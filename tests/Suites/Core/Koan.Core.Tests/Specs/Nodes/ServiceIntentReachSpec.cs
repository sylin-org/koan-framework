using System.Collections.Concurrent;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// An explicit connection intent (<c>zen-garden://service</c>) is resolved by the graph at reach, beside the literal
/// <c>auto</c> route: through <see cref="IServiceDiscoveryCoordinator.ResolveServiceIntent"/>, never through automatic
/// discovery, and never handed to the owner's probe. Unresolved, the node is misconfigured with the explicit-intent
/// diagnosis rather than a generic route error.
/// </summary>
public sealed class ServiceIntentReachSpec
{
    private const string Intent = "zen-garden://weaviate";
    private static readonly Uri Placed = new("http://127.0.0.1:18080/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AdapterProfile Profile => new()
    {
        Timeout = TimeSpan.FromSeconds(5),
        Http = new HttpProfile { Timeout = TimeSpan.FromSeconds(5) }
    };

    [Fact]
    public async Task An_intent_resolves_through_required_discovery_and_binds_the_placed_route()
    {
        var discovery = new Discovery(AdapterDiscoveryResult.Success("weaviate", Placed.ToString(), "zen-garden"));
        var probe = new Recorder();
        using var graph = new AdapterGraph(TimeProvider.System, discovery: discovery);
        var node = graph.Declare(new NodeDeclaration("data:spec", "data")
        {
            Route = Intent,
            DiscoveryService = "weaviate",
            Owner = probe,
            Profile = Profile
        });

        node.Http.Should().BeNull("an intent is not an address, so nothing is bound before reach");
        node.Status.Reason.Should().NotBe(AdapterReason.Misconfigured, "composing an intent is not a route error");

        await node.Recheck(Ct);

        node.Status.State.Should().Be(NodeState.Ready);
        node.Route.Should().Be(Placed.ToString());
        node.Http!.Route.Should().Be(Placed);
        discovery.Required.Should().ContainSingle().Which.Should().Be(("weaviate", Intent));
        discovery.AutomaticCalls.Should().Be(0);
        probe.Routes.Should().NotContain(Intent);
    }

    [Fact]
    public async Task An_unsatisfied_intent_is_misconfigured_and_never_falls_back_to_automatic_discovery()
    {
        var discovery = new Discovery(AdapterDiscoveryResult.Failed("weaviate", "No ready offering matched the intent."));
        var probe = new Recorder();
        using var graph = new AdapterGraph(TimeProvider.System, discovery: discovery);
        var node = graph.Declare(new NodeDeclaration("data:spec", "data")
        {
            Route = Intent,
            DiscoveryService = "weaviate",
            Owner = probe,
            Profile = Profile
        });

        await node.Recheck(Ct);

        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("explicit intent").And.Contain("No ready offering matched the intent.");
        node.Status.Message.Should().NotContain("absolute HTTP");
        node.Route.Should().Be(Intent);
        discovery.AutomaticCalls.Should().Be(0);
        discovery.Required.Should().ContainSingle();
        probe.Routes.Should().BeEmpty();
    }

    [Fact]
    public async Task An_intent_on_a_host_without_discovery_is_misconfigured()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration("data:spec", "data") { Route = Intent, Owner = new Recorder(), Profile = Profile });

        await node.Recheck(Ct);

        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
        node.Status.Message.Should().Contain("explicit intent");
    }

    [Fact]
    public async Task An_intent_whose_source_is_not_ready_yet_is_retried_and_becomes_ready_without_a_change()
    {
        var discovery = new Discovery(
            AdapterDiscoveryResult.Failed("weaviate", "The placed service is still starting."),
            AdapterDiscoveryResult.Success("weaviate", Placed.ToString(), "zen-garden"));
        var time = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(time);
        builder.Services.AddSingleton<IServiceDiscoveryCoordinator>(discovery);
        builder.Configuration[Koan.Core.Hosting.Workers.KoanWorkersOptions.EnabledKey] = "false";
        builder.Services.AddSingleton(new NodeDeclaration("data:spec", "data")
        {
            Route = Intent,
            DiscoveryService = "weaviate",
            Owner = new Recorder(),
            Profile = Profile
        });
        builder.Services.AddKoan();
        using var host = builder.Build();
        await host.StartAsync(Ct);
        try
        {
            var node = host.Services.GetRequiredService<AdapterGraph>().Node("data:spec");
            await Until(() => node.Status.State == NodeState.Unavailable);
            node.Status.Message.Should().Contain("still starting");

            time.Advance(TimeSpan.FromSeconds(2));

            await Until(() => node.Status.State == NodeState.Ready);
            node.Route.Should().Be(Placed.ToString());
            discovery.AutomaticCalls.Should().Be(0);
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition()) await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
    }

    private sealed class Recorder : IAdapterProbe
    {
        public ConcurrentQueue<string> Routes { get; } = new();

        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
        {
            Routes.Enqueue(route);
            return ValueTask.FromResult(ProbeResult.Reached("answered"));
        }
    }

    private sealed class Discovery(params AdapterDiscoveryResult[] answers) : IServiceDiscoveryCoordinator
    {
        private int _automatic;
        private int _asked;

        public int AutomaticCalls => Volatile.Read(ref _automatic);

        public ConcurrentQueue<(string Service, string Intent)> Required { get; } = new();

        public Task<AdapterDiscoveryResult> DiscoverService(string serviceName, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _automatic);
            return Task.FromResult(AdapterDiscoveryResult.Failed(serviceName, "unexpected automatic discovery"));
        }

        public Task<AdapterDiscoveryResult> ResolveServiceIntent(string serviceName, string intent, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
        {
            Required.Enqueue((serviceName, intent));
            return Task.FromResult(answers[Math.Min(Interlocked.Increment(ref _asked) - 1, answers.Length - 1)]);
        }

        public IServiceDiscoveryAdapter[] GetRegisteredAdapters() => [];
    }
}
