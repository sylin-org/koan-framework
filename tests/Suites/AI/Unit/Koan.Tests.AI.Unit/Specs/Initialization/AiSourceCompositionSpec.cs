using Koan.Testing.Integration;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts;
using Koan.AI;
using Koan.AI.Connector.Ollama;
using Koan.AI.Connector.Ollama.Options;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Initialization;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.Tests.AI.Unit.Specs.Initialization;

/// <summary>
/// Ai§7 compose: a source's route comes from its profile; an explicit Zen Garden intent is resolved through core
/// discovery or fails startup without a fallback; the source definition is derived from the profile once, and a source
/// already registered is reused.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AiSourceCompositionSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_explicit_endpoint_becomes_one_source_with_one_member()
    {
        using var services = Build(new() { ["Koan:Ai:Ollama:Endpoints:0"] = "http://localhost:6001", ["Koan:Ai:Ollama:DefaultModel"] = "phi3" });

        await services.GetRequiredService<AiSourceComposition>().Compose(Ct);

        var source = services.GetRequiredService<IAiSourceRegistry>().GetSource("ollama")!;
        source.Origin.Should().Be("composition");
        source.IsAutoDiscovered.Should().BeFalse();
        var member = source.Members.Should().ContainSingle().Subject;
        member.Name.Should().Be("ollama::member-1");
        member.ConnectionString.Should().Be("http://localhost:6001");
        source.Capabilities.Should().ContainKey("Chat").WhoseValue.Model.Should().Be("phi3");
        services.GetRequiredService<AdapterGraph>().TryGetNode("ai:ollama", out _).Should().BeTrue();
    }

    [Fact]
    public async Task An_explicit_zen_garden_intent_is_resolved_by_core_discovery_unchanged()
    {
        const string intent = "zen-garden://ollama?cap=llama3.2,nomic-embed-text";
        var discovery = StubDiscoveryCoordinator.Resolving("http://zen-ollama:11434");
        using var services = Build(new() { ["ConnectionStrings:Ollama"] = intent, ["Koan:Ai:Ollama:DefaultModel"] = "llama3.2" }, discovery);

        await services.GetRequiredService<AiSourceComposition>().Compose(Ct);

        discovery.ResolveRequests.Should().ContainSingle().Which.Should().Be(intent);
        services.GetRequiredService<IAiSourceRegistry>().GetSource("ollama")!.Members
            .Should().ContainSingle().Which.ConnectionString.Should().Be("http://zen-ollama:11434");
    }

    [Fact]
    public async Task An_unresolved_zen_garden_intent_fails_startup_without_a_fallback()
    {
        using var services = Build(new() { ["ConnectionStrings:Ollama"] = "zen-garden://ollama" }, StubDiscoveryCoordinator.Failing());

        var compose = () => services.GetRequiredService<AiSourceComposition>().Compose(Ct);

        await compose.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*explicit Zen Garden intent could not be satisfied*Koan.ZenGarden*automatic discovery*native HTTP endpoint*");
        services.GetRequiredService<IAiSourceRegistry>().GetSource("ollama").Should().BeNull();
    }

    [Fact]
    public async Task A_source_already_registered_is_reused()
    {
        using var services = Build(new() { ["Koan:Ai:Ollama:Endpoints:0"] = "http://localhost:6005" });
        var existing = new AiSourceDefinition
        {
            Name = "ollama",
            Provider = "ollama",
            Members = [new AiMemberDefinition { Name = "ollama::pinned", ConnectionString = "http://pinned:11434" }],
            Capabilities = new Dictionary<string, AiCapabilityConfig>()
        };
        services.GetRequiredService<IAiSourceRegistry>().RegisterSource(existing);

        await services.GetRequiredService<AiSourceComposition>().Compose(Ct);

        services.GetRequiredService<IAiSourceRegistry>().GetSource("ollama")!.Members
            .Should().ContainSingle().Which.ConnectionString.Should().Be("http://pinned:11434");
    }

    [Fact]
    public async Task A_listed_catalog_without_the_default_model_leaves_the_node_degraded_but_serving()
    {
        // The graph runs nodes once the host starts.
        await using var host = await KoanTestHost.Start(services => services.AddAiProvider(_ => new Catalogued()), ct: Ct);
        var node = host.GetRequiredService<AdapterGraph>().Node("ai:catalogued");
        await node.Ready(Ct);

        node.Status.State.Should().Be(NodeState.Degraded);
        node.Status.Serves.Should().BeTrue();
    }

    private static ServiceProvider Build(
        Dictionary<string, string?> settings, IServiceDiscoveryCoordinator? discovery = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var ollama = configuration.GetSection("Koan:Ai:Ollama").Get<OllamaOptions>() ?? new OllamaOptions();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging();
        services.AddSingleton(new AdapterGraph(TimeProvider.System));
        services.AddAi();
        services.AddSingleton<IOptions<AiOptions>>(Options.Create(new AiOptions { AutoDiscoveryEnabled = false }));
        services.AddAiProvider(sp => new OllamaAdapter(
            new HttpClient(), NullLogger<OllamaAdapter>.Instance, sp.GetRequiredService<AdapterGraph>(), ollama, configuration));
        services.AddSingleton<AiSourceComposition>();
        if (discovery is not null) services.AddSingleton(discovery);
        return services.BuildServiceProvider();
    }

    private sealed class Catalogued : IChat, IAiModelCatalog
    {
        public string Id => "catalogued";
        public string Name => "Catalogued";
        public string Type => "stub";
        public AiProfile Ai { get; } = new()
        {
            Transport = AiTransport.Local,
            DefaultModels = new Dictionary<AiVerb, string> { [AiVerb.Chat] = "missing-model" }
        };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([new AiModelDescriptor { Name = "present-model", AdapterId = Id }]);

        public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
            => throw new NotSupportedException();
    }

    private sealed class StubDiscoveryCoordinator(AdapterDiscoveryResult resolution) : IServiceDiscoveryCoordinator
    {
        public List<string> ResolveRequests { get; } = [];

        public static StubDiscoveryCoordinator Resolving(string endpoint)
            => new(AdapterDiscoveryResult.Success("ollama", endpoint, "zen-garden"));

        public static StubDiscoveryCoordinator Failing() => new(AdapterDiscoveryResult.Failed("ollama", "not available"));

        public Task<AdapterDiscoveryResult> DiscoverService(
            string serviceName, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
            => Task.FromResult(AdapterDiscoveryResult.Failed(serviceName, "not discovered"));

        public Task<AdapterDiscoveryResult> ResolveServiceIntent(
            string serviceName, string intent, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
        {
            ResolveRequests.Add(intent);
            return Task.FromResult(resolution);
        }

        public IServiceDiscoveryAdapter[] GetRegisteredAdapters() => [];
    }
}
