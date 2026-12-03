using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Koan.Core.Routes;
using Koan.Core.Security;
using Microsoft.Extensions.Configuration;

namespace Koan.Tests.Core.Unit.Specs.Nodes;

/// <summary>
/// A node whose profile declares <see cref="AdapterProfile.Http"/> hands its owner one <see cref="AdapterHttp"/>, bound
/// by the graph to the resolved route and credential: the credential goes only to the route's origin, there is no
/// client before the route is resolved, the client is built again when a run finds the route or credential changed,
/// and a child speaks through its parent's client at its own route. Real sockets on loopback, no host.
/// </summary>
public sealed class NodeHttpSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AdapterProfile Profile => new()
    {
        Timeout = TimeSpan.FromSeconds(10),
        Credential = new CredentialResolver().FromEnvironment("SPEC_NODE_KEY"),
        Http = new HttpProfile { Timeout = TimeSpan.FromSeconds(10), CredentialHeader = "Authorization", CredentialScheme = "Bearer" }
    };

    [Fact]
    public async Task The_node_hands_a_client_that_sends_the_credential_only_to_its_route_origin()
    {
        await using var route = new Origin();
        await using var elsewhere = new Origin();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: Configuration("k1"));

        var node = graph.Declare(new NodeDeclaration("ai:spec", "ai") { Route = route.Url.ToString(), Profile = Profile });

        node.Http.Should().NotBeNull();
        node.Http!.Route.Should().Be(route.Url);
        using (await node.Http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct)) { }
        using (await node.Http.Send(new HttpRequestMessage(HttpMethod.Get, elsewhere.Url), ct: Ct)) { }

        route.Authorization.Should().ContainSingle().Which.Should().Be("Bearer k1");
        elsewhere.Authorization.Should().ContainSingle().Which.Should().BeNull("another origin never receives the credential");
    }

    [Fact]
    public async Task A_run_that_finds_the_credential_changed_builds_the_client_again_and_an_unchanged_run_keeps_it()
    {
        await using var route = new Origin();
        var configuration = Configuration("k1");
        using var graph = new AdapterGraph(TimeProvider.System, configuration: configuration);
        var node = graph.Declare(new NodeDeclaration("ai:spec", "ai") { Route = route.Url.ToString(), Profile = Profile });
        var first = node.Http;

        await node.Recheck(Ct);
        node.Http.Should().BeSameAs(first, "nothing the client is bound to changed");

        configuration["SPEC_NODE_KEY"] = "k2";
        await node.Recheck(Ct);

        node.Http.Should().NotBeSameAs(first);
        using (await node.Http!.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct)) { }
        route.Authorization.Should().ContainSingle().Which.Should().Be("Bearer k2");
    }

    [Fact]
    public async Task An_auto_route_has_no_client_until_reach_resolves_it()
    {
        await using var route = new Origin();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: Configuration("k1"), discovery: new Finds(route.Url));
        var node = graph.Declare(new NodeDeclaration("ai:spec", "ai") { Route = "auto", Owner = new Reached(), Profile = Profile });

        node.Http.Should().BeNull("an unresolved route has no client and no placeholder address");

        await node.Recheck(Ct);

        node.Status.State.Should().Be(NodeState.Ready);
        node.Http.Should().NotBeNull();
        node.Http!.Route.Should().Be(route.Url);
    }

    [Fact]
    public async Task A_child_speaks_through_its_parents_client_at_its_own_route()
    {
        await using var route = new Origin();
        await using var other = new Origin();
        using var graph = new AdapterGraph(TimeProvider.System, configuration: Configuration("k1"));
        var node = graph.Declare(new NodeDeclaration("ai:spec", "ai") { Route = route.Url.ToString(), Profile = Profile });

        var child = node.Child("other", id => new NodeDeclaration(id, "ai") { Route = other.Url.ToString() });
        var shared = node.Child("same", id => new NodeDeclaration(id, "ai"));

        child.Http!.Route.Should().Be(other.Url);
        child.Http.Should().BeSameAs(child.Http, "a child's client is built once per parent client");
        shared.Http.Should().BeSameAs(node.Http, "a child with no HTTP route speaks at its parent's");
        using (await child.Http!.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct)) { }
        other.Authorization.Should().ContainSingle().Which.Should().Be("Bearer k1");
    }

    [Fact]
    public void A_route_that_is_not_an_http_address_is_a_misconfigured_node()
    {
        using var graph = new AdapterGraph(TimeProvider.System, configuration: Configuration("k1"));

        var node = graph.Declare(new NodeDeclaration("ai:spec", "ai") { Route = "tcp://store:6379", Profile = Profile });

        node.Http.Should().BeNull();
        node.Status.State.Should().Be(NodeState.Unavailable);
        node.Status.Reason.Should().Be(AdapterReason.Misconfigured);
    }

    private static IConfigurationRoot Configuration(string key)
        => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["SPEC_NODE_KEY"] = key }).Build();

    private sealed class Reached : IAdapterProbe
    {
        public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => ValueTask.FromResult(ProbeResult.Reached("answered"));
    }

    private sealed class Finds(Uri url) : IServiceDiscoveryCoordinator
    {
        public Task<AdapterDiscoveryResult> DiscoverService(string serviceName, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
            => Task.FromResult(AdapterDiscoveryResult.Success(serviceName, url.ToString(), "spec"));

        public Task<AdapterDiscoveryResult> ResolveServiceIntent(string serviceName, string intent, DiscoveryContext? context = null, CancellationToken cancellationToken = default)
            => DiscoverService(serviceName, context, cancellationToken);

        public IServiceDiscoveryAdapter[] GetRegisteredAdapters() => [];
    }

    /// <summary>A loopback HTTP/1.1 origin that answers every request 200 and records its Authorization header.</summary>
    private sealed class Origin : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serving;

        public Origin()
        {
            _listener.Start();
            Url = new Uri($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            _serving = Serve();
        }

        public Uri Url { get; }

        public ConcurrentQueue<string?> Authorization { get; } = new();

        private async Task Serve()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    var buffer = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) &&
                           await stream.ReadAsync(buffer, _stop.Token) == 1)
                    {
                        head.Append((char)buffer[0]);
                    }

                    Authorization.Enqueue(head.ToString().Split("\r\n")
                        .FirstOrDefault(line => line.StartsWith("Authorization:", StringComparison.OrdinalIgnoreCase))?
                        ["Authorization:".Length..].Trim());
                    await stream.WriteAsync(
                        "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}"u8.ToArray(),
                        _stop.Token);
                }
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            await _serving;
            _stop.Dispose();
        }
    }
}
