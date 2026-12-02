using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Jobs.Tests;

/// <summary>
/// DATA-0184 Decision C: two replicas replaying one outbox entry can both miss the job the first dispatch appended (each
/// read before it landed), so the append of the outbox-derived job id must itself be insert-if-absent. A replay never
/// overwrites the stored job: a Running row keeps its Status and Revision, and exactly one JobRecord exists.
/// </summary>
public sealed class OutboxReplicaReplaySpec
{
    private const string EntryId = "outbox-replica-entry";

    [Fact]
    public async Task Concurrent_replays_of_one_outbox_entry_leave_the_running_job_untouched()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await JobsHarness.StartInMemoryAsync();
        using var appScope = AppHost.PushScope(host.Services);

        var jobId = JobRecord.OutboxSubmissionId(EntryId);
        var coordinator = (JobCoordinator)host.Coordinator;

        // Replica A dispatches the entry; a worker claims the job.
        var first = await coordinator.SubmitFromOutbox(Work(), "", null, EntryId, ct);
        first.JobId.Should().Be(jobId);
        var now = host.Clock.GetUtcNow();
        var claimed = await host.Ledger.ClaimNext("worker-a", now, now.AddMinutes(5), Array.Empty<string>(), ct);
        claimed.Should().NotBeNull();
        claimed!.Id.Should().Be(jobId);
        claimed.Status.Should().Be(JobStatus.Running);
        var runningRevision = claimed.Revision;

        // Two stale replicas replay the same entry. Each read the ledger before replica A's append landed, so the
        // coordinator's fast-path read misses; only the append itself can refuse the duplicate.
        var stale = ActivatorUtilities.CreateInstance<JobCoordinator>(host.Services, new StaleReadLedger(host.Ledger, jobId));
        var replays = await Task.WhenAll(
            Task.Run(() => stale.SubmitFromOutbox(Work(), "", null, EntryId, ct), ct),
            Task.Run(() => stale.SubmitFromOutbox(Work(), "", null, EntryId, ct), ct));

        replays.Select(handle => handle.JobId).Should().AllBe(jobId, "a replay answers with the job the first dispatch appended");
        var stored = await host.Ledger.Get(jobId, ct);
        stored.Should().NotBeNull();
        stored!.Status.Should().Be(JobStatus.Running, "a replay must never put a running job back in the queue");
        stored.Revision.Should().Be(runningRevision, "a replay must never write over the stored job");
        stored.Owner.Should().Be("worker-a");
        (await host.Ledger.Query(new JobQuery(WorkType: typeof(GreetJob).FullName), ct))
            .Should().ContainSingle("one outbox entry submits exactly one JobRecord");
    }

    [Fact]
    public async Task DataJobLedger_AppendIfAbsent_never_overwrites_a_held_id()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await JobsHarness.StartInMemoryAsync();
        using var appScope = AppHost.PushScope(host.Services);

        var ledger = new DataJobLedger(Options.Create(new JobsOptions()), host.Services.GetRequiredService<JobTypeRegistry>());
        var now = host.Clock.GetUtcNow();
        var jobId = JobRecord.OutboxSubmissionId(EntryId);

        (await ledger.AppendIfAbsent(Record(jobId, now), ct)).Should().BeNull("the first append of an absent id lands");
        var claimed = await ledger.ClaimNext("worker-a", now, now.AddMinutes(5), Array.Empty<string>(), ct);
        claimed.Should().NotBeNull();
        claimed!.Id.Should().Be(jobId);
        var runningRevision = claimed.Revision;

        var holders = await Task.WhenAll(
            Task.Run(() => ledger.AppendIfAbsent(Record(jobId, now), ct), ct),
            Task.Run(() => ledger.AppendIfAbsent(Record(jobId, now), ct), ct));

        holders.Select(holder => holder?.Id).Should().AllBe(jobId, "the row holding the id answers every replay");
        var stored = await ledger.Get(jobId, ct);
        stored!.Status.Should().Be(JobStatus.Running);
        stored.Revision.Should().Be(runningRevision);
        (await ledger.Query(new JobQuery(WorkType: typeof(GreetJob).FullName), ct)).Should().ContainSingle();
    }

    private static GreetJob Work() => new() { Id = "outbox-replica-work", Name = "replica" };

    private static JobRecord Record(string id, DateTimeOffset now) => new()
    {
        Id = id,
        WorkType = typeof(GreetJob).FullName!,
        WorkId = "outbox-replica-work",
        Action = "",
        Lane = "default",
        Status = JobStatus.Queued,
        FirstSubmittedAt = now,
        VisibleAt = now,
    };

    /// <summary>The ledger as a stale replica saw it: its read of <paramref name="staleId"/> predates the append, so it
    /// answers null. Every write goes to the real ledger.</summary>
    private sealed class StaleReadLedger(IJobLedger inner, string staleId) : IJobLedger
    {
        public Task Append(JobRecord record, CancellationToken ct) => inner.Append(record, ct);
        public Task AppendMany(IReadOnlyCollection<JobRecord> records, CancellationToken ct) => inner.AppendMany(records, ct);

        public Task<JobRecord?> Get(string jobId, CancellationToken ct)
            => string.Equals(jobId, staleId, StringComparison.Ordinal) ? Task.FromResult<JobRecord?>(null) : inner.Get(jobId, ct);

        public Task<JobRecord?> FindCoalescing(string workType, string coalesceKey, CancellationToken ct)
            => inner.FindCoalescing(workType, coalesceKey, ct);
        public Task<JobRecord?> AppendCoalescing(JobRecord record, CancellationToken ct) => inner.AppendCoalescing(record, ct);
        public Task<JobRecord?> AppendIfAbsent(JobRecord record, CancellationToken ct) => inner.AppendIfAbsent(record, ct);

        public Task<JobRecord?> ClaimNext(string owner, DateTimeOffset now, DateTimeOffset leaseUntil,
            IReadOnlyCollection<string> saturatedLanes, CancellationToken ct,
            IReadOnlyDictionary<string, PoolDispatchContext>? pools = null)
            => inner.ClaimNext(owner, now, leaseUntil, saturatedLanes, ct, pools);

        public Task<bool> Update(JobRecord record, CancellationToken ct) => inner.Update(record, ct);
        public Task<bool> TryReserve(string jobId, string hand, DateTimeOffset reservedUntil, DateTimeOffset now, CancellationToken ct)
            => inner.TryReserve(jobId, hand, reservedUntil, now, ct);
        public Task<IReadOnlyList<JobRecord>> ReservationCandidates(DateTimeOffset now, int limit, CancellationToken ct)
            => inner.ReservationCandidates(now, limit, ct);
        public Task<IReadOnlyList<JobRecord>> Reservations(CancellationToken ct) => inner.Reservations(ct);
        public Task<IReadOnlyList<JobRecord>> Stuck(DateTimeOffset now, int limit, CancellationToken ct) => inner.Stuck(now, limit, ct);
        public Task<IReadOnlyList<JobRecord>> Orphaned(IReadOnlyCollection<string> liveOwners, int limit, CancellationToken ct)
            => inner.Orphaned(liveOwners, limit, ct);
        public Task<IReadOnlyDictionary<string, int>> RunningLoad(IReadOnlyCollection<string> owners, CancellationToken ct)
            => inner.RunningLoad(owners, ct);
        public Task<IReadOnlyList<JobRecord>> Query(JobQuery query, CancellationToken ct) => inner.Query(query, ct);
        public Task SetGate(string gateKey, DateTimeOffset releaseAt, string? reason, CancellationToken ct)
            => inner.SetGate(gateKey, releaseAt, reason, ct);
        public Task<IReadOnlyList<JobGateRecord>> ActiveGates(DateTimeOffset now, CancellationToken ct) => inner.ActiveGates(now, ct);
        public Task<int> PurgeReleasedGates(DateTimeOffset now, int limit, CancellationToken ct) => inner.PurgeReleasedGates(now, limit, ct);
        public Task<int> PurgeArchivable(DateTimeOffset olderThan, int limit, CancellationToken ct)
            => inner.PurgeArchivable(olderThan, limit, ct);
        public Task<int> PurgeFailed(DateTimeOffset olderThan, int limit, CancellationToken ct) => inner.PurgeFailed(olderThan, limit, ct);
        public Task<int> TrimTerminal(string workType, int keep, int limit, CancellationToken ct)
            => inner.TrimTerminal(workType, keep, limit, ct);
        public Task<long> CountActive(string workType, CancellationToken ct) => inner.CountActive(workType, ct);
        public Task<JobsHealthSnapshot> HealthSnapshot(DateTimeOffset now, CancellationToken ct) => inner.HealthSnapshot(now, ct);
    }
}
