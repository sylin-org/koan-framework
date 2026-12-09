using System.Linq.Expressions;
using Koan.Data.Core.Querying;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW rule 1 (S1-Q1): the seek and the order are judged on one side. The store here compares and orders strings
/// ignoring case while Koan compares ordinally, and cannot compare a nested member, so a filter on one is Koan's residual.
/// Whichever side judges, a stream and a keyset page return every row once: none skipped, none repeated. The order of the
/// output is the judge's, so the specs compare sets and count repeats rather than fix an order.
/// <para>Each store posture is one host: one that orders, one that does not. The stream legs hold since S1R; the keyset
/// legs were refused until card RW4 (DATA-0170, amended). Green since RW4.</para>
/// </summary>
public static class OneJudgeForTheComparisonSpec
{
    /// <summary>The collating store that applies the order it is given.</summary>
    public sealed class WhenTheStoreOrders(CollatingWindowHost fixture)
        : Posture(fixture), IClassFixture<CollatingWindowHost>;

    /// <summary>The collating store that returns its candidates in its own order.</summary>
    public sealed class WhenTheStoreDoesNotOrder(UnorderedCollatingWindowHost fixture)
        : Posture(fixture), IClassFixture<UnorderedCollatingWindowHost>;

    public abstract class Posture(ReadWindowHost fixture)
    {
        private const int Bound = 30_000;
        private static readonly string[] Keys = ["a", "B", "c", "D", "e"];
        private readonly WindowRows<WindowRecord> _store = fixture.Rows<WindowRecord>();

        [Fact(Timeout = Bound)]
        public async Task Stream_and_keyset_page_neither_skip_nor_repeat_a_row_when_the_store_compares_strings_its_own_way()
        {
            var all = Keys;
            var kept = Keys.Where(key => key != "c").ToArray();
            Expression<Func<WindowRecord, bool>> residual = record => record.Detail.Value == "kept";
            var byTitle = Keyset<WindowRecord>.By(order => order.OrderBy(record => record.Title));

            AssertEveryRowOnce(await Stream(WindowRecord.AllStream(batchSize: 2)), all, "stream");
            AssertEveryRowOnce(await Stream(WindowRecord.QueryStream(residual, batchSize: 2)), kept, "stream with a residual");
            AssertEveryRowOnce(await Pages(byTitle, null), all, "keyset page");
            AssertEveryRowOnce(await Pages(byTitle, residual), kept, "keyset page with a residual");
        }

        private void Reset()
            => _store.Reset(Keys.Select((key, index) => new WindowRecord
            {
                Id = key,
                Title = key,
                Sequence = index + 1,
                Detail = new WindowDetail { Value = key == "c" ? "dropped" : "kept" }
            }));

        private async Task<List<string>> Stream(IAsyncEnumerable<WindowRecord> stream)
        {
            Reset();
            var read = new List<string>();
            await foreach (var record in stream.WithCancellation(TestContext.Current.CancellationToken))
                read.Add(record.Id);
            return read;
        }

        private async Task<List<string>> Pages(Keyset<WindowRecord> order, Expression<Func<WindowRecord, bool>>? residual)
        {
            Reset();
            var ct = TestContext.Current.CancellationToken;
            var read = new List<string>();
            KeysetKey? after = null;
            for (var page = 0; page < Keys.Length + 1; page++)
            {
                var next = residual is null
                    ? await WindowRecord.Page(order, after, 2, ct)
                    : await WindowRecord.Page(order, after, 2, residual, ct);
                read.AddRange(next.Items.Select(record => record.Id));
                if (next.Next is null) return read;
                after = next.Next;
            }
            throw new InvalidOperationException($"The keyset pages did not end after {Keys.Length + 1} pages: {string.Join(",", read)}.");
        }

        private static void AssertEveryRowOnce(List<string> read, string[] expected, string because)
        {
            read.Should().OnlyHaveUniqueItems($"a {because} repeats no row");
            read.Should().BeEquivalentTo(expected, $"a {because} skips no row");
        }
    }
}
