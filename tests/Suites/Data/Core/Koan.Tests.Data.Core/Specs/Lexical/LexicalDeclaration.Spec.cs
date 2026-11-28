using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Composition;
using Koan.Core.Diagnostics;
using Koan.Core.Observability.Health;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Lexical;

/// <summary>
/// DATA-0175: an entity that declares <c>[Searchable]</c> writes freely on every provider and searches via portable
/// filter fallback when the store does not advertise <c>query.lexical</c>, while the composition facts report the
/// <c>Searchable</c> trait and native FTS capability when kept by SQLite/PostgreSQL.
/// </summary>
[Collection(nameof(LexicalDeclarationSpec))]
[CollectionDefinition(nameof(LexicalDeclarationSpec), DisableParallelization = true)]
public sealed class LexicalDeclarationSpec
{
    public sealed class Article : Koan.Data.Core.Model.Entity
    {
        [Searchable] public string Title { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class Memo : Koan.Data.Core.Model.Entity
    {
        [Searchable] public string Title { get; set; } = "";
        [Searchable] public string Body { get; set; } = "";
    }

    [Theory]
    [InlineData("json")]
    [InlineData("inmemory")]
    public async Task A_provider_without_native_fts_writes_and_searches_via_portable_filter(string adapter)
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync();
        using var route = EntityContext.With(adapter: adapter, partition: $"searchable-{Guid.CreateVersion7():n}");

        var match = await new Article { Title = "Portable Searchable Note" }.Save();
        await new Article { Title = "Unrelated Document" }.Save();

        (await Article.Get(match.Id)).Should().NotBeNull("writes on non-FTS stores must not be blocked");

        var results = await Article.Search("searchable", 5);
        results.Should().ContainSingle().Which.Id.Should().Be(match.Id);

        var facts = runtime.Services.GetRequiredService<IKoanRuntimeFacts>();
        facts.Current.Facts.Should().Contain(fact =>
            fact.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SearchMode
            && fact.ReasonCode == "portable-filter");

        var lexicalHealth = runtime.Services.GetServices<IHealthContributor>().Single(c => c.Name == "data:lexical");
        var report = await lexicalHealth.Check();
        report.State.Should().NotBe(HealthState.Degraded);
    }

    [Fact]
    public async Task The_facts_name_the_indexed_entity_its_fields_its_language_and_its_provider()
    {
        await using var runtime = await DataCoreRuntimeFixture.CreateAsync(includeSqlite: true);

        var lockfile = KoanCompositionSnapshot.Build(
            runtime.Services, "spec", runtime.Services.GetRequiredService<IConfiguration>());

        lockfile.Capabilities.Should().ContainKey("data:lexical:memo")
            .WhoseValue.Should().Contain("provider:sqlite").And.Contain("fields:Title,Body").And.Contain("language:english");
        lockfile.Entities.Should().Contain(entity => entity.Type == nameof(Memo) && entity.Traits.Contains("Searchable"));
    }
}
