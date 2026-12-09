using System.Reflection;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Filtering;
using Koan.Data.Core.Pipeline.Reads;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// Card RW7 (R79, owner decision O4): a stream in a non-identity order seeks through the store's batches instead of reading
/// the candidates whole. A member that can hold null keeps its null rows: the seek continues within the null block or past
/// it by the placement the judge of the comparison declares, and a store that declares none has Koan judge the order. A
/// collection or aggregate term has no value a seek continues from, so such an order is read once in the store's order and
/// the read's fact says why. The tie-break is the identity in the direction of the last member named (RW3).
/// </summary>
public static class SortedStreamsSeekSpec
{
    private const int Bound = 30_000;

    /// <summary>The seek predicate alone: for each placement and each direction, the rows after any row's key are exactly
    /// the rows that follow it in that placement's order.</summary>
    public sealed class ThePredicate
    {
        [Theory]
        [InlineData(NullPlacement.Low)]
        [InlineData(NullPlacement.High)]
        public void Continues_within_and_past_the_null_block_by_the_declared_placement(NullPlacement nulls)
        {
            foreach (var order in new[] { "Rank,Label", "-Rank,Label", "Rank,-Label", "-Rank,-Label", "Label", "-Label" })
            {
                var total = TotalOrder.Of(typeof(RankedRecord), SortSpecParser.ParseStrict<RankedRecord>(order));
                var sorted = Reference.Sort(Rows(), total, nulls);
                for (var index = 0; index < sorted.Count; index++)
                {
                    var key = Reference.KeyOf(sorted[index], total);
                    var after = InMemoryFilterEvaluator.Compile<RankedRecord>(WindowSeek.Predicate(total, key, nulls));
                    sorted.Where(after).Select(row => row.Id).Should().Equal(
                        sorted.Skip(index + 1).Select(row => row.Id),
                        $"the rows after {sorted[index].Id} in '{order}' with nulls {nulls}");
                }
            }
        }

        [Fact]
        public void A_seek_across_a_member_that_can_hold_null_is_never_spelled_without_a_placement()
        {
            var total = TotalOrder.Of(typeof(RankedRecord), SortSpecParser.ParseStrict<RankedRecord>("Rank"));
            var spell = () => WindowSeek.Predicate(total, [1, "r1"]);

            spell.Should().Throw<InvalidOperationException>().WithMessage("*null placement*");
            // An order whose only member before the identity cannot hold null needs none.
            var sequence = TotalOrder.Of(typeof(WindowRecord), SortSpecParser.ParseStrict<WindowRecord>("Sequence"));
            WindowSeek.Predicate(sequence, [1, "a"]).Should().NotBeNull();
        }
    }

    /// <summary>The read plan, compiled from declarations alone (no host).</summary>
    public sealed class ThePlan
    {
        [Fact]
        public void A_stream_on_a_member_that_can_hold_null_seeks_in_store_batches_with_the_store_s_placement()
        {
            foreach (var (host, nulls) in new (ReadWindowHost, NullPlacement)[]
                     { (new CollatingWindowHost(), NullPlacement.Low), (new NullsHighWindowHost(), NullPlacement.High) })
            {
                var plan = Plan<WindowRecord>(Declared<WindowRecord>(host), ReadVerb.Stream, "Title");

                plan.Comparison.Should().Be(ReadJudge.Store);
                plan.StoreTake.Should().Be(WindowTake.Batch);
                plan.Continuation.Should().Be(ReadContinuation.Seek);
                plan.ReadsWhole.Should().BeFalse();
                plan.Nulls.Should().Be(nulls);
                plan.Seek(new WindowSeek([null, "a"]))!.Nulls.Should().Be(nulls);
                plan.Fact("read-window").ReasonCode.Should().Be("store-judged");
            }
        }

        [Fact]
        public void A_page_or_keyset_on_a_member_that_can_hold_null_continues_by_seek_when_Koan_filters()
        {
            var filter = Filter.On(FieldPath.Of(nameof(WindowRecord.Title)), FilterOperator.Eq, FilterValue.Of("kept"));
            foreach (var verb in new[] { ReadVerb.Page, ReadVerb.Keyset })
            {
                var plan = Plan<WindowRecord>(Declared<WindowRecord>(new CollatingWindowHost()), verb, "Title", filter, [nameof(WindowRecord.Title)]);

                plan.Comparison.Should().Be(ReadJudge.Store);
                plan.Continuation.Should().Be(ReadContinuation.Seek, $"a {verb} continues through the null block");
                plan.StoreTake.Should().Be(WindowTake.Batch);
                plan.ResultTake.Should().Be(ReadJudge.Koan);
                plan.ReadsWhole.Should().BeFalse();
            }
        }

        [Fact]
        public void A_store_that_declares_no_placement_has_Koan_judge_every_read_whose_seek_can_meet_a_null()
        {
            var undeclared = new StoreReadDeclaration(true, FilterSupport.Full, new WindowSupport(static _ => true));
            var transformed = Filter.On(FieldPath.Of(nameof(RankedRecord.Label)), FilterOperator.Eq, FilterValue.Of("kept"));

            Plan<RankedRecord>(undeclared, ReadVerb.Stream, "Rank").Comparison.Should().Be(ReadJudge.Koan);
            Plan<RankedRecord>(undeclared, ReadVerb.Keyset, "Label").Comparison.Should().Be(ReadJudge.Koan);
            Plan<RankedRecord>(undeclared, ReadVerb.Page, "Rank", transformed, [nameof(RankedRecord.Label)])
                .Comparison.Should().Be(ReadJudge.Koan, "a page that continues by seek can meet a null");
            Plan<RankedRecord>(undeclared, ReadVerb.Page, "Rank").Comparison
                .Should().Be(ReadJudge.Store, "a numbered page the store takes whole never seeks");
            Plan<WindowRecord>(undeclared, ReadVerb.Stream, "Sequence").Continuation
                .Should().Be(ReadContinuation.Seek, "a member that cannot hold null needs no placement");
        }

        [Fact]
        public void A_store_whose_filter_cannot_compare_null_has_Koan_judge_a_nullable_order_and_keeps_a_non_nullable_one()
        {
            var support = FilterSupport.Full with { SupportsNullComparison = false };
            StoreReadDeclaration NoNull<TEntity>() => new(true, support,
                new WindowSupport(order => StoreWindow.Compares(order, support, typeof(TEntity)), NullPlacement.Low));

            Plan<RankedRecord>(NoNull<RankedRecord>(), ReadVerb.Stream, "Label").Comparison.Should().Be(ReadJudge.Koan, "a string member can hold null");
            Plan<RankedRecord>(NoNull<RankedRecord>(), ReadVerb.Stream, "Rank").Comparison.Should().Be(ReadJudge.Koan, "an int? member can hold null");
            Plan<WindowRecord>(NoNull<WindowRecord>(), ReadVerb.Stream, "Sequence").Comparison.Should().Be(ReadJudge.Store, "an int member cannot hold null");
        }

        [Fact]
        public void A_stream_in_a_collection_term_is_read_once_in_the_store_s_order_and_its_fact_says_why()
        {
            var plan = Plan<RankedRecord>(Declared<RankedRecord>(new FullWindowHost()), ReadVerb.Stream, "-Scores");

            plan.Comparison.Should().Be(ReadJudge.Store);
            plan.Continuation.Should().Be(ReadContinuation.None);
            plan.ReadsWhole.Should().BeTrue();
            plan.Fact("read-window").Correction.Should().Contain("collection or aggregate");
        }

        private static ReadPlan Plan<TEntity>(StoreReadDeclaration store, ReadVerb verb, string order, Filter? filter = null, string[]? transformed = null)
            where TEntity : class
            => ReadPlan.Compile(new ReadShape(typeof(TEntity), verb)
            {
                Order = SortSpecParser.ParseStrict<TEntity>(order),
                Filter = filter,
                TransformedMembers = new HashSet<string>(transformed ?? [], StringComparer.Ordinal),
            }, store);

        private static StoreReadDeclaration Declared<TEntity>(ReadWindowHost host) where TEntity : class, IEntity<string>
        {
            var store = new WindowStore<TEntity, string>(host.Rows<TEntity>());
            return new StoreReadDeclaration(true, store.FilterSupport, store.Window);
        }
    }

    /// <summary>A store that declares nulls low, as the relational, Mongo and Couchbase stores do.</summary>
    public sealed class WhenTheStoreDeclaresNullsLow(FullWindowHost fixture)
        : Posture(fixture, NullPlacement.Low, storeSeeks: true), IClassFixture<FullWindowHost>;

    /// <summary>A store that declares nulls high.</summary>
    public sealed class WhenTheStoreDeclaresNullsHigh(NullsHighWindowHost fixture)
        : Posture(fixture, NullPlacement.High, storeSeeks: true), IClassFixture<NullsHighWindowHost>;

    /// <summary>A store that orders but declares no placement: Koan judges, nulls low.</summary>
    public sealed class WhenTheStoreDeclaresNoPlacement(UndeclaredNullsWindowHost fixture)
        : Posture(fixture, NullPlacement.Low, storeSeeks: false), IClassFixture<UndeclaredNullsWindowHost>;

    /// <summary>A store that cannot page: Koan judges, nulls low.</summary>
    public sealed class WhenTheStoreCannotPage(UnpagedWindowHost fixture)
        : Posture(fixture, NullPlacement.Low, storeSeeks: false), IClassFixture<UnpagedWindowHost>;

    public abstract class Posture(ReadWindowHost fixture, NullPlacement judged, bool storeSeeks)
    {
        private readonly WindowRows<RankedRecord> _store = fixture.Rows<RankedRecord>();

        [Theory(Timeout = Bound)]
        [InlineData("Rank,Label")]
        [InlineData("-Rank,Label")]
        [InlineData("Label,-Rank")]
        public async Task A_stream_returns_every_row_once_in_the_judge_s_order_null_rows_included(string order)
        {
            _store.Reset(Rows());
            var read = new List<string>();
            await foreach (var row in RankedRecord.AllStream(order, batchSize: 2, ct: TestContext.Current.CancellationToken))
                read.Add(row.Id);

            read.Should().Equal(Expected(order));
            if (storeSeeks)
                _store.QueryCalls.Should().HaveCountGreaterThan(1).And.OnlyContain(call => call.HasPagination,
                    "the store judges the order and the stream continues by seek in its batches");
        }

        [Theory(Timeout = Bound)]
        [InlineData("Rank,Label")]
        [InlineData("-Rank,-Label")]
        public async Task Keyset_pages_continue_through_the_null_block(string order)
        {
            _store.Reset(Rows());
            var keyset = Keyset<RankedRecord>.By(order);
            var ct = TestContext.Current.CancellationToken;
            var read = new List<string>();
            KeysetKey? after = null;
            for (var page = 0; page < 10; page++)
            {
                var next = await RankedRecord.Page(keyset, after, 3, ct);
                read.AddRange(next.Items.Select(row => row.Id));
                if (next.Next is null) break;
                // A key on a row that holds null travels as text and is read back with its null segment.
                after = keyset.Read(keyset.Write(next.Next));
                after.Should().Be(next.Next);
            }

            read.Should().Equal(Expected(order));
        }

        private string[] Expected(string order)
            => Reference.Sort(Rows(), TotalOrder.Of(typeof(RankedRecord), SortSpecParser.ParseStrict<RankedRecord>(order)), judged)
                .Select(row => row.Id).ToArray();
    }

    private static List<RankedRecord> Rows() =>
    [
        new() { Id = "r1", Rank = null, Label = "b" },
        new() { Id = "r2", Rank = 2, Label = null },
        new() { Id = "r3", Rank = null, Label = null },
        new() { Id = "r4", Rank = 1, Label = "a" },
        new() { Id = "r5", Rank = 2, Label = "a" },
        new() { Id = "r6", Rank = null, Label = "a" },
        new() { Id = "r7", Rank = 3, Label = "c" },
        new() { Id = "r8", Rank = 2, Label = "a" },
        new() { Id = "r9", Rank = 1, Label = null },
    ];

    /// <summary>The order a judge with a given null placement applies: strings ordinally, nulls placed, a descending term mirrored.</summary>
    private static class Reference
    {
        public static List<RankedRecord> Sort(List<RankedRecord> rows, IReadOnlyList<SortSpec> order, NullPlacement nulls)
        {
            var sorted = rows.ToList();
            sorted.Sort((left, right) =>
            {
                foreach (var term in order)
                {
                    var compared = Compare(Value(left, term), Value(right, term), nulls == NullPlacement.High);
                    if (compared != 0) return term.Desc ? -compared : compared;
                }
                return 0;
            });
            return sorted;
        }

        public static object?[] KeyOf(RankedRecord row, IReadOnlyList<SortSpec> order)
            => order.Select(term => Value(row, term)).ToArray();

        private static object? Value(RankedRecord row, SortSpec term)
            => ((PropertyInfo)term.Path.Members[0]).GetValue(row);

        private static int Compare(object? left, object? right, bool nullsHigh) => (left, right) switch
        {
            (null, null) => 0,
            (null, _) => nullsHigh ? 1 : -1,
            (_, null) => nullsHigh ? -1 : 1,
            (string a, string b) => string.CompareOrdinal(a, b),
            _ => Comparer<object>.Default.Compare(left, right),
        };
    }
}
