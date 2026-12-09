using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Tests.Data.AI.Specs;

[Embedding(Template = "{Title}", Dimensions = 5)]
public sealed class Note : Entity
{
    public string Title { get; set; } = "";
}

/// <summary>Rollout item 3: the type-scoped AI gateway — Note.Ai.Search/Embed — and the instance
/// twin note.Similar(), bound to the kind's declared embedding configuration, proven over the
/// in-memory stack.</summary>
public sealed class EntityAiGatewaySpec
{

    private static async Task<IHost> StartHost()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
            ["Koan:Data:VectorDefaults:DefaultProvider"] = "inmemory",
            ["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false",
            // A host built directly runs no background workers unless a spec asks for them.
            ["Koan:BackgroundServices:Enabled"] = "false",
        };

        var host = Host.CreateDefaultBuilder()
            .UseEnvironment("Test")
            .ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(settings))
            .ConfigureServices(services => services.AddKoan(koan => koan.Data.Embedding<Note>()))
            .Build();
        await host.StartAsync();
        return host;
    }

    private sealed class FixedWidthPipeline(int width, float[]? vector = null) : IAiPipeline
    {
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default) =>
            Task.FromResult(new AiEmbeddingsResponse { Vectors = [vector ?? Unit(width)], Model = "measured-embed" });

        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task search_finds_saved_entities_by_query()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5));

        var note = await new Note { Title = "sunset over the harbor" }.Save();
        await Vector<Note>.Save(note.Id, Unit(5));

        var hits = await Note.Ai.Search("sunset", s => s.Top(5));

        hits.Should().ContainSingle(e => e.Id == note.Id);
    }

    [Fact]
    public async Task search_without_configuration_uses_defaults()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5));

        var note = await new Note { Title = "sunset over the harbor" }.Save();
        await Vector<Note>.Save(note.Id, Unit(5));

        var hits = await Note.Ai.Search("sunset");

        hits.Should().ContainSingle(e => e.Id == note.Id);
    }

    [Fact]
    public async Task search_scored_returns_similarity_with_entities()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5));

        var note = await new Note { Title = "dawn over the hills" }.Save();
        await Vector<Note>.Save(note.Id, Unit(5));

        var scored = await Note.Ai.SearchScored("dawn", s => s.Top(5));

        scored.Should().ContainSingle(m => m.Entity.Id == note.Id);
        scored[0].Similarity.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task threshold_filters_scored_matches()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5, [1f, 0, 0, 0, 0]));

        var aligned = await new Note { Title = "aligned" }.Save();
        await Vector<Note>.Save(aligned.Id, [1f, 0, 0, 0, 0]);
        var orthogonal = await new Note { Title = "orthogonal" }.Save();
        await Vector<Note>.Save(orthogonal.Id, [0f, 1, 0, 0, 0]);

        var scored = await Note.Ai.SearchScored("aligned", s => s.Top(5).Threshold(0.75));

        scored.Should().ContainSingle(m => m.Entity.Id == aligned.Id);
        scored.Should().NotContain(m => m.Entity.Id == orthogonal.Id);

        var unfiltered = await Note.Ai.SearchScored("aligned", s => s.Top(5));
        unfiltered.Should().HaveCount(2);
    }

    [Fact]
    public async Task embed_routes_through_the_declared_configuration()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5));

        var vector = await Note.Ai.Embed(new Note { Title = "embed me" });

        vector.Should().HaveCount(5);
    }

    [Fact]
    public async Task similar_excludes_the_source_entity()
    {
        using var host = await StartHost();
        using var pipeline = Ai.With(new FixedWidthPipeline(5));

        var note = await new Note { Title = "the source" }.Save();
        await Vector<Note>.Save(note.Id, Unit(5));

        var similar = await note.Similar(limit: 5);

        similar.Should().NotContain(n => n.Id == note.Id, "find-similar excludes the source by default");
    }

    // A cosine space refuses an all-zero vector; a unit vector is the smallest valid one.
    private static float[] Unit(int width)
    {
        var vector = new float[width];
        vector[0] = 1f;
        return vector;
    }
}
