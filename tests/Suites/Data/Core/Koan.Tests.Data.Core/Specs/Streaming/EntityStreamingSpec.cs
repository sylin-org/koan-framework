using Koan.Core;
using Koan.Core.Context;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Sorting;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Streaming;

/// <summary>
/// The Entity stream over one algorithm (adapter convergence phase 5, S1). The fake is a store: it implements
/// <see cref="IDataStore{TEntity,TKey}"/> and <see cref="IStoreQuery{TEntity,TKey}"/> over a list, and its knobs
/// describe a store, honest or faulty. What a store lacks the framework supplies; what a store lies about is refused.
/// Every asynchronous case carries a timeout, because a stream that does not end must fail rather than run on.
/// <para>What a store declares compiles once per host, so each declared profile is one host
/// (<see cref="StreamingStore"/>), shared by the class that reads it; a test resets the rows and the store's honest or
/// faulty behaviour, never the host.</para>
/// </summary>
public sealed class EntityStreamingSpec(EntityStreamingSpec.FullStore fixture) : IClassFixture<EntityStreamingSpec.FullStore>
{
    private const int Bound = 30_000;

    private readonly FakeStreamingRows<StreamingRecord> _store = fixture.Records;
    private readonly FakeStreamingRows<CustomKeyRecord> _customStore = fixture.CustomRecords;
    private readonly IntegrationHost _host = fixture.Host;

    [Theory(Timeout = Bound)]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task Invalid_batch_size_rejects_before_query(int batchSize)
    {
        _store.Reset(Rows(1, 2, 3));

        var exception = await Reject(StreamingRecord.AllStream(batchSize));

        AssertCorrective(exception, batchSize);
        _store.QueryCalls.Should().BeEmpty();
        _store.CountCalls.Should().Be(0);
    }

    [Fact(Timeout = Bound)]
    public async Task Streams_exact_candidate_pages_without_counting()
    {
        _store.Reset(Rows(1, 2, 3, 4, 5));

        var result = await Collect(StreamingRecord.AllStream(batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(1, 2, 3, 4, 5);
        _store.QueryCalls.Select(query => query.EffectivePage()).Should().Equal(1, 1, 1);
        _store.QueryCalls.Select(query => query.Filter).Should().OnlyContain(filter => filter == null,
            "the seek is a window axis, never part of the filter");
        _store.QueryCalls.Select(Sent).Should().Equal(
            [null, Seek("0002"), Seek("0004")], Filter.Equivalent);
        _store.QueryCalls.Select(query => query.EffectivePageSize()).Should().OnlyContain(size => size == 2);
        _store.QueryCalls.Should().OnlyContain(query => query.CountStrategy == null);
        _store.QueryCalls.Select(query => SortOf(query)).Should().OnlyContain(sort => sort == nameof(StreamingRecord.Id));
        _store.CountCalls.Should().Be(0);

        var fact = StreamFact(_host);
        fact.State.Should().Be(KoanFactState.Selected);
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StoreJudgedRead);
        fact.Summary.Should().Contain(nameof(StreamingRecord)).And.Contain("continues by seek in store batches");
    }

    /// <summary>
    /// NK-205, NK-207, NK-254. A stream in identity order asks for the rows after the last identity it read, always as
    /// the first page: no offset moves when another writer inserts or deletes, and no page number bounds the read.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task Identity_order_continues_after_the_last_identity_and_keeps_the_callers_filter()
    {
        _store.Reset([Record(1, true), Record(2, false), Record(3, true), Record(4, true), Record(5, true)]);

        var result = await Collect(StreamingRecord.QueryStream(record => record.Include, batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(1, 3, 4, 5);
        _store.QueryCalls.Should().OnlyContain(query => query.EffectivePage() == 1);
        Filter.Equivalent(_store.QueryCalls[1].SeekFilter(), Seek("0003")).Should().BeTrue();
        _store.QueryCalls[1].Filter.Should().NotBeNull("the caller's filter goes to the store beside the seek");
    }

    [Fact(Timeout = Bound)]
    public async Task Descending_identity_order_continues_before_the_last_identity()
    {
        _store.Reset(Rows(1, 2, 3));

        var result = await Collect(StreamingRecord.AllStream("-Id", batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(3, 2, 1);
        _store.QueryCalls.Should().HaveCount(2);
        _store.QueryCalls[0].Sort.Should().ContainSingle().Which.Desc.Should().BeTrue();
        Filter.Equivalent(Sent(_store.QueryCalls[1]),
            new FieldFilter(FieldPath.Of(nameof(StreamingRecord.Id)), FilterOperator.Lt, FilterValue.Of("0002")))
            .Should().BeTrue("a descending read continues before the last identity it returned");
    }

    /// <summary>
    /// The source changes between two pages, ahead of the read and behind it. A numbered page is a position: two
    /// deletes behind it skip rows, and two inserts behind it repeat one. A row present for the whole read must come
    /// back exactly once whatever the other writer does.
    /// </summary>
    [Theory(Timeout = Bound)]
    [InlineData("delete-behind")]
    [InlineData("insert-behind")]
    public async Task A_stream_neither_skips_nor_repeats_rows_when_the_source_changes_during_the_read(string change)
    {
        _store.Reset(Rows(1, 2, 3, 4, 5, 6, 7, 8));
        var seen = new List<int>();
        await using (var rows = StreamingRecord.AllStream(batchSize: 3).GetAsyncEnumerator())
        {
            while (seen.Count < 3 && await rows.MoveNextAsync()) seen.Add(rows.Current.Sequence);
            _store.Mutate(items =>
            {
                if (change == "delete-behind")
                {
                    items.RemoveAll(record => record.Sequence is 1 or 2 or 5);
                    items.Add(Record(9, include: true));
                }
                else
                {
                    items.Add(Record(0, include: true));
                    items.Add(new StreamingRecord { Id = "0002a", Sequence = 20, Include = true });
                    items.Add(new StreamingRecord { Id = "0006a", Sequence = 60, Include = true });
                }
            });
            while (await rows.MoveNextAsync()) seen.Add(rows.Current.Sequence);
        }

        seen.Should().Equal(change == "delete-behind"
            ? [1, 2, 3, 4, 6, 7, 8, 9]
            : [1, 2, 3, 4, 5, 6, 60, 7, 8]);
    }

    /// <summary>
    /// A store that ignores the seek it receives hands back the row the stream continued from, and the stream would
    /// never end. The surviving loop refuses that batch.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task A_provider_that_ignores_the_seek_is_refused_instead_of_streaming_forever()
    {
        _store.Reset(Rows(1, 2, 3, 4), ignoreFilter: true);

        var exception = await Reject(StreamingRecord.AllStream(batchSize: 2));

        exception.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.InvalidStreamReceipt);
        exception.Correction.Should().Contain("the row the stream continued from");
        _store.QueryCalls.Should().HaveCount(2);
    }

    /// <summary>DATA-0170: a keyset page asks the store for one row past the page, after the key of the last row read, in the declared
    /// order with the identity breaking ties, and counts nothing.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_continues_in_the_store_after_the_last_key_and_counts_nothing()
    {
        _store.Reset(Rows(1, 2, 3, 4, 5));
        var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence));

        var first = await StreamingRecord.Page(bySequence, null, 2, TestContext.Current.CancellationToken);
        var second = await StreamingRecord.Page(bySequence, first.Next, 2, TestContext.Current.CancellationToken);
        var last = await StreamingRecord.Page(bySequence, second.Next, 2, TestContext.Current.CancellationToken);

        first.Items.Select(record => record.Sequence).Should().Equal(1, 2);
        second.Items.Select(record => record.Sequence).Should().Equal(3, 4);
        last.Items.Select(record => record.Sequence).Should().Equal(5);
        last.Next.Should().BeNull("no row follows the last page");
        bySequence.Read(bySequence.Write(first.Next!)).Should().Be(first.Next, "a key reads back exactly as it was written");
        _store.QueryCalls.Should().OnlyContain(query => query.EffectivePage() == 1 && query.EffectivePageSize() == 3 && query.CountStrategy == null);
        _store.QueryCalls[0].Sort.Select(spec => spec.Path.DotPath).Should().Equal(nameof(StreamingRecord.Sequence), nameof(StreamingRecord.Id));
        Filter.Equivalent(Sent(_store.QueryCalls[1]), Filter.All(
                new FieldFilter(FieldPath.Of(nameof(StreamingRecord.Sequence)), FilterOperator.Gte, FilterValue.Of(2)),
                Filter.Any(
                    new FieldFilter(FieldPath.Of(nameof(StreamingRecord.Sequence)), FilterOperator.Gt, FilterValue.Of(2)),
                    Seek("0002"))))
            .Should().BeTrue("the seek is one range of the order, then the identity at the key's own value");
        _store.CountCalls.Should().Be(0);
    }

    /// <summary>S1-Q1 (card RW4, DATA-0170 amended): a keyset page over a store that does not judge the order is served, Koan
    /// judging the comparison over the candidates; only an order marked Required refuses it, before any row is handed out.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_on_a_provider_that_does_not_judge_the_order_is_served_and_refused_only_when_required()
    {
        _store.Reset(Rows(3, 1, 2), sortHandled: false);
        var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence));

        var first = await StreamingRecord.Page(bySequence, null, 2, TestContext.Current.CancellationToken);
        var second = await StreamingRecord.Page(bySequence, first.Next, 2, TestContext.Current.CancellationToken);

        first.Items.Select(record => record.Sequence).Should().Equal(1, 2);
        second.Items.Select(record => record.Sequence).Should().Equal(3);
        second.Next.Should().BeNull();
        _store.QueryCalls.Should().OnlyContain(query => !query.HasWindow, "the store judges no part of a window it declined");

        var required = () => StreamingRecord.Page(bySequence.Required(), null, 2, TestContext.Current.CancellationToken);
        (await required.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().Contain("does not judge");
    }

    [Fact]
    public void A_keyset_order_over_a_member_that_holds_many_values_or_a_nested_object_is_refused()
    {
        var detail = () => Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Detail));

        detail.Should().Throw<InvalidOperationException>().WithMessage("*Detail*");
    }

    [Fact(Timeout = Bound)]
    public async Task Materialized_item_query_preserves_null_count_intent_while_explicit_count_still_counts()
    {
        var rows = new[]
        {
            Record(3, include: true),
            Record(1, include: true),
            Record(2, include: false)
        };
        var shaping = QueryDefinition.All
            .WithSort<StreamingRecord>(sort => sort.OrderBy(record => record.Sequence))
            .WithPagination(page: 1, pageSize: 2);
        _store.Reset(rows);

        var items = await StreamingRecord.Query(record => record.Include, shaping);

        items.Select(record => record.Sequence).Should().Equal(1, 3);
        _store.QueryCalls.Should().ContainSingle()
            .Which.CountStrategy.Should().BeNull("the list-returning facade does not need a total");
        _store.CountCalls.Should().Be(0);

        _store.Reset(rows);
        var counted = await StreamingRecord.QueryWithCount(
            record => record.Include,
            shaping.WithCountStrategy(CountStrategy.Exact));

        counted.Items.Select(record => record.Sequence).Should().Equal(1, 3);
        counted.TotalCount.Should().Be(2);
        _store.QueryCalls.Should().ContainSingle()
            .Which.CountStrategy.Should().Be(CountStrategy.Exact);
    }

    [Fact(Timeout = Bound)]
    public async Task First_yield_does_not_request_a_later_page()
    {
        _store.Reset(Rows(1, 2, 3, 4));
        var enumerator = StreamingRecord.AllStream(batchSize: 2).GetAsyncEnumerator();

        try
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            enumerator.Current.Sequence.Should().Be(1);
            _store.QueryCalls.Should().ContainSingle()
                .Which.EffectivePage().Should().Be(1);
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    [Fact(Timeout = Bound)]
    public async Task Early_dispose_does_not_fetch_another_page()
    {
        _store.Reset(Rows(1, 2, 3, 4));
        var enumerator = StreamingRecord.AllStream(batchSize: 2).GetAsyncEnumerator();

        (await enumerator.MoveNextAsync()).Should().BeTrue();
        await enumerator.DisposeAsync();

        _store.QueryCalls.Should().ContainSingle()
            .Which.EffectivePage().Should().Be(1);
        _store.CountCalls.Should().Be(0);
    }

    /// <summary>
    /// A store that cannot take the page it is asked for declines the whole window (READ-WINDOW §3): it is sent neither the
    /// seek nor the order nor the batch, each read returns its candidates whole, and Koan judges all three.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task A_store_that_does_not_page_declines_the_window_and_the_framework_judges_it()
    {
        _store.Reset(Rows(1, 2, 3), paginationHandled: false);

        var result = await Collect(StreamingRecord.AllStream(batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        _store.QueryCalls.Should().HaveCount(2, "Koan reads the candidates whole on every call and seeks past the last row it emitted (READ-WINDOW §3): two rows, then the last one")
            .And.OnlyContain(query => !query.HasWindow && query.Filter == null);
        _store.CountCalls.Should().Be(0);
        var fact = StreamFact(_host);
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
        fact.Summary.Should().Contain("Koan judges the comparison");
        fact.Correction.Should().Contain("Route the Entity to a store that judges");
    }

    [Fact(Timeout = Bound)]
    public async Task Provider_that_returns_too_many_candidates_rejects_before_page_yield()
    {
        _store.Reset(Rows(1, 2, 3, 4), returnOneExtraCandidate: true);

        var exception = await Reject(StreamingRecord.AllStream(batchSize: 2));

        AssertCorrective(exception, 2);
        exception.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StreamPageLimitExceeded);
        _store.QueryCalls.Should().ContainSingle();
        _store.CountCalls.Should().Be(0);
    }

    /// <summary>A store that does not order its candidates is ordered by the framework, in the caller's order.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_store_that_does_not_order_is_ordered_by_the_framework()
    {
        _store.Reset(Rows(3, 1, 2), sortHandled: false);

        var result = await Collect(StreamingRecord.AllStream(nameof(StreamingRecord.Sequence), batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        _store.CountCalls.Should().Be(0);
        var fact = StreamFact(_host, order: "+Sequence,+Id");
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
        fact.Summary.Should().Contain("Koan judges the comparison");
        fact.Correction.Should().Contain("Route the Entity to a store that judges");
    }

    /// <summary>
    /// A store that declares it does not order gives Koan the comparison: every read asks for the candidates without the
    /// seek, the order or the batch, and Koan applies all three.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task An_identity_stream_over_a_store_that_does_not_order_is_seeked_and_ordered_by_the_framework()
    {
        _store.Reset(Rows(3, 1, 5, 2, 4), sortHandled: false);

        var result = await Collect(StreamingRecord.AllStream(batchSize: 2));

        result.Select(record => record.Sequence).Should().Equal(1, 2, 3, 4, 5);
        _store.QueryCalls.Should().HaveCount(3, "Koan reads the candidates whole on every call and seeks past the last row it emitted (READ-WINDOW §3): five rows in batches of two");
        _store.QueryCalls.Should().OnlyContain(query => query.Filter == null && !query.HasWindow,
            "a seek the store compared would not stand beside Koan's order");
        var fact = StreamFact(_host);
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
        fact.Summary.Should().Contain("Koan judges the comparison");
        fact.Correction.Should().Contain("Route the Entity to a store that judges");
    }

    /// <summary>
    /// READ-WINDOW rule 1: the seek and the order are judged on one side. A store whose collation ignores case and that
    /// does not order (CouchDB's Mango over a string identity) would, given the seek, compare "after B" its own way while
    /// Koan orders ordinally, and skip "a" and "c". Koan judges both instead. The same store when it orders judges both
    /// itself, and the stream follows its order.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task The_seek_and_the_order_are_judged_by_one_side_when_the_store_compares_strings_its_own_way()
    {
        _store.Reset(Keyed("a", "B", "c", "D"), sortHandled: false, caseInsensitiveIds: true);

        var koanJudged = await Collect(StreamingRecord.AllStream(batchSize: 2));

        koanJudged.Select(record => record.Id).Should().Equal("B", "D", "a", "c");
        _store.QueryCalls.Should().OnlyContain(query => query.Filter == null && !query.HasWindow);

        _store.Reset(Keyed("a", "B", "c", "D"), caseInsensitiveIds: true);

        var storeJudged = await Collect(StreamingRecord.AllStream(batchSize: 2));

        storeJudged.Select(record => record.Id).Should().Equal("a", "B", "c", "D");
        Filter.Equivalent(Sent(_store.QueryCalls[1]), Seek("B")).Should().BeTrue();
        StreamFact(_host).ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StoreJudgedRead);
    }

    /// <summary>A store that ordered the first batch and not a later one did not apply a window it declared it judges; Koan
    /// cannot judge the rest without mixing the two, so the stream is refused as an invalid receipt rather than continued
    /// from the other side's key.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_store_that_stops_ordering_during_the_stream_is_refused()
    {
        _store.Reset(Rows(1, 2, 3, 4, 5), ordersOnlyFirstRead: true);

        var exception = await Reject(StreamingRecord.AllStream(batchSize: 2));

        AssertCorrective(exception, 2);
        exception.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.InvalidStreamReceipt);
        exception.Correction.Should().Contain("did not apply it");
        _store.QueryCalls.Should().HaveCount(2);
    }

    /// <summary>A receipt that misreports what the store did is a stream refusal with the validator's correction, and the
    /// refusal is a fact.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_page_taken_over_an_order_the_store_did_not_apply_is_refused_as_an_invalid_receipt()
    {
        _store.Reset(Rows(1, 2, 3, 4), pageUnordered: true);

        var exception = await Reject(StreamingRecord.AllStream(batchSize: 2));

        AssertCorrective(exception, 2);
        exception.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.InvalidStreamReceipt);
        exception.Correction.Should().Contain("did not apply it");
        _store.QueryCalls.Should().ContainSingle();
        var fact = StreamFact(_host);
        fact.State.Should().Be(KoanFactState.Rejected);
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.InvalidStreamReceipt);
    }

    [Fact(Timeout = Bound)]
    public async Task Business_id_member_does_not_replace_the_entity_key_tiebreaker()
    {
        _store.Reset(Rows(1, 2, 3));

        _ = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.BusinessId),
            batchSize: 2));

        _store.QueryCalls.Should().NotBeEmpty();
        _store.QueryCalls[0].Sort.Select(spec => spec.Path.DotPath)
            .Should().Equal(nameof(StreamingRecord.BusinessId), nameof(StreamingRecord.Id));
    }

    /// <summary>
    /// A caller's own order by the Entity identifier is the identity order (R76): the stream seeks on it in bounded
    /// batches and sends it once, never repeated as its own tie-break (`ORDER BY Id, Id` is refused by SQL Server).
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task Caller_requested_entity_id_order_is_the_identity_order_and_streams_in_batches()
    {
        _store.Reset(Rows(1, 2, 3));

        var streamed = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.Id),
            batchSize: 2));

        streamed.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        _store.QueryCalls.Select(query => SortOf(query)).Should().OnlyContain(sort => sort == nameof(StreamingRecord.Id));
        _store.QueryCalls.Select(Sent).Should().Equal([null, Seek("0002")], Filter.Equivalent);
        StreamFact(_host).ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StoreJudgedRead);
    }

    /// <summary>
    /// An identity whose order no two stores are proven to share cannot carry a seek, so the stream reads the candidates
    /// once and Koan orders them, as it does for any order it cannot continue from; the fact names the identity type and
    /// the correction.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task A_custom_entity_key_is_read_once_and_ordered_by_the_framework()
    {
        _customStore.Reset([new CustomKeyRecord { Id = 10m }, new CustomKeyRecord { Id = 1.5m }, new CustomKeyRecord { Id = 2m }]);

        var result = await Collect(Data<CustomKeyRecord, decimal>.AllStream(batchSize: 2));

        result.Select(record => record.Id).Should().Equal(1.5m, 2m, 10m);
        _customStore.QueryCalls.Should().ContainSingle().Which.HasPagination.Should().BeFalse();
        var fact = StreamFact(_host, nameof(CustomKeyRecord));
        fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
        fact.Summary.Should().Contain("Decimal");
        fact.Correction.Should().Contain("Key the Entity by a string, Guid, int or long");
    }

    [Fact]
    public void Filter_field_resolution_distinguishes_the_entity_key_from_a_business_id()
    {
        var key = FieldPathResolver.Resolve(typeof(StreamingRecord), FieldPath.Of(nameof(StreamingRecord.Id)));
        var business = FieldPathResolver.Resolve(typeof(StreamingRecord), FieldPath.Of(nameof(StreamingRecord.BusinessId)));

        key.Members.Single().Name.Should().Be(nameof(StreamingRecord.Id));
        business.Members.Single().Name.Should().Be(nameof(StreamingRecord.BusinessId));
    }

    /// <summary>
    /// Whether a key can be ordered is the provider's answer, not a guess made from its CLR type. When the
    /// provider declines a key that nothing can order, the refusal says which provider and which key, because
    /// "unsupported sort" sends the reader hunting while "sqlite does not order Detail" does not.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task A_provider_that_cannot_order_the_key_is_named_in_the_refusal()
    {
        _store.Reset(Rows(1, 2, 3), sortHandled: false);

        var exception = await Reject(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.Detail),
            batchSize: 2));

        exception.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StreamSortNotHandled);

        // Leads with the reason this key in particular could not be ordered, in the caller's own terms, and
        // names a value inside the object rather than telling the caller to sort it themselves.
        exception.Correction.Should().Contain(nameof(StreamingRecord.Detail))
            .And.Contain(nameof(StreamingDetail))
            .And.Contain("no ordering of its own")
            // Names a field that actually exists on the type, rather than gesturing at one.
            .And.Contain($"{nameof(StreamingRecord.Detail)}.")
            // A materializing read is NOT offered here: the in-memory sorter would compare ToString() and
            // produce a stable-looking nonsense, so recommending it would be recommending that.
            .And.NotContain("All() or Page()");
    }

    /// <summary>
    /// An order whose meaning the store defines — a string by collation, a nullable column by the provider's
    /// null placement, a DateTime by whatever kind it was written with — is streamed rather than refused. The fact
    /// that would say so shares its id with the stream's strategy fact and is overwritten (register R82).
    ///
    /// <para>Refusing them held every provider to what the weakest one could do, and the advice offered in
    /// exchange was to materialize the query: to load the whole set, which is the one thing a stream exists to
    /// avoid. The sequence such a key produces is stable and complete on the store it runs against; what it
    /// does not carry is agreement with a different backend.</para>
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task Orders_the_store_defines_are_streamed()
    {
        _store.Reset(Rows(1, 2, 3));
        var byTitle = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.Title), batchSize: 2));
        byTitle.Select(record => record.Sequence).Should().Equal([1, 2, 3], "equal titles fall back to the identity");

        _store.Reset(Rows(1, 2, 3));
        var byNullable = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.OptionalSequence), batchSize: 2));
        byNullable.Select(record => record.Sequence).Should().Equal([1, 2, 3], "provider null placement is still a placement");

        _store.Reset(Rows(1, 2, 3));
        var byDateTime = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.ObservedAt), batchSize: 2));
        byDateTime.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        SortOf(_store.QueryCalls[0]).Should().Be($"{nameof(StreamingRecord.ObservedAt)},{nameof(StreamingRecord.Id)}");
    }

    /// <summary>
    /// A value whose ordering the cross-adapter oracle proves may carry a stream, and reaches the provider
    /// rather than being turned away. These two were refused until that proof existed — the floor is a record
    /// of what has been demonstrated, so it moves when the demonstration does.
    /// </summary>
    [Fact(Timeout = Bound)]
    public async Task Orders_proven_across_adapters_reach_the_provider()
    {
        _store.Reset(Rows(1, 2, 3));
        var byAmount = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.Amount), batchSize: 2));

        byAmount.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        _store.QueryCalls.Should().NotBeEmpty("a decimal order is proven and belongs to the provider");
        _store.QueryCalls[0].Sort.Select(spec => spec.Path.DotPath)
            .Should().Equal(nameof(StreamingRecord.Amount), nameof(StreamingRecord.Id));

        _store.Reset(Rows(1, 2, 3));
        var byRevision = await Collect(StreamingRecord.AllStream(
            sort => sort.OrderBy(record => record.Revision), batchSize: 2));

        byRevision.Select(record => record.Sequence).Should().Equal(1, 2, 3);
        SortOf(_store.QueryCalls[0]).Should().Be($"{nameof(StreamingRecord.Revision)},{nameof(StreamingRecord.Id)}",
            "a long orders exactly as an int does on every adapter");
    }

    [Theory]
    [InlineData(typeof(bool), true)]
    [InlineData(typeof(byte), true)]
    [InlineData(typeof(sbyte), true)]
    [InlineData(typeof(short), true)]
    [InlineData(typeof(ushort), true)]
    [InlineData(typeof(int), true)]
    [InlineData(typeof(long), true)]
    [InlineData(typeof(decimal), true)]
    [InlineData(typeof(double), true)]
    [InlineData(typeof(DateTimeOffset), true)]
    [InlineData(typeof(DateOnly), true)]
    [InlineData(typeof(TimeOnly), true)]
    [InlineData(typeof(TimeSpan), true)]
    [InlineData(typeof(StreamSortTier), true)]
    // Nullable: provider null placement is not normalized for a plain column.
    [InlineData(typeof(int?), false)]
    // Collation, not values: the same rows order differently under a different database collation.
    [InlineData(typeof(string), false)]
    [InlineData(typeof(char), false)]
    [InlineData(typeof(Guid), false)]
    // No offset, so the ordering depends on the kind each value was written with.
    [InlineData(typeof(DateTime), false)]
    // Never put through the cross-adapter corpus; the list is evidence, so absence of proof keeps them out.
    [InlineData(typeof(uint), false)]
    [InlineData(typeof(ulong), false)]
    [InlineData(typeof(float), false)]
    public void Portable_stream_sort_floor_is_exact(Type type, bool expected)
    {
        TypeClassification.IsPortableStreamSortScalar(type).Should().Be(expected);
        Koan.Data.Core.Sorting.TotalOrder.IsProviderStableIdentifierType(type).Should().Be(
            type == typeof(string) || type == typeof(Guid) || type == typeof(int) || type == typeof(long));
    }

    [Fact]
    public void Pagination_rejects_an_offset_that_exceeds_the_provider_contract()
    {
        Action fluent = () => QueryDefinition.All.WithPagination(int.MaxValue, 2);
        Action direct = () => _ = new QueryDefinition { Page = int.MaxValue, PageSize = 2 }.EffectiveOffset();

        fluent.Should().Throw<ArgumentOutOfRangeException>();
        direct.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact(Timeout = Bound)]
    public async Task Cancellation_is_checked_between_items_without_fetching_another_page()
    {
        _store.Reset(Rows(1, 2, 3));
        using var cancellation = new CancellationTokenSource();
        var enumerator = StreamingRecord.AllStream(batchSize: 2, ct: cancellation.Token).GetAsyncEnumerator();

        try
        {
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            cancellation.Cancel();

            Func<Task> moveNext = async () => _ = await enumerator.MoveNextAsync();
            await moveNext.Should().ThrowAsync<OperationCanceledException>();
            _store.QueryCalls.Should().ContainSingle();
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    [Fact(Timeout = Bound)]
    public async Task Cancellation_token_overloads_reject_before_query_when_pre_cancelled()
    {
        _store.Reset(Rows(1, 2, 3));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Func<Task> all = () => Collect(StreamingRecord.AllStream(cancellation.Token));
        Func<Task> query = () => Collect(StreamingRecord.QueryStream(record => record.Include, cancellation.Token));

        await all.Should().ThrowAsync<OperationCanceledException>();
        await query.Should().ThrowAsync<OperationCanceledException>();
        _store.QueryCalls.Should().BeEmpty();
        _store.CountCalls.Should().Be(0);
    }

    [Fact]
    public void Default_literal_calls_remain_source_compatible()
    {
        IAsyncEnumerable<StreamingRecord> all = StreamingRecord.AllStream(default);
        IAsyncEnumerable<StreamingRecord> query = StreamingRecord.QueryStream(
            static record => record.Include, default);

        all.Should().NotBeNull();
        query.Should().NotBeNull();
    }

    [Fact(Timeout = Bound)]
    public async Task Enumeration_keeps_its_initial_routing_and_registered_context_across_pages()
    {
        _store.Reset(Rows(1, 2, 3, 4));
        IAsyncEnumerator<StreamingRecord> enumerator;

        using (EntityContext.With(source: "stream_a", partition: "stream-a"))
        using (KoanContext.Push(new StreamingAxis("axis-a")))
        {
            enumerator = StreamingRecord.AllStream(batchSize: 2).GetAsyncEnumerator();
            (await enumerator.MoveNextAsync()).Should().BeTrue();
            (await enumerator.MoveNextAsync()).Should().BeTrue();
        }

        try
        {
            using (EntityContext.With(source: "stream_b", partition: "stream-b"))
            using (KoanContext.Push(new StreamingAxis("axis-b")))
                (await enumerator.MoveNextAsync()).Should().BeTrue();

            _store.ObservedContainers.Should().HaveCount(2)
                .And.OnlyContain(container => container.EndsWith("stream-a", StringComparison.Ordinal));
            _store.ObservedSources.Should().Equal("stream_a", "stream_a");
            _store.ObservedAxes.Should().Equal("axis-a", "axis-a");
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    /// <summary>
    /// One host over the fake store with one declared profile. The fixture's host is each test's host
    /// (<see cref="IKoanHostFixture"/>); a test resets its rows, and what the store declares never changes while the host
    /// lives.
    /// </summary>
    public abstract class StreamingStore(bool advertiseBoundedPaging, FilterSupport filterSupport) : IAsyncLifetime, IKoanHostFixture
    {
        internal FakeStreamingRows<StreamingRecord> Records { get; } = new(advertiseBoundedPaging, filterSupport);
        internal FakeStreamingRows<CustomKeyRecord> CustomRecords { get; } = new(advertiseBoundedPaging, filterSupport);
        internal IntegrationHost Host { get; private set; } = null!;

        public IServiceProvider? Services => Host?.Services;

        public async ValueTask InitializeAsync()
        {
            Host = await KoanIntegrationHost.Configure()
                .WithEnvironment("Test")
                .WithSetting("Koan:Data:Sources:stream_a:Adapter", FakeStreamingStoreFactory.ProviderId)
                .WithSetting("Koan:Data:Sources:stream_b:Adapter", FakeStreamingStoreFactory.ProviderId)
                .ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<IDataStoreFactory>(new FakeStreamingStoreFactory(Records, CustomRecords));
                    services.AddSingleton<IKoanContextCarrier, StreamingAxisCarrier>();
                })
                .Start();
        }

        public async ValueTask DisposeAsync()
        {
            if (Host is not null) await Host.DisposeAsync();
        }
    }

    /// <summary>A store that declares bounded paging and applies every filter.</summary>
    public sealed class FullStore() : StreamingStore(advertiseBoundedPaging: true, FilterSupport.Full);

    /// <summary>A store that does not declare provider-bounded paging.</summary>
    public sealed class UnboundedStore() : StreamingStore(advertiseBoundedPaging: false, FilterSupport.Full);

    /// <summary>A store that applies no filter in its store.</summary>
    public sealed class UnfilteredStore() : StreamingStore(advertiseBoundedPaging: true, FilterSupport.None);

    /// <summary>A store that applies every operator, but not on a nested path.</summary>
    public sealed class FlatFilterStore() : StreamingStore(advertiseBoundedPaging: true, FilterSupport.Of(
        Enum.GetValues<FilterOperator>(), Enum.GetValues<FilterOperator>(), nestedPaths: false));

    /// <summary>A store that pages and orders but applies no comparison operator.</summary>
    public sealed class UncomparingStore() : StreamingStore(advertiseBoundedPaging: true, FilterSupport.Of(
        Enum.GetValues<FilterOperator>().Except([FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte]),
        Enum.GetValues<FilterOperator>()));

    /// <summary>The cases over a store that does not declare provider-bounded paging.</summary>
    public sealed class WithoutBoundedPaging(UnboundedStore fixture) : IClassFixture<UnboundedStore>
    {
        private readonly FakeStreamingRows<StreamingRecord> _store = fixture.Records;
        private readonly IntegrationHost _host = fixture.Host;

        /// <summary>
        /// A store without provider-bounded paging declines the window and is served by the framework, not refused
        /// (ARCH-0151 §5): each read returns the candidates whole, the stream returns every row in order, and the facts
        /// say the read was materialised.
        /// </summary>
        [Fact(Timeout = Bound)]
        public async Task A_store_without_bounded_paging_is_streamed_and_the_materialised_read_is_recorded()
        {
            _store.Reset(Rows(1, 2, 3));

            var result = await Collect(StreamingRecord.AllStream(batchSize: 2));

            result.Select(record => record.Sequence).Should().Equal(1, 2, 3);
            // Koan read the candidates whole on each call, and judged the seek, the order and the batch itself.
            _store.QueryCalls.Should().HaveCount(2).And.OnlyContain(query => query.CountStrategy == null && !query.HasWindow);
            _store.CountCalls.Should().Be(0);

            var fact = StreamFact(_host);
            fact.State.Should().Be(KoanFactState.Selected);
            fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
            fact.Correction.Should().Contain("Route the Entity to a store that judges");
        }

        /// <summary>S1-Q1: served by Koan over the candidates; refused only when the caller marks bounded paging Required.</summary>
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_on_a_provider_without_bounded_paging_is_served_and_refused_only_when_required()
        {
            _store.Reset(Rows(1, 2, 3));
            var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence));

            var page = await StreamingRecord.Page(bySequence, null, 2, TestContext.Current.CancellationToken);

            page.Items.Select(record => record.Sequence).Should().Equal(1, 2);
            page.Next.Should().NotBeNull();
            var required = () => StreamingRecord.Page(bySequence.Required(), null, 2, TestContext.Current.CancellationToken);
            (await required.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().Contain("Required");
        }
    }

    /// <summary>The cases over a store that applies no filter itself.</summary>
    public sealed class WithoutStoreFilters(UnfilteredStore fixture) : IClassFixture<UnfilteredStore>
    {
        private readonly FakeStreamingRows<StreamingRecord> _store = fixture.Records;
        private readonly IntegrationHost _host = fixture.Host;

        /// <summary>S1-Q1: served by Koan over the candidates; refused only when the caller marks bounded paging Required.</summary>
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_on_a_provider_that_cannot_compare_in_its_store_is_served_and_refused_only_when_required()
        {
            _store.Reset(Rows(1, 2, 3));
            var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence));

            var first = await StreamingRecord.Page(bySequence, null, 2, TestContext.Current.CancellationToken);
            var second = await StreamingRecord.Page(bySequence, first.Next, 2, TestContext.Current.CancellationToken);

            first.Items.Select(record => record.Sequence).Should().Equal(1, 2);
            second.Items.Select(record => record.Sequence).Should().Equal(3);
            var required = () => StreamingRecord.Page(bySequence.Required(), null, 2, TestContext.Current.CancellationToken);
            (await required.Should().ThrowAsync<NotSupportedException>()).Which.Message.Should().Contain("does not judge");
        }

        /// <summary>
        /// A store that cannot apply the filter, the seek included, receives none of it: each batch reads the candidates
        /// whole, and the framework applies the filter, the seek, the order and the batch, so every matching row comes
        /// back once, in order, and nothing is counted.
        /// </summary>
        [Fact(Timeout = Bound)]
        public async Task A_filter_the_store_cannot_apply_is_finished_by_the_framework()
        {
            _store.Reset([Record(1, include: true), Record(2, include: false), Record(3, include: true),
                Record(4, include: true), Record(5, include: false), Record(6, include: true)]);

            var result = await Collect(StreamingRecord.QueryStream(record => record.Include, batchSize: 2));

            result.Select(record => record.Sequence).Should().Equal(1, 3, 4, 6);
            _store.QueryCalls.Should().HaveCount(2, "Koan reads the candidates whole on every call and seeks past the last row it emitted (READ-WINDOW §3), after its filter: four matching rows in batches of two");
            _store.QueryCalls.Should().OnlyContain(query => query.Filter == null && !query.HasWindow);
            _store.CountCalls.Should().Be(0);
            var fact = StreamFact(_host);
            fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
            fact.Correction.Should().Contain("Route the Entity to a store that judges");
        }
    }

    /// <summary>The cases over a store that cannot filter on a nested path.</summary>
    public sealed class WithFlatFilters(FlatFilterStore fixture) : IClassFixture<FlatFilterStore>
    {
        private readonly FakeStreamingRows<StreamingRecord> _store = fixture.Records;
        private readonly IntegrationHost _host = fixture.Host;

        /// <summary>S1-Q1 (DATA-0170 amended): a filter the store cannot apply whole is Koan's residual; the store seeks, orders and
        /// takes batches, and the page continues by seek after the last candidate until it fills. It is bounded, so Required
        /// serves it too.</summary>
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_whose_filter_the_provider_cannot_apply_in_its_store_is_filled_by_seek()
        {
            _store.Reset(Rows(1, 2, 3, 4, 5).Select(record =>
            {
                record.Detail.Value = record.Sequence is 2 or 4 or 5 ? "kept" : "dropped";
                return record;
            }).ToList());
            var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence)).Required();

            var first = await StreamingRecord.Page(bySequence, null, 2, record => record.Detail.Value == "kept", TestContext.Current.CancellationToken);
            var second = await StreamingRecord.Page(bySequence, first.Next, 2, record => record.Detail.Value == "kept", TestContext.Current.CancellationToken);

            first.Items.Select(record => record.Sequence).Should().Equal(2, 4);
            second.Items.Select(record => record.Sequence).Should().Equal(5);
            second.Next.Should().BeNull();
            _store.QueryCalls.Should().OnlyContain(query => query.HasPagination && query.TakeKind == WindowTake.Batch,
                "every store call takes a batch of a continuation, never the caller's result");
        }

        /// <summary>
        /// READ-WINDOW rule 2: a batch take need not follow every filter. The store seeks, orders and takes each batch;
        /// Koan finishes the filter the store cannot apply, continues after the last candidate rather than the last row it
        /// yielded, and stops on the store's short batch. A batch the filter empties does not end the stream.
        /// </summary>
        [Fact(Timeout = Bound)]
        public async Task A_filter_the_store_cannot_apply_is_finished_by_the_framework_over_store_bounded_batches()
        {
            _store.Reset(Rows(1, 2, 3, 4, 5).Select(record =>
            {
                record.Detail.Value = record.Sequence is 3 or 5 ? "kept" : "dropped";
                return record;
            }).ToList());

            var result = await Collect(StreamingRecord.QueryStream(record => record.Detail.Value == "kept", batchSize: 2));

            result.Select(record => record.Sequence).Should().Equal(3, 5);
            _store.QueryCalls.Should().OnlyContain(query => query.EffectivePage() == 1 && query.EffectivePageSize() == 2);
            _store.QueryCalls.Select(Sent).Should().Equal(
                [null, Seek("0002"), Seek("0004")], Filter.Equivalent);
            StreamFact(_host).ReasonCode.Should().Be(Constants.Diagnostics.Reasons.StoreJudgedRead);
        }

        /// <summary>A store that ignores the seek it receives hands back the row the page continued from, and a keyset page
        /// continued by seek would never fill. The page refuses that batch, as the stream does.</summary>
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_over_a_provider_that_ignores_the_seek_is_refused_instead_of_looping()
        {
            _store.Reset(Rows(1, 2, 3, 4).Select(record =>
            {
                record.Detail.Value = record.Sequence == 1 ? "kept" : "dropped";
                return record;
            }).ToList(), ignoreFilter: true);
            var bySequence = Keyset<StreamingRecord>.By(order => order.OrderBy(record => record.Sequence));

            var page = () => StreamingRecord.Page(bySequence, null, 2, record => record.Detail.Value == "kept", TestContext.Current.CancellationToken);

            (await page.Should().ThrowAsync<Koan.Data.Abstractions.QueryReceiptRejectedException>())
                .Which.Message.Should().Contain("the row the read continued from");
            _store.QueryCalls.Should().HaveCount(2);
        }
    }

    /// <summary>The cases over a store that pages and orders but cannot compare (no Gt, Gte, Lt or Lte).</summary>
    public sealed class WithoutStoreComparison(UncomparingStore fixture) : IClassFixture<UncomparingStore>
    {
        private readonly FakeStreamingRows<StreamingRecord> _store = fixture.Records;
        private readonly IntegrationHost _host = fixture.Host;

        /// <summary>
        /// The store could take the first batch's page, but not the seek every later batch needs, so it declares it judges
        /// no window: every read carries no seek and no page, Koan judges the comparison, and the fact says the read was
        /// materialised because the store does not judge the identity order's window.
        /// </summary>
        [Fact(Timeout = Bound)]
        public async Task A_store_that_cannot_compare_the_identity_is_never_given_the_seek_or_the_batch()
        {
            _store.Reset(Rows(1, 2, 3, 4, 5));

            var result = await Collect(StreamingRecord.AllStream(batchSize: 2));

            result.Select(record => record.Sequence).Should().Equal(1, 2, 3, 4, 5);
            _store.QueryCalls.Should().HaveCount(3, "each batch reads the candidates whole: five rows in batches of two");
            _store.QueryCalls.Should().OnlyContain(query => query.Filter == null && !query.HasWindow);
            var fact = StreamFact(_host);
            fact.ReasonCode.Should().Be(Constants.Diagnostics.Reasons.KoanJudgedRead);
            fact.Summary.Should().Contain("Koan judges the comparison");
        }
    }

    private static async Task<QueryStreamRejectedException> Reject(IAsyncEnumerable<StreamingRecord> stream)
    {
        Func<Task> enumerate = async () => _ = await Collect(stream);
        return (await enumerate.Should().ThrowAsync<QueryStreamRejectedException>()).Which;
    }

    private static void AssertCorrective(QueryStreamRejectedException exception, int batchSize)
    {
        exception.EntityType.Should().Contain(nameof(StreamingRecord));
        exception.Provider.Should().Be(FakeStreamingStoreFactory.ProviderId);
        exception.ReasonCode.Should().NotBeNullOrWhiteSpace();
        exception.Correction.Should().NotBeNullOrWhiteSpace();
        exception.BatchSize.Should().Be(batchSize);
    }

    private static async Task<List<TEntity>> Collect<TEntity>(IAsyncEnumerable<TEntity> stream)
    {
        var result = new List<TEntity>();
        await foreach (var item in stream)
            result.Add(item);
        return result;
    }

    /// <summary>The read plan's one fact for a stream of <paramref name="entity"/> in <paramref name="order"/> (card RW4: the
    /// stream's fact is the read's, on the read plan's code, one subject per read shape).</summary>
    private static KoanFact StreamFact(IntegrationHost host, string entity = nameof(StreamingRecord), string order = "+Id")
        => host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts.Single(fact =>
            fact.Code == Constants.Diagnostics.Codes.ReadPlan
            && fact.Subject.EndsWith($"+{entity}:stream:{order}", StringComparison.Ordinal));

    private static string SortOf(QueryDefinition query)
        => string.Join(",", query.Sort.Select(spec => spec.Path.DotPath));

    private static IReadOnlyList<StreamingRecord> Keyed(params string[] ids)
        => ids.Select((id, index) => new StreamingRecord { Id = id, Sequence = index + 1, Include = true }).ToList();

    private static Filter Seek(string after)
        => new FieldFilter(FieldPath.Of(nameof(StreamingRecord.Id)), FilterOperator.Gt, FilterValue.Of(after));

    /// <summary>The seek the store was sent, as the comparison it spells (the window axis, apart from the filter).</summary>
    private static Filter? Sent(QueryDefinition query) => query.SeekFilter();

    private static IReadOnlyList<StreamingRecord> Rows(params int[] sequences)
        => sequences.Select(sequence => Record(sequence, include: true)).ToList();

    private static StreamingRecord Record(int sequence, bool include)
        => new()
        {
            Id = sequence.ToString("D4"),
            BusinessId = sequence % 2,
            Sequence = sequence,
            Include = include
        };

    [DataAdapter(FakeStreamingStoreFactory.ProviderId)]
    internal sealed class StreamingRecord : Entity
    {
        public int BusinessId { get; set; }
        public int Sequence { get; set; }
        public bool Include { get; set; }
        public string Title { get; set; } = "";
        public StreamSortTier Tier { get; set; }
        public int? OptionalSequence { get; set; }
        public long Revision { get; set; }
        public decimal Amount { get; set; }
        public DateTime ObservedAt { get; set; }
        public StreamingDetail Detail { get; set; } = new();
    }

    internal sealed class StreamingDetail
    {
        public string Value { get; set; } = "";
    }

    [DataAdapter(FakeStreamingStoreFactory.ProviderId)]
    internal sealed class CustomKeyRecord : Entity<decimal>
    {
    }

    private sealed record StreamingAxis(string Value);

    private sealed class StreamingAxisCarrier : IKoanContextCarrier
    {
        public string AxisKey => "stream-spec";
        public ContextIngressTrust MinimumIngressTrust => ContextIngressTrust.HostTrusted;
        public string? Capture() => KoanContext.Get<StreamingAxis>()?.Value;
        public IDisposable Restore(string captured) => KoanContext.Push(new StreamingAxis(captured));
        public IDisposable Suppress() => KoanContext.Suppress<StreamingAxis>();
    }

    private sealed class FakeStreamingStoreFactory(
        FakeStreamingRows<StreamingRecord> records,
        FakeStreamingRows<CustomKeyRecord> customRecords) : IDataStoreFactory
    {
        public const string ProviderId = "streaming-spec";

        public string Provider => ProviderId;

        public StoreProfile Profile { get; } = new(memoryResident: true);

        public IDataStore<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            if (typeof(TEntity) == typeof(StreamingRecord) && typeof(TKey) == typeof(string))
                return (IDataStore<TEntity, TKey>)(object)new FakeStreamingStore<StreamingRecord, string>(records, binding.Source);
            if (typeof(TEntity) == typeof(CustomKeyRecord) && typeof(TKey) == typeof(decimal))
                return (IDataStore<TEntity, TKey>)(object)new FakeStreamingStore<CustomKeyRecord, decimal>(customRecords, binding.Source);
            throw new InvalidOperationException($"The streaming spec store cannot hold {typeof(TEntity).Name}<{typeof(TKey).Name}>.");
        }

        public StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => new()
            {
                Style = StorageNamingStyle.EntityType,
                PartitionSeparator = '#',
                Partition = PartitionTokenPolicy.Default
            };
    }

    /// <summary>
    /// The rows and the posture of one fake store, shared by the store each source binding opens. The knobs describe
    /// a store: what it declares (<c>filterSupport</c>; its window, which it judges only when it pages
    /// (<c>advertiseBoundedPaging</c>, <c>paginationHandled</c>), orders (<c>sortHandled</c>) and compares the seek's
    /// members), how it compares (<c>caseInsensitiveIds</c>: it compares and orders identities ignoring case, as a store's
    /// collation can, where Koan compares ordinally), and how it can lie (<c>ignoreFilter</c>: it reports a filter handled
    /// that it did not apply, the seek with it; <c>returnOneExtraCandidate</c>: it applies the window and returns one row
    /// more; <c>pageUnordered</c>: it takes the page over an order it did not apply and says it did not apply the window;
    /// <c>ordersOnlyFirstRead</c>: it applies the window it declared on its first read and no later one, and says so).
    /// </summary>
    internal sealed class FakeStreamingRows<TEntity>(bool advertiseBoundedPaging, FilterSupport filterSupport) where TEntity : class
    {
        public List<TEntity> Items { get; private set; } = [];
        public bool IgnoreFilter { get; private set; }
        public bool AdvertiseBoundedPaging { get; } = advertiseBoundedPaging;
        public FilterSupport FilterSupport { get; } = filterSupport;
        public bool PaginationHandled { get; private set; } = true;
        public bool SortHandled { get; private set; } = true;
        public bool ReturnOneExtraCandidate { get; private set; }
        public bool CaseInsensitiveIds { get; private set; }
        public bool OrdersOnlyFirstRead { get; private set; }
        public bool PageUnordered { get; private set; }

        public List<QueryDefinition> QueryCalls { get; } = [];
        public List<string> ObservedContainers { get; } = [];
        public List<string> ObservedSources { get; } = [];
        public List<string?> ObservedAxes { get; } = [];
        public int CountCalls { get; set; }

        public void Reset(
            IReadOnlyList<TEntity> items,
            bool paginationHandled = true,
            bool sortHandled = true,
            bool returnOneExtraCandidate = false,
            bool ignoreFilter = false,
            bool caseInsensitiveIds = false,
            bool ordersOnlyFirstRead = false,
            bool pageUnordered = false)
        {
            Items = items.ToList();
            IgnoreFilter = ignoreFilter;
            PaginationHandled = paginationHandled;
            SortHandled = sortHandled;
            ReturnOneExtraCandidate = returnOneExtraCandidate;
            CaseInsensitiveIds = caseInsensitiveIds;
            OrdersOnlyFirstRead = ordersOnlyFirstRead;
            PageUnordered = pageUnordered;
            QueryCalls.Clear();
            ObservedContainers.Clear();
            ObservedSources.Clear();
            ObservedAxes.Clear();
            CountCalls = 0;
        }

        public void Mutate(Action<List<TEntity>> change) => change(Items);
    }

    private sealed class FakeStreamingStore<TEntity, TKey>(FakeStreamingRows<TEntity> rows, string source)
        : IDataStore<TEntity, TKey>, IStoreQuery<TEntity, TKey>
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public FilterSupport FilterSupport => rows.FilterSupport;
        public FilterExecutionProfile FilterExecution { get; } = new(FilterExecutionKind.Native, SupportsBoundedCandidates: true);
        public WindowSupport Window { get; } = new(order =>
            rows.AdvertiseBoundedPaging && rows.SortHandled && rows.PaginationHandled &&
            StoreWindow.Compares(order, rows.FilterSupport, typeof(TEntity)), NullPlacement.Low);

        public Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            // A faulty store under test can make a stream run on; the test's own token ends it when the timeout fires.
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            rows.QueryCalls.Add(query);
            rows.ObservedContainers.Add(container.Value);
            rows.ObservedSources.Add(source);
            rows.ObservedAxes.Add(KoanContext.Get<StreamingAxis>()?.Value);

            // The window arrives only for an order this store declared it judges; an honest store applies all of it, the seek
            // in its own collation.
            var applies = query.HasWindow && !rows.PageUnordered && !(rows.OrdersOnlyFirstRead && rows.QueryCalls.Count > 1);
            var filter = applies ? StoreWindow.FilterWithSeek(query) : query.Filter;
            IEnumerable<TEntity> candidates = rows.Items.ToList();
            if (filter is not null && !rows.IgnoreFilter)
                candidates = candidates.Where(rows.CaseInsensitiveIds
                    ? entity => MatchesIgnoringIdCase(filter, entity)
                    : InMemoryFilterEvaluator.Compile<TEntity>(filter));
            var selected = candidates.ToList();

            IReadOnlyList<TEntity> ordered = !applies || !query.HasSort
                ? selected
                : rows.CaseInsensitiveIds
                    ? (query.Sort[0].Desc
                        ? selected.OrderByDescending(entity => (string)(object)entity.Id, StringComparer.OrdinalIgnoreCase)
                        : selected.OrderBy(entity => (string)(object)entity.Id, StringComparer.OrdinalIgnoreCase)).ToList()
                    : InMemorySorter.Apply(selected, query.Sort);

            // The unordered-page lie takes the page over the order it did not apply.
            var pages = query.HasPagination && (applies || rows.PageUnordered);
            IReadOnlyList<TEntity> page = pages
                ? ordered.Skip(query.EffectiveOffset())
                    .Take(query.EffectivePageSize() + (rows.ReturnOneExtraCandidate ? 1 : 0))
                    .ToList()
                : ordered;

            return Task.FromResult(new RepositoryQueryResult<TEntity>
            {
                Items = page,
                FilterHandled = query.Filter is not null,
                TotalCount = query.CountStrategy is null ? null : selected.Count,
                CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                IsEstimate = false,
                WindowApplied = applies
            });
        }

        /// <summary>The filter as a store whose collation ignores case answers it: an identity comparison ignores case, the
        /// rest is the framework's own evaluation.</summary>
        private static bool MatchesIgnoringIdCase(Filter filter, TEntity entity) => filter switch
        {
            AllOf all => all.Operands.All(operand => MatchesIgnoringIdCase(operand, entity)),
            AnyOf any => any.Operands.Any(operand => MatchesIgnoringIdCase(operand, entity)),
            FieldFilter { Value: FilterValue.Scalar { Value: string bound } } field
                when field.Field.ToString() == "Id" && entity.Id is string id &&
                     field.Operator is FilterOperator.Gt or FilterOperator.Gte or FilterOperator.Lt or FilterOperator.Lte =>
                (field.Operator, StringComparer.OrdinalIgnoreCase.Compare(id, bound)) switch
                {
                    (FilterOperator.Gt, var order) => order > 0,
                    (FilterOperator.Gte, var order) => order >= 0,
                    (FilterOperator.Lt, var order) => order < 0,
                    (_, var order) => order <= 0
                },
            _ => InMemoryFilterEvaluator.Compile<TEntity>(filter)(entity)
        };

        public Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            rows.CountCalls++;
            var count = query.Filter is null
                ? rows.Items.Count
                : rows.Items.Count(InMemoryFilterEvaluator.Compile<TEntity>(query.Filter));
            return Task.FromResult(CountResult.Exact(count));
        }

        public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(rows.Items.FirstOrDefault(item => Equals(item.Id, key.Identity)) is { } found
                ? new StoredRecord<TEntity>(found)
                : null);

        public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct)
        {
            rows.Items.RemoveAll(item => Equals(item.Id, key.Identity));
            rows.Items.Add(record.Entity);
            return Task.CompletedTask;
        }

        public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct)
            => Task.FromResult(rows.Items.RemoveAll(item => Equals(item.Id, key.Identity)) > 0);

        public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
            ScanRequest request,
            ContainerName container,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await Task.CompletedTask;
            foreach (var item in rows.Items.ToList())
            {
                ct.ThrowIfCancellationRequested();
                yield return new StoredRecord<TEntity>(item);
            }
        }

        public Task<long?> Clear(ContainerName container, CancellationToken ct)
        {
            var removed = rows.Items.Count;
            rows.Items.Clear();
            return Task.FromResult<long?>(removed);
        }
    }
}

/// <summary>An enum orders by its underlying integral value, which every adapter agrees on.</summary>
public enum StreamSortTier { Bronze = 1, Silver = 2, Gold = 3 }
