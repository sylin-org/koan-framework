using Koan.AI.Catalog;
using Koan.Core.Nodes;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Koan.Core.Failures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Koan.AI.ProviderActivation.Tests;

public sealed class ProviderActivationSpec
{
    [Fact]
    public async Task AddKoan_compiles_provider_references_preserves_explicit_intent_and_disposes_once()
    {
        DisposableAdapter.Reset();
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
            ["Koan:BackgroundServices:Enabled"] = "false",
            ["Koan:Ai:Ollama:Endpoints:0"] = "http://ollama.example:11434",
            ["Koan:Ai:Ollama:DefaultModel"] = "llama3.2",
            ["Koan:Ai:LMStudio:Endpoints:0"] = "http://lmstudio.example:1234",
            ["Koan:Ai:LMStudio:DefaultModel"] = "qwen3-4b"
        });
        builder.Services.AddKoan();

        using (var host = builder.Build())
        {
            await host.StartAsync();

            var graph = host.Services.GetRequiredService<AdapterGraph>();
            AiSourceSlot.Of(graph, "ollama")!.Serving().Route.Should().Be("http://ollama.example:11434");
            AiSourceSlot.Of(graph, "lmstudio")!.Serving().Route.Should().Be("http://lmstudio.example:1234");
            AiSourceSlot.Of(graph, "test-disposable").Should().NotBeNull();

            await host.StopAsync();
        }

        DisposableAdapter.DisposeCount.Should().Be(1);
    }

    [Fact]
    public async Task Conflicting_explicit_provider_placement_starts_the_host_with_that_node_misconfigured()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Koan:Ai:AutoDiscoveryEnabled"] = "false",
            ["Koan:BackgroundServices:Enabled"] = "false",
            ["ConnectionStrings:LMStudio"] = "http://lmstudio-a.example:1234",
            ["Koan:Ai:LMStudio:Endpoints:0"] = "http://lmstudio-b.example:1234"
        });
        builder.Services.AddKoan();
        using var host = builder.Build();

        await host.StartAsync();

        var node = AiSourceSlot.Of(host.Services.GetRequiredService<AdapterGraph>(), "lmstudio")!.Node;
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("LM Studio placement is configured twice");
        node.Status.Correction.Should().Contain("ConnectionStrings:LMStudio").And.Contain("Koan:Ai:LMStudio:Endpoints");

        await host.StopAsync();
    }
}

internal sealed class DisposableProviderModule : KoanModule
{
    public override void Register(IServiceCollection services)
        => services.AddAiProvider(static _ => new DisposableAdapter());
}

internal sealed class DisposableAdapter : IAiProvider, IDisposable
{
    private static int _disposeCount;
    private int _disposed;

    public static int DisposeCount => Volatile.Read(ref _disposeCount);
    public static void Reset() => Volatile.Write(ref _disposeCount, 0);

    public string Id => "test-disposable";
    public string Name => "Disposable test provider";
    public string Type => Id;
    public AiProfile Ai { get; } = new() { Transport = AiTransport.Local };
    public IAiModelManager? ModelManager => null;

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0) Interlocked.Increment(ref _disposeCount);
    }
}
