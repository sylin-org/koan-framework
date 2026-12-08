using System.Net;
using Koan.Storage.Connector.S3.Tests.Conformance;
using Koan.Storage.Connector.S3.Tests.Oracle;

namespace Koan.Storage.Connector.S3.Tests;

/// <summary>
/// <c>CaCertificatePath</c> proven hermetically: the oracle serves HTTPS with a certificate issued by a private root
/// generated for this run and written to a temporary <c>ca.pem</c> — the AWS Emulator's own arrangement. Trusting
/// that file opens the connection; trusting nothing, or a different root, refuses it before any request is sent.
/// </summary>
public sealed class S3PrivateCaTrustSpec : IAsyncLifetime
{
    private readonly List<S3StorageProvider> _providers = [];
    private readonly List<Koan.Core.Nodes.AdapterGraph> _graphs = [];
    private readonly string _foreignDirectory = Path.Combine(Path.GetTempPath(), "koan-s3-foreign-ca-" + Guid.NewGuid().ToString("N"));
    private S3WireOracle? _oracle;

    private S3WireOracle Wire => _oracle ?? throw new InvalidOperationException("The oracle has not started.");

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _oracle = await S3WireOracle.Start(new S3WireOracleOptions { Https = true });

    public async ValueTask DisposeAsync()
    {
        foreach (var provider in _providers) provider.Dispose();
        foreach (var graph in _graphs) graph.Dispose();
        if (_oracle is not null) await _oracle.DisposeAsync();
        try { if (Directory.Exists(_foreignDirectory)) Directory.Delete(_foreignDirectory, recursive: true); }
        catch (IOException) { /* best-effort temp cleanup */ }
    }

    private S3StorageProvider Provider(string? caCertificatePath)
    {
        var provider = S3Graph.Bind(new S3StorageOptions
        {
            Endpoint = Wire.EndpointUrl,
            UseSsl = true,
            AccessKey = Wire.AccessKey,
            SecretKey = Wire.SecretKey,
            Region = Wire.Region,
            BucketPrefix = "tls",
            DiscoverEmulator = false,
            CaCertificatePath = caCertificatePath,
        }, _graphs);
        _providers.Add(provider);
        return provider;
    }

    [Fact]
    public async Task Trusting_the_private_root_round_trips_over_TLS_with_unsigned_payloads_still_signature_checked()
    {
        Wire.Endpoint.Scheme.Should().Be(Uri.UriSchemeHttps);
        var provider = Provider(Wire.CaCertificatePath);
        var payload = new byte[] { 1, 2, 3, 4, 5 };

        await provider.Write("secure", "a.bin", new MemoryStream(payload), "application/octet-stream");

        (await S3ProviderTestIo.ReadAll(await provider.OpenRead("secure", "a.bin"))).Should().Equal(payload);
        var put = Wire.JournalOf(S3Operation.PutObject).Single();
        put.Verified.Should().BeTrue();
        // Over HTTPS the SDK declares UNSIGNED-PAYLOAD (TLS carries integrity); the request signature is still checked.
        put.ContentSha256.Should().Be(S3SigV4.UnsignedPayload);
        Wire.Calls.Should().OnlyContain(entry => entry.Verified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Against_an_HTTPS_endpoint_a_scheme_wins_over_UseSsl_and_a_bare_host_port_honours_UseSsl(bool urlForm)
    {
        // The other direction of S3ProviderWireSpec's plain-HTTP theory: https:// with UseSsl=false must still speak
        // TLS, and bare host:port with UseSsl=true must negotiate TLS. The oracle only answers TLS, so success proves it.
        var options = new S3StorageOptions
        {
            Endpoint = urlForm ? Wire.EndpointUrl : $"127.0.0.1:{Wire.Port}",
            UseSsl = !urlForm,
            AccessKey = Wire.AccessKey,
            SecretKey = Wire.SecretKey,
            Region = Wire.Region,
            BucketPrefix = "tls",
            DiscoverEmulator = false,
            CaCertificatePath = Wire.CaCertificatePath,
        };
        var scheme = S3Graph.Bind(options, _graphs);
        _providers.Add(scheme);

        await scheme.Write("scheme", "x.txt", new MemoryStream([1]), "text/plain");

        (await scheme.Head("scheme", "x.txt")).Should().NotBeNull();
        var put = Wire.JournalOf(S3Operation.PutObject).Single();
        put.Verified.Should().BeTrue();
        put.ContentSha256.Should().Be(S3SigV4.UnsignedPayload, "the SDK itself believed it was on TLS");
    }

    [Fact]
    public async Task A_presigned_URL_on_the_private_endpoint_works_through_a_handler_trusting_the_same_root()
    {
        var provider = Provider(Wire.CaCertificatePath);
        await provider.Write("secure", "shared.bin", new MemoryStream([7, 7]), "application/octet-stream");

        var url = await provider.PresignRead("secure", "shared.bin", TimeSpan.FromMinutes(1));

        url.Scheme.Should().Be(Uri.UriSchemeHttps);
        using var http = new HttpClient(PrivateRootTrust.CreateHandler(Wire.CaCertificatePath));
        using var response = await http.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal([7, 7]);
    }

    [Fact]
    public async Task Without_the_root_the_connection_is_refused_before_any_request_reaches_the_server()
    {
        var provider = Provider(caCertificatePath: null);

        var act = () => provider.Write("secure", "a.bin", new MemoryStream([1]), "application/octet-stream");

        await act.Should().ThrowAsync<Exception>();
        Wire.Journal.Should().BeEmpty("validation is never disabled: an untrusted certificate stops the handshake");
    }

    [Fact]
    public async Task A_different_private_root_does_not_widen_trust_to_this_server()
    {
        Directory.CreateDirectory(_foreignDirectory);
        var foreignPem = Path.Combine(_foreignDirectory, "ca.pem");
        using (var foreign = S3OracleCertificateAuthority.Create("Somebody Else"))
        {
            foreign.WriteRootPem(foreignPem);
        }

        var provider = Provider(foreignPem);

        var act = () => provider.Write("secure", "a.bin", new MemoryStream([1]), "application/octet-stream");

        await act.Should().ThrowAsync<Exception>();
        Wire.Journal.Should().BeEmpty();
    }
}
