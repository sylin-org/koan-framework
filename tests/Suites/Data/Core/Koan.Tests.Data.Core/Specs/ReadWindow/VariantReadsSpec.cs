using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Querying;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// A variant read through its root (R86, card RW4). The store holds the root's rows and declares its window over the root's
/// members, so an order over a member only the variant has is Koan's to judge, while an order over a root member keeps the
/// store's window. The variant's membership and filter are Koan's, applied after the cut, and a count holds only the variant's rows.
/// </summary>
public sealed class VariantReadsSpec(FullWindowHost fixture) : IClassFixture<FullWindowHost>
{
    private const int Bound = 30_000;
    private readonly WindowRows<WindowMedia> _store = fixture.Rows<WindowMedia>();

    [Fact(Timeout = Bound)]
    public async Task A_numbered_page_ordered_by_a_member_only_the_variant_has_is_judged_by_Koan()
    {
        Reset();

        var page = await Data<WindowAnime, string>.Page(1, 2, sort => sort.OrderBy(anime => anime.Episodes), TestContext.Current.CancellationToken);

        page.Select(anime => anime.Episodes).Should().Equal(5, 7);
        _store.QueryCalls.Should().OnlyContain(call => !call.HasSort && !call.HasWindow,
            "the store declared its window over the root's members, so an order over the variant's own member is never sent");
    }

    [Fact(Timeout = Bound)]
    public async Task A_keyset_page_with_a_filter_on_a_variant_member_holds_only_the_variants_rows_once()
    {
        Reset();
        var bySequence = Keyset<WindowAnime>.By(order => order.OrderBy(anime => anime.Sequence));
        var ct = TestContext.Current.CancellationToken;
        var read = new List<int>();
        KeysetKey? after = null;
        for (var guard = 0; guard < 10; guard++)
        {
            var page = await Data<WindowAnime, string>.Page(bySequence, after, 2, anime => anime.Episodes > 6, ct);
            read.AddRange(page.Items.Select(anime => anime.Sequence));
            if (page.Next is null) break;
            after = page.Next;
        }

        read.Should().Equal([1, 3, 6], "the manga at 2 and 5 and the short anime at 4 are not the variant's rows to read");
    }

    [Fact(Timeout = Bound)]
    public async Task A_numbered_page_with_a_count_totals_only_the_variants_rows()
    {
        Reset();
        var variant = (IQueryRepository<WindowAnime, string>)fixture.Services!.GetRequiredService<Koan.Data.Core.IDataService>()
            .GetRepository<WindowAnime, string>();

        var page = await variant.Query(QueryDefinition.All.WithPagination(1, 2).WithCountStrategy(CountStrategy.Exact), TestContext.Current.CancellationToken);

        page.Items.Should().HaveCount(2);
        page.TotalCount.Should().Be(4, "the count holds the variant's rows, not the root's");
    }

    private void Reset()
        => _store.Reset([
            new WindowAnime { Id = "0001", Sequence = 1, Episodes = 12 },
            new WindowManga { Id = "0002", Sequence = 2, Volumes = 3 },
            new WindowAnime { Id = "0003", Sequence = 3, Episodes = 24 },
            new WindowAnime { Id = "0004", Sequence = 4, Episodes = 5 },
            new WindowManga { Id = "0005", Sequence = 5, Volumes = 9 },
            new WindowAnime { Id = "0006", Sequence = 6, Episodes = 7 }
        ]);
}
