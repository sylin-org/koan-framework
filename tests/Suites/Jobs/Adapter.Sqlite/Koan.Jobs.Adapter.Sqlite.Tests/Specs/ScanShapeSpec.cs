using Koan.Data.Core;

namespace Koan.Jobs.Adapter.Sqlite.Tests.Specs;

/// <summary>
/// JOBS-0005 §19 at the boundary: the dashboard query applies its predicate in the store and the claim reads the
/// ordered head of the backlog. Correctness of the shape is proven here on a few dozen rows; that both stay bounded as
/// the ledger grows to a hundred thousand is the Saturation tier's measurement (<c>Koan.Jobs.Adapter.Sqlite.Saturation</c>).
/// </summary>
public sealed class ScanShapeSpec
{
    private const string WorkType = "shape-work";

    [Fact(DisplayName = "JOBS-0005/shape: a dashboard query returns only its matches among settled rows")]
    public async Task Dashboard_query_returns_only_matches()
    {
        await using var h = await JobsHarness.StartSqlite();
        var now = h.Clock.GetUtcNow();
        await Seed(40, i => Make($"c{i}", JobStatus.Completed, now.AddSeconds(-i - 1), settled: now.AddSeconds(-i - 1)));
        await Seed(5, i => Make($"q{i}", JobStatus.Queued, now.AddDays(-1).AddMilliseconds(i), settled: null));

        var active = await h.Ledger.Query(new JobQuery(WorkType: WorkType, Status: JobStatus.Queued), default);

        active.Should().HaveCount(5);
        active.Should().OnlyContain(r => r.Status == JobStatus.Queued);
    }

    [Fact(DisplayName = "JOBS-0005/shape: a claim takes the first-submitted row of a backlog and marks it running")]
    public async Task Claim_takes_the_fifo_head()
    {
        await using var h = await JobsHarness.StartSqlite();
        var now = h.Clock.GetUtcNow();
        await Seed(40, i => Make($"q{i}", JobStatus.Queued, now.AddDays(-1).AddMilliseconds(i), settled: null));

        var claimed = await h.Ledger.ClaimNext("owner-1", now, now.AddMinutes(1), Array.Empty<string>(), default);

        claimed.Should().NotBeNull();
        claimed!.WorkId.Should().Be("q0");
        claimed.Status.Should().Be(JobStatus.Running);
    }

    private static async Task Seed(int count, Func<int, JobRecord> make)
        => await JobRecord.UpsertMany(Enumerable.Range(0, count).Select(make).ToList());

    private static JobRecord Make(string id, JobStatus status, DateTimeOffset submitted, DateTimeOffset? settled) => new()
    {
        Id = id,
        WorkType = WorkType,
        WorkId = id,
        Action = "",
        Status = status,
        Lane = "default",
        VisibleAt = submitted,
        FirstSubmittedAt = submitted,
        LastSettledAt = settled,
        Exclusive = true,
    };
}
