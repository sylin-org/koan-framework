using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.AI.Connector.Onnx;
using Koan.AI.Connector.Onnx.Initialization;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs;

public sealed class OnnxRerankSpec
{
    private static string? FindModelPath([CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile) ?? AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Koan.sln"))) dir = dir.Parent;
        if (dir is null) return null;
        var model = Path.Combine(dir.FullName, "assets", "models", "all-MiniLM-L6-v2", "model_quantized.onnx");
        return File.Exists(model) ? model : null;
    }

    private static OnnxEmbeddingAdapter CreateAdapter(string modelPath, string? rerankModelPath = null)
    {
        var services = new ServiceCollection();
        services.Configure<OnnxOptions>(o =>
        {
            o.ModelPath = modelPath;
            o.RerankModelPath = rerankModelPath;
        });
        using var sp = services.BuildServiceProvider();
        return OnnxAdapterContributor.CreateAdapter(sp);
    }

    [Fact]
    public async Task Rerank_BiEncoder_Ranks_Relevant_Document_First()
    {
        var modelPath = FindModelPath();
        Assert.SkipWhen(modelPath is null, "ONNX model asset not present (assets/models/all-MiniLM-L6-v2).");

        using var adapter = CreateAdapter(modelPath!);
        adapter.Capabilities.Should().Contain(AiCapability.Rerank);
        adapter.HasDedicatedRerankSession.Should().BeFalse();

        var ct = TestContext.Current.CancellationToken;
        var response = await adapter.Rerank(new RerankRequest
        {
            Query = "domestic feline pets",
            Documents =
            [
                "Quarterly tax depreciation schedules",
                "Cats and kittens as indoor pets",
                "Sourdough bread fermentation guide",
            ],
        }, ct);

        response.Model.Should().Be("all-MiniLM-L6-v2");
        response.Documents.Should().HaveCount(3);
        response.Documents[0].Index.Should().Be(1);
        response.Documents[0].Document.Should().Be("Cats and kittens as indoor pets");
        response.Documents[0].Score.Should().BeGreaterThan(response.Documents[1].Score);
        response.Documents[1].Score.Should().BeGreaterThanOrEqualTo(response.Documents[2].Score);
    }

    [Fact]
    public async Task Rerank_Respects_TopN_And_Empty_Documents()
    {
        var modelPath = FindModelPath();
        Assert.SkipWhen(modelPath is null, "ONNX model asset not present (assets/models/all-MiniLM-L6-v2).");

        using var adapter = CreateAdapter(modelPath!);
        var ct = TestContext.Current.CancellationToken;

        var topTwo = await adapter.Rerank(new RerankRequest
        {
            Query = "indoor house cats",
            Documents =
            [
                "Kubernetes ingress TLS termination",
                "Kittens playing in a sunlit room",
                "Felines and domestic cat care",
            ],
            TopN = 2,
        }, ct);

        topTwo.Documents.Should().HaveCount(2);
        topTwo.Documents.Select(d => d.Index).Should().OnlyContain(i => i == 1 || i == 2);
        topTwo.Documents[0].Score.Should().BeGreaterThanOrEqualTo(topTwo.Documents[1].Score);

        var empty = await adapter.Rerank(new RerankRequest
        {
            Query = "anything",
            Documents = [],
        }, ct);

        empty.Documents.Should().BeEmpty();
    }

    [Fact]
    public void Rerank_Calibrates_CrossEncoder_Logits_And_Rejects_Missing_RerankModelPath()
    {
        var options = new OnnxOptions();
        options.RerankMaxTokens.Should().Be(512);

        OnnxEmbeddingAdapter.CalibrateLogits([2.0f]).Should().BeApproximately(1.0 / (1.0 + Math.Exp(-2.0)), 1e-6);
        OnnxEmbeddingAdapter.CalibrateLogits([-1.0f, 3.0f]).Should().BeGreaterThan(0.95);
        OnnxEmbeddingAdapter.CalibrateLogits([-2.0f, 0.0f, 4.0f]).Should().BeGreaterThan(0.95);

        var modelPath = FindModelPath();
        Assert.SkipWhen(modelPath is null, "ONNX model asset not present (assets/models/all-MiniLM-L6-v2).");

        var act = () => CreateAdapter(modelPath!, rerankModelPath: "missing-cross-encoder.onnx");
        act.Should().Throw<FileNotFoundException>()
            .WithMessage("*Koan:Ai:Onnx:RerankModelPath*");
    }
}
