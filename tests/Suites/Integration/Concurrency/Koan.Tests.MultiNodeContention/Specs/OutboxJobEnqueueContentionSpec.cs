using System.Collections.Concurrent;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Jobs;
using Koan.Jobs.Testing;
using Koan.Testing.Integration;
using Koan.Tests.MultiNodeContention.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Tests.MultiNodeContention.Specs;

/// <summary>A shipment whose every committed save enqueues the label job that prints it, through the outbox.</summary>
public class ContentionShipment : Entity, IConfiguredEntity
{
    public string Destination { get; set; } = "";

    public static void Configure() => ContentionShipment.Lifecycle.Enqueue(context => new ShipmentLabelJob
    {
        Id = ShipmentLabelJob.For(context.Current.Id),
        ShipmentId = context.Current.Id
    });
}

/// <summary>Prints one shipment's label. Every execution is recorded with the replica that ran it.</summary>
public class ShipmentLabelJob : Entity, IKoanJob<ShipmentLabelJob>
{
    private const string IdPrefix = "label-";

    public string ShipmentId { get; set; } = "";

    public static string For(string shipmentId) => IdPrefix + shipmentId;

    public static Task Execute(ShipmentLabelJob job, JobContext ctx, CancellationToken ct)
    {
        LabelExecutions.Record(job.ShipmentId, ctx.Services.GetService<ReplicaIdentity>()?.Name ?? ReplicaIdentity.Unknown);
        return Task.CompletedTask;
    }
}

/// <summary>Every label job execution in the process, by shipment. The assembly runs its specs one at a time.</summary>
internal static class LabelExecutions
{
    private static readonly ConcurrentQueue<(string Shipment, string Replica)> Runs = new();

    public static void Reset() => Runs.Clear();

    public static void Record(string shipment, string replica) => Runs.Enqueue((shipment, replica));

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ByShipment()
        => Runs.GroupBy(static run => run.Shipment, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => (IReadOnlyList<string>)group.Select(static run => run.Replica).ToArray(),
                StringComparer.Ordinal);
}

/// <summary>Names the label job as a work type even where generated discovery is not wired.</summary>
internal sealed class ShipmentLabelJobContributor : IJobTypeContributor
{
    public IEnumerable<Type> GetWorkTypes(IServiceProvider services)
    {
        yield return typeof(ShipmentLabelJob);
    }
}

/// <summary>
/// End-to-end <c>.Enqueue&lt;TJob&gt;</c> over the transactional outbox, across replicas sharing one SQLite WAL file
/// (DATA-0184 Decision C). A shipment's save and its job's outbox entry commit together; the entry is dispatched by one
/// replica (the writer's post-commit flush or any replica's sweeper, racing on the lease CAS) into the Jobs ledger; and
/// the job is claimed and run by one replica (every replica draining at once, racing on the claim CAS). Whatever the
/// interleaving, every enqueued job yields exactly one <see cref="JobRecord"/> and runs exactly once - including when the
/// replica that dispatched an entry dies before it can settle (delete) it, and a survivor replays the entry after the
/// job already ran.
/// <para>
/// Revert for the crash spec: in <c>src/Koan.Jobs/Outbox/JobsOutboxHandler.cs</c>, submit through
/// <c>coordinator.Submit(job, payload.Action, after, ct)</c> instead of
/// <c>owned.SubmitFromOutbox(job, payload.Action, after, entry.Id, ct)</c>: the replay appends a second
/// <see cref="JobRecord"/> beside the completed one and the label runs twice. Replacing the derived-id
/// <c>AppendIfAbsent</c> in <c>JobCoordinator.Accept</c> with <c>AppendCoalescing</c> leaves the crash spec green (its
/// fast-path read finds the completed job) - that hole is <c>OutboxReplicaReplaySpec</c>'s proof.
/// </para>
/// </summary>
public sealed class OutboxJobEnqueueContentionSpec
{
    private const int ShipmentCount = 20;
    private const int SweepBatchSize = 25;
    private const string ShipmentPrefix = "shipment-";
    private const string WarmupShipment = "shipment-warmup";
    private const string CrashedShipment = "shipment-crashed";
    private const string DeadReplica = "dead-replica";
    private const string SurvivorPrefix = "survivor-";
    private const string Destination = "Lisbon";

    // The outbox kind Koan.Jobs dispatches .Enqueue<TJob> entries under (JobsOutboxHandler.KindName, internal to Jobs).
    private const string JobsEnqueueKind = "jobs.enqueue";

    // As OutboxLeaseContentionSpec: short enough that the sweepers race the writers' own flushes, long enough that four
    // sweepers' empty CAS attempts do not starve the writers of SQLite's single write lock.
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(25);

    // Past the lease the dead replica writes, so advancing the survivors' clock by this much expires it.
    private static readonly TimeSpan PastTheLease = new OutboxOptions().LeaseDuration + TimeSpan.FromSeconds(1);

    // Disposing the dead replica must not wait on its hung dispatch; past this bound the spec fails instead of hanging.
    private static readonly TimeSpan DeadReplicaDisposeBound = TimeSpan.FromSeconds(30);

    private static readonly string LabelWorkType = typeof(ShipmentLabelJob).FullName!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Jobs_enqueued_through_the_outbox_on_four_racing_replicas_each_land_once_and_run_once()
    {
        LabelExecutions.Reset();
        using var store = SharedSqliteStore.Create();
        var dispatches = new DeliveryRecorder();
        var replicas = new List<IntegrationHost>();
        string[] shipments;
        try
        {
            for (var ordinal = 0; ordinal < ReplicaSettings.ReplicaCount; ordinal++)
            {
                replicas.Add(await StartSweepingReplica(store, ReplicaSettings.ReplicaName(ordinal), dispatches));
                // The first replica carries one shipment end to end alone, provisioning every table on the path (the
                // Entity, the outbox, the job work item, the ledger): cold provisioning is ConcurrentColdStartSpec's proof.
                if (ordinal == 0) await WarmUp(replicas[0]);
            }

            // Phase 1: forty shipments saved concurrently, round-robin over the four replicas. Each save commits its row
            // and its job's outbox entry atomically; the writer's post-commit flush and all four sweepers race to
            // dispatch every entry into the Jobs ledger.
            shipments = Enumerable.Range(0, ShipmentCount).Select(static i => ShipmentPrefix + i.ToString("D3")).ToArray();
            await Contention.ReleaseTogether(replicas.Count, async ordinal =>
            {
                using var scope = replicas[ordinal].Enter();
                for (var i = ordinal; i < shipments.Length; i += replicas.Count)
                    await SaveShipment(shipments[i]);
                return ordinal;
            }, Ct);

            var undrained = await OutboxRows(replicas[0], untilEmpty: true);
            undrained.Should().BeEmpty(
                $"every committed shipment's job entry is dispatched and settled; left behind: {string.Join("; ", undrained.Select(Describe))}");

            // Phase 2: all four replicas drain the ledger at once, racing to claim every queued label job.
            await DrainTogether(replicas);

            var expected = shipments.Prepend(WarmupShipment).ToArray();
            var records = await LabelRecords(replicas[0]);
            records.Should().HaveCount(expected.Length, "every enqueued job yields exactly one JobRecord");
            records.Select(static record => record.WorkId)
                .Should().BeEquivalentTo(expected.Select(ShipmentLabelJob.For), "each shipment's job lands once, for that shipment");
            records.Should().OnlyContain(static record => record.Status == JobStatus.Completed, "every landed job ran to completion");
        }
        finally
        {
            for (var i = replicas.Count - 1; i >= 0; i--) await replicas[i].DisposeAsync();
        }

        // Read after every sweeper has stopped, so a late second dispatch or run cannot slip in after the assertion.
        var everyShipment = shipments.Prepend(WarmupShipment).ToArray();
        dispatches.Snapshot().Should().HaveCount(everyShipment.Length, "one outbox entry is enlisted per committed shipment");
        dispatches.Snapshot().Where(static pair => pair.Value.Count != 1)
            .Select(static pair => $"{pair.Key} x{pair.Value.Count} by {string.Join("+", pair.Value)}")
            .Should().BeEmpty("each job's outbox entry is dispatched exactly once across the four replicas");

        var runs = LabelExecutions.ByShipment();
        runs.Keys.Should().BeEquivalentTo(everyShipment, "only the enqueued labels run");
        runs.Where(static pair => pair.Value.Count != 1)
            .Select(static pair => $"{pair.Key} x{pair.Value.Count} by {string.Join("+", pair.Value)}")
            .Should().BeEmpty("each label job runs exactly once across the four replicas");
    }

    [Fact]
    public async Task An_entry_replayed_after_its_dispatcher_died_before_settle_never_lands_or_runs_its_job_twice()
    {
        LabelExecutions.Reset();
        using var store = SharedSqliteStore.Create();
        var deadClock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());
        DiesBeforeSettleOutboxHandler? dying = null;

        // The doomed replica: no sweeper, a fake clock (the outbox stamps its lease from it), and its real handlers
        // wrapped so the dispatch completes - the job is appended to the ledger - and the replica then never settles.
        var dead = await store.Replica(services =>
        {
            services.AddSingleton(new ReplicaIdentity(DeadReplica));
            services.AddSingleton<IJobTypeContributor, ShipmentLabelJobContributor>();
            services.Configure<OutboxOptions>(options => options.EnableSweeper = false);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(deadClock);
            OutboxHandlerDecoration.Decorate(services, inner => inner.Kind == JobsEnqueueKind
                ? (dying = new DiesBeforeSettleOutboxHandler(inner))
                : inner);
        }).Start(Ct);

        var survivors = new List<IntegrationHost>();
        try
        {
            // The shipment commits; the dead replica's own post-commit flush claims its entry and dispatches it into the
            // ledger, then hangs before settling. The flush runs inside the save, so the save never returns: it is left
            // running, as a killed process leaves its work.
            using (dead.Enter())
            {
                // Resolving the handlers builds the wrapper, so the spec can wait on it.
                _ = dead.Services.GetServices<IKoanOutboxHandler>().ToArray();
                _ = Task.Run(() => SaveShipment(CrashedShipment), Ct);
            }

            dying.Should().NotBeNull("the dead replica's jobs outbox handler is wrapped");
            (await Contention.Within(dying!.Dispatched, Ct)).Should().BeTrue("the dead replica dispatches the entry before it dies");
            var dispatched = await dying.Dispatched;

            var stranded = (await OutboxRows(dead, untilEmpty: false)).Should().ContainSingle(
                "the dispatched entry was never settled").Which;
            stranded.Id.Should().Be(dispatched.Id);
            stranded.LeaseUntil.Should().NotBeNull()
                .And.BeAfter(deadClock.GetUtcNow(), "the dead replica's lease is live when it dies");
            (await LabelRecords(dead)).Should().ContainSingle("the dispatch appended the job before the replica died")
                .Which.Status.Should().Be(JobStatus.Queued);

            // A replica that died is disposed while its save still hangs; bound the dispose so a shutdown that waited on
            // that in-flight work fails here instead of hanging until the test-host timeout.
            await dead.DisposeAsync().AsTask().WaitAsync(DeadReplicaDisposeBound, Ct);

            // Three survivors share one fake clock that starts where the dead replica's stood, and flush and drain on
            // demand, so whether the lease is live or expired is decided by the clock, not by timing.
            var survivorClock = new FakeTimeProvider(deadClock.GetUtcNow());
            for (var ordinal = 0; ordinal < ReplicaSettings.ReplicaCount - 1; ordinal++)
                survivors.Add(await StartRecoveringReplica(store, SurvivorPrefix + ordinal, survivorClock));

            // The job the dead replica appended is in the ledger: the survivors race to run it, and one does.
            await DrainTogether(survivors);
            (await LabelRecords(survivors[0])).Should().ContainSingle()
                .Which.Status.Should().Be(JobStatus.Completed, "a survivor ran the job the dead replica appended");

            // While the stranded entry's lease is live, no survivor takes it.
            (await FlushTogether(survivors)).Should().Be(0, "a live lease is honoured by every survivor");

            // The lease expires and the survivors race to reclaim the entry: one replays it into the Jobs handler. The job
            // it submits already exists - and already ran - so the replay lands nothing.
            survivorClock.Advance(PastTheLease);
            (await FlushTogether(survivors)).Should().Be(1, "exactly one survivor reclaims and replays the stranded entry");
            var leftovers = await OutboxRows(survivors[0], untilEmpty: false);
            leftovers.Should().BeEmpty($"the replayed entry is settled; left behind: {string.Join("; ", leftovers.Select(Describe))}");

            // Nothing new is claimable after the replay.
            await DrainTogether(survivors);

            var records = await LabelRecords(survivors[0]);
            records.Should().ContainSingle("a replayed outbox entry never appends a second JobRecord")
                .Which.Status.Should().Be(JobStatus.Completed, "a replay never puts a settled job back in the queue");
            records[0].WorkId.Should().Be(ShipmentLabelJob.For(CrashedShipment));

            using (survivors[0].Enter())
                (await ContentionShipment.Query(shipment => shipment.Id == CrashedShipment, Ct)).Should().ContainSingle(
                    "the shipment committed before its replica died");
        }
        finally
        {
            // The survivors settled the entry, so the dead replica's fenced failure bookkeeping writes nothing; ending the
            // hung dispatch keeps its pending save from outliving this spec in the shared, serial test process.
            dying?.Kill();
            for (var i = survivors.Count - 1; i >= 0; i--) await survivors[i].DisposeAsync();
            await dead.DisposeAsync();
        }

        dying!.Dispatches.Should().Be(1, "the dead replica dispatched the entry once and never settled it");
        var runs = LabelExecutions.ByShipment();
        runs.Keys.Should().BeEquivalentTo(new[] { CrashedShipment });
        runs[CrashedShipment].Should().ContainSingle("the label job runs exactly once despite the replay")
            .Which.Should().StartWith(SurvivorPrefix);
    }

    private static Task<IntegrationHost> StartSweepingReplica(SharedSqliteStore store, string name, DeliveryRecorder dispatches)
        => store.Replica(services =>
        {
            services.AddSingleton(new ReplicaIdentity(name));
            services.AddSingleton<IJobTypeContributor, ShipmentLabelJobContributor>();
            services.Configure<OutboxOptions>(options =>
            {
                options.Mode = OutboxMode.Auto;
                options.EnableSweeper = true;
                options.SweepInterval = SweepInterval;
                options.BatchSize = SweepBatchSize;
            });
            OutboxHandlerDecoration.Decorate(services, inner => new ObservedOutboxHandler(inner, name, dispatches));
        }).WithWorkers().Start(Ct); // the sweeper is a periodic worker a test host holds unless asked

    /// <summary>A survivor: no sweep timer, the shared fake clock as its time seam, and its real handlers.</summary>
    private static Task<IntegrationHost> StartRecoveringReplica(SharedSqliteStore store, string name, TimeProvider clock)
        => store.Replica(services =>
        {
            services.AddSingleton(new ReplicaIdentity(name));
            services.AddSingleton<IJobTypeContributor, ShipmentLabelJobContributor>();
            services.Configure<OutboxOptions>(options =>
            {
                options.Mode = OutboxMode.Auto;
                options.EnableSweeper = false;
                options.BatchSize = SweepBatchSize;
            });
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(clock);
        }).Start(Ct);

    private static async Task WarmUp(IntegrationHost replica)
    {
        using (replica.Enter())
            await SaveShipment(WarmupShipment);
        (await OutboxRows(replica, untilEmpty: true)).Should().BeEmpty("the warm-up shipment's job entry is dispatched and settled");
        await DrainTogether([replica]);
    }

    /// <summary>
    /// One save inside an atomic scope: the shipment and its job's outbox entry commit together, so the job travels
    /// through the outbox rather than being submitted directly.
    /// </summary>
    private static Task SaveShipment(string id)
        => EntityContext.Atomic(async ct =>
        {
            await new ContentionShipment { Id = id, Destination = Destination }.Save(ct);
        }, Ct);

    /// <summary>Every replica drains its ready jobs at once, through the production claim/run/settle path.</summary>
    private static async Task DrainTogether(IReadOnlyList<IntegrationHost> replicas)
        => await Contention.ReleaseTogether(replicas.Count, async ordinal =>
        {
            var replica = replicas[ordinal];
            using var scope = replica.Enter();
            await JobsTestDriver.From(replica.Services).Drain(Ct);
            return ordinal;
        }, Ct);

    /// <summary>One flush by every replica, released together; answers how many entries they dispatched in total.</summary>
    private static async Task<int> FlushTogether(IReadOnlyList<IntegrationHost> replicas)
    {
        var dispatched = await Contention.ReleaseTogether(replicas.Count, async ordinal =>
        {
            var replica = replicas[ordinal];
            using var scope = replica.Enter();
            return await replica.Services.GetRequiredService<IKoanOutboxProcessor>().FlushPending(Ct);
        }, Ct);
        return dispatched.Sum();
    }

    /// <summary>The label jobs' ledger rows, as <paramref name="replica"/> reads them from the shared file.</summary>
    private static async Task<IReadOnlyList<JobRecord>> LabelRecords(IntegrationHost replica)
    {
        using var scope = replica.Enter();
        var workType = LabelWorkType;
        return await JobRecord.Query(record => record.WorkType == workType, Ct);
    }

    /// <summary>The outbox rows as <paramref name="replica"/> reads them; when asked, once they have drained.</summary>
    private static async Task<IReadOnlyList<KoanOutboxEntry>> OutboxRows(IntegrationHost replica, bool untilEmpty)
    {
        using var scope = replica.Enter();
        return untilEmpty
            ? await Contention.UntilEmpty(() => KoanOutboxEntry.All(Ct), Ct)
            : await KoanOutboxEntry.All(Ct);
    }

    private static string Describe(KoanOutboxEntry entry)
        => $"{entry.Id} kind={entry.Kind} status={entry.Status} owner={entry.Owner ?? "-"} lease={entry.LeaseUntil?.ToString("O") ?? "-"} attempts={entry.Attempts} error={entry.LastError ?? "-"}";
}
