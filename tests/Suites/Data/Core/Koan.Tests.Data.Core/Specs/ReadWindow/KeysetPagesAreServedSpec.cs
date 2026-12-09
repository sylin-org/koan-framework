using System.Linq.Expressions;
using Koan.Core.Diagnostics;
using Koan.Data.Core.Querying;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW §5 (S1-Q1): a keyset page is served, not refused. A store that cannot compare, cannot take the page, or
/// cannot apply the whole filter still answers the right rows: the store judges what it can, Koan the rest, and the read
/// records where the comparison was judged. The refusal stays only where the caller marks bounded paging Required.
/// <para>Each posture is one host. Green since card RW4.</para>
/// </summary>
public static class KeysetPagesAreServedSpec
{
    private const int Bound = 30_000;

    /// <summary>A store that pages and orders but applies no comparison operator.</summary>
    public sealed class WhenTheStoreCannotCompare(UncomparingWindowHost fixture) : IClassFixture<UncomparingWindowHost>
    {
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_returns_the_right_rows_and_records_where_the_comparison_was_judged()
        {
            fixture.Rows<WindowRecord>().Reset(Records(1, 2, 3, 4, 5));

            (await PagesBySequence()).Should().BeEquivalentTo<int[]>([[1, 2], [3, 4], [5]], options => options.WithStrictOrdering());
            RecordsWhereTheComparisonWasJudged(fixture);
        }
    }

    /// <summary>
    /// A store that cannot take a page and returns its candidates whole. Since RW2 that is the same window declaration
    /// as a store that cannot compare (it declines the window whole); the hosts still differ in filter support and collation.
    /// </summary>
    public sealed class WhenTheStoreCannotPage(UnpagedWindowHost fixture) : IClassFixture<UnpagedWindowHost>
    {
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_returns_the_right_rows_and_records_where_the_comparison_was_judged()
        {
            fixture.Rows<WindowRecord>().Reset(Records(1, 2, 3, 4, 5));

            (await PagesBySequence()).Should().BeEquivalentTo<int[]>([[1, 2], [3, 4], [5]], options => options.WithStrictOrdering());
            RecordsWhereTheComparisonWasJudged(fixture);
        }
    }

    /// <summary>A store that cannot filter on a nested path, given a filter on one.</summary>
    public sealed class WhenTheStoreCannotApplyTheWholeFilter(FlatFilterWindowHost fixture) : IClassFixture<FlatFilterWindowHost>
    {
        [Fact(Timeout = Bound)]
        public async Task A_keyset_page_returns_the_right_rows_and_records_where_the_comparison_was_judged()
        {
            fixture.Rows<WindowRecord>().Reset(Records(1, 2, 3, 4, 5, 6).Select(record =>
            {
                record.Detail.Value = record.Sequence == 3 ? "dropped" : "kept";
                return record;
            }));

            (await PagesBySequence(record => record.Detail.Value == "kept"))
                .Should().BeEquivalentTo<int[]>([[1, 2], [4, 5], [6]], options => options.WithStrictOrdering());
            RecordsWhereTheComparisonWasJudged(fixture);
        }
    }

    private static async Task<List<int[]>> PagesBySequence(Expression<Func<WindowRecord, bool>>? predicate = null)
    {
        var order = Keyset<WindowRecord>.By(sort => sort.OrderBy(record => record.Sequence));
        var ct = TestContext.Current.CancellationToken;
        var pages = new List<int[]>();
        KeysetKey? after = null;
        for (var guard = 0; guard < 10; guard++)
        {
            var page = predicate is null
                ? await WindowRecord.Page(order, after, 2, ct)
                : await WindowRecord.Page(order, after, 2, predicate, ct);
            pages.Add(page.Items.Select(record => record.Sequence).ToArray());
            if (page.Next is null) return pages;
            after = page.Next;
        }
        throw new InvalidOperationException("The keyset pages did not end after ten pages.");
    }

    /// <summary>One fact per read names where the comparison was judged (READ-WINDOW §3; its vocabulary is card RW3's).</summary>
    private static void RecordsWhereTheComparisonWasJudged(ReadWindowHost host)
        => host.Facts.Should().Contain(fact =>
                fact.Subject.Contains(nameof(WindowRecord), StringComparison.Ordinal) &&
                fact.Summary.Contains("comparison", StringComparison.OrdinalIgnoreCase),
            "a keyset page the store could not judge whole says which side judged its comparison");

    private static IEnumerable<WindowRecord> Records(params int[] sequences)
        => sequences.Select(sequence => new WindowRecord
        {
            Id = sequence.ToString("D4"),
            Sequence = sequence,
            Title = $"title-{sequence}",
            Detail = new WindowDetail { Value = "kept" }
        });
}
