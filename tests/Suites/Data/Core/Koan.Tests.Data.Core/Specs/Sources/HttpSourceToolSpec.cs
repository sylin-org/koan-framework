using System.Net;
using System.Net.Sockets;
using System.Text;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Sources;

/// <summary>
/// The HTTP source tool an HTTP-routed data factory calls instead of holding its own route, credential and probe
/// (ARCH-0151 §4): the auto route, an endpoint that is not a URI, the bound node's client, the credential's order and
/// the probe's answer by failure kind.
/// </summary>
public sealed class HttpSourceToolSpec
{
    private const string Provider = "probe-http";

    [Theory]
    [InlineData("auto")]
    [InlineData(" AUTO ")]
    public async Task An_auto_endpoint_declares_the_auto_route_for_discovery(string endpoint)
    {
        var source = Tool(Configuration(), defaultEndpoint: endpoint);

        var node = source.Declare(Services(), Plan());

        node.Route.Should().Be(HttpSource.Automatic);
        node.DiscoveryService.Should().Be(Provider);
        node.Profile!.Http.Should().BeSameAs(source.Declaration.Http);
        var probe = node.Owner.Should().BeAssignableTo<IAdapterProbe>().Subject;
        var answer = await probe.Probe(node.Route!, TestContext.Current.CancellationToken);
        answer.Reachable.Should().BeFalse();
        answer.Reason.Should().Be(AdapterReason.MissingDependency);

        var unresolved = () => source.Http(binding: null, "Default", TimeProvider.System);
        unresolved.Should().Throw<InvalidOperationException>().WithMessage("*has not resolved an endpoint route yet*");
    }

    [Fact]
    public void A_configured_endpoint_is_normalized_to_a_base_address()
    {
        var source = Tool(Configuration((Key("ConnectionString"), "http://example.test:6333/base?x=1#f")));

        source.Declare(Services(), Plan()).Route.Should().Be("http://example.test:6333/base/");
    }

    [Fact]
    public async Task An_endpoint_that_is_not_a_uri_declares_a_node_that_fails_validation_until_changed()
    {
        var source = Tool(Configuration((Key("ConnectionString"), "ftp://example.test")));

        var node = source.Declare(Services(), Plan());

        node.Route.Should().BeNull();
        node.Owner.Should().BeNull();
        var validation = await node.Lifecycle!.Validate!(null!, TestContext.Current.CancellationToken);
        validation.Kind.Should().Be(DataTargetValidationKind.Invalid);
        validation.Reason.Should().Be(AdapterReason.Misconfigured);
        validation.UntilChanged.Should().BeTrue();
        validation.Message.Should().Contain("must be an absolute HTTP or HTTPS URI");

        var send = () => source.Http(binding: null, "Default", TimeProvider.System);
        send.Should().Throw<InvalidOperationException>().WithMessage("*must be an absolute HTTP or HTTPS URI*");
    }

    [Fact]
    public void A_default_endpoint_that_is_not_a_uri_is_refused_at_construction()
    {
        var construct = () => Tool(Configuration(), defaultEndpoint: "not a uri");

        construct.Should().Throw<InvalidOperationException>().WithMessage("Probe endpoint 'not a uri'*");
    }

    [Fact]
    public void Provisioning_consent_is_read_from_the_source_settings()
    {
        HttpSource.Consents(new Dictionary<string, string> { ["AllowProductionProvisioning"] = "true" }).Should().BeTrue();
        HttpSource.Consents(new Dictionary<string, string> { ["AllowProductionDdl"] = "True" }).Should().BeTrue();
        HttpSource.Consents(new Dictionary<string, string> { ["AllowProductionDdl"] = "yes" }).Should().BeFalse();
        HttpSource.Consents(new Dictionary<string, string>()).Should().BeFalse();

        var source = Tool(Configuration((Key("ConnectionString"), "http://example.test")));
        source.Declare(Services(), Plan(new Dictionary<string, string> { ["AllowProductionProvisioning"] = "true" }))
            .ProvisionConsent.Should().BeTrue();
    }

    [Fact]
    public async Task A_bound_source_node_lends_its_own_client()
    {
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration("data:probe-http:default", "data")
        {
            Route = "http://example.test/",
            Profile = new AdapterProfile { Http = Profile() }
        });
        await node.Ready(TestContext.Current.CancellationToken);
        node.Http.Should().NotBeNull();

        var source = Tool(Configuration((Key("ConnectionString"), "http://other.test")));

        source.Http(new Binding(node), "Default", TimeProvider.System).Should().BeSameAs(node.Http);
    }

    [Fact]
    public async Task The_node_credential_is_sent_before_the_option_key()
    {
        using var server = new StubServer(200);
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration("data:probe-http:default", "data")
        {
            Route = server.Endpoint,
            Profile = new AdapterProfile { Credential = CredentialResolver.Optional.FromOptions("node", "node-secret") }
        });
        await node.Ready(TestContext.Current.CancellationToken);
        node.Http.Should().BeNull("the node declares no HTTP profile, so the tool builds the client");

        var source = Tool(Configuration(
            (Key("ConnectionString"), server.Endpoint),
            (Key("ApiKey"), "option-secret")));

        using (var http = source.Http(new Binding(node), "Default", TimeProvider.System))
            await Get(http);
        using (var http = source.Http(binding: null, "Default", TimeProvider.System))
            await Get(http);

        server.ApiKeys.Should().Equal("node-secret", "option-secret");
    }

    [Fact]
    public async Task A_source_names_the_setting_its_credential_is_read_from()
    {
        using var server = new StubServer(200);
        var declaration = Declaration() with { CredentialSetting = "Token" };
        var source = new HttpSource(new Owner(), Configuration(
            (Key("ConnectionString"), server.Endpoint),
            (Key("ApiKey"), "not-the-credential"),
            (Key("Token"), "token-secret")), new DataSourceRegistry(), declaration);

        using (var http = source.Http(binding: null, "Default", TimeProvider.System))
            await Get(http);

        server.ApiKeys.Should().Equal("token-secret");
        var bad = await new HttpSourceProbe(declaration, configuration: null, TimeProvider.System, apiKey: null)
            .Probe("not-a-uri", TestContext.Current.CancellationToken);
        bad.Correction.Should().Contain("Koan:Data:Probe:Endpoint and Token");
    }

    [Fact]
    public async Task A_discovered_node_route_serves_when_the_configuration_says_auto()
    {
        using var server = new StubServer(200);
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration("data:probe-http:default", "data") { Route = server.Endpoint });
        await node.Ready(TestContext.Current.CancellationToken);

        var source = Tool(Configuration(), defaultEndpoint: "auto");

        using var http = source.Http(new Binding(node), "Default", TimeProvider.System);
        http.Route.Should().Be(new Uri(server.Endpoint + "/"));
        await Get(http);
        server.ApiKeys.Should().ContainSingle();
    }

    [Fact]
    public async Task An_explicit_intent_declares_itself_as_the_route_for_the_graph_and_the_probe_refuses_it()
    {
        const string intent = "zen-garden://probe-http";
        var source = Tool(Configuration(), defaultEndpoint: intent);

        HttpSource.IsUnresolved(intent).Should().BeTrue();
        var node = source.Declare(Services(), Plan());

        node.Route.Should().Be(intent);
        node.DiscoveryService.Should().Be(Provider);
        var probe = node.Owner.Should().BeAssignableTo<IAdapterProbe>().Subject;
        var answer = await probe.Probe(node.Route!, TestContext.Current.CancellationToken);
        answer.Reachable.Should().BeFalse();
        answer.Reason.Should().Be(AdapterReason.Misconfigured);

        var unresolved = () => source.Http(binding: null, "Default", TimeProvider.System);
        unresolved.Should().Throw<InvalidOperationException>().WithMessage("*has not resolved an endpoint route yet*");
    }

    [Fact]
    public async Task A_placed_node_route_serves_when_the_configuration_holds_an_intent()
    {
        using var server = new StubServer(200);
        using var graph = new AdapterGraph(TimeProvider.System);
        var node = graph.Declare(new NodeDeclaration("data:probe-http:default", "data") { Route = server.Endpoint });
        await node.Ready(TestContext.Current.CancellationToken);

        var source = Tool(Configuration(), defaultEndpoint: "zen-garden://probe-http");

        using var http = source.Http(new Binding(node), "Default", TimeProvider.System);
        http.Route.Should().Be(new Uri(server.Endpoint + "/"));
        await Get(http);
    }

    [Theory]
    [InlineData(200, true, null)]
    [InlineData(401, false, AdapterReason.Unauthenticated)]
    [InlineData(403, false, AdapterReason.Unauthenticated)]
    [InlineData(400, false, AdapterReason.Misconfigured)]
    [InlineData(503, false, AdapterReason.Unreachable)]
    public async Task The_probe_answers_by_failure_kind(int status, bool reachable, AdapterReason? reason)
    {
        using var server = new StubServer(status);
        var probe = new HttpSourceProbe(Declaration(), configuration: null, TimeProvider.System, apiKey: "probe-secret");

        var answer = await probe.Probe(server.Endpoint, TestContext.Current.CancellationToken);

        answer.Reachable.Should().Be(reachable);
        if (reason is { } expected)
            answer.Reason.Should().Be(expected);
        else
            answer.Message.Should().Be("Probe answered /ready.");
        server.Paths.Should().ContainSingle().Which.Should().Be("/ready", "the probe never retries");
        server.ApiKeys.Should().Equal("probe-secret");
    }

    [Fact]
    public async Task The_probe_answers_unreachable_where_nothing_listens_and_misconfigured_for_a_bad_route()
    {
        var probe = new HttpSourceProbe(Declaration(), configuration: null, TimeProvider.System, apiKey: null);

        var nothing = await probe.Probe(UnusedEndpoint(), TestContext.Current.CancellationToken);
        nothing.Reachable.Should().BeFalse();
        nothing.Reason.Should().Be(AdapterReason.Unreachable);

        var bad = await probe.Probe("not-a-uri", TestContext.Current.CancellationToken);
        bad.Reason.Should().Be(AdapterReason.Misconfigured);
        bad.Correction.Should().Contain("Koan:Data:Probe:Endpoint");
    }

    private static HttpSource Tool(IConfiguration configuration, string? defaultEndpoint = "http://default.test")
        => new(new Owner(), configuration, new DataSourceRegistry(), Declaration(defaultEndpoint));

    private static HttpSourceDeclaration Declaration(string? defaultEndpoint = "http://default.test") => new(
        "Probe",
        "Koan:Data:Probe",
        defaultEndpoint,
        DefaultApiKey: null,
        Profile(),
        "/ready",
        new NameGrammar { MaxBytes = 64 });

    private static HttpProfile Profile() => new()
    {
        Timeout = TimeSpan.FromSeconds(5),
        CredentialHeader = "api-key",
        SecretHeaders = ["api-key"]
    };

    private static string Key(string setting) => $"Koan:Data:Sources:Default:{Provider}:{setting}";

    private static IConfiguration Configuration(params (string Key, string? Value)[] values)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(pair => new KeyValuePair<string, string?>(pair.Key, pair.Value)))
            .Build();

    private static ServiceProvider Services() => new ServiceCollection().BuildServiceProvider();

    private static DataSourcePlan Plan(IReadOnlyDictionary<string, string>? settings = null)
        => new("Default", Provider, StorageLifecycle.Managed, DataSourceAccess.ReadWrite, "default", "default", settings);

    private static async Task Get(AdapterHttp http)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "ready");
        using var response = await http.Send(request, RetryScope.Never, neverCapture: true,
            ct: TestContext.Current.CancellationToken);
    }

    private static string UnusedEndpoint()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return $"http://127.0.0.1:{port}";
    }

    private sealed class Owner : IAdapterFactory
    {
        public string Provider => HttpSourceToolSpec.Provider;
        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();
    }

    private sealed class Binding(AdapterNode node) : IDataStoreBinding
    {
        public string Source => "Default";
        public ContainerName BaseContainer => null!;
        public AdapterNode SourceNode => node;
        public AdapterNode BindingNode => node;
        public AdapterNode VariantNode(ContainerName container) => node;
        public object Slot(Type type, Func<object> create) => create();
        public DataSourcePlan Plan => DataSourcePlan.Default;
    }

    // Answers every request with one status and records the path and the api-key header it was sent.
    private sealed class StubServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        private readonly int _status;
        private readonly List<string> _paths = [];
        private readonly List<string?> _apiKeys = [];

        public StubServer(int status)
        {
            _status = status;
            _listener.Start();
            Endpoint = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _loop = Task.Run(Serve);
        }

        public string Endpoint { get; }

        public IReadOnlyList<string> Paths { get { lock (_paths) return [.. _paths]; } }

        public IReadOnlyList<string?> ApiKeys { get { lock (_paths) return [.. _apiKeys]; } }

        private async Task Serve()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false); }
                catch (Exception) { return; }
                _ = Task.Run(() => Answer(client));
            }
        }

        private async Task Answer(TcpClient client)
        {
            using (client)
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
                var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                if (string.IsNullOrEmpty(requestLine)) return;
                string? apiKey = null;
                while (await reader.ReadLineAsync().ConfigureAwait(false) is { Length: > 0 } line)
                {
                    var colon = line.IndexOf(':');
                    if (colon > 0 && string.Equals(line[..colon].Trim(), "api-key", StringComparison.OrdinalIgnoreCase))
                        apiKey = line[(colon + 1)..].Trim();
                }

                lock (_paths)
                {
                    _paths.Add(requestLine.Split(' ')[1]);
                    _apiKeys.Add(apiKey);
                }

                var response = Encoding.ASCII.GetBytes(
                    $"HTTP/1.1 {_status} Status\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(response).ConfigureAwait(false);
                await stream.FlushAsync().ConfigureAwait(false);
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch (AggregateException) { }
            _stop.Dispose();
        }
    }
}
