using Koan.AI.Initialization;
using Koan.Core.Nodes;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using FastBertTokenizer;
using Koan.AI;
using Koan.AI.Connector.Onnx;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resolution;
using Koan.AI.Sources;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ML.OnnxRuntime;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Connectors;

[Trait("Category", "Unit")]
public sealed class FrontierAndMediaConnectorsSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public void Dispose() => AppHost.Current = _initialHost;

    [Fact]
    public async Task Real_Onnx_allMiniLM_serves_Ai_Judge_and_Ai_Rerank_end_to_end()
    {
        var modelPath = FindRealOnnxModelPath();
        Assert.SkipWhen(modelPath is null, "ONNX model asset not present (assets/models/all-MiniLM-L6-v2).");

        var vocabPath = Path.Combine(Path.GetDirectoryName(modelPath!)!, "vocab.txt");
        Assert.SkipWhen(!File.Exists(vocabPath), "ONNX vocab.txt asset not present.");

        var tokenizer = new BertTokenizer();
        using (var reader = File.OpenText(vocabPath))
        {
            await tokenizer.LoadVocabularyAsync(reader, convertInputToLowercase: true);
        }

        using var session = new InferenceSession(modelPath!);
        var options = new OnnxOptions { ModelPath = modelPath, VocabPath = vocabPath };
        using var onnx = new OnnxEmbeddingAdapter(options, session, tokenizer);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(new AdapterGraph(TimeProvider.System));
        services.AddAi();
        services.AddAiProvider(_ => onnx);
        services.AddSingleton<AiSourceComposition>();
        await using var sp = services.BuildServiceProvider();
        await sp.GetRequiredService<AiSourceComposition>().Compose(TestContext.Current.CancellationToken);

        AppHost.Current = sp;

        var matched = await Koan.AI.Ai.Judge(
            candidate: "I adore felines and kittens.",
            reference: "I love cats and pets.");
        var mismatched = await Koan.AI.Ai.Judge(
            candidate: "Quarterly tax depreciation schedules are due Friday.",
            reference: "I love cats and pets.");

        matched.Confidence.Should().BeGreaterThan(mismatched.Confidence);

        var reranked = await Koan.AI.Ai.Rerank(
            query: "domestic feline pets",
            documents:
            [
                "Sourdough bread fermentation schedule",
                "Cats and kittens as indoor pets",
                "Kubernetes ingress TLS termination"
            ],
            new RerankOptions { TopN = 2 });

        reranked.Should().HaveCount(2);
        reranked[0].Index.Should().Be(1);
        reranked[0].Score.Should().BeGreaterThan(reranked[1].Score);
    }

    private static string? FindRealOnnxModelPath([CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile) ?? AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Koan.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null) return null;
        var model = Path.Combine(dir.FullName, "assets", "models", "all-MiniLM-L6-v2", "model_quantized.onnx");
        return File.Exists(model) ? model : null;
    }
}
