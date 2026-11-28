using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;

namespace Koan.Tests.Data.Core.Specs.Lexical;

/// <summary>
/// DATA-0159 / DATA-0175: a lexical page is bounded when it is built, not when a store runs it. A page whose offset would
/// overflow, and one that starts deeper than <see cref="LexicalQuery.MaximumOffset"/> matches, are refused by
/// <see cref="LexicalQuery"/> with the bound named; bounded <c>Entity.Search</c> enforces <see cref="LexicalQuery.MaximumSize"/>
/// and runs cleanly on SQLite.
/// </summary>
[Collection(nameof(LexicalPageBoundSpec))]
[CollectionDefinition(nameof(LexicalPageBoundSpec), DisableParallelization = true)]
public sealed class LexicalPageBoundSpec
{
    [DataAdapter("sqlite")]
    public sealed class Note : Koan.Data.Core.Model.Entity
    {
        [Searchable] public string Title { get; set; } = "";
    }

    [Theory]
    [InlineData(int.MaxValue, LexicalQuery.MaximumSize)]
    [InlineData(int.MaxValue, 1)]
    public void A_page_whose_offset_would_overflow_is_refused_at_construction(int page, int size)
    {
        var query = () => new LexicalQuery("bounded", page, size);
        query.Should().Throw<ArgumentOutOfRangeException>()
            .Which.Message.Should().Contain(LexicalQuery.MaximumOffset.ToString()).And.Contain("narrow the search");
    }

    [Fact]
    public void A_page_past_the_maximum_offset_is_refused_and_the_deepest_allowed_page_builds()
    {
        var deepest = LexicalQuery.MaximumOffset / LexicalQuery.MaximumSize + 1;

        var past = () => new LexicalQuery("bounded", deepest + 1, LexicalQuery.MaximumSize);
        past.Should().Throw<ArgumentOutOfRangeException>().Which.Message
            .Should().Contain(LexicalQuery.MaximumOffset.ToString())
            .And.Contain($"page {deepest + 1} of {LexicalQuery.MaximumSize}")
            .And.Contain($"no later than {deepest}");

        new LexicalQuery("bounded", deepest, LexicalQuery.MaximumSize).Offset.Should().Be(LexicalQuery.MaximumOffset);
        new LexicalQuery("bounded", LexicalQuery.MaximumOffset + 1, 1).Offset.Should().Be(LexicalQuery.MaximumOffset);
    }

    [Fact]
    public async Task Bounded_search_runs_on_sqlite_and_rejects_excessive_limit()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);
        using var partition = runtime.UsePartition();
        await new Note { Title = "a bounded page" }.Save();

        var first = await Note.Search("bounded", 5);
        first.Should().ContainSingle();

        var overLimit = () => Note.Search("bounded", LexicalQuery.MaximumSize + 1);
        await overLimit.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }
}
