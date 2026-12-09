using Koan.Storage.Connector.S3.Tests.Conformance;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Koan.Storage.Connector.S3.Tests.Oracle;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// The legacy presign path: only a configured <c>MossEndpoint</c> sends presigning to Moss
/// (<c>POST {MossEndpoint}/api/v1/storage/s3/presign</c>), and the URL Moss answers with is the one returned.
/// Without it presigning is local SigV4 and nothing ever reaches Moss. A loopback stub records every request.
/// </summary>
public sealed class S3MossPresignSpec : IAsyncLifetime
{
    private const string PresignPath = "/api/v1/storage/s3/presign";
    private const string DelegatedUrl = "https://moss.example.test/signed/doc.txt?token=moss";

    private readonly List<S3StorageProvider> _providers = [];
    private readonly List<Koan.Core.Nodes.AdapterGraph> _graphs = [];
    private readonly List<(string Method, string Path, string? ContentType, string Body)> _received = [];
    private readonly object _gate = new();
    private WebApplication? _moss;
    private S3WireOracle? _oracle;
    private int _mossPort;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    private string MossEndpoint => $"http://127.0.0.1:{_mossPort.ToString(CultureInfo.InvariantCulture)}";

    private IReadOnlyList<(string Method, string Path, string? ContentType, string Body)> Received
    {
        get { lock (_gate) return _received.ToArray(); }
    }

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync()
    {
        _oracle = await S3WireOracle.Start();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [] });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
        _moss = builder.Build();
        _moss.Run(async context =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync(context.RequestAborted);
            lock (_gate) _received.Add((context.Request.Method, context.Request.Path.Value ?? string.Empty, context.Request.ContentType, body));
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"url\":\"" + DelegatedUrl + "\"}", context.RequestAborted);
        });
        await _moss.StartAsync();
        _mossPort = new Uri(_moss.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First()).Port;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers) provider.Dispose();
        foreach (var graph in _graphs) graph.Dispose();
        if (_moss is not null)
        {
            await _moss.StopAsync();
            await _moss.DisposeAsync();
        }

        if (_oracle is not null) await _oracle.DisposeAsync();
    }

    private S3StorageProvider Provider(string? mossEndpoint)
    {
        var provider = S3Graph.Bind(new S3StorageOptions
        {
            Endpoint = Wire.EndpointUrl,
            AccessKey = Wire.AccessKey,
            SecretKey = Wire.SecretKey,
            Region = Wire.Region,
            BucketPrefix = "moss",
            DiscoverEmulator = false,
            MossEndpoint = mossEndpoint,
        }, _graphs);
        _providers.Add(provider);
        return provider;
    }

    [Fact]
    public async Task A_configured_MossEndpoint_delegates_read_and_write_presigning_and_returns_its_URL()
    {
        var provider = Provider(MossEndpoint);

        var read = await provider.PresignRead("docs", "doc.txt", TimeSpan.FromMinutes(5));
        var write = await provider.PresignWrite("docs", "doc.txt", TimeSpan.FromMinutes(5), "text/plain");

        read.Should().Be(new Uri(DelegatedUrl));
        write.Should().Be(new Uri(DelegatedUrl));
        var received = Received;
        received.Should().HaveCount(2);
        received.Should().OnlyContain(request => request.Method == HttpMethods.Post && request.Path == PresignPath);
        received.Should().OnlyContain(request => request.Body.Contains("moss-docs", StringComparison.Ordinal)
            && request.Body.Contains("doc.txt", StringComparison.Ordinal));
        received[0].Body.Should().Contain("GET");
        received[1].Body.Should().Contain("PUT");
        Wire.Calls.Should().BeEmpty("delegated presigning never talks to S3; the node's reach probe is its only request");
    }

    [Fact]
    public async Task The_Moss_request_body_is_JSON_with_exact_property_names_types_and_a_null_content_type()
    {
        var provider = Provider(MossEndpoint);

        await provider.PresignRead("docs", "doc.txt", TimeSpan.FromMinutes(5));
        await provider.PresignWrite("docs", "doc.txt", TimeSpan.FromMinutes(5), "text/plain");

        var received = Received;
        received.Should().HaveCount(2);
        received.Should().OnlyContain(request => request.ContentType != null
            && request.ContentType.StartsWith("application/json", StringComparison.OrdinalIgnoreCase));

        // The shape the serializer-based body had: declaration order, snake_case names, an integer expiry, and a
        // missing content type written as JSON null rather than omitted.
        AssertBody(received[0].Body, "GET", contentType: null);
        AssertBody(received[1].Body, "PUT", contentType: "text/plain");
    }

    private static void AssertBody(string body, string method, string? contentType)
    {
        using var document = System.Text.Json.JsonDocument.Parse(body);
        var root = document.RootElement;
        root.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Object);
        root.EnumerateObject().Select(static property => property.Name).Should().Equal(
            "bucket", "key", "method", "expiry_seconds", "content_type");

        root.GetProperty("bucket").GetString().Should().Be("moss-docs");
        root.GetProperty("key").GetString().Should().Be("doc.txt");
        root.GetProperty("method").GetString().Should().Be(method);
        var expiry = root.GetProperty("expiry_seconds");
        expiry.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Number);
        expiry.TryGetInt32(out var seconds).Should().BeTrue("the expiry is an integer number of seconds");
        seconds.Should().Be(300);

        var type = root.GetProperty("content_type");
        if (contentType is null)
        {
            type.ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null);
        }
        else
        {
            type.ValueKind.Should().Be(System.Text.Json.JsonValueKind.String);
            type.GetString().Should().Be(contentType);
        }
    }

    [Fact]
    public async Task Without_a_MossEndpoint_presigning_is_local_SigV4_and_nothing_reaches_Moss()
    {
        var provider = Provider(mossEndpoint: null);

        var read = await provider.PresignRead("docs", "doc.txt", TimeSpan.FromMinutes(5));
        var write = await provider.PresignWrite("docs", "doc.txt", TimeSpan.FromMinutes(5), "text/plain");

        read.Port.Should().Be(Wire.Port);
        write.Port.Should().Be(Wire.Port);
        read.Query.Should().Contain("X-Amz-Signature=");
        write.Query.Should().Contain("X-Amz-Signature=");
        Received.Should().BeEmpty();
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { return ((IPEndPoint)listener.LocalEndpoint).Port; }
        finally { listener.Stop(); }
    }
}
