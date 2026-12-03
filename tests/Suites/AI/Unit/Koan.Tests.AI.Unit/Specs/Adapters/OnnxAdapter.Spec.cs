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
using Koan.AI.Routing;
using Koan.Core.Nodes;
using Koan.Tests.AI.Unit.Support;
using Microsoft.Extensions.DependencyInjection;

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
    public async Task Election_gives_evaluate_and_rerank_to_the_priority_60_inproc_source_over_priority_50_cloud_without_competing_for_imagine()
    {
        await using var host = await AiTestSources.Compose([new FakeOnnxAdapter(), new FakeCloudAdapter()],
            ct: TestContext.Current.CancellationToken);
        var graph = host.GetRequiredService<AdapterGraph>();
        var election = host.GetRequiredService<AiElection>();

        ProtocolAdapterResolver.Resolve<IEvaluate>(graph, election, AiVerb.Evaluate, null).Id.Should().Be("onnx");
        ProtocolAdapterResolver.Resolve<IRerank>(graph, election, AiVerb.Rerank, null).Id.Should().Be("onnx");
        ProtocolAdapterResolver.Resolve<IImagine>(graph, election, AiVerb.Imagine, null).Id.Should().Be("cloud");
    }

    private sealed class FakeOnnxAdapter : IEmbed, IEvaluate, IRerank
    {
        public string Id => "onnx";
        public string Name => "ONNX";
        public string Type => "onnx";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Priority = Constants.Source.Priority }; // 60
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
            => Task.FromResult(new AiEmbeddingsResponse { Vectors = [[1f]], Dimension = 1 });
        public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
            => Task.FromResult(new EvaluateResponse { Score = 0.9 });
        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
            => Task.FromResult(new RerankResponse { Documents = [] });
    }

    private sealed class FakeCloudAdapter : IChatStream, IEmbed, IEvaluate, IRerank, IImagine
    {
        public string Id => "cloud";
        public string Name => "Cloud";
        public string Type => "cloud";
        public AiProfile Ai { get; } = new() { Transport = AiTransport.Local, Priority = 50 };
        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);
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
}
