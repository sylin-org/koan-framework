using Koan.AI.Contracts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Pipeline;
using Microsoft.Extensions.Options;
using Xunit;
using Koan.Tests.AI.Unit.Support;

namespace Koan.Tests.AI.Unit.Specs.Routing;

public sealed class AiRoutingEngineSpec
{
    private static AiCategoryRouter CreateRouter(AiTestSources sources)
    {
        sources.ElectByPriority();
        return new(sources.Graph, sources.Election, Options.Create(new AiOptions()));
    }

    // alpha (priority 50) and beta (priority 90), both chat and embed, each at its own route.
    private static AiCategoryRouter AlphaAndBeta()
    {
        var sources = new AiTestSources();
        sources.Add(new TestAdapter("alpha", AiTestSources.Profile(50, (AiVerb.Chat, "alpha-chat"))), "http://alpha.test/");
        sources.Add(new TestAdapter("beta", AiTestSources.Profile(90, (AiVerb.Chat, "beta-chat"))), "http://beta.test/");
        return CreateRouter(sources);
    }

    [Fact]
    public void ResolveChat_without_hints_selects_highest_priority_source_at_its_route()
    {
        var router = AlphaAndBeta();

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") }
        });

        resolution.Source.Should().Be("beta");
        resolution.Adapter.Id.Should().Be("beta");
        resolution.Route.Should().Be("http://beta.test/", "the request goes to the source node's route");
        resolution.EffectiveModel.Should().Be("beta-chat");
    }

    [Fact]
    public void ResolveChat_with_explicit_source_and_model_preserves_both()
    {
        var router = AlphaAndBeta();

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha" }
        });

        resolution.Source.Should().Be("alpha");
        resolution.Route.Should().Be("http://alpha.test/");
        resolution.EffectiveModel.Should().Be("explicit-model");
    }

    [Fact]
    public void ResolveChat_with_missing_explicit_source_and_model_lists_usable_sources()
    {
        var router = AlphaAndBeta();

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "missing" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'missing' not found*Usable sources for capability 'Chat': beta, alpha");
    }

    [Fact]
    public void ResolveChat_with_incompatible_explicit_source_and_model_lists_usable_sources()
    {
        var sources = new AiTestSources();
        sources.Add(new EmbedAdapter("alpha", AiTestSources.Profile(100, (AiVerb.Embed, "alpha-embedding"))));
        sources.Add(new TestAdapter("beta", AiTestSources.Profile(90, (AiVerb.Chat, "beta-chat"))));
        var router = CreateRouter(sources);

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model",
            Route = new AiRouteHints { Source = "alpha" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'alpha' does not support capability 'Chat'. Usable sources: beta");
    }

    [Fact]
    public void ResolveChat_with_model_and_no_source_retains_priority_election()
    {
        var router = AlphaAndBeta();

        var resolution = router.ResolveChat(new AiChatRequest
        {
            Messages = [new("user", "hi")],
            Model = "explicit-model"
        });

        resolution.Source.Should().Be("beta");
        resolution.EffectiveModel.Should().Be("explicit-model");
    }

    [Fact]
    public void ResolveEmbeddings_with_model_uses_the_elected_source()
    {
        var sources = new AiTestSources();
        sources.Add(new TestAdapter("alpha", AiTestSources.Profile(50)));
        sources.Add(new TestAdapter("beta", AiTestSources.Profile(90)));
        var router = CreateRouter(sources);

        var resolution = router.ResolveEmbeddings(new AiEmbeddingsRequest
        {
            Model = "text-embedding-x",
            Input = new List<string> { "hello" }
        });

        resolution.Source.Should().Be("beta");
        resolution.Route.Should().BeNull("a node with no route leaves the request to the adapter's own client");
        resolution.EffectiveModel.Should().Be("text-embedding-x");
    }

    [Fact]
    public void ResolveChat_with_unknown_source_hint_throws_informative_error()
    {
        var sources = new AiTestSources();
        sources.Add(new TestAdapter("alpha", AiTestSources.Profile(50, (AiVerb.Chat, "alpha-chat"))));
        var router = CreateRouter(sources);

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") },
            Route = new AiRouteHints { AdapterId = "missing" }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Source 'missing' not found*");
    }

    [Fact]
    public void ResolveChat_without_a_composed_source_fails_with_the_records_reason()
    {
        var router = CreateRouter(new AiTestSources());

        var act = () => router.ResolveChat(new AiChatRequest
        {
            Messages = new List<AiMessage> { new("user", "hi") }
        });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("No AI source serves Chat*", "no adapter is composed, so no source was elected for chat");
    }

    private sealed class TestAdapter(string id, AiProfile profile) : IChatStream, IEmbed
    {
        public AiProfile Ai { get; } = profile;
        public string Id => id;
        public string Name => id;
        public string Type => id;

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { AdapterId = id });

        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Model = request.Model ?? id });

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }

    private sealed class EmbedAdapter(string id, AiProfile profile) : IEmbed
    {
        public AiProfile Ai { get; } = profile;
        public string Id => id;
        public string Name => id;
        public string Type => id;

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Model = request.Model ?? id });

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }
}
