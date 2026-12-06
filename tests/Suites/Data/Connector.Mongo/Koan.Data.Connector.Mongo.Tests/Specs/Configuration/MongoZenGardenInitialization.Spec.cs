using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.Mongo.Initialization;
using Koan.Mongo;
using Koan.Mongo.Options;
using Koan.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using MongoModule = Koan.Mongo.Initialization.MongoModule;

namespace Koan.Data.Connector.Mongo.Tests.Specs.Configuration;

public sealed class MongoZenGardenInitializationSpec
{
    [Fact]
    public async Task Probe_against_closed_port_honours_node_probe_contract()
    {
        var probe = new MongoAdapter();
        var closedRoute = $"mongodb://127.0.0.1:{AdapterConformance.ClosedPort()}";

        await AdapterConformance.ProbeHolds(probe, closedRoute);
    }

    [Fact]
    public void Options_are_pure_and_leave_auto_unresolved_before_reach()
    {
        var discovery = new CapturingDiscoveryCoordinator(
            automatic: AdapterDiscoveryResult.Success(
                "mongo",
                "mongodb://mongo-zen:27019/appdb",
                "zengarden-offering"));
        using var provider = BuildProvider(
            new Dictionary<string, string?>
            {
                ["Koan:Data:Mongo:Database"] = "appdb"
            },
            discovery);

        var backendOptions = provider.GetRequiredService<IOptions<MongoBackendOptions>>().Value;
        var dataOptions = provider.GetRequiredService<IOptions<MongoOptions>>().Value;

        backendOptions.ConnectionString.Should().Be("auto");
        dataOptions.ConnectionString.Should().Be("auto");
        discovery.AutomaticCalls.Should().Be(0);
        discovery.RequiredCalls.Should().Be(0);
    }

    [Fact]
    public async Task Node_reach_resolves_auto_once_and_shares_one_client_per_route()
    {
        var discovery = new CapturingDiscoveryCoordinator(
            automatic: AdapterDiscoveryResult.Success(
                "mongo",
                "mongodb://127.0.0.1:27019/appdb",
                "zengarden-offering"));
        using var provider = BuildProvider(
            new Dictionary<string, string?>
            {
                ["Koan:Data:Mongo:Database"] = "appdb"
            },
            discovery);

        var declaration = provider.GetRequiredService<NodeDeclaration>();
        declaration.Id.Should().Be(MongoAdapter.NodeId);
        declaration.Route.Should().Be("auto");

        var clients = provider.GetRequiredService<IMongoClientProvider>();
        var a = await clients.Rent("mongodb://127.0.0.1:27019/appdb", TestContext.Current.CancellationToken);
        var b = await clients.Rent("mongodb://127.0.0.1:27019/appdb", TestContext.Current.CancellationToken);

        a.Value.Should().BeSameAs(b.Value);
        await a.DisposeAsync();
        await b.DisposeAsync();
    }

    [Fact]
    public async Task Cancelled_rent_does_not_poison_route_for_next_caller()
    {
        using var provider = BuildProvider(new Dictionary<string, string?>(), new CapturingDiscoveryCoordinator());
        var clients = provider.GetRequiredService<IMongoClientProvider>();
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await FluentActions.Invoking(() => clients.Rent("mongodb://127.0.0.1:27019/appdb", cancelled.Token).AsTask())
            .Should().ThrowAsync<OperationCanceledException>();

        await using var next = await clients.Rent("mongodb://127.0.0.1:27019/appdb", TestContext.Current.CancellationToken);
        next.Value.Settings.Servers.Should().ContainSingle(static s => s.Host == "127.0.0.1" && s.Port == 27019);
    }

    [Fact]
    public async Task Auto_route_without_backing_instance_fails_probe_cleanly()
    {
        var probe = new MongoAdapter();
        var result = await probe.Probe("auto", TestContext.Current.CancellationToken);

        result.Reachable.Should().BeFalse();
        result.Reason.Should().Be(AdapterReason.MissingDependency);
    }

    private static ServiceProvider BuildProvider(
        IDictionary<string, string?> settings,
        IServiceDiscoveryCoordinator discoveryCoordinator)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(discoveryCoordinator);
        new MongoModule().Register(services);
        new Initialization.MongoModule().Register(services);
        return services.BuildServiceProvider();
    }

    private sealed class CapturingDiscoveryCoordinator(
        AdapterDiscoveryResult? automatic = null,
        AdapterDiscoveryResult? required = null) : IServiceDiscoveryCoordinator
    {
        private int _automaticCalls;
        private int _requiredCalls;

        public int AutomaticCalls => Volatile.Read(ref _automaticCalls);
        public int RequiredCalls => Volatile.Read(ref _requiredCalls);

        public Task<AdapterDiscoveryResult> DiscoverService(
            string serviceName,
            DiscoveryContext? context = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _automaticCalls);
            return Task.FromResult(automatic ?? AdapterDiscoveryResult.Failed(serviceName, "no discovery"));
        }

        public Task<AdapterDiscoveryResult> ResolveServiceIntent(
            string serviceName,
            string intent,
            DiscoveryContext? context = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _requiredCalls);
            return Task.FromResult(required ?? AdapterDiscoveryResult.Failed(serviceName, "no intent"));
        }

        public IServiceDiscoveryAdapter[] GetRegisteredAdapters() => [];
    }
}
