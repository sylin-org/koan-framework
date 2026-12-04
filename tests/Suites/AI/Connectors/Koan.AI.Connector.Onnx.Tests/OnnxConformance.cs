using Koan.AI.Catalog;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Security;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.AI.Connector.Onnx.Tests;

public sealed class OnnxConformance
{
    private const string NodeId = "ai:onnx";
    private const string Section = "Koan:Ai:Onnx";
    private const string ModelName = "all-MiniLM-L6-v2";
    private static readonly string ModelPath = Path.Combine(AppContext.BaseDirectory, "Models", "model_quantized.onnx");
    private static readonly string VocabPath = Path.Combine(AppContext.BaseDirectory, "Models", "vocab.txt");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Readiness_loads_the_real_model_and_catalog_keeps_its_measured_width()
    {
        await using var host = await Boot().WithSetting($"{Section}:Dimension", "5").Start(Ct);
        var node = Node(host);
        await node.Ready(Ct);

        Assert.Equal(CredentialNeed.None, node.Declaration.Profile.Credential.Need);
        var catalog = Assert.IsType<AiModelSnapshot>(AiSourceSlot.Of(node)?.Catalog.Last);
        Assert.True(catalog.Authoritative);
        var model = Assert.Single(catalog.Models);
        Assert.Equal(ModelName, model.Name);
        Assert.Equal(384, model.Limits?.Dimension);

        using var scope = host.Enter();
        var embed = await Ai.Traced(() => Ai.Embed(new AiEmbeddingsRequest { Input = ["a domestic cat"] }, Ct));
        Assert.Equal(384, Assert.Single(embed.Value.Vectors).Length);
        Assert.Equal(ModelName, embed.Value.Model);
        var receipt = Assert.Single(embed.Receipt.Steps);
        Assert.Equal("onnx", receipt.Provider);
        Assert.True(receipt.TokensIn > 0);

        var ranked = await Ai.Traced(() => Ai.Rerank("animal companions", ["a tax return", "a pet cat"], Ct));
        Assert.Equal(1, ranked.Value[0].Index);
        Assert.Equal(ModelName, Assert.Single(ranked.Receipt.Steps).Model);
    }

    [Fact]
    public async Task Explicit_models_are_checked_before_embed_evaluate_and_rerank()
    {
        await using var host = await Boot().Start(Ct);
        using var scope = host.Enter();
        const string unknown = "a-different-model";
        await Refuses(() => Ai.Embed(new AiEmbeddingsRequest { Model = unknown, Input = ["a cat"] }, Ct));
        await Refuses(() => Ai.Judge("a cat", reference: "a feline", model: unknown, ct: Ct));
        await Refuses(() => Ai.Rerank("a cat", ["a feline"], new RerankOptions { Model = unknown }, Ct));

        var known = await Ai.Embed(new AiEmbeddingsRequest
        {
            Model = $"  {ModelName.ToUpperInvariant()} ",
            Input = ["a cat"]
        }, Ct);
        Assert.Equal(ModelName, known.Model);

        static async Task Refuses(Func<Task> operation)
        {
            var failure = await Assert.ThrowsAsync<AdapterFailureException>(operation);
            Assert.Equal(AdapterFailureKind.InvalidRequest, failure.Kind);
            Assert.Equal(NodeId, failure.NodeId);
            Assert.False(failure.RetrySafe);
            Assert.Contains(unknown, failure.Message);
        }
    }

    [Theory]
    [InlineData("ModelPath", false, AdapterReason.NotInstalled)]
    [InlineData("ModelPath", true, AdapterReason.Misconfigured)]
    [InlineData("EvaluatorModelPath", true, AdapterReason.Misconfigured)]
    [InlineData("RerankModelPath", true, AdapterReason.Misconfigured)]
    public async Task Reach_reports_the_failed_asset_and_its_configuration_key(string setting, bool exists, AdapterReason reason)
    {
        var directory = Directory.CreateTempSubdirectory("koan-onnx");
        try
        {
            var path = Path.Combine(directory.FullName, "invalid.onnx");
            if (exists) await File.WriteAllTextAsync(path, "invalid ONNX content", Ct);

            await using var host = await Boot().WithSetting($"{Section}:{setting}", path).Start(Ct);
            var node = Node(host);

            Assert.NotNull(await Record.ExceptionAsync(() => node.Ready(Ct).AsTask()));
            Assert.False(node.Status.Serves);
            Assert.Equal(reason, node.Status.Reason);
            Assert.Contains($"{Section}:{setting}", node.Status.Correction);
            Assert.Null(AiSourceSlot.Of(node)?.Catalog.Last);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Probe_never_throws_and_direct_embed_failure_wraps_as_AdapterFailureException()
    {
        var directory = Directory.CreateTempSubdirectory("koan-onnx-probe");
        try
        {
            var missing = Path.Combine(directory.FullName, "missing.onnx");
            var invalid = Path.Combine(directory.FullName, "invalid.onnx");
            await File.WriteAllTextAsync(invalid, "invalid ONNX content", Ct);

            await using var host = await Boot()
                .WithSetting($"{Section}:ModelPath", invalid)
                .Start(Ct);
            var provider = host.Services.GetServices<IAiProvider>().Single(static p => p.Id == "onnx");
            var probe = (Koan.Core.Routes.IAdapterProbe)provider;
            var embed = (IEmbed)provider;

            using var cancelled = new CancellationTokenSource();
            await cancelled.CancelAsync();
            var cancelledResult = await probe.Probe(invalid, cancelled.Token);
            Assert.False(cancelledResult.Reachable);
            Assert.Equal(AdapterReason.Unreachable, cancelledResult.Reason);

            var outsideRouteResult = await probe.Probe(missing, Ct);
            Assert.False(outsideRouteResult.Reachable);
            Assert.Equal(AdapterReason.Misconfigured, outsideRouteResult.Reason);

            var failure = await Assert.ThrowsAsync<AdapterFailureException>(
                () => embed.Embed(new AiEmbeddingsRequest { Input = ["hello"] }, Ct));
            Assert.Equal(AdapterFailureKind.InvalidRequest, failure.Kind);
            Assert.Equal(NodeId, failure.NodeId);
            Assert.False(failure.RetrySafe);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static KoanIntegrationHost.Builder Boot()
        => KoanIntegrationHost.Configure()
            .WithSetting($"{Section}:ModelPath", ModelPath)
            .WithSetting($"{Section}:VocabPath", VocabPath)
            .WithSetting("Koan:Providers:Ai", "onnx")
            .ConfigureServices(static services => services.AddKoan());

    private static AdapterNode Node(IntegrationHost host)
        => host.Services.GetRequiredService<AdapterGraph>().Node(NodeId);
}
