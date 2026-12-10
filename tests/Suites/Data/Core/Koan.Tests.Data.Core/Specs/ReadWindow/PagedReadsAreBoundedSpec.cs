using Koan.Data.Core.Querying;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// The examination cap (the caller's <c>absoluteMaxRecords</c>) bounds a paged read as it bounds an unpaged one: a page Koan
/// judges, by a continuation that seeks past a Koan filter or over candidates the store returns whole, refuses past the cap
/// with the safety limit and never serves a partial page.
/// </summary>
public static class PagedReadsAreBoundedSpec
{
    private const int Bound = 30_000;

    /// <summary>The store seeks and takes batches while Koan drops the expired rows: the continuation counts what it reads.</summary>
    public sealed class WhenKoanFiltersASeekingPage(NumericRangeWindowHost fixture) : IClassFixture<NumericRangeWindowHost>
    {
        private readonly WindowRows<ExpiringCounter> _store = fixture.Rows<ExpiringCounter>();

        [Fact(Timeout = Bound)]
        public async Task A_page_whose_continuation_reads_past_the_cap_reports_the_safety_limit()
        {
            Reset();

            var read = await Data<ExpiringCounter, int>.QueryWithoutCount(
                QueryDefinition.All.WithPagination(1, 2), TestContext.Current.CancellationToken, absoluteMaxRecords: 3);

            read.ExceededSafetyLimit.Should().BeTrue("the page needs four candidates to fill past an expired row, and the cap is three");
            read.Items.Should().BeEmpty("a read past its cap is never a partial page");
        }

        [Fact(Timeout = Bound)]
        public async Task A_page_within_the_cap_is_served()
        {
            Reset();

            var read = await Data<ExpiringCounter, int>.QueryWithoutCount(
                QueryDefinition.All.WithPagination(1, 2), TestContext.Current.CancellationToken, absoluteMaxRecords: 100);

            read.ExceededSafetyLimit.Should().BeFalse();
            read.Items.Select(row => row.Sequence).Should().Equal([1, 3]);
        }

        private void Reset()
        {
            var now = DateTimeOffset.UtcNow;
            _store.Reset(Enumerable.Range(1, 5).Select(sequence => new ExpiringCounter
            {
                Id = sequence,
                Sequence = sequence,
                ExpiresAt = sequence == 2 ? now.AddHours(-1) : now.AddHours(1),
            }));
        }
    }

    /// <summary>The store cannot take a page: it returns every candidate and Koan slices the page.</summary>
    public sealed class WhenTheStoreReturnsThePageWhole(UnpagedWindowHost fixture) : IClassFixture<UnpagedWindowHost>
    {
        private readonly WindowRows<WindowRecord> _store = fixture.Rows<WindowRecord>();

        [Fact(Timeout = Bound)]
        public async Task A_page_request_is_served_even_when_the_store_returns_more_than_the_cap()
        {
            Reset();

            var read = await Data<WindowRecord, string>.QueryWithoutCount(
                QueryDefinition.All.WithPagination(1, 2), TestContext.Current.CancellationToken, absoluteMaxRecords: 3);

            // A store that cannot page is a missing capability the framework supplies, not a reason to refuse a page.
            read.ExceededSafetyLimit.Should().BeFalse("a page request is never refused for the size of the collection");
            read.Items.Should().HaveCount(2);
        }

        [Fact(Timeout = Bound)]
        public async Task A_page_read_whole_within_the_cap_is_served()
        {
            Reset();

            var read = await Data<WindowRecord, string>.QueryWithoutCount(
                QueryDefinition.All.WithPagination(1, 2), TestContext.Current.CancellationToken, absoluteMaxRecords: 100);

            read.ExceededSafetyLimit.Should().BeFalse();
            read.Items.Should().HaveCount(2);
        }

        private void Reset()
            => _store.Reset(Enumerable.Range(1, 5).Select(sequence => new WindowRecord
            {
                Id = $"{sequence:0000}",
                Sequence = sequence,
            }));
    }
}
