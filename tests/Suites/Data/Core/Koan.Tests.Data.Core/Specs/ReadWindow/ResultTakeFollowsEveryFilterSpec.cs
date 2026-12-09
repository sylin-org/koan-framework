using Koan.Data.Core.Querying;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW rule 2 (register R83): a result take follows every filter; a batch take may precede a Koan filter only
/// when the continuation advances from the last candidate and ends on the store's short batch. The store here compares
/// numbers and nothing else, so it can seek on the integral identity and sequence while the expiry scope (a date) is
/// finished by Koan. An expired row inside a full batch must neither end the stream nor shorten a page.
/// <para>Green since card RW4 (one executor).</para>
/// </summary>
public sealed class ResultTakeFollowsEveryFilterSpec(NumericRangeWindowHost fixture) : IClassFixture<NumericRangeWindowHost>
{
    private const int Bound = 30_000;
    private readonly WindowRows<ExpiringCounter> _store = fixture.Rows<ExpiringCounter>();

    /// <summary>The store takes each batch before Koan's expiry filter (rule 2 allows it), and the stream continues past a
    /// batch the filter shortened.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_stream_across_an_expired_row_in_a_full_batch_returns_every_live_row()
    {
        _store.Reset(Counters(live: [1, 3, 4, 5], expired: [2]));

        var streamed = new List<int>();
        await foreach (var row in Data<ExpiringCounter, int>.AllStream(batchSize: 2, ct: TestContext.Current.CancellationToken))
            streamed.Add(row.Sequence);

        _store.QueryCalls.Should().OnlyContain(query => query.HasPagination && query.EffectivePageSize() == 2,
            "the store compares the integral identity, so it seeks and takes each batch of two before Koan's expiry filter");
        streamed.Should().Equal([1, 3, 4, 5], "the batch [1, 2] was full in the store; the expired row 2 is Koan's to drop, not a short batch");
    }

    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_across_an_expired_row_fills_to_its_size_and_returns_a_next_key()
    {
        _store.Reset(Counters(live: [1, 3, 4, 5], expired: [2]));
        var bySequence = Keyset<ExpiringCounter>.By(order => order.OrderBy(row => row.Sequence));
        var ct = TestContext.Current.CancellationToken;

        var first = await Data<ExpiringCounter, int>.Page(bySequence, null, 2, ct);

        first.Items.Select(row => row.Sequence).Should().Equal([1, 3], "the page fills to its size past the expired row");
        first.Next.Should().NotBeNull("rows 4 and 5 follow the page");
        var second = await Data<ExpiringCounter, int>.Page(bySequence, first.Next, 2, ct);
        second.Items.Select(row => row.Sequence).Should().Equal(4, 5);
    }

    /// <summary>A numbered page is a result take: it follows the expiry filter, so it holds its size while live rows remain.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_numbered_page_across_an_expired_row_fills_to_its_size()
    {
        _store.Reset(Counters(live: [1, 3, 4, 5], expired: [2]));

        var first = await Data<ExpiringCounter, int>.Page(1, 2, nameof(ExpiringCounter.Sequence), TestContext.Current.CancellationToken);

        first.Select(row => row.Sequence).Should().Equal([1, 3], "the page is taken after the expired row 2 is dropped, not before");
    }

    /// <summary>A Required keyset over a filter Koan finishes is still served: the store seeks and takes bounded batches.</summary>
    [Fact(Timeout = Bound)]
    public async Task A_required_keyset_page_across_an_expired_row_is_served()
    {
        _store.Reset(Counters(live: [1, 3, 4, 5], expired: [2]));
        var bySequence = Keyset<ExpiringCounter>.By(order => order.OrderBy(row => row.Sequence)).Required();

        var first = await Data<ExpiringCounter, int>.Page(bySequence, null, 2, TestContext.Current.CancellationToken);

        first.Items.Select(row => row.Sequence).Should().Equal([1, 3]);
        _store.QueryCalls.Should().OnlyContain(call => call.HasPagination && call.TakeKind == WindowTake.Batch);
    }

    /// <summary>Top over an order that cannot tie: with no Koan filter the store takes the one row, with the order as the
    /// caller wrote it (no identity tie-break); with a Koan filter the store reads in order and Koan takes the first row
    /// that survives.</summary>
    [Fact(Timeout = Bound)]
    public async Task Top_is_taken_by_the_store_without_a_Koan_filter_and_by_Koan_over_the_store_s_order_with_one()
    {
        var ct = TestContext.Current.CancellationToken;
        var live = fixture.Rows<WindowRecord>();
        live.Reset([new WindowRecord { Id = "0002", Sequence = 20 }, new WindowRecord { Id = "0001", Sequence = 10 }]);

        var top = await Data<WindowRecord, string>.Top(sort => sort.OrderBy(row => row.Sequence), ct);

        top!.Sequence.Should().Be(10);
        var call = live.QueryCalls.Should().ContainSingle().Which;
        call.EffectivePageSize().Should().Be(1);
        call.Sort.Should().ContainSingle("Top is over an order that cannot tie, so the identity is not appended");

        _store.Reset(Counters(live: [3, 4], expired: [1, 2]));
        var filtered = await Data<ExpiringCounter, int>.Top(sort => sort.OrderBy(row => row.Sequence), ct);

        filtered!.Sequence.Should().Be(3, "the expired rows ahead of it are Koan's to drop before it takes the first");
        _store.QueryCalls.Should().OnlyContain(query => query.HasSort && !(query.HasPagination && query.EffectivePageSize() == 1),
            "with a Koan filter the store does not take the one row");
    }

    private static IEnumerable<ExpiringCounter> Counters(int[] live, int[] expired)
    {
        var now = DateTimeOffset.UtcNow;
        return live.Select(sequence => (sequence, expires: now.AddHours(1)))
            .Concat(expired.Select(sequence => (sequence, expires: now.AddHours(-1))))
            .OrderBy(row => row.sequence)
            .Select(row => new ExpiringCounter { Id = row.sequence, Sequence = row.sequence, ExpiresAt = row.expires });
    }
}
