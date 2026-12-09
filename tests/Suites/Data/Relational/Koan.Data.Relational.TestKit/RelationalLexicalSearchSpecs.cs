using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Testing.Containers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.TestKit;

/// <summary>The searchable entities every lexical-search kit cell drives.</summary>
public static class LexicalSearchProbes
{
    public sealed class Post : Entity
    {
        [Searchable] public string Title { get; set; } = "";
        [Searchable] public string Body { get; set; } = "";
        public string Author { get; set; } = "";
        public bool FailOnSave { get; set; }
    }

    [Storage(Name = "KOAN_LEXICAL_LEGACY")]
    public sealed class LegacyNote : Entity
    {
        public string Title { get; set; } = "";
        public string Body { get; set; } = "";
    }

    [Storage(Name = "KOAN_LEXICAL_LEGACY")]
    public sealed class IndexedNote : Entity
    {
        [Searchable] public string Title { get; set; } = "";
        [Searchable] public string Body { get; set; } = "";
    }

    public static ILexicalSearchRepository<T, string> Fts<T>()
        where T : class, IEntity<string>
        => Data<T, string>.As<ILexicalSearchRepository<T, string>>()!;
}

/// <summary>
/// DATA-0175 / DATA-0159: the lexical-search contract every relational adapter that claims <c>Lexical</c> keeps, held once.
/// An entity's <c>[Searchable]</c> string properties are indexed by the engine's own mechanism (FTS5 triggers, a stored
/// <c>tsvector</c> under GIN), and <c>Entity.Search</c> / <c>ILexicalSearchRepository</c> answer bounded, ranked results over
/// it. A cell supplies its provider id, its DDL policy key and the one assertion on rows that predate the declaration, which
/// differs by mechanism; what its engine adds (a mechanism's index, the atomic scope, the probe) stays in its own suite.
/// An adapter that does not declare <c>Lexical</c> does not derive this class.
/// </summary>
public abstract class RelationalLexicalSearchSpecs<TFixture>(TFixture fixture, ITestOutputHelper output)
    : KoanDataSpec<TFixture>(fixture, output)
    where TFixture : KoanContainerFixture
{
    /// <summary>The provider id the readiness report names (<c>sqlite</c>, <c>postgres</c>).</summary>
    protected abstract string ProviderId { get; }

    /// <summary>The setting that closes the DDL gate (<c>Koan:Data:Sqlite:DdlPolicy</c>).</summary>
    protected abstract string DdlPolicyKey { get; }

    /// <summary>What the status reads for rows written before the declaration, before the first rebuild.</summary>
    protected abstract void AssertPreexistingRowsStatus(LexicalIndexStatus before);

    [Fact]
    public async Task The_index_is_built_on_save_and_a_term_from_each_field_finds_the_row()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-save"));
        var post = await new LexicalSearchProbes.Post { Title = "Quantum gardening", Body = "Compost thrives under moonlight", Author = "zelda" }.Save();

        (await LexicalSearchProbes.Post.Search("gardening", 10)).Should().ContainSingle().Which.Id.Should().Be(post.Id);
        (await LexicalSearchProbes.Post.Search("moonlight", 10)).Should().ContainSingle().Which.Id.Should().Be(post.Id);
        (await LexicalSearchProbes.Post.Search("zelda", 10)).Should().BeEmpty("the author is not a declared field");
        (await LexicalSearchProbes.Post.Search("compost", 10)).Should().ContainSingle().Which.Title.Should().Be("Quantum gardening");
    }

    [Fact]
    public async Task A_two_term_query_ranks_the_row_holding_both_terms_above_the_row_holding_one()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-rank"));
        var both = await new LexicalSearchProbes.Post { Title = "alpha beta", Body = "a note about both words" }.Save();
        var one = await new LexicalSearchProbes.Post { Title = "alpha", Body = "a note about one word" }.Save();
        await new LexicalSearchProbes.Post { Title = "gamma", Body = "a note about neither" }.Save();
        await new LexicalSearchProbes.Post { Title = "delta", Body = "another note about neither" }.Save();

        var found = await LexicalSearchProbes.Post.Search("alpha beta", 10);
        found.Select(static item => item.Id).Should().Equal(both.Id, one.Id);

        var matches = await LexicalSearchProbes.Fts<LexicalSearchProbes.Post>().Search(new LexicalQuery("alpha beta", 1, 10), null);
        matches.Select(static match => match.Id).Should().Equal(both.Id, one.Id);
        matches[0].Score.Should().BeGreaterThan(matches[1].Score);
    }

    [Fact]
    public async Task A_removed_row_leaves_the_results_and_an_edited_row_is_found_by_its_new_text_only()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-edit"));
        var removed = await new LexicalSearchProbes.Post { Title = "velvet curtain", Body = "" }.Save();
        var edited = await new LexicalSearchProbes.Post { Title = "ancient map", Body = "" }.Save();

        await removed.Remove();
        edited.Title = "modern chart";
        await edited.Save();

        (await LexicalSearchProbes.Post.Search("velvet", 10)).Should().BeEmpty();
        (await LexicalSearchProbes.Post.Search("ancient", 10)).Should().BeEmpty();
        (await LexicalSearchProbes.Post.Search("chart", 10)).Should().ContainSingle().Which.Id.Should().Be(edited.Id);
    }

    [Fact]
    public async Task Paging_is_bounded_and_two_pages_over_one_result_set_neither_overlap_nor_skip()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-page"));
        var ids = new List<string>();
        for (var index = 0; index < 7; index++)
            ids.Add((await new LexicalSearchProbes.Post { Title = $"pagination row {index}", Body = "" }.Save()).Id);

        var fts = LexicalSearchProbes.Fts<LexicalSearchProbes.Post>();
        var zeroPage = () => fts.Search(new LexicalQuery("pagination", 0, 3), null);
        await zeroPage.Should().ThrowAsync<ArgumentOutOfRangeException>();

        var first = await fts.Search(new LexicalQuery("pagination", 1, 3), null);
        var second = await fts.Search(new LexicalQuery("pagination", 2, 3), null);
        var third = await fts.Search(new LexicalQuery("pagination", 3, 3), null);

        first.Should().HaveCount(3);
        second.Should().HaveCount(3);
        third.Should().HaveCount(1);
        var seen = first.Concat(second).Concat(third).Select(static match => match.Id).ToArray();
        seen.Should().OnlyHaveUniqueItems("two pages over one result set do not overlap");
        seen.Should().BeEquivalentTo(ids, "the pages cover the result set");
    }

    [Fact]
    public async Task A_snippet_highlights_the_matched_terms_within_a_bounded_window()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-snippet"));
        await new LexicalSearchProbes.Post
        {
            Title = "Field notes",
            Body = "The orchard slept through the afternoon while the river kept moving and only the heron noticed the moonlight on the water before dawn arrived"
        }.Save();

        var match = (await LexicalSearchProbes.Fts<LexicalSearchProbes.Post>()
                .Search(new LexicalQuery("moonlight", 1, 1, new LexicalSnippet(6, "[", "]")), null))
            .Should().ContainSingle().Which;

        match.Snippet.Should().NotBeNull().And.Contain("[moonlight]");
        match.Snippet!.Replace("…", string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Should().HaveCountLessThanOrEqualTo(6, "the window is six words");
    }

    [Fact]
    public async Task A_text_read_as_typed_finds_the_word_it_ends_in_by_its_start_and_every_other_word_whole()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-typed"));
        var lanterns = await new LexicalSearchProbes.Post { Title = "Copper lanterns", Body = "The glass is cut" }.Save();
        var streams = await new LexicalSearchProbes.Post { Title = "Streams", Body = "Water keeps running" }.Save();
        var fts = LexicalSearchProbes.Fts<LexicalSearchProbes.Post>();

        (await fts.Search(new LexicalQuery("lant", 1, 10), null)).Should().BeEmpty("a word is whole unless the text is read as typed");
        (await fts.Search(new LexicalQuery("lant", 1, 10, typed: true), null)).Should().ContainSingle().Which.Id.Should().Be(lanterns.Id);
        (await fts.Search(new LexicalQuery("gla", 1, 10, typed: true), null)).Should().ContainSingle().Which.Id.Should().Be(lanterns.Id);
        (await fts.Search(new LexicalQuery("lant streams", 1, 10, typed: true), null)).Should().ContainSingle().Which.Id.Should().Be(streams.Id);
        (await fts.Search(new LexicalQuery("lant ", 1, 10, typed: true), null)).Should().BeEmpty("a space ends the word");
        (await fts.Search(new LexicalQuery("lant", 1, 1, new LexicalSnippet(6, "[", "]"), typed: true), null)).Should().ContainSingle()
            .Which.Snippet.Should().Contain("[lanterns]");

        (await fts.Search(new LexicalQuery("runnin", 1, 10, typed: true), null)).Should().BeEmpty("the stem of the partial word is not the start of 'run'");
        (await fts.Search(new LexicalQuery("running", 1, 10, typed: true), null)).Should().ContainSingle().Which.Id.Should().Be(streams.Id);
    }

    [Fact]
    public async Task A_search_within_a_predicate_ranks_and_pages_only_the_rows_it_holds_for()
    {
        RequireBackingStore();
        var host = await SharedHost();
        using var entered = host.Enter();
        using var _ = Lease(NewPartition("lexical-within"));
        for (var index = 0; index < 4; index++)
            await new LexicalSearchProbes.Post { Title = "lantern lantern lantern", Author = "closed" }.Save();
        var open = new List<string>();
        for (var index = 0; index < 3; index++)
            open.Add((await new LexicalSearchProbes.Post { Title = "a lantern among other words", Author = "open" }.Save()).Id);
        var allowed = new HashSet<string> { "open" };
        var fts = LexicalSearchProbes.Fts<LexicalSearchProbes.Post>();

        var scopedFilter = LinqFilterCompiler.Compile<LexicalSearchProbes.Post>(post => allowed.Contains(post.Author));
        var first = await fts.Search(new LexicalQuery("lantern", 1, 2), scopedFilter);
        var second = await fts.Search(new LexicalQuery("lantern", 2, 2), scopedFilter);

        first.Should().HaveCount(2, "a page is full where such rows remain");
        second.Should().ContainSingle();
        first.Concat(second).Select(static match => match.Id).Should().BeEquivalentTo(open);
        (await LexicalSearchProbes.Post.Where(post => allowed.Contains(post.Author)).Search("lantern", 10))
            .Select(static p => p.Id).Should().BeEquivalentTo(open);
    }

    [Fact]
    public async Task Rows_that_existed_before_the_declaration_are_indexed_by_a_rebuild_that_answers_the_count()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("lexical-rebuild"));
        for (var index = 0; index < 3; index++)
            await new LexicalSearchProbes.LegacyNote { Title = $"legacy note {index}", Body = "written before the index" }.Save();

        var fts = LexicalSearchProbes.Fts<LexicalSearchProbes.IndexedNote>();
        var before = await fts.Status();
        before.Exists.Should().BeTrue("first use provisions the index structures");
        before.Rows.Should().Be(3);
        AssertPreexistingRowsStatus(before);

        (await fts.Rebuild()).Should().Be(3);

        var after = await fts.Status();
        after.Current.Should().BeTrue();
        (await LexicalSearchProbes.IndexedNote.Search("legacy", 10)).Should().HaveCount(3);
    }

    [Fact]
    public async Task Under_a_validate_policy_the_row_lands_and_the_search_refuses_naming_the_missing_index()
    {
        RequireBackingStore();
        var partition = NewPartition("lexical-validate");
        await using (var creating = await Boot())
        {
            using var _ = Lease(partition);
            await new LexicalSearchProbes.LegacyNote { Title = "before the index", Body = "" }.Save();
        }

        await using var validating = await Boot(new Dictionary<string, string?> { [DdlPolicyKey] = "Validate" });
        using var lease = Lease(partition);
        var note = await new LexicalSearchProbes.IndexedNote { Title = "lands without an index", Body = "" }.Save();
        var fts = LexicalSearchProbes.Fts<LexicalSearchProbes.IndexedNote>();

        var search = () => fts.Search(new LexicalQuery("lands", 1, 5), null);
        var refusal = (await search.Should().ThrowAsync<NotSupportedException>()).Which;
        refusal.Message.Should().Contain("LX_").And.Contain("__koan_lexical").And.Contain("DdlPolicy=AutoCreate");
        var rebuild = () => fts.Rebuild();
        await rebuild.Should().ThrowAsync<NotSupportedException>();
        (await LexicalSearchProbes.IndexedNote.Get(note.Id))!.Title.Should().Be("lands without an index");
        (await fts.Status()).Exists.Should().BeFalse();
    }

    [Fact]
    public async Task Readiness_reports_the_indexed_entity_its_provider_and_whether_the_index_is_current()
    {
        RequireBackingStore();
        await using var host = await Boot();
        using var _ = Lease(NewPartition("lexical-readiness"));
        await new LexicalSearchProbes.Post { Title = "ready", Body = "" }.Save();

        var status = await LexicalSearchProbes.Fts<LexicalSearchProbes.Post>().Status();
        status.Provider.Should().Be(ProviderId);
        status.Fields.Should().Equal("Title", "Body");
        status.Language.Should().Be("english");
        status.Current.Should().BeTrue();

        var contributor = host.Services.GetServices<IHealthContributor>().Single(candidate => candidate.Name == "data:lexical");
        var report = await contributor.Check();
        Output.WriteLine(string.Join(Environment.NewLine, report.Data!.Select(pair => $"{pair.Key}={pair.Value}")));
        report.State.Should().Be(HealthState.Healthy);
        report.Data.Should().ContainKey(nameof(LexicalSearchProbes.Post)).WhoseValue.As<string>().Should().StartWith($"{ProviderId}:current:");
    }
}
