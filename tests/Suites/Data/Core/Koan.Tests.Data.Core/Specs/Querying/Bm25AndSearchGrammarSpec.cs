using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Core.Search;
using Koan.Tests.Data.Core.Support;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Querying;

[Collection(nameof(Bm25AndSearchGrammarSpec))]
[CollectionDefinition(nameof(Bm25AndSearchGrammarSpec), DisableParallelization = true)]
public sealed class Bm25AndSearchGrammarSpec
{
    [DataAdapter("inmemory")]
    public sealed class SearchArticle : Entity
    {
        [Searchable(Weight = 3.0)]
        public string Title { get; set; } = "";

        [Searchable(Weight = 1.0)]
        public string Body { get; set; } = "";

        [Searchable(Weight = 1.0, CaseSensitive = true)]
        public string Code { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class FtsMemo : Entity
    {
        [Searchable(Weight = 2.0)]
        public string Title { get; set; } = "";

        [Searchable]
        public string Body { get; set; } = "";
    }

    [Fact]
    public async Task Multi_term_OR_BM25_weights_length_normalization_and_TF_saturation_rank_correctly()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        // Doc matching both terms ranks above doc matching only one term.
        var bothTerms = await new SearchArticle
        {
            Id = "a-both",
            Title = "Distributed consensus",
            Body = "Raft protocol details"
        }.Save();

        var oneTerm = await new SearchArticle
        {
            Id = "b-one",
            Title = "Distributed logging",
            Body = "Append only storage"
        }.Save();

        var multiHits = await SearchArticle.SearchScored("distributed consensus");
        multiHits.Select(static h => h.Entity.Id).Should().Equal(bothTerms.Id, oneTerm.Id);
        multiHits[0].Score.Should().BeGreaterThan(multiHits[1].Score);

        // Concise weighted title match ranks above noisy long body match.
        using var weightPartition = runtime.UsePartition();
        var conciseTitle = await new SearchArticle
        {
            Id = "c-title",
            Title = "Indexing",
            Body = "Short summary"
        }.Save();

        var noisyBody = await new SearchArticle
        {
            Id = "d-body",
            Title = "General guide",
            Body = "This long verbose body mentions indexing once among many unrelated filler words about hardware storage networking and telemetry"
        }.Save();

        var weightHits = await SearchArticle.SearchScored("indexing");
        weightHits.Select(static h => h.Entity.Id).Should().Equal(conciseTitle.Id, noisyBody.Id);
        weightHits[0].Score.Should().BeGreaterThan(weightHits[1].Score);

        // Repeated term boosts score, but BM25 saturates sublinearly.
        using var tfPartition = runtime.UsePartition();
        var once = await new SearchArticle { Id = "tf-1", Title = "Alpha", Body = "kernel" }.Save();
        var thrice = await new SearchArticle { Id = "tf-3", Title = "Alpha", Body = "kernel kernel kernel" }.Save();
        var tenTimes = await new SearchArticle
        {
            Id = "tf-10",
            Title = "Alpha",
            Body = "kernel kernel kernel kernel kernel kernel kernel kernel kernel kernel"
        }.Save();

        var tfHits = await SearchArticle.SearchScored("kernel");
        tfHits.Select(static h => h.Entity.Id).Should().Equal(tenTimes.Id, thrice.Id, once.Id);
        var gain1To3 = tfHits[1].Score - tfHits[2].Score;
        var gain3To10 = tfHits[0].Score - tfHits[1].Score;
        gain1To3.Should().BeGreaterThan(gain3To10, "BM25 term frequency saturates as tf grows");
    }

    [Fact]
    public async Task Exact_phrase_prefix_and_exclusion_clauses_filter_and_rank_accurately()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        var adjacent = await new SearchArticle
        {
            Id = "phrase-hit",
            Title = "Fast vector index engine",
            Body = "Production notes"
        }.Save();

        await new SearchArticle
        {
            Id = "phrase-split",
            Title = "Vector search with custom index",
            Body = "Non-adjacent words"
        }.Save();

        var phraseHits = await SearchArticle.SearchScored("\"vector index\"");
        phraseHits.Should().ContainSingle().Which.Entity.Id.Should().Be(adjacent.Id);
        phraseHits[0].Snippet.Should().Contain("<mark>vector index</mark>");

        // Prefix matching: rout* matches routing and router, not sprout.
        using var prefixPartition = runtime.UsePartition();
        var routing = await new SearchArticle { Id = "p-1", Title = "Message routing", Body = "Core" }.Save();
        var router = await new SearchArticle { Id = "p-2", Title = "Edge router", Body = "Core" }.Save();
        await new SearchArticle { Id = "p-3", Title = "Garden sprout", Body = "Core" }.Save();

        var prefixHits = await SearchArticle.Search("rout*");
        prefixHits.Select(static e => e.Id).Should().BeEquivalentTo([routing.Id, router.Id]);

        // Exclusion term and excluded phrase.
        using var exclPartition = runtime.UsePartition();
        var kept = await new SearchArticle
        {
            Id = "ex-keep",
            Title = "Deployment guide",
            Body = "Uses deprecated settings and separate api module"
        }.Save();
        await new SearchArticle
        {
            Id = "ex-term",
            Title = "Deployment guide",
            Body = "Legacy migration notes"
        }.Save();
        await new SearchArticle
        {
            Id = "ex-phrase",
            Title = "Deployment guide",
            Body = "Avoid this deprecated api immediately"
        }.Save();

        var exclHits = await SearchArticle.Search("guide -legacy -\"deprecated api\"");
        exclHits.Should().ContainSingle().Which.Id.Should().Be(kept.Id);

        // Exclusion-only query has no positive clauses and returns empty.
        (await SearchArticle.Search("-legacy")).Should().BeEmpty();

        // Intra-word hyphen is tokenized as positive terms, not an exclusion.
        var hyphenParsed = SearchQueryParser.Parse("real-time");
        hyphenParsed.Terms.Should().Equal("real", "time");
        hyphenParsed.ExcludedTerms.Should().BeEmpty();
    }

    [Fact]
    public async Task Diacritic_folding_and_case_sensitive_fields_are_respected()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        var cafe = await new SearchArticle { Id = "d-1", Title = "Le Café Moderne", Code = "ExactCode" }.Save();
        var naive = await new SearchArticle { Id = "d-2", Title = "A naïve approach", Code = "OtherCode" }.Save();

        var cafeHits = await SearchArticle.SearchScored("cafe");
        cafeHits.Should().ContainSingle().Which.Entity.Id.Should().Be(cafe.Id);
        cafeHits[0].Snippet.Should().Contain("<mark>Café</mark>", "snippet preserves original casing and diacritics");

        var naiveHits = await SearchArticle.SearchScored("naive");
        naiveHits.Should().ContainSingle().Which.Entity.Id.Should().Be(naive.Id);
        naiveHits[0].Snippet.Should().Contain("<mark>naïve</mark>");

        (await SearchArticle.Search("exactcode")).Should().BeEmpty("Code declares CaseSensitive = true");
        (await SearchArticle.Search("ExactCode")).Should().ContainSingle().Which.Id.Should().Be(cafe.Id);
    }

    [Fact]
    public async Task Snippet_builder_cuts_12_word_window_merges_overlaps_and_preserves_casing()
    {
        var fields = Koan.Data.Core.Model.EntityDescriptor.For(typeof(SearchArticle)).Search!.Fields;
        var article = new SearchArticle
        {
            Title = "Overview",
            Body = "One two three four five six seven eight nine ten eleven twelve Vector Index thirteen fourteen fifteen sixteen seventeen eighteen"
        };

        var parsed = SearchQueryParser.Parse("\"vector index\" vector");
        var snippet = SearchSnippetBuilder.Build(article, fields, parsed);

        snippet.Should().NotBeNull();
        snippet!.Should().StartWith("…").And.EndWith("…");
        snippet.Should().Contain("<mark>Vector Index</mark>");
        snippet.Should().NotContain("<mark><mark>");

        var plainText = snippet.Replace("…", "", StringComparison.Ordinal)
            .Replace("<mark>", "", StringComparison.Ordinal)
            .Replace("</mark>", "", StringComparison.Ordinal);
        plainText.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length.Should().BeLessThanOrEqualTo(12);
    }

    [Fact]
    public async Task Entity_SearchIndex_facade_and_native_fts_post_verification_work_on_sqlite()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(includeSqlite: true);
        using var partition = runtime.UsePartition();

        var match = await new FtsMemo
        {
            Id = "fts-1",
            Title = "Quantum routing guide",
            Body = "Clean production overview"
        }.Save();

        await new FtsMemo
        {
            Id = "fts-2",
            Title = "Quantum routing guide",
            Body = "Contains legacy deprecation notice"
        }.Save();

        await new FtsMemo
        {
            Id = "fts-3",
            Title = "Routing for quantum workloads",
            Body = "Words are not adjacent"
        }.Save();

        var rebuilt = await FtsMemo.SearchIndex.Rebuild();
        rebuilt.Should().Be(3);

        var status = await FtsMemo.SearchIndex.Status();
        status.Exists.Should().BeTrue();
        status.Current.Should().BeTrue();
        status.Indexed.Should().Be(3);

        var hits = await FtsMemo.Search("\"quantum routing\" -legacy");
        hits.Should().ContainSingle().Which.Id.Should().Be(match.Id);
    }

    [Fact]
    public async Task Bare_terms_match_prefix_and_plural_stems_while_ranking_exact_matches_higher()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        var exact = await new SearchArticle { Id = "stem-exact", Title = "Copper Lantern", Body = "Porch light" }.Save();
        var plural = await new SearchArticle { Id = "stem-plural", Title = "Copper Lanterns", Body = "Porch lights" }.Save();
        var berries = await new SearchArticle { Id = "stem-berries", Title = "Wild Berries", Body = "Forest fruit" }.Save();
        var boxes = await new SearchArticle { Id = "stem-boxes", Title = "Cedar Box", Body = "Storage" }.Save();

        var lanternHits = await SearchArticle.SearchScored("lantern");
        lanternHits.Select(static h => h.Entity.Id).Should().Equal(exact.Id, plural.Id);
        lanternHits[0].Score.Should().BeGreaterThan(lanternHits[1].Score);
        lanternHits[1].Snippet.Should().Contain("<mark>Lanterns</mark>");

        var berryHits = await SearchArticle.Search("berry");
        berryHits.Should().ContainSingle().Which.Id.Should().Be(berries.Id);

        var boxHits = await SearchArticle.Search("boxes");
        boxHits.Should().ContainSingle().Which.Id.Should().Be(boxes.Id);
    }
}
