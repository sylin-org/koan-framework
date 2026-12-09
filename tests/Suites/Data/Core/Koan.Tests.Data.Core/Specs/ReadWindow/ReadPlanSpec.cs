using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Pipeline.Reads;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// The read plan (card RW3): every store posture of the read-window fakes compiles to the plan the sketch's three rules
/// give, with no host and no I/O. A posture's declaration is read from the fake store itself, so the plan is proved
/// against what the stores the acceptance specs run on actually declare.
/// </summary>
public sealed class ReadPlanSpec
{
    private static readonly DateTimeOffset Boundary = new(2026, 12, 9, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Every_read_breaks_ties_by_the_identity_in_the_direction_of_the_last_member_named()
    {
        Canonical(TotalOrder.Of(typeof(WindowRecord), Order<WindowRecord>("-Sequence"))).Should().Equal("-Sequence", "-Id");
        Canonical(TotalOrder.Of(typeof(WindowRecord), Order<WindowRecord>("Sequence"))).Should().Equal("+Sequence", "+Id");
        Canonical(TotalOrder.Of(typeof(WindowRecord), [])).Should().Equal("+Id");
        Canonical(TotalOrder.Of(typeof(WindowRecord), Order<WindowRecord>("Title,-Id,Sequence"))).Should().Equal("+Title", "-Id");

        // The keyset, the numbered page and the stream derive it from the one stage.
        var keyset = Keyset<WindowRecord>.By("-Sequence").Order;
        var page = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Page, "-Sequence").Order;
        var stream = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Stream, "-Sequence").Order;
        Canonical(page).Should().Equal(Canonical(keyset));
        Canonical(stream).Should().Equal(Canonical(keyset));
    }

    [Fact]
    public void A_store_that_judges_the_identity_order_seeks_a_stream_in_its_own_batches()
    {
        var plan = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Stream);

        plan.Comparison.Should().Be(ReadJudge.Store);
        plan.StoreTake.Should().Be(WindowTake.Batch);
        plan.Continuation.Should().Be(ReadContinuation.Seek);
        plan.ResultTake.Should().Be(ReadJudge.None);
        plan.KoanStages.Should().Equal(KoanReadStage.Load, KoanReadStage.Evidence);
        plan.Fact("read-window").ReasonCode.Should().Be("store-judged");
    }

    [Fact]
    public void A_keyset_page_whose_filter_runs_in_Koan_takes_batches_and_seeks_until_it_fills()
    {
        // The store judges the comparison; a member it holds transformed is filtered by Koan after reverse, so the store's
        // take is a batch and Koan takes the result (rule 2).
        var plan = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Keyset, "-Sequence",
            filter: Filter.On(FieldPath.Of(nameof(WindowRecord.Title)), FilterOperator.Eq, FilterValue.Of("kept")),
            transformed: [nameof(WindowRecord.Title)]);

        plan.Comparison.Should().Be(ReadJudge.Store);
        plan.StoreFilter.Should().BeNull();
        plan.KoanResidual.Should().NotBeNull();
        plan.StoreTake.Should().Be(WindowTake.Batch);
        plan.ResultTake.Should().Be(ReadJudge.Koan);
        plan.Continuation.Should().Be(ReadContinuation.Seek);
        plan.KoanStages.Should().Equal(KoanReadStage.Reverse, KoanReadStage.Residual, KoanReadStage.Take,
            KoanReadStage.Load, KoanReadStage.Evidence);
    }

    [Fact]
    public void A_TTL_scope_the_store_cannot_compare_is_Koan_s_and_the_page_still_seeks_in_the_store()
    {
        // R83's posture: the store compares numbers only, so it seeks the sequence but not the expiry.
        var plan = Plan<ExpiringCounter, int>(new NumericRangeWindowHost(), ReadVerb.Keyset, "Sequence", movable: NotExpired());

        plan.Comparison.Should().Be(ReadJudge.Store);
        plan.KoanScopeFilter.Should().NotBeNull();
        plan.StoreTake.Should().Be(WindowTake.Batch);
        plan.Continuation.Should().Be(ReadContinuation.Seek);
        plan.KoanStages.Should().Equal(KoanReadStage.ScopeFilter, KoanReadStage.Take, KoanReadStage.Load, KoanReadStage.Evidence);
    }

    [Fact]
    public void A_store_that_cannot_page_gives_Koan_the_candidates_whole_and_Koan_judges_the_window()
    {
        var plan = Plan<WindowRecord, string>(new UnpagedWindowHost(), ReadVerb.Keyset, "-Sequence");

        plan.Comparison.Should().Be(ReadJudge.Koan);
        plan.ResultTake.Should().Be(ReadJudge.Koan);
        plan.StoreTake.Should().BeNull();
        plan.Continuation.Should().Be(ReadContinuation.None);
        plan.ReadsWhole.Should().BeTrue();
        plan.KoanStages.Should().Equal(KoanReadStage.Comparison, KoanReadStage.Take, KoanReadStage.Load, KoanReadStage.Evidence);
        plan.Fact("read-window").ReasonCode.Should().Be("koan-judged");
    }

    [Fact]
    public void An_order_the_store_cannot_compare_is_judged_whole_by_Koan_and_never_split()
    {
        // The flat-filter store compares the sequence but not a nested member; no order is half the store's.
        Plan<WindowRecord, string>(new FlatFilterWindowHost(), ReadVerb.Page, "Sequence").Comparison.Should().Be(ReadJudge.Store);
        Plan<WindowRecord, string>(new FlatFilterWindowHost(), ReadVerb.Page, "Detail.Value,Sequence").Comparison.Should().Be(ReadJudge.Koan);
        Plan<WindowRecord, string>(new UncomparingWindowHost(), ReadVerb.Keyset, "Sequence").Comparison.Should().Be(ReadJudge.Koan);
        Plan<WindowRecord, string>(new UnorderedCollatingWindowHost(), ReadVerb.Page, "Title").Comparison.Should().Be(ReadJudge.Koan);
    }

    [Fact]
    public void A_collating_store_that_orders_judges_its_own_comparison_and_a_stream_on_a_nullable_member_seeks_in_its_order()
    {
        var page = Plan<WindowRecord, string>(new CollatingWindowHost(), ReadVerb.Page, "Title");
        page.Comparison.Should().Be(ReadJudge.Store);
        page.ResultTake.Should().Be(ReadJudge.Store);
        page.StoreTake.Should().Be(WindowTake.Result);

        // A string can hold null; the store declares where it places nulls, so the stream seeks through the null block (RW7).
        var stream = Plan<WindowRecord, string>(new CollatingWindowHost(), ReadVerb.Stream, "Title");
        stream.Comparison.Should().Be(ReadJudge.Store);
        stream.StoreTake.Should().Be(WindowTake.Batch);
        stream.Continuation.Should().Be(ReadContinuation.Seek);
        stream.ReadsWhole.Should().BeFalse();
        stream.Nulls.Should().Be(NullPlacement.Low);
    }

    [Fact]
    public void A_page_or_keyset_ordered_by_a_member_that_can_hold_null_seeks_when_Koan_filters()
    {
        var filter = Filter.On(FieldPath.Of(nameof(WindowRecord.Title)), FilterOperator.Eq, FilterValue.Of("kept"));

        foreach (var verb in new[] { ReadVerb.Page, ReadVerb.Keyset })
        {
            var plan = Plan<WindowRecord, string>(new CollatingWindowHost(), verb, "Title", filter: filter, transformed: [nameof(WindowRecord.Title)]);

            plan.Comparison.Should().Be(ReadJudge.Store);
            plan.Continuation.Should().Be(ReadContinuation.Seek, $"a {verb} continues through the null block (RW7)");
            plan.StoreTake.Should().Be(WindowTake.Batch);
            plan.ResultTake.Should().Be(ReadJudge.Koan);
            plan.ReadsWhole.Should().BeFalse();
        }

        Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Page, "Sequence", filter: filter, transformed: [nameof(WindowRecord.Title)])
            .Continuation.Should().Be(ReadContinuation.Seek);
    }

    [Fact]
    public void Two_refused_reads_of_one_verb_in_different_orders_have_different_fact_subjects()
    {
        var counterpart = Filter.SameIdIn(typeof(WindowRecord),
            Filter.On(FieldPath.Of(nameof(WindowRecord.Title)), FilterOperator.Eq, FilterValue.Of("x")), "archive");

        var first = Plan<WindowRecord, string>(new FlatFilterWindowHost(), ReadVerb.Page, "Sequence", filter: counterpart);
        var second = Plan<WindowRecord, string>(new FlatFilterWindowHost(), ReadVerb.Page, "-Sequence", filter: counterpart);
        var unordered = Plan<WindowRecord, string>(new FlatFilterWindowHost(), ReadVerb.Page, filter: counterpart);

        first.Refusal.Should().NotBeNull();
        new[] { first.Fact("read-window").Subject, second.Fact("read-window").Subject, unordered.Fact("read-window").Subject }
            .Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void The_read_scope_is_split_by_isolation_an_isolation_contributor_is_pinned_and_any_other_is_movable()
    {
        var input = ReadScopeInput.Now(typeof(WindowRecord));
        var tenant = Filter.Eq("Tenant", "acme");
        var live = Filter.Eq("Live", true);
        IReadFilterContributor[] contributors = [new FixedScope(tenant, isolation: true), new FixedScope(live, isolation: false), new FixedScope(null, isolation: true)];

        var (pinned, movable) = ReadScopeFold.Classes(contributors, input);

        pinned.Should().BeSameAs(tenant);
        movable.Should().BeSameAs(live);
        ReadScopeFold.Classes([], input).Should().Be((null, null));
    }

    private sealed class FixedScope(Filter? filter, bool isolation) : IReadFilterContributor
    {
        public Filter? ReadFilter(ReadScopeInput input) => filter;
        public DataIsolationRequirement RequiredIsolation => DataIsolationRequirement.None;
        public bool IsIsolationScope => isolation;
    }

    [Fact]
    public void A_pinned_filter_the_store_cannot_apply_refuses_the_read_and_a_movable_one_moves_to_Koan()
    {
        var counterpart = Filter.SameIdIn(typeof(ExpiringNote),
            Filter.On(FieldPath.Of(nameof(ExpiringNote.Title)), FilterOperator.Eq, FilterValue.Of("x")), "archive");

        var refused = Plan<ExpiringNote, string>(new FlatFilterWindowHost(), ReadVerb.List, filter: counterpart);
        refused.Refusal.Should().NotBeNull();
        refused.Fact("read-window").State.Should().Be(KoanFactState.Rejected);

        var served = Plan<ExpiringNote, string>(new FullWindowHost(), ReadVerb.List, filter: counterpart, movable: NotExpired());
        served.Refusal.Should().BeNull();
        served.StoreFilter.Should().NotBeNull();
        served.KoanScopeFilter.Should().BeNull();

        var isolation = Filter.On(FieldPath.Of(nameof(ExpiringNote.Title)), FilterOperator.Eq, FilterValue.Of("tenant"));
        var unscoped = ReadPlan.Compile(new ReadShape(typeof(ExpiringNote), ReadVerb.Count) { PinnedScope = isolation },
            StoreReadDeclaration.NoQueryEngine);
        unscoped.Refusal.Should().NotBeNull();

        var counted = ReadPlan.Compile(new ReadShape(typeof(ExpiringNote), ReadVerb.Count) { MovableScope = NotExpired() },
            StoreReadDeclaration.NoQueryEngine);
        counted.Refusal.Should().BeNull();
        counted.CountJudge.Should().Be(ReadJudge.Koan);
        counted.KoanStages.Should().Equal(KoanReadStage.ScopeFilter);
    }

    [Fact]
    public void A_count_the_store_can_filter_whole_is_the_store_s()
    {
        var plan = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Count);

        plan.CountJudge.Should().Be(ReadJudge.Store);
        plan.Comparison.Should().Be(ReadJudge.None);
        plan.KoanStages.Should().BeEmpty();
    }

    [Fact]
    public void A_score_ordered_read_with_a_Koan_filter_widens()
    {
        var kind = Filter.On(FieldPath.Of(nameof(SearchRecord.Kind)), FilterOperator.Eq, FilterValue.Of("kept"));

        var widened = Plan<SearchRecord, string>(new FullWindowHost(), ReadVerb.Ranked, filter: kind, transformed: [nameof(SearchRecord.Kind)]);
        widened.Comparison.Should().Be(ReadJudge.Store);
        widened.StoreTake.Should().Be(WindowTake.Batch);
        widened.ResultTake.Should().Be(ReadJudge.Koan);
        widened.Continuation.Should().Be(ReadContinuation.Widen);

        var whole = Plan<SearchRecord, string>(new FullWindowHost(), ReadVerb.Ranked, filter: kind);
        whole.StoreTake.Should().Be(WindowTake.Result);
        whole.Continuation.Should().Be(ReadContinuation.None);
    }

    [Fact]
    public void Each_read_shape_has_its_own_fact_and_no_other_fact_shares_its_identity()
    {
        var stream = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Stream).Fact("read-window");
        var page = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Page, "Title").Fact("read-window");
        var sorted = Plan<WindowRecord, string>(new FullWindowHost(), ReadVerb.Stream, "-Sequence").Fact("read-window");

        new[] { stream.Subject, page.Subject, sorted.Subject }.Should().OnlyHaveUniqueItems();
        stream.Code.Should().Be("koan.data.read.plan")
            .And.NotBe(Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.QueryFallback);
        stream.Subject.Should().Contain(nameof(WindowRecord)).And.Contain("stream");
    }

    public static TheoryData<string> Postures() =>
        ["full", "numeric", "unpaged", "flat", "collating", "unordered", "uncomparing", "none"];

    [Theory]
    [MemberData(nameof(Postures))]
    public void Every_plan_runs_Koan_s_stages_in_the_one_order_and_never_sends_a_result_take_past_a_Koan_filter(string posture)
    {
        foreach (var verb in Enum.GetValues<ReadVerb>())
        foreach (var order in new[] { "", "Sequence", "-Sequence", "Title", "Detail.Value" })
        foreach (var transformed in new[] { Array.Empty<string>(), [nameof(WindowRecord.Title)] })
        {
            var shape = new ReadShape(typeof(WindowRecord), verb)
            {
                Order = Order<WindowRecord>(order),
                Filter = Filter.On(FieldPath.Of(nameof(WindowRecord.Title)), FilterOperator.Eq, FilterValue.Of("kept")),
                TransformedMembers = new HashSet<string>(transformed, StringComparer.Ordinal),
            };
            var plan = ReadPlan.Compile(shape, Declaration(posture));

            plan.KoanStages.Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
            var koanFilters = plan.KoanScopeFilter is not null || plan.KoanResidual is not null;
            if (koanFilters) plan.StoreTake.Should().NotBe(WindowTake.Result, $"{posture} {verb} '{order}' filters in Koan");
            if (plan.Comparison == ReadJudge.Koan) plan.StoreTake.Should().BeNull($"{posture} {verb} '{order}' is judged by Koan");
            // A seek Koan judges belongs to a stream alone: each call reads the candidates whole and Koan seeks past the
            // last row it emitted (READ-WINDOW §3); a page or keyset Koan judges is answered by one call.
            if (plan.Continuation == ReadContinuation.Seek && plan.Comparison == ReadJudge.Koan)
                verb.Should().Be(ReadVerb.Stream, $"{posture} '{order}' seeks by Koan's judgement");
        }
    }

    private static StoreReadDeclaration Declaration(string posture) => posture switch
    {
        "full" => Declared<WindowRecord, string>(new FullWindowHost()),
        "numeric" => Declared<WindowRecord, string>(new NumericRangeWindowHost()),
        "unpaged" => Declared<WindowRecord, string>(new UnpagedWindowHost()),
        "flat" => Declared<WindowRecord, string>(new FlatFilterWindowHost()),
        "collating" => Declared<WindowRecord, string>(new CollatingWindowHost()),
        "unordered" => Declared<WindowRecord, string>(new UnorderedCollatingWindowHost()),
        "uncomparing" => Declared<WindowRecord, string>(new UncomparingWindowHost()),
        _ => StoreReadDeclaration.NoQueryEngine,
    };

    // The declaration the fake store makes for the posture; constructing it starts no host.
    private static StoreReadDeclaration Declared<TEntity, TKey>(ReadWindowHost host)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var store = new WindowStore<TEntity, TKey>(host.Rows<TEntity>());
        return new StoreReadDeclaration(true, store.FilterSupport, store.Window);
    }

    private static ReadPlan Plan<TEntity, TKey>(
        ReadWindowHost host,
        ReadVerb verb,
        string order = "",
        Filter? filter = null,
        Filter? movable = null,
        string[]? transformed = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => ReadPlan.Compile(
            new ReadShape(typeof(TEntity), verb)
            {
                Order = verb == ReadVerb.Keyset ? Keyset<TEntity>.By(order).Order : Order<TEntity>(order),
                Filter = filter,
                MovableScope = movable,
                TransformedMembers = new HashSet<string>(transformed ?? [], StringComparer.Ordinal),
            },
            Declared<TEntity, TKey>(host));

    private static IReadOnlyList<SortSpec> Order<TEntity>(string order)
        => string.IsNullOrEmpty(order) ? [] : SortSpecParser.ParseStrict<TEntity>(order);

    private static string[] Canonical(IReadOnlyList<SortSpec> order) => order.Select(static term => term.ToCanonicalString()).ToArray();

    // The TTL scope as its contributor spells it: no expiry, or an expiry after the boundary.
    private static Filter NotExpired()
        => Filter.Any(
            Filter.On(FieldPath.Of(nameof(ExpiringCounter.ExpiresAt)), FilterOperator.Eq, FilterValue.Of(null)),
            Filter.On(FieldPath.Of(nameof(ExpiringCounter.ExpiresAt)), FilterOperator.Gt, FilterValue.Of(Boundary)));
}
