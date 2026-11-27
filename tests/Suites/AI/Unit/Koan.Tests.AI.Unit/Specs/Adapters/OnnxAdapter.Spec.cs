using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.AI;
using Koan.AI.Connector.Onnx;
using Koan.AI.Connector.Onnx.Infrastructure;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resolution;
using Koan.AI.Sources;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Adapters;

[Trait("Category", "Unit")]
public sealed class OnnxAdapterSpec
{
    [Fact]
    public void Source_priority_is_60_so_in_process_wins_over_priority_50_cloud_adapters()
    {
        Constants.Source.Priority.Should().Be(60);
    }

    [Fact]
    public void Options_expose_cross_encoder_evaluator_settings()
    {
        var options = new OnnxOptions
        {
            ModelPath = "models/embed.onnx",
            EvaluatorModelPath = "models/reranker.onnx",
            EvaluatorVocabPath = "models/reranker-vocab.txt",
        };

        options.EvaluatorModelPath.Should().Be("models/reranker.onnx");
        options.EvaluatorVocabPath.Should().Be("models/reranker-vocab.txt");
    }

    [Fact]
    public void CosineSimilarity_returns_one_for_identical_vectors_and_low_for_orthogonal()
    {
        ReadOnlySpan<float> a = [0.6f, 0.8f, 0.0f];
        ReadOnlySpan<float> b = [0.6f, 0.8f, 0.0f];
        ReadOnlySpan<float> c = [0.0f, 0.0f, 1.0f];

        OnnxEmbeddingAdapter.CosineSimilarity(a, b).Should().BeApproximately(1.0, 1e-6);
        OnnxEmbeddingAdapter.CosineSimilarity(a, c).Should().BeApproximately(0.0, 1e-6);
    }

    [Fact]
    public void CalibrateLogits_handles_single_binary_and_three_class_nli_logits()
    {
        // 1-logit sigmoid: 0 -> 0.5, +4 -> > 0.98, -4 -> < 0.02
        OnnxEmbeddingAdapter.CalibrateLogits([0f]).Should().BeApproximately(0.5, 1e-6);
        OnnxEmbeddingAdapter.CalibrateLogits([4f]).Should().BeGreaterThan(0.98);
        OnnxEmbeddingAdapter.CalibrateLogits([-4f]).Should().BeLessThan(0.02);

        // 2-logit softmax [neg, pos]
        OnnxEmbeddingAdapter.CalibrateLogits([0f, 3f]).Should().BeGreaterThan(0.95);
        OnnxEmbeddingAdapter.CalibrateLogits([3f, 0f]).Should().BeLessThan(0.05);

        // 3-logit NLI softmax [contradiction, neutral, entailment]
        OnnxEmbeddingAdapter.CalibrateLogits([-2f, 0f, 3f]).Should().BeGreaterThan(0.93);
        OnnxEmbeddingAdapter.CalibrateLogits([3f, 0f, -2f]).Should().BeLessThan(0.05);
    }

    [Fact]
    public void ProtocolAdapterResolver_elects_priority_60_inproc_evaluator_and_reranker_over_priority_50_cloud_without_competing_for_imagine()
    {
        var adapters = new InMemoryAdapterRegistry();
        var sources = new AiSourceRegistry();

        var onnxLike = new FakeOnnxAdapter();
        var cloudLike = new FakeCloudAdapter();
        adapters.Add(onnxLike);
        adapters.Add(cloudLike);

        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "onnx",
            Provider = onnxLike.Id,
            Priority = Constants.Source.Priority, // 60
            Origin = Constants.Source.Origin,
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["Embedding"] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
                [AiCapability.Evaluate] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
                [AiCapability.Rerank] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
            },
            Members = [new AiMemberDefinition { Name = "onnx::inproc", ConnectionString = "inproc://onnx", Order = 0 }],
        });

        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "cloud",
            Provider = cloudLike.Id,
            Priority = 50,
            Origin = "cloud",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["Chat"] = new() { Model = "gpt-5" },
                ["Embedding"] = new() { Model = "text-embedding-3" },
                [AiCapability.Evaluate] = new() { Model = "gpt-5" },
                [AiCapability.Rerank] = new() { Model = "rerank-1" },
                [AiCapability.Imagine] = new() { Model = "gpt-image-1" },
            },
            Members = [new AiMemberDefinition { Name = "cloud::primary", ConnectionString = "https://api.example.test", Order = 0 }],
        });

        ProtocolAdapterResolver.Resolve<IEvaluatorAdapter>(adapters, sources, AiCapability.Evaluate, null)
            .Id.Should().Be("onnx");
        ProtocolAdapterResolver.Resolve<IRerankAdapter>(adapters, sources, AiCapability.Rerank, null)
            .Id.Should().Be("onnx");
        ProtocolAdapterResolver.Resolve<IImagineAdapter>(adapters, sources, AiCapability.Imagine, null)
            .Id.Should().Be("cloud");
    }

    [Fact]
    public void ProtocolAdapterResolver_excludes_adapter_whose_declared_capabilities_omit_the_requested_capability()
    {
        var adapters = new InMemoryAdapterRegistry();
        var sources = new AiSourceRegistry();

        // Implements IRerankAdapter on the CLR type, but explicitly declares only Chat in Capabilities.
        var chatOnly = new CapabilityGatedRerankAdapter("gated", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Chat });
        var realReranker = new CapabilityGatedRerankAdapter("real", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { AiCapability.Rerank });
        adapters.Add(chatOnly);
        adapters.Add(realReranker);

        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "gated",
            Provider = "gated",
            Priority = 90,
            Members = [new AiMemberDefinition { Name = "gated::m", ConnectionString = "http://a", Order = 0 }],
        });
        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "real",
            Provider = "real",
            Priority = 50,
            Members = [new AiMemberDefinition { Name = "real::m", ConnectionString = "http://b", Order = 0 }],
        });

        ProtocolAdapterResolver.Resolve<IRerankAdapter>(adapters, sources, AiCapability.Rerank, null)
            .Id.Should().Be("real");
    }

    private sealed class FakeOnnxAdapter : IEmbedAdapter, IEvaluatorAdapter, IRerankAdapter
    {
        public string Id => "onnx";
        public string Name => "ONNX";
        public string Type => "onnx";
        public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Embed, AiCapability.Evaluate, AiCapability.Rerank
        };
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Vectors = [[1f]], Dimension = 1 });
        public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
            => Task.FromResult(new EvaluateResponse { Score = 0.9 });
        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
            => Task.FromResult(new RerankResponse { Documents = [] });
    }

    private sealed class FakeCloudAdapter : IChatAdapter, IEmbedAdapter, IEvaluatorAdapter, IRerankAdapter, IImagineAdapter
    {
        public string Id => "cloud";
        public string Name => "Cloud";
        public string Type => "cloud";
        public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Chat, AiCapability.Embed, AiCapability.Evaluate, AiCapability.Rerank, AiCapability.Imagine
        };
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
        public bool CanServe(AiChatRequest request) => true;
        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiChatResponse { Text = "ok", AdapterId = Id });
        public async IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, [EnumeratorCancellation] CancellationToken ct = default)
        { await Task.CompletedTask; yield break; }
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Vectors = [[1f]], Dimension = 1 });
        public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
            => Task.FromResult(new EvaluateResponse { Score = 0.8 });
        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
            => Task.FromResult(new RerankResponse { Documents = [] });
        public Task<ImagineResponse> Imagine(ImagineRequest request, CancellationToken ct = default)
            => Task.FromResult(new ImagineResponse { Image = [1, 2, 3] });
    }

    private sealed class CapabilityGatedRerankAdapter(string id, IReadOnlySet<string> capabilities) : IRerankAdapter
    {
        public string Id => id;
        public string Name => id;
        public string Type => id;
        public IReadOnlySet<string> Capabilities => capabilities;
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
            => Task.FromResult(new RerankResponse { Documents = [] });
    }
}
