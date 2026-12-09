using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Lexical;
using Koan.Data.Core.Transactions;
using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Data.Relational.TestKit;
using Microsoft.Extensions.DependencyInjection;
using static Koan.Data.Relational.TestKit.LexicalSearchProbes;

namespace Koan.Data.Connector.Sqlite.Tests.Specs;

/// <summary>
/// DATA-0175 / DATA-0159 on SQLite: the shared lexical-search contract (<see cref="RelationalLexicalSearchSpecs{TFixture}"/>)
/// plus what the FTS5 external-content table adds: typed-text case folding, a page that says whether a next one holds rows,
/// a predicate the store cannot run, the index facade, the probe's cache and the trigger's atomicity with the row.
/// </summary>
public sealed class SqliteLexicalSearchSpec(SqliteFixture fixture, ITestOutputHelper output)
    : RelationalLexicalSearchSpecs<SqliteFixture>(fixture, output), IClassFixture<SqliteFixture>
{
    protected override string ProviderId => "sqlite";

    protected override string DdlPolicyKey => "Koan:Data:Sqlite:DdlPolicy";

    protected override void AssertPreexistingRowsStatus(LexicalIndexStatus before)
    {
        before.Indexed.Should().Be(0);
        before.Current.Should().BeFalse();
    }

    private static void FailFlaggedPosts() =>
        Post.Lifecycle.BeforeUpsert(context => context.Current.FailOnSave
            ? throw new InvalidOperationException("deliberate second-row failure")
            : EntityLifecycleResult.Proceed());

    [Fact]
    public async Task A_page_is_bounded_in_width_and_one_more_says_whether_a_next_page_holds_any()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-one-more"));
        for (var index = 0; index < 7; index++)
            await new Post { Title = $"pagination row {index}", Body = "" }.Save();

        var tooWide = () => Fts<Post>().Search(new LexicalQuery("pagination", 1, LexicalQuery.MaximumSize + 1), null);
        await tooWide.Should().ThrowAsync<ArgumentOutOfRangeException>();

        var second = await Fts<Post>().Search(new LexicalQuery("pagination", 2, 3), null);
        var third = await Fts<Post>().Search(new LexicalQuery("pagination", 3, 3), null);
        var secondAndOne = await Fts<Post>().Search(new LexicalQuery("pagination", 2, 3, oneMore: true), null);
        var thirdAndOne = await Fts<Post>().Search(new LexicalQuery("pagination", 3, 3, oneMore: true), null);
        secondAndOne.Should().HaveCount(4);
        secondAndOne.Take(3).Select(static match => match.Id).Should().Equal(second.Select(static match => match.Id));
        secondAndOne[3].Id.Should().Be(third[0].Id);
        thirdAndOne.Should().ContainSingle();
    }

    [Fact]
    public async Task Typed_text_folds_case_and_a_predicate_scopes_the_prefix_search()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-typed-extras"));
        var lanterns = await new Post { Title = "Copper lanterns", Body = "The glass is cut", Author = "open" }.Save();
        (await Fts<Post>().Search(new LexicalQuery("LANTERNS", 1, 10, typed: true), null)).Should().ContainSingle().Which.Id.Should().Be(lanterns.Id);
        await new Post { Title = "Lantern keeper", Body = "", Author = "closed" }.Save();

        (await Fts<Post>().Search(new LexicalQuery("lant", 1, 10, typed: true), LinqFilterCompiler.Compile<Post>(post => post.Author == "open")))
            .Should().ContainSingle().Which.Id.Should().Be(lanterns.Id);
    }

    [Fact]
    public async Task A_predicate_chain_over_a_flagged_row_answers_every_clause()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-within-chain"));
        for (var index = 0; index < 4; index++)
            await new Post { Title = "lantern lantern lantern", Author = "closed" }.Save();
        for (var index = 0; index < 3; index++)
            await new Post { Title = "a lantern among other words", Author = "open" }.Save();
        var flagged = await new Post { Title = "a lantern among other words", Author = "open", FailOnSave = true }.Save();
        var allowed = new HashSet<string> { "open" };
        string[] denied = ["closed"];

        (await Post.Where(post => allowed.Contains(post.Author) && !post.FailOnSave).Search("lantern", 10)).Should().HaveCount(3);
        (await Post.Where(post => !denied.Contains(post.Author)).Search("lantern", 10)).Should().HaveCount(4);
        (await Post.Where(post => post.Author == "open").Where(post => post.FailOnSave).Search("lantern", 10))
            .Should().ContainSingle("a row answers both").Which.Id.Should().Be(flagged.Id);
    }

    [Fact]
    public async Task A_predicate_the_store_cannot_run_is_refused_rather_than_applied_after_the_page()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-residual"));
        await new Post { Title = "lantern", Author = "open" }.Save();

        var search = () => Fts<Post>().Search(
            new LexicalQuery("lantern", 1, 10),
            LinqFilterCompiler.Compile<Post>(post => post.Author.Trim() == "open"));

        await search.Should().ThrowAsync<NotSupportedException>().WithMessage("*runs its scope in the store*");
    }

    [Fact]
    public async Task Entity_SearchIndex_facade_reports_status_and_rebuilds()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-search-index-facade"));
        await new Post { Title = "Copper lantern", Body = "Harbor watch" }.Save();

        var status = await Post.SearchIndex.Status();
        status.Exists.Should().BeTrue();
        status.Rows.Should().Be(1);
        status.Indexed.Should().Be(1);
        status.Current.Should().BeTrue();

        (await Post.SearchIndex.Rebuild()).Should().Be(1);
    }

    [Fact]
    public async Task Two_probes_in_quick_succession_measure_the_index_once()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("lexical-probe"));
        await new Post { Title = "probed", Body = "" }.Save();
        var contributor = (LexicalIndexHealthContributor)host.Services.GetServices<IHealthContributor>()
            .Single(candidate => candidate.Name == "data:lexical");

        var first = await contributor.Check();
        var measured = contributor.Measurements;
        var second = await contributor.Check();

        measured.Should().BeGreaterThan(0, "the first probe measures each declaring entity");
        contributor.Measurements.Should().Be(measured, "the second probe answers the first measurement");
        second.Data.Should().ContainKey("interval").WhoseValue.Should().Be("00:05:00");
        second.Data.Should().ContainKey("observedAt").WhoseValue.Should().Be(first.Data!["observedAt"]);
    }

    [Fact]
    public async Task A_save_that_fails_inside_an_atomic_scope_before_commit_leaves_the_index_unchanged()
    {
        RequireBackingStore();
        await using var host = await Boot(FailFlaggedPosts);
        using var _ = Lease(NewPartition("lexical-atomic"));
        await new Post { Title = "settled", Body = "" }.Save();
        var good = new Post { Title = "quarantine notice", Body = "" };
        var bad = new Post { Title = "quarantine failure", Body = "", FailOnSave = true };

        using (EntityContext.Transaction("writer", TransactionGuarantee.Atomic))
        {
            await good.Save();
            await bad.Save();
            var commit = () => EntityContext.Commit();
            await commit.Should().ThrowAsync<TransactionException>();
        }

        (await Post.Search("quarantine", 10)).Should().BeEmpty("the first row's index entry rolled back with the row");
        var status = await Fts<Post>().Status();
        status.Rows.Should().Be(1);
        status.Indexed.Should().Be(1);
        status.Current.Should().BeTrue();
    }
}
