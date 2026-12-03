using Koan.AI.Catalog;
using Koan.Core.Nodes;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Limits;
using Koan.AI.Testing;

namespace Koan.Tests.AI.Unit.Specs.Limits;

/// <summary>
/// Ai§4, amended by consultant ruling 2026-12-03: an adapter interface carries verbs only, limits are data its profile
/// states once, the layer answers limit questions in one place, and capability names are derived from interfaces and
/// limits, never declared.
/// </summary>
public sealed class AiCapabilityProjectionSpec
{
    [Fact]
    public void A_provider_without_a_catalog_answers_its_profile_default_limits_for_any_model()
    {
        var provider = new Talker(new AiModelLimits { Sees = true, MaxOutput = 4096, Sampling = AiSampling.Temperature });

        var source = Source(provider);
        AiLimits.Of(source).Should().BeSameAs(provider.Ai.DefaultLimits);
        AiLimits.Of(source, "some-model").Should().BeSameAs(provider.Ai.DefaultLimits);
        AiModelLimits.Text.Sampling.Should().Be(AiSampling.All, "a model takes every sampling setting unless its limits say otherwise");
    }

    [Fact]
    public void Names_come_from_the_verb_interfaces_and_the_input_limits()
    {
        AiCapabilities.Of(new Talker(new AiModelLimits { Sees = true, Hears = true, Reads = true }))
            .Should().BeEquivalentTo(AiCapability.Chat, AiCapability.Vision, AiCapability.AudioIn, AiCapability.PdfIn);

        AiCapabilities.Of(new Talker(AiModelLimits.Text)).Should().BeEquivalentTo(AiCapability.Chat);
    }

    [Fact]
    public void A_guarantee_needs_both_the_interface_and_the_limit()
    {
        AiCapabilities.Of(new Streamer(new AiModelLimits { CallsTools = true, Constrains = true }))
            .Should().Contain([AiCapability.Tools, AiCapability.JsonSchema, AiCapability.Streaming]);

        AiCapabilities.Of(new Streamer(AiModelLimits.Text))
            .Should().NotContain([AiCapability.Tools, AiCapability.JsonSchema], "the wire can, the model cannot");

        AiCapabilities.Of(new Talker(new AiModelLimits { CallsTools = true, Constrains = true }))
            .Should().NotContain([AiCapability.Tools, AiCapability.JsonSchema], "the model can, the wire cannot");
    }

    [Fact]
    public void Batch_embedding_is_a_batch_limit_above_one()
    {
        AiCapabilities.Of(new Embedder(new AiModelLimits { MaxBatch = 64 }))
            .Should().BeEquivalentTo(AiCapability.Embed, AiCapability.BatchEmbed);
        AiCapabilities.Of(new Embedder(new AiModelLimits { MaxBatch = 1 })).Should().BeEquivalentTo(AiCapability.Embed);
        AiCapabilities.Of(new Embedder(AiModelLimits.Text)).Should().BeEquivalentTo(AiCapability.Embed);
    }

    [Fact]
    public void A_model_manager_projects_pull_and_remove()
        => AiCapabilities.Of(new Embedder(AiModelLimits.Text, new Manager()))
            .Should().Contain([AiCapability.Pull, AiCapability.ModelRemove]);

    [Fact]
    public void The_in_memory_provider_projects_every_verb_it_implements()
        => AiCapabilities.Of(new InMemoryAiAdapter()).Should().BeEquivalentTo(
            AiCapability.Chat, AiCapability.Vision, AiCapability.AudioIn, AiCapability.PdfIn, AiCapability.Streaming,
            AiCapability.Tools, AiCapability.JsonSchema, AiCapability.Embed, AiCapability.BatchEmbed,
            AiCapability.Evaluate, AiCapability.Rerank, AiCapability.Imagine, AiCapability.Edit, AiCapability.Speak,
            AiCapability.Transcribe, AiCapability.Ocr);

    private static AiSourceSlot Source(IAiProvider provider)
    {
        var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration(AiSourceSlot.NodeId(provider.Id), "ai"));
        return AiSourceSlot.Attach(node, provider, new AiModelCatalog(provider), allowed: true, elected: new HashSet<AiVerb>());
    }

    private class Talker(AiModelLimits limits) : IChat
    {
        public string Id => "spec";
        public string Name => "spec";
        public string Type => "spec";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, DefaultLimits = limits };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class Streamer(AiModelLimits limits) : Talker(limits), IChatStream, IToolCalls, INativeSchema
    {
        public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class Embedder(AiModelLimits limits, IAiModelManager? manager = null) : IEmbed
    {
        public string Id => "spec";
        public string Name => "spec";
        public string Type => "spec";
        public IAiModelManager? ModelManager => manager;
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, DefaultLimits = limits };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class Manager : IAiModelManager
    {
        public Task<AiModelOperationResult> EnsureInstalled(AiModelOperationRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<AiModelOperationResult> Refresh(AiModelOperationRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<AiModelOperationResult> Flush(AiModelOperationRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<IReadOnlyList<AiModelDescriptor>> ListManagedModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
    }
}
