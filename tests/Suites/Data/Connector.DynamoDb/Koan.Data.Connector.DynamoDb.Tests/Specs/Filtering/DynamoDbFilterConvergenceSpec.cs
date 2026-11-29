using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs.Filtering;

/// <summary>
/// DynamoDB derivation of the shared filter oracle (ARCH-0079). The adapter answers the whole corpus itself —
/// it scans the table and evaluates every operator, element-LIKE included, with the framework's evaluator — so
/// convergence is hosted unconditionally. The pushdown guard is NOT hosted, by design: DynamoDB executes no
/// filter for this adapter, every receipt says <c>MaterializedAllCandidates</c>, and the framework records the
/// unbounded read as a <c>koan.data.query.fallback</c> fact. That fact is the declared limit, and the
/// residual-honesty cell below proves it is recorded — silence would be the defect.
/// </summary>
public sealed class DynamoDbFilterConvergenceSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    [Fact(DisplayName = "DynamoDb: every filter converges with the in-memory oracle")]
    public async Task Adapter_converges_with_oracle_across_the_corpus()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var _ = Lease(NewPartition("converge"));
        await FilterConvergence.AssertConvergesAsync();
    }

    [Fact(DisplayName = "DynamoDb: element-LIKE converges with the in-memory oracle")]
    public async Task Element_like_converges_with_oracle()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var _ = Lease(NewPartition("element-like"));
        await FilterConvergence.AssertHasContainsConvergesAsync();
    }

    [Fact(DisplayName = "DynamoDb: a scan-answered query records its unbounded read as a fallback fact")]
    public async Task A_scan_answered_query_is_reported_not_hidden()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var _ = Lease(NewPartition("residual"));
        await ConvergenceWidget.UpsertMany(FilterConvergence.Corpus);

        var before = PushdownGuard.Fallbacks(host.Services);
        await Data<ConvergenceWidget, string>.Query("{ \"Level\": { \"$gt\": 15 } }");
        var recorded = PushdownGuard.Fallbacks(host.Services).Where(fact => !before.Contains(fact)).ToArray();

        recorded.Should().ContainSingle(fact => fact.Contains(nameof(ConvergenceWidget), StringComparison.Ordinal),
            "a read answered by materializing the whole table must say so in the runtime facts");
    }

    [Fact(DisplayName = "DynamoDb: temporal values converge and order per DATA-0100")]
    public async Task Temporal_values_converge()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var _ = Lease(NewPartition("temporal"));
        await TemporalConvergence.AssertConvergesAsync();
    }

    [Fact(DisplayName = "DynamoDb: a DateTimeOffset round-trips by instant with its offset normalized to UTC")]
    public async Task Temporal_round_trip_strips_the_offset()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var _ = Lease(NewPartition("temporal-rt"));
        await TemporalConvergence.AssertRoundTripAndOffsetStrippedAsync();
    }
}
