using System.Collections.Concurrent;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Querying;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW §3, the fixed Koan stage order after the cut: reverse, managed filter, residual, take, load, evidence.
/// Load runs only on the rows the caller receives (§4 g), and a filter on a transformed field is evaluated on the reversed
/// value, after reverse (§4 h), on every read verb, each verb its own fact. The host stores <see cref="TransformedRecord.Body"/> upper-cased and
/// reverses it to lower case on read, and counts the rows its load lifecycle saw.
/// <para>Green since card RW4.</para>
/// </summary>
public sealed class KoanStageOrderSpec(StageOrderWindowHost fixture) : IClassFixture<StageOrderWindowHost>
{
    private const int Bound = 30_000;

    [Fact(Timeout = Bound)]
    public async Task A_keyset_pages_load_lifecycle_runs_only_on_the_rows_the_caller_receives()
    {
        fixture.Rows<LoadedRecord>().Reset(Enumerable.Range(1, 5)
            .Select(sequence => new LoadedRecord { Id = sequence.ToString("D4"), Sequence = sequence }));
        fixture.Loaded.Clear();
        var bySequence = Keyset<LoadedRecord>.By(order => order.OrderBy(record => record.Sequence));

        var page = await LoadedRecord.Page(bySequence, null, 2, TestContext.Current.CancellationToken);

        page.Items.Select(record => record.Sequence).Should().Equal(1, 2);
        fixture.Loaded.Order().Should().Equal([1, 2], "the row read past the page to find the next key is never handed out, so it is never loaded");
    }

    /// <summary>A read the caller loads afterwards needs whole rows, so the load lifecycle never runs on a projection: the
    /// select never reaches the store.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_with_a_select_on_an_entity_with_a_load_hook_reads_whole_rows()
    {
        var rows = fixture.Rows<LoadedRecord>();
        rows.Reset(Enumerable.Range(1, 5)
            .Select(sequence => new LoadedRecord { Id = sequence.ToString("D4"), Sequence = sequence }));
        fixture.Loaded.Clear();
        var bySequence = Keyset<LoadedRecord>.By(order => order.OrderBy(record => record.Sequence));
        var selected = QueryDefinition.All.WithSelect([FieldPath.Of(nameof(LoadedRecord.Sequence))]);

        var page = await LoadedRecord.Page(bySequence, null, 2, selected, TestContext.Current.CancellationToken);

        page.Items.Select(record => record.Sequence).Should().Equal(1, 2);
        rows.QueryCalls.Should().OnlyContain(call => !call.HasSelect, "the rows are loaded after the read, and a load hook needs whole rows");
        fixture.Loaded.Order().Should().Equal(1, 2);
    }

    /// <summary>The store holds the member in another form than the caller reads, so its comparison is Koan's: the store
    /// receives no order and no seek, and Koan seeks on the reversed value the key was built from.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_ordered_by_a_transformed_member_is_judged_by_Koan_on_the_reversed_value()
    {
        var rows = fixture.Rows<TransformedRecord>();
        rows.Reset([
            new TransformedRecord { Id = "0001", Sequence = 1, Body = "DI" },
            new TransformedRecord { Id = "0002", Sequence = 2, Body = "ADA" },
            new TransformedRecord { Id = "0003", Sequence = 3, Body = "CY" },
            new TransformedRecord { Id = "0004", Sequence = 4, Body = "BOB" }
        ]);
        var byBody = Keyset<TransformedRecord>.By(order => order.OrderBy(record => record.Body));
        var ct = TestContext.Current.CancellationToken;

        var first = await TransformedRecord.Page(byBody, null, 2, ct);
        var second = await TransformedRecord.Page(byBody, first.Next, 2, ct);

        first.Items.Select(record => record.Body).Should().Equal("ada", "bob");
        second.Items.Select(record => record.Body).Should().Equal("cy", "di");
        second.Next.Should().BeNull();
        rows.QueryCalls.Should().OnlyContain(call => !call.HasSort && !call.HasWindow, "the store does not judge an order over a member it holds transformed");
    }

    // §4 h, one fact per read verb so each verb fails on its own. The store hands out copies, so the reverse one verb
    // applies to the rows it reads never rewrites what another verb then reads.

    [Fact(Timeout = Bound)]
    public async Task A_filter_on_a_transformed_field_is_evaluated_after_reverse_on_stream()
    {
        StoreTransformedBodies();
        var streamed = new List<int>();
        await foreach (var record in TransformedRecord.QueryStream(record => record.Body == "ada", batchSize: 2,
                           ct: TestContext.Current.CancellationToken))
            streamed.Add(record.Sequence);

        streamed.Should().Equal([1, 3], "the caller filters the value it reads, which is the reversed one");
    }

    [Fact(Timeout = Bound)]
    public async Task A_filter_on_a_transformed_field_is_evaluated_after_reverse_on_query()
    {
        StoreTransformedBodies();

        var queried = await TransformedRecord.Query(record => record.Body == "ada", TestContext.Current.CancellationToken);

        queried.Select(record => record.Sequence).Should().BeEquivalentTo([1, 3], "the caller filters the value it reads, which is the reversed one");
    }

    [Fact(Timeout = Bound)]
    public async Task A_filter_on_a_transformed_field_is_evaluated_after_reverse_on_count()
    {
        StoreTransformedBodies();

        var counted = await Data<TransformedRecord, string>.Count(record => record.Body == "ada", ct: TestContext.Current.CancellationToken);

        counted.Should().Be(2, "the caller counts the rows whose read value matches, and the read value is the reversed one");
    }

    /// <summary>As stored: the transform wrote each body upper-cased.</summary>
    private void StoreTransformedBodies()
        => fixture.Rows<TransformedRecord>().Reset([
            new TransformedRecord { Id = "0001", Sequence = 1, Body = "ADA" },
            new TransformedRecord { Id = "0002", Sequence = 2, Body = "GRACE" },
            new TransformedRecord { Id = "0003", Sequence = 3, Body = "ADA" }
        ]);
}

/// <summary>The full store with a load lifecycle on <see cref="LoadedRecord"/> and an upper-casing field transform on
/// <see cref="TransformedRecord"/>.</summary>
public sealed class StageOrderWindowHost : FullWindowHost
{
    internal ConcurrentBag<int> Loaded { get; } = [];

    protected override void Configure(IntegrationHostBuilderSettings settings)
    {
        settings.WhileComposing = () => LoadedRecord.Lifecycle.AfterLoad(context => Loaded.Add(context.Current.Sequence));
        settings.AfterKoan = services => services.AddSingleton<IFieldTransformContributor, UpperCaseBody>();
    }

    private sealed class UpperCaseBody : IFieldTransformContributor
    {
        public string Id => "read-window-upper-case-body";

        public IFieldTransform? Build(Type entityType) => entityType == typeof(TransformedRecord) ? new Transform() : null;

        private sealed class Transform : IFieldTransform
        {
            public void ApplyOnWrite(object entity) { if (entity is TransformedRecord record) record.Body = record.Body.ToUpperInvariant(); }
            public void ApplyOnRead(object entity) { if (entity is TransformedRecord record) record.Body = record.Body.ToLowerInvariant(); }
        }
    }
}
