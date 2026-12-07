using System.Net;
using System.Net.Sockets;
using System.Text;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Connector.Qdrant;
using Koan.Testing.Integration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class QdrantProbeAndRetrySpec
{
    [VectorAdapter("qdrant")]
    public sealed class RetryDoc : Entity { }

    [Fact]
    public async Task Host_cancellation_is_reported_as_Unreachable_probe_failure()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var accepted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var serverCts = new CancellationTokenSource();

        var acceptLoop = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync(serverCts.Token).ConfigureAwait(false);
            accepted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, serverCts.Token).ConfigureAwait(false);
        });

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Data:Qdrant:Endpoint"] = $"http://127.0.0.1:{port}"
                })
                .Build();
            var sources = new DataSourceRegistry();
            sources.DiscoverFromConfiguration(configuration);
            var options = Options.Create(new QdrantOptions
            {
                Endpoint = $"http://127.0.0.1:{port}",
                TimeoutSeconds = 30
            });
            var factory = new QdrantVectorAdapterFactory(configuration, sources, options);

            using var services = new ServiceCollection().BuildServiceProvider();
            var descriptor = ((IDataSourceNodeFactory)factory).DeclareSource(
                services,
                sources.GetPlan("Default", factory.Provider));

            using var stopping = new CancellationTokenSource();
            var probeTask = ((IAdapterProbe)descriptor.Owner!).Probe($"http://127.0.0.1:{port}", stopping.Token).AsTask();
            await accepted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            stopping.Cancel();

            var result = await probeTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            result.Reachable.Should().BeFalse();
            result.Reason.Should().Be(AdapterReason.Unreachable);
        }
        finally
        {
            await serverCts.CancelAsync();
            try { await acceptLoop; } catch { }
        }
    }

    [Fact]
    public async Task Create_collection_is_never_retried_while_reads_and_point_mutations_retry_safely_with_redacted_api_key()
    {
        const string secretKey = "qdrant-super-secret-value";
        var collectionPutCount = 0;
        var collectionGetCount = 0;
        var pointPutCount = 0;
        var queryPostCount = 0;
        var observedApiKeys = new List<string?>();

        using var stub = new QdrantStubServer(req =>
        {
            observedApiKeys.Add(req.Headers.TryGetValue("api-key", out var key) ? key : null);

            if (req.Method == "GET" && req.Path.StartsWith("/collections/", StringComparison.Ordinal))
            {
                collectionGetCount++;
                if (collectionGetCount == 1)
                    return (404, """{"status":{"error":"Collection not found"}}""");
                if (collectionGetCount == 2)
                    return (503, $"{{\"status\":{{\"error\":\"overloaded {secretKey}\"}}}}");
                return (200, """{"result":{"config":{"params":{"vectors":{"retry":{"size":2,"distance":"Cosine"}}}}}}""");
            }

            if (req.Method == "PUT" && !req.Path.Contains("/points", StringComparison.Ordinal))
            {
                collectionPutCount++;
                return (503, $"{{\"status\":{{\"error\":\"create overloaded {secretKey}\"}}}}");
            }

            if (req.Method == "POST" && req.Path.EndsWith("/points", StringComparison.Ordinal))
                return (200, """{"result":[]}""");

            if (req.Method == "PUT" && req.Path.Contains("/points", StringComparison.Ordinal))
            {
                pointPutCount++;
                if (pointPutCount == 1)
                    return (503, """{"status":{"error":"write busy"}}""");
                return (200, """{"result":{"status":"completed"}}""");
            }

            if (req.Method == "POST" && req.Path.EndsWith("/points/query", StringComparison.Ordinal))
            {
                queryPostCount++;
                if (queryPostCount == 1)
                    return (503, """{"status":{"error":"query busy"}}""");
                return (200, """{"result":{"points":[]}}""");
            }

            return (200, """{"status":"ok"}""");
        });

        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Development)
            .WithSetting("Koan:Data:Qdrant:Endpoint", stub.Endpoint)
            .WithSetting("Koan:Data:Qdrant:ApiKey", secretKey)
            .WithSetting("Koan:Providers:Vector", "qdrant")
            .ConfigureServices(services => services.AddKoan(koan =>
                koan.Data.Source("Default").Vector<RetryDoc>(v => v.Name("retry").Dimensions(2))))
            .Start(TestContext.Current.CancellationToken);

        using var scope = AppHost.PushScope(host.Services);

        // First run: GET /collections -> 404, then PUT /collections -> 503 with RetryScope.Never (never retried!).
        var createAct = () => Vector<RetryDoc>.EnsureCreated(TestContext.Current.CancellationToken);
        var createEx = (await createAct.Should().ThrowAsync<AdapterFailureException>()).Which;
        createEx.Kind.Should().Be(AdapterFailureKind.Overloaded);
        createEx.Message.Should().NotContain(secretKey);
        collectionPutCount.Should().Be(1, "collection PUT uses RetryScope.Never");

        // Second run: GET /collections hits 503 once then 200 (RetryScope.Safe retried!).
        // Subsequent Save and Search each hit 503 once and retry to 200 (RetryScope.Safe).
        await Vector<RetryDoc>.Save("p1", [1f, 0f], ct: TestContext.Current.CancellationToken);
        collectionGetCount.Should().BeGreaterThanOrEqualTo(3);
        pointPutCount.Should().Be(2);

        var hits = await Vector<RetryDoc>.Search([1f, 0f], q => q.Top(5), TestContext.Current.CancellationToken);
        hits.Items.Should().BeEmpty();
        queryPostCount.Should().Be(2);

        observedApiKeys.Should().NotBeEmpty();
        observedApiKeys.Should().OnlyContain(value => value == secretKey);
    }

    private sealed class QdrantStubServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;

        public QdrantStubServer(Func<StubRequest, (int Status, string Body)> handler)
        {
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Endpoint = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _loop = Task.Run(() => Serve(handler));
        }

        public string Endpoint { get; }

        private async Task Serve(Func<StubRequest, (int Status, string Body)> handler)
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
                catch { break; }

                _ = Task.Run(() => HandleClient(client, handler));
            }
        }

        private static async Task HandleClient(
            TcpClient client,
            Func<StubRequest, (int Status, string Body)> handler)
        {
            using (client)
            {
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

                while (true)
                {
                    var requestLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (string.IsNullOrEmpty(requestLine)) break;

                    var parts = requestLine.Split(' ');
                    var method = parts[0];
                    var path = parts[1];
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    var contentLength = 0;

                    while (true)
                    {
                        var line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (string.IsNullOrEmpty(line)) break;
                        var colon = line.IndexOf(':');
                        if (colon > 0)
                        {
                            var name = line[..colon].Trim();
                            var value = line[(colon + 1)..].Trim();
                            headers[name] = value;
                            if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                                _ = int.TryParse(value, out contentLength);
                        }
                    }

                    if (contentLength > 0)
                    {
                        var buffer = new char[contentLength];
                        var read = 0;
                        while (read < contentLength)
                        {
                            var n = await reader.ReadAsync(buffer.AsMemory(read, contentLength - read)).ConfigureAwait(false);
                            if (n == 0) break;
                            read += n;
                        }
                    }

                    var (status, body) = handler(new StubRequest(method, path, headers));
                    var bodyBytes = Encoding.UTF8.GetBytes(body);
                    var header =
                        $"HTTP/1.1 {status} Status\r\n" +
                        $"Content-Type: application/json\r\n" +
                        $"Content-Length: {bodyBytes.Length}\r\n" +
                        "Connection: keep-alive\r\n\r\n";
                    var headerBytes = Encoding.ASCII.GetBytes(header);
                    await stream.WriteAsync(headerBytes).ConfigureAwait(false);
                    await stream.WriteAsync(bodyBytes).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
        }
    }

    private sealed record StubRequest(string Method, string Path, IReadOnlyDictionary<string, string> Headers);
}
