namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW continuation for mutation feeds (register R85): a cascade reads its children by seeking past the last
/// candidate, not by re-reading the first numbered page. A delete of a parent together with a full page of its own
/// children leaves the cascade a first page whose rows the cycle guard does not admit (they are being deleted by the
/// caller); the child after that page is admitted and must be deleted too.
/// <para>The control (a cascade within one page) runs beside it, so a failure of the second spec is the continuation,
/// not a cascade this host never runs. Green since card RW5 (mutation feeds onto the seek continuation).</para>
/// </summary>
public sealed class MutationFeedContinuationSpec(FullWindowHost fixture) : IClassFixture<FullWindowHost>
{
    private const int Bound = 60_000;

    // Today's cascade reads numbered pages of 1,000; past that size the first page is all the caller's own deletes.
    private const int CascadePage = 1_000;

    private readonly WindowRows<WindowNode> _store = fixture.Rows<WindowNode>();

    [Fact(Timeout = Bound)]
    public async Task A_cascade_within_one_page_deletes_every_child_of_the_deleted_parent()
    {
        await AssertTheCascadeDeletesChildrenWithinOnePage();
    }

    [Fact(Timeout = Bound)]
    public async Task A_cascade_whose_first_page_holds_no_admitted_row_deletes_every_admitted_row()
    {
        await AssertTheCascadeDeletesChildrenWithinOnePage();

        var children = Enumerable.Range(1, CascadePage + 1)
            .Select(index => new WindowNode { Id = $"child-{index:D5}", ParentId = "parent" })
            .ToList();
        _store.Reset([new WindowNode { Id = "parent" }, .. children]);
        var deletedWithTheParent = children.Take(CascadePage).Select(child => child.Id).ToList();
        var last = children[^1].Id;

        await Data<WindowNode, string>.DeleteMany(["parent", .. deletedWithTheParent], TestContext.Current.CancellationToken);

        _store.Items.Select(node => node.Id).Should().NotContain(last,
            $"'{last}' is a child of the deleted parent and the cascade admits it; the cascade's first page held only the {CascadePage} children the caller deleted");
        _store.Items.Should().BeEmpty();
    }

    /// <summary>The cascade runs on this host: a parent deleted alone takes its children, fewer than one page of them.</summary>
    private async Task AssertTheCascadeDeletesChildrenWithinOnePage()
    {
        _store.Reset([
            new WindowNode { Id = "parent" },
            new WindowNode { Id = "child-1", ParentId = "parent" },
            new WindowNode { Id = "child-2", ParentId = "parent" },
            new WindowNode { Id = "child-3", ParentId = "parent" },
            new WindowNode { Id = "unrelated" }
        ]);

        await Data<WindowNode, string>.DeleteMany(["parent"], TestContext.Current.CancellationToken);

        _store.Items.Select(node => node.Id).Should().Equal(["unrelated"],
            "the cascade deletes every child of a parent deleted alone when they fit in one page");
    }
}
