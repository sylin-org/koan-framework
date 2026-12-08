using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Outbox;
using Koan.Testing.Integration;
using Koan.Tests.MultiNodeContention.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Tests.MultiNodeContention.Specs;

/// <summary>A business mutation that commits together with the outbox work it emits.</summary>
public class ContentionOrder : Entity
{
    public string Marker { get; set; } = "";

    public string Replica { get; set; } = "";
}

/// <summary>
/// The transactional outbox under four replicas sharing one SQLite file, every replica's <c>KoanOutboxSweeper</c>
/// sweeping on a short interval. A replica claims an entry with a lease written as a compare-and-set on the entry's
/// revision, dispatches it, and deletes it; every other replica races it for the same rows. Whatever the interleaving,
/// each entry is dispatched exactly once and no entry is left pending, leased or dead - including one whose lease
/// belongs to a replica that died mid-dispatch, which no survivor may take while the lease is live.
/// <para>
/// Scope: the work is enlisted through <see cref="KoanOutboxWriter"/> directly, with a probe kind and a recording
/// handler, so this proves the shared lease-CAS dispatch every outbox kind rides on - outbox entries are dispatched
/// exactly once. It does not prove that <c>.Emits(...)</c> event emission or <c>.Enqueue&lt;TJob&gt;(...)</c> job enqueue
/// enlist in the outbox, nor that a job lands and runs exactly once across replicas; <c>.Enqueue&lt;TJob&gt;</c> end to
/// end is <see cref="OutboxJobEnqueueContentionSpec"/>'s proof.
/// </para>
/// </summary>
public sealed class OutboxLeaseContentionSpec
{
    private const int MutationCount = 200;
    private const int OrphanCount = 50;
    private const int SweepBatchSize = 50;
    private const string MutationPrefix = "mutation-";
    private const string OrphanPrefix = "orphan-";
    private const string CrashedMarker = "crashed-lease";
    private const string DeadReplica = "dead-replica";
    private const string SurvivorPrefix = "survivor-";

    // Short enough that phase 2 drains its orphans in a handful of sweeps; long enough that four sweepers' empty CAS
    // attempts do not keep SQLite's single write lock busy and starve the writers they are meant to race.
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMilliseconds(25);

    // Past the lease the dead replica writes (the default LeaseDuration), so advancing a survivor's clock by this much
    // turns the live lease into an expired one. No spec waits for a lease: every clock in the crash spec is a fake.
    private static readonly TimeSpan PastTheLease = new OutboxOptions().LeaseDuration + TimeSpan.FromSeconds(1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Outbox_work_spread_across_four_sweeping_replicas_is_delivered_exactly_once_and_nothing_stays_leased()
    {
        using var store = SharedSqliteStore.Create();
        var recorder = new DeliveryRecorder();
        var replicas = new List<IntegrationHost>();
        try
        {
            for (var ordinal = 0; ordinal < ReplicaSettings.ReplicaCount; ordinal++)
            {
                replicas.Add(await StartSweepingReplica(store, ReplicaSettings.ReplicaName(ordinal), recorder));
                // The first replica provisions the schema alone: concurrent cold provisioning is ConcurrentColdStartSpec's
                // proof, and this spec isolates lease contention from it.
                if (ordinal == 0) await ProvisionSchema(replicas[0]);
            }

            // Phase 1: 200 mutations, each committing its row and its outbox entry atomically, spread round-robin over
            // the four replicas and written concurrently. The writing replica claims its entry right after commit while
            // all four sweepers race it for the same row.
            var mutations = Enumerable.Range(0, MutationCount).Select(static i => MutationPrefix + i.ToString("D3")).ToArray();
            await Contention.ReleaseTogether(replicas.Count, async ordinal =>
            {
                var replica = replicas[ordinal];
                using var scope = replica.Enter();
                var writer = replica.Services.GetRequiredService<KoanOutboxWriter>();
                for (var i = ordinal; i < mutations.Length; i += replicas.Count)
                    await Mutate(writer, mutations[i], ReplicaSettings.ReplicaName(ordinal));
                return ordinal;
            }, Ct);

            (await Contention.Within(recorder.WhenDelivered(mutations), Ct)).Should().BeTrue(
                $"every committed mutation's outbox work must be delivered; still missing: {string.Join(", ", recorder.Missing(mutations).Take(10))}");

            // Phase 2: 50 entries committed with no writer left to flush them (as if each writer died between its commit
            // and its post-commit flush), landed in one batch. Only the sweepers can deliver them, so all four sweepers
            // contend for the same pages of the same rows.
            var orphans = Enumerable.Range(0, OrphanCount).Select(static i => OrphanPrefix + i.ToString("D3")).ToArray();
            using (replicas[0].Enter())
            {
                var now = TimeProvider.System.GetUtcNow();
                var entries = orphans.Select(marker => new KoanOutboxEntry
                {
                    Kind = OutboxProbe.Kind,
                    PayloadJson = OutboxProbe.Payload(marker),
                    Status = OutboxStatus.Pending,
                    VisibleAt = now,
                    CreatedAt = now,
                    Revision = Guid.NewGuid()
                }).ToList();
                (await KoanOutboxEntry.UpsertMany(entries, Ct)).Should().Be(OrphanCount);
            }

            (await Contention.Within(recorder.WhenDelivered(orphans), Ct)).Should().BeTrue(
                $"every orphaned entry must be swept; still missing: {string.Join(", ", recorder.Missing(orphans).Take(10))}");

            var leftovers = await OutboxRows(replicas[0]);
            leftovers.Should().BeEmpty(
                $"a delivered entry is deleted; left behind: {string.Join("; ", leftovers.Select(Describe))}");

            using (replicas[0].Enter())
                (await ContentionOrder.All(Ct)).Should().HaveCount(MutationCount, "every mutation committed exactly once");
        }
        finally
        {
            foreach (var replica in replicas) await replica.DisposeAsync();
        }

        // Read after every sweeper has stopped, so a late second delivery cannot slip in after the assertion.
        var deliveries = recorder.Snapshot();
        var expected = Enumerable.Range(0, MutationCount).Select(static i => MutationPrefix + i.ToString("D3"))
            .Concat(Enumerable.Range(0, OrphanCount).Select(static i => OrphanPrefix + i.ToString("D3")))
            .ToArray();
        deliveries.Keys.Should().BeEquivalentTo(expected, "only the work that was written is delivered");
        deliveries.Where(static pair => pair.Value.Count != 1)
            .Select(static pair => $"{pair.Key} x{pair.Value.Count} by {string.Join("+", pair.Value)}")
            .Should().BeEmpty("each outbox entry is delivered exactly once across all four replicas");
    }

    [Fact]
    public async Task An_entry_leased_by_a_replica_that_died_mid_dispatch_is_recovered_and_delivered_once_by_a_survivor()
    {
        using var store = SharedSqliteStore.Create();
        var recorder = new DeliveryRecorder();
        var crashing = new CrashingOutboxHandler();
        var deadClock = new FakeTimeProvider(TimeProvider.System.GetUtcNow());

        // The doomed replica: no sweeper, a fake clock (the processor's time seam stamps the lease from it), and a
        // handler that never returns.
        var dead = await store.Replica(services =>
        {
            services.AddSingleton<IKoanOutboxHandler>(crashing);
            services.Configure<OutboxOptions>(options => options.EnableSweeper = false);
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(deadClock);
        }).Start(Ct);

        var survivors = new List<IntegrationHost>();
        try
        {
            // The mutation commits, and the dead replica's own post-commit flush claims the entry and hands it to the
            // handler, which hangs: the lease is taken and the delivery is in flight when the replica dies. The flush
            // runs inside the commit, so the mutation itself never returns; it is left running, as a killed process
            // leaves its work.
            Task inFlight;
            using (dead.Enter())
            {
                var writer = dead.Services.GetRequiredService<KoanOutboxWriter>();
                inFlight = Task.Run(() => Mutate(writer, CrashedMarker, DeadReplica), Ct);
            }

            (await Contention.Within(crashing.Entered, Ct)).Should().BeTrue("the dead replica claims the entry before it dies");
            var claimed = await crashing.Entered;
            claimed.Owner.Should().NotBeNullOrWhiteSpace("a claim writes its owner");

            var leased = (await OutboxRows(dead, untilEmpty: false)).Should().ContainSingle().Which;
            leased.Id.Should().Be(claimed.Id);
            leased.Status.Should().Be(OutboxStatus.Pending, "a claimed entry stays pending until it is settled");
            leased.Owner.Should().Be(claimed.Owner, "the stored lease is the dead replica's");
            leased.LeaseUntil.Should().NotBeNull()
                .And.BeAfter(deadClock.GetUtcNow(), "the dead replica's lease is live when it dies");

            // The replica dies with the lease held.
            await dead.DisposeAsync();

            // The survivors share one fake clock that starts where the dead replica's stood, and flush on demand rather
            // than on a sweep timer, so whether the lease is live or expired is decided by the clock, not by timing.
            var survivorClock = new FakeTimeProvider(deadClock.GetUtcNow());
            for (var ordinal = 0; ordinal < ReplicaSettings.ReplicaCount - 1; ordinal++)
                survivors.Add(await StartRecoveringReplica(store, SurvivorPrefix + ordinal, recorder, survivorClock));

            // Negative control: while the lease is live, no survivor may take the entry - not even all three at once.
            (await FlushTogether(survivors)).Should().Be(0, "a live lease is honoured by every survivor");
            recorder.Snapshot().Should().BeEmpty("no survivor delivers an entry another replica holds a live lease on");
            (await OutboxRows(survivors[0], untilEmpty: false)).Should().ContainSingle(
                "the leased entry stays in the outbox while its lease is live");

            // The lease expires, and the three survivors race to reclaim it: exactly one wins.
            survivorClock.Advance(PastTheLease);
            (await FlushTogether(survivors)).Should().Be(1, "exactly one survivor reclaims the expired lease and delivers the entry");

            var leftovers = await OutboxRows(survivors[0], untilEmpty: false);
            leftovers.Should().BeEmpty(
                $"the recovered entry is settled; left behind: {string.Join("; ", leftovers.Select(Describe))}");

            using (survivors[0].Enter())
                (await ContentionOrder.Query(order => order.Marker == CrashedMarker, Ct)).Should().ContainSingle(
                    "the mutation committed before its replica died");

            inFlight.IsCompleted.Should().BeFalse("the dead replica never completed or settled its delivery");
        }
        finally
        {
            foreach (var survivor in survivors) await survivor.DisposeAsync();
            await dead.DisposeAsync();
        }

        crashing.Dispatches.Should().Be(1, "the dead replica began the delivery once and never finished it");
        var deliveries = recorder.Snapshot();
        deliveries.Keys.Should().BeEquivalentTo(new[] { CrashedMarker });
        deliveries[CrashedMarker].Should().ContainSingle("the recovered entry is delivered exactly once")
            .Which.Should().StartWith(SurvivorPrefix);
    }

    private static Task<IntegrationHost> StartSweepingReplica(SharedSqliteStore store, string name, DeliveryRecorder recorder)
        => store.Replica(services =>
        {
            services.AddSingleton<IKoanOutboxHandler>(new RecordingOutboxHandler(name, recorder));
            services.Configure<OutboxOptions>(options =>
            {
                options.Mode = OutboxMode.Auto;
                options.EnableSweeper = true;
                options.SweepInterval = SweepInterval;
                options.BatchSize = SweepBatchSize;
            });
        }).WithWorkers().Start(Ct); // the sweeper is a periodic worker a test host holds unless asked

    /// <summary>A survivor: no sweep timer, the shared fake clock as its time seam, and a recording handler.</summary>
    private static Task<IntegrationHost> StartRecoveringReplica(
        SharedSqliteStore store,
        string name,
        DeliveryRecorder recorder,
        TimeProvider clock)
        => store.Replica(services =>
        {
            services.AddSingleton<IKoanOutboxHandler>(new RecordingOutboxHandler(name, recorder));
            services.Configure<OutboxOptions>(options =>
            {
                options.Mode = OutboxMode.Auto;
                options.EnableSweeper = false;
                options.BatchSize = SweepBatchSize;
            });
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(clock);
        }).Start(Ct);

    /// <summary>One sweep by every replica, released together; answers how many entries they dispatched in total.</summary>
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

    private static async Task ProvisionSchema(IntegrationHost replica)
    {
        using var scope = replica.Enter();
        _ = await KoanOutboxEntry.All(Ct);
        _ = await ContentionOrder.All(Ct);
    }

    private static async Task Mutate(KoanOutboxWriter writer, string marker, string replica)
    {
        var enlisted = false;
        await EntityContext.Atomic(async ct =>
        {
            await new ContentionOrder { Marker = marker, Replica = replica }.Save(ct);
            enlisted = await writer.TryEnqueue(OutboxProbe.Kind, OutboxProbe.Payload(marker), ct);
        }, Ct);
        enlisted.Should().BeTrue($"{marker} must enlist in the outbox: SQLite is a durable adapter under OutboxMode.Auto");
    }

    /// <summary>The outbox rows as <paramref name="replica"/> reads them; by default, once they have drained.</summary>
    private static async Task<IReadOnlyList<KoanOutboxEntry>> OutboxRows(IntegrationHost replica, bool untilEmpty = true)
    {
        using var scope = replica.Enter();
        return untilEmpty
            ? await Contention.UntilEmpty(() => KoanOutboxEntry.All(Ct), Ct)
            : await KoanOutboxEntry.All(Ct);
    }

    private static string Describe(KoanOutboxEntry entry)
        => $"{OutboxProbe.Marker(entry)} status={entry.Status} owner={entry.Owner ?? "-"} lease={entry.LeaseUntil?.ToString("O") ?? "-"} attempts={entry.Attempts} error={entry.LastError ?? "-"}";
}
