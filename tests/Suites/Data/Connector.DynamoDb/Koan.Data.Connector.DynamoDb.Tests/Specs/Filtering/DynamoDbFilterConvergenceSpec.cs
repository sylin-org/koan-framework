using Koan.Data.AdapterSurface.TestKit;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs.Filtering;

/// <summary>
/// DynamoDB's residual honesty for the shared filter oracle (ARCH-0079). The adapter answers the whole corpus itself —
/// it scans the table and evaluates every operator, element-LIKE included, with the framework's evaluator — so
/// convergence (filters, element-LIKE, temporal values) is hosted by <c>DynamoDbConformance</c>. The pushdown guard is NOT hosted, by design: DynamoDB executes no
/// filter for this adapter, its store judges no window, and the framework records the
/// unbounded read as a <c>koan.data.query.fallback</c> fact. That fact is the declared limit, and the
/// residual-honesty cell below proves it is recorded — silence would be the defect.
/// </summary>
public sealed class DynamoDbFilterConvergenceSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    [Fact(DisplayName = "DynamoDb: a scan-answered query records its unbounded read as a fallback fact")]
    public async Task A_scan_answered_query_is_reported_not_hidden()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("residual"));
        await ConvergenceWidget.UpsertMany(FilterConvergence.Corpus);

        var before = PushdownGuard.Fallbacks(host.Services);
        await Data<ConvergenceWidget, string>.Query("{ \"Level\": { \"$gt\": 15 } }");
        var recorded = PushdownGuard.Fallbacks(host.Services).Where(fact => !before.Contains(fact)).ToArray();

        recorded.Should().ContainSingle(fact => fact.Contains(nameof(ConvergenceWidget), StringComparison.Ordinal),
            "a read answered by materializing the whole table must say so in the runtime facts");
    }
}
