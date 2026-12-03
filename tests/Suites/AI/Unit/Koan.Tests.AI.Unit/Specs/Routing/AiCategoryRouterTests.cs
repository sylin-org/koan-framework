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
using Koan.AI.Context;
using Koan.AI.Pipeline;
using Microsoft.Extensions.Options;
using Xunit;
using Koan.Tests.AI.Unit.Support;

namespace Koan.Tests.AI.Unit.Specs.Routing;

/// <summary>
/// Tests for AiCategoryRouter: category-aware routing, OCR Via delegation, and scope integration.
/// </summary>
[Trait("ADR", "AI-0021")]
[Trait("Category", "Unit")]
public sealed class AiCategoryRouterTests
{
    private static AiCategoryRouter CreateRouter(AiTestSources sources, AiOptions? options = null)
    {
        sources.ElectByPriority();
        return new(sources.Graph, sources.Election, Options.Create(options ?? new AiOptions()));
    }

    // alpha (priority 50) and beta (priority 90), both chat and embed.
    private static AiTestSources AlphaAndBeta()
    {
        var sources = new AiTestSources();
        sources.Add(new ChatEmbedAdapter("alpha",
            AiTestSources.Profile(50, (AiVerb.Chat, "alpha-chat"), (AiVerb.Embed, "alpha-embed"))));
        sources.Add(new ChatEmbedAdapter("beta",
            AiTestSources.Profile(90, (AiVerb.Chat, "beta-chat"), (AiVerb.Embed, "beta-embed"))));
        return sources;
    }

    // ========================================================================
    // OCR Via Delegation
    // ========================================================================

    [Fact]
    public void Ocr_with_no_dedicated_adapter_delegates_via_Chat()
    {
        var sources = new AiTestSources();
        sources.Add(new ChatOnlyAdapter("ollama", AiTestSources.Profile(50, (AiVerb.Chat, "llama3"))));
        var router = CreateRouter(sources);

        var resolution = router.Resolve("Ocr");

        resolution.Category.Should().Be("Chat", "OCR should delegate via Chat when no IOcr exists");
        resolution.Adapter.Should().BeAssignableTo<IChat>();
        resolution.Source.Should().Be("ollama");
    }

    [Fact]
    public void Ocr_with_dedicated_adapter_resolves_directly()
    {
        var sources = new AiTestSources();
        sources.Add(new OcrOnlyAdapter("ocr-engine", AiTestSources.Profile(50, (AiVerb.Ocr, "tesseract-5"))));
        var router = CreateRouter(sources);

        var resolution = router.Resolve("Ocr");

        resolution.Category.Should().Be("Ocr", "OCR should resolve directly when IOcr exists");
        resolution.Adapter.Should().BeAssignableTo<IOcr>();
    }

    [Fact]
    public void Ocr_via_delegation_uses_default_model_when_not_configured()
    {
        var sources = new AiTestSources();
        sources.Add(new ChatOnlyAdapter("provider", AiTestSources.Profile(50, (AiVerb.Chat, "default-chat"))));
        var router = CreateRouter(sources);

        var resolution = router.Resolve("Ocr");

        // Via delegation with default Ocr model "glm-ocr" should override Chat's default
        resolution.EffectiveModel.Should().Be("glm-ocr",
            "OCR default model should be 'glm-ocr' per category definition");
    }

    // ========================================================================
    // Category Resolution
    // ========================================================================

    [Fact]
    public void Chat_resolves_to_IChatAdapter()
    {
        var sources = new AiTestSources();
        sources.Add(new ChatOnlyAdapter("chat-provider", AiTestSources.Profile(50, (AiVerb.Chat, "gpt-4"))));
        var router = CreateRouter(sources);

        var resolution = router.Resolve("Chat");

        resolution.Category.Should().Be("Chat");
        resolution.Adapter.Should().BeAssignableTo<IChat>();
        resolution.EffectiveModel.Should().Be("gpt-4");
    }

    [Fact]
    public void Embed_resolves_to_IEmbedAdapter()
    {
        var sources = new AiTestSources();
        sources.Add(new EmbedOnlyAdapter("embed-provider", AiTestSources.Profile(50, (AiVerb.Embed, "text-embedding-3"))));
        var router = CreateRouter(sources);

        var resolution = router.Resolve("Embed");

        resolution.Category.Should().Be("Embed");
        resolution.Adapter.Should().BeAssignableTo<IEmbed>();
        resolution.EffectiveModel.Should().Be("text-embedding-3");
    }

    [Fact]
    public void Unknown_category_throws()
    {
        var router = CreateRouter(new AiTestSources());

        var act = () => router.Resolve("Unknown");

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("Unknown AI category*");
    }

    // ========================================================================
    // Per-Category Config Override
    // ========================================================================

    [Fact]
    public void A_verb_record_naming_a_source_overrides_default_resolution()
    {
        // Chat's record names alpha; Embed keeps the default (beta, highest priority).
        var sources = AlphaAndBeta();
        var router = CreateRouter(sources);
        sources.Elect(AiVerb.Chat, "alpha");

        var chatResolution = router.Resolve("Chat");
        var embedResolution = router.Resolve("Embed");

        chatResolution.Source.Should().Be("alpha", "Chat's record names alpha");
        embedResolution.Source.Should().Be("beta", "Embed uses highest priority (beta)");
    }

    // ========================================================================
    // Scope Integration
    // ========================================================================

    [Fact]
    public void Scope_overrides_source_per_category()
    {
        var router = CreateRouter(AlphaAndBeta());

        using (new AiCategoryScope(chatSource: "alpha", embedSource: "beta"))
        {
            var chatResolution = router.Resolve("Chat");
            var embedResolution = router.Resolve("Embed");

            chatResolution.Source.Should().Be("alpha");
            embedResolution.Source.Should().Be("beta");
        }
    }

    [Fact]
    public void Scope_all_applies_to_every_category()
    {
        var router = CreateRouter(AlphaAndBeta());

        using (new AiCategoryScope(all: "alpha"))
        {
            var chatResolution = router.Resolve("Chat");
            var embedResolution = router.Resolve("Embed");

            chatResolution.Source.Should().Be("alpha", "all scope should apply to Chat");
            embedResolution.Source.Should().Be("alpha", "all scope should apply to Embed");
        }
    }

    [Fact]
    public void Scope_disposes_cleanly_restoring_default_routing()
    {
        var router = CreateRouter(AlphaAndBeta());

        using (new AiCategoryScope(chatSource: "alpha"))
        {
            router.Resolve("Chat").Source.Should().Be("alpha");
        }

        // After dispose, reverts to default (beta = highest priority)
        router.Resolve("Chat").Source.Should().Be("beta");
    }

    // ========================================================================
    // Test Adapters
    // ========================================================================

    private sealed class ChatOnlyAdapter(string id, AiProfile profile) : IChatStream
    {
        public AiProfile Ai { get; } = profile;
        public string Id => id;
        public string Name => id;
        public string Type => id;
        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { AdapterId = id });
        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        { await Task.CompletedTask; yield break; }
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }

    private sealed class EmbedOnlyAdapter(string id, AiProfile profile) : IEmbed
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

    private sealed class OcrOnlyAdapter(string id, AiProfile profile) : IOcr
    {
        public AiProfile Ai { get; } = profile;
        public string Id => id;
        public string Name => id;
        public string Type => id;
        public Task<OcrResponse> Recognize(OcrRequest request, CancellationToken ct = default)
            => Task.FromResult(new OcrResponse { Text = "recognized" });
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }

    private sealed class ChatEmbedAdapter(string id, AiProfile profile) : IChatStream, IEmbed
    {
        public AiProfile Ai { get; } = profile;
        public string Id => id;
        public string Name => id;
        public string Type => id;
        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { AdapterId = id });
        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        { await Task.CompletedTask; yield break; }
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Model = request.Model ?? id });
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }
}
