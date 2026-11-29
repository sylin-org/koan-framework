using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AdapterSurface.TestKit;
using Koan.Data.Connector.DynamoDb.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Connector.DynamoDb.Tests.Specs;

/// <summary>
/// The honesty contract, locked as behavior: DynamoDB filters, orders, and pages nothing for this adapter —
/// every query is a complete scan evaluated by the adapter — so the filter capability is declared with a
/// <see cref="FilterExecutionKind.Scan"/> profile and every receipt says it materialized all candidates.
/// Atomic batches and provider-bounded streams are not claimed; the AODB suite proves the stream rejection.
/// </summary>
public sealed class DynamoDbCapabilityTruthSpec(AwsEmulatorFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<AwsEmulatorFixture>(fixture, output)
{
    [Fact]
    public async Task Declared_capabilities_match_what_the_adapter_can_honor()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        var repo = host.Services.GetRequiredService<IDataService>().GetRepository<ConvergenceWidget, string>();
        var caps = DataCaps.Describe(repo, repo.GetType().Name);

        caps.Has(DataCaps.Query.Filter).Should().BeTrue();
        caps.Has(DataCaps.Isolation.RowScoped).Should().BeTrue();
        caps.Has(DataCaps.Isolation.ContainerScoped).Should().BeTrue();
        caps.Has(DataCaps.Isolation.DatabaseScoped).Should().BeTrue();
        caps.Has(DataCaps.Write.AtomicBatch).Should().BeFalse(
            "BatchWriteItem commits per item; atomicity is not claimed");
        caps.Has(DataCaps.Query.ProviderBoundedPaging).Should().BeFalse(
            "no provider-bounded cursor is exposed; streaming is not announced");
        caps.Has(DataCaps.Query.String).Should().BeFalse(
            "no server-side string query language (PartiQL) is implemented");

        // Row isolation rests on the adapter evaluating every operator itself; a narrower detail would leave
        // part of the isolation predicate to caller memory.
        caps.Detail<FilterSupport>(DataCaps.Query.Filter).Should().Be(FilterSupport.Full);
        var execution = caps.Detail<FilterExecutionProfile>(DataCaps.Query.FilterExecution);
        execution.Should().NotBeNull();
        execution!.Kind.Should().Be(FilterExecutionKind.Scan,
            "DynamoDB evaluates no filter for this adapter; the adapter scans and evaluates");
    }

    [Fact]
    public async Task An_unfiltered_read_through_the_facade_records_that_the_whole_table_was_read()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("receipt"));
        await Data<ConvergenceWidget, string>.UpsertMany(FilterConvergence.Corpus);

        // No filter, no sort, no page: nothing could fall back, so only the adapter's own receipt can produce the fact.
        var before = PushdownGuard.Fallbacks(host.Services);
        var all = await Data<ConvergenceWidget, string>.All(TestContext.Current.CancellationToken);
        var recorded = PushdownGuard.Fallbacks(host.Services).Where(fact => !before.Contains(fact)).ToArray();

        all.Should().HaveCount(FilterConvergence.Corpus.Count);
        recorded.Should().ContainSingle(fact => fact.Contains(nameof(ConvergenceWidget), StringComparison.Ordinal),
            "an adapter that reads the whole table must say so even when no axis fell back");
    }

    [Fact]
    public async Task A_linq_predicate_answers_exactly_as_its_filter_document_does()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("linq"));
        await Data<ConvergenceWidget, string>.UpsertMany(FilterConvergence.Corpus);

        var linq = await Data<ConvergenceWidget, string>.Query(
            widget => widget.Level > 15 && widget.Name != "Charlie", TestContext.Current.CancellationToken);
        var document = await Data<ConvergenceWidget, string>.Query(
            "{ \"Level\": { \"$gt\": 15 }, \"Name\": { \"$ne\": \"Charlie\" } }", TestContext.Current.CancellationToken);
        var expected = FilterConvergence.Corpus
            .Where(widget => widget.Level > 15 && widget.Name != "Charlie")
            .Select(widget => widget.Id)
            .ToArray();

        expected.Should().NotBeEmpty("the cell must select something to prove anything");
        linq.Select(widget => widget.Id).Should().BeEquivalentTo(expected);
        document.Select(widget => widget.Id).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public async Task Scalar_orders_converge_with_the_framework_sorter()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("sort"));
        await SortPushdownConvergence.AssertScalarOrderingConvergesAsync(host.Services);
    }

    [Fact]
    public async Task Collection_aggregate_orders_converge_with_the_framework_sorter()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("aggregate-sort"));
        await SortPushdownConvergence.AssertConvergesAsync(host.Services);
    }

    [Fact]
    public async Task Pages_are_exact_windows()
    {
        RequireBackingStore();
        await using var host = await BootAsync();
        using var lease = Lease(NewPartition("pages"));
        await SortPushdownConvergence.AssertPagesAsync();
    }

    [Fact]
    public void The_declaration_is_exactly_the_set_these_specs_prove()
    {
        // An independent list: widening the declaration must be a deliberate edit here, next to its proof.
        Capability[] proven =
        [
            DataCaps.Persistency,
            DataCaps.Query.Linq,
            DataCaps.Query.Filter,
            DataCaps.Query.FilterExecution,
            DataCaps.Write.BulkUpsert,
            DataCaps.Write.BulkDelete,
            DataCaps.Write.ConditionalReplace,
            DataCaps.Isolation.RowScoped,
            DataCaps.Isolation.ContainerScoped,
            DataCaps.Isolation.DatabaseScoped
        ];

        DynamoDbFeatures.All.Should().BeEquivalentTo(proven);
        var described = new CapabilitySet();
        DynamoDbFeatures.Describe(described);
        described.Has(DataCaps.Write.AtomicBatch).Should().BeFalse();
        described.Has(DataCaps.Write.ConditionalDelete).Should().BeFalse("scoped deletes are checked first, not carried to the store");
        described.Has(DataCaps.Retention.TtlIndex).Should().BeFalse("no native [Ttl] expiry is implemented");
    }
}
