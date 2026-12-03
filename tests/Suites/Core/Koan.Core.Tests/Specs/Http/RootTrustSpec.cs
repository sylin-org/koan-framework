using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Http;
using Koan.Core.Nodes;

namespace Koan.Tests.Core.Unit.Specs.Http;

/// <summary>
/// <see cref="HttpProfile.TrustedRoots"/> against a real TLS server whose certificate a root generated for this run
/// issued, written to a temporary <c>ca.pem</c>: trusting that file opens the connection; trusting nothing, or another
/// root, refuses it; a certificate for another name is refused even under the trusted root; and a root issued again
/// under the same path is honoured by the next handshake. Nothing is committed: every certificate is made here.
/// </summary>
public sealed class RootTrustSpec : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "koan-root-trust-" + Guid.NewGuid().ToString("N"));

    public RootTrustSpec() => Directory.CreateDirectory(_directory);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (IOException) { /* best-effort temp cleanup */ }
    }

    [Fact]
    public async Task A_chain_to_the_trusted_root_is_accepted()
    {
        using var root = Root("trusted");
        await using var server = TlsServer.Start(Leaf(root, "127.0.0.1"));

        using var http = Client(server, Pem(root, "ca.pem"));
        using var response = await http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct);

        (await response.Content.ReadAsStringAsync(Ct)).Should().Be("ok");
    }

    [Fact]
    public async Task The_bare_handler_honours_the_trusted_root_too()
    {
        using var root = Root("trusted");
        await using var server = TlsServer.Start(Leaf(root, "127.0.0.1"));
        var profile = Profile(Pem(root, "ca.pem"));

        using var client = new HttpClient(AdapterHttp.Handler(profile, TimeProvider.System));
        using var response = await client.GetAsync(server.Address, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Without_trusted_roots_the_private_chain_is_refused()
    {
        using var root = Root("trusted");
        await using var server = TlsServer.Start(Leaf(root, "127.0.0.1"));

        using var http = Client(server, roots: null);
        var call = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Unreachable);
    }

    [Fact]
    public async Task Another_root_in_the_file_does_not_repair_the_chain()
    {
        using var root = Root("trusted");
        using var foreign = Root("foreign");
        await using var server = TlsServer.Start(Leaf(root, "127.0.0.1"));

        using var http = Client(server, Pem(foreign, "ca.pem"));
        var call = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Unreachable);
    }

    [Fact]
    public async Task A_certificate_for_another_name_is_refused_under_the_trusted_root()
    {
        using var root = Root("trusted");
        await using var server = TlsServer.Start(Leaf(root, "elsewhere.test"));

        using var http = Client(server, Pem(root, "ca.pem"));
        var call = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Unreachable);
    }

    [Fact]
    public async Task A_missing_file_trusts_nothing_more_than_the_system()
    {
        using var root = Root("trusted");
        await using var server = TlsServer.Start(Leaf(root, "127.0.0.1"));

        using var http = Client(server, Path.Combine(_directory, "absent.pem"));
        var call = () => http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct);

        (await call.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.Unreachable);
    }

    [Fact]
    public async Task A_root_issued_again_under_the_same_path_is_read_at_the_next_handshake()
    {
        using var first = Root("first run");
        using var second = Root("second run");
        var path = Pem(first, "ca.pem");
        await using var before = TlsServer.Start(Leaf(first, "127.0.0.1"));
        await using var after = TlsServer.Start(Leaf(second, "127.0.0.1"));

        using (var http = Client(before, path))
        using (var response = await http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        Pem(second, "ca.pem");
        using (var http = Client(after, path))
        using (var response = await http.Send(new HttpRequestMessage(HttpMethod.Get, "ping"), ct: Ct))
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_blank_path_is_refused(string roots)
    {
        var create = () => AdapterHttp.Create(Profile(roots), new Uri("https://127.0.0.1/"), null, TimeProvider.System);

        create.Should().Throw<ArgumentException>().WithMessage("*TrustedRoots*");
    }

    private static HttpProfile Profile(string? roots) => new()
    {
        Timeout = TimeSpan.FromSeconds(30),
        Retry = RetrySchedule.None,
        TrustedRoots = roots
    };

    private static AdapterHttp Client(TlsServer server, string? roots)
        => AdapterHttp.Create(Profile(roots), server.Address, null, TimeProvider.System);

    private string Pem(X509Certificate2 root, string name)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, root.ExportCertificatePem());
        return path;
    }

    private static X509Certificate2 Root(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN=Koan spec root ({name})", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        var now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }

    // A server certificate the root issued for one name (an IP address or a DNS name), with its private key usable by
    // SslStream on every platform.
    private static X509Certificate2 Leaf(X509Certificate2 root, string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        if (IPAddress.TryParse(name, out var address)) names.AddIpAddress(address);
        else names.AddDnsName(name);
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var now = DateTimeOffset.UtcNow;
        var serial = RandomNumberGenerator.GetBytes(16);
        using var issued = request.Create(root, now.AddMinutes(-1), now.AddMinutes(50), serial);
        using var withKey = issued.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null);
    }

    /// <summary>A loopback HTTPS server that answers every request with <c>200 ok</c> and closes.</summary>
    private sealed class TlsServer : IAsyncDisposable
    {
        private readonly TcpListener _listener;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;

        private TlsServer(X509Certificate2 certificate)
        {
            _certificate = certificate;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Address = new Uri($"https://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/");
            _accepting = Accept();
        }

        public Uri Address { get; }

        public static TlsServer Start(X509Certificate2 certificate) => new(certificate);

        private async Task Accept()
        {
            while (!_stop.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_stop.Token); }
                catch (Exception) { return; }
                _ = Serve(client);
            }
        }

        private async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    await using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(_certificate, false, false);
                    var buffer = new byte[4096];
                    var request = new StringBuilder();
                    while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
                    {
                        var read = await tls.ReadAsync(buffer, _stop.Token);
                        if (read == 0) return;
                        request.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    }

                    await tls.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray(), _stop.Token);
                }
                catch (Exception)
                {
                    // A refused handshake ends here: the client is the one under test.
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Stop();
            await _accepting;
            _stop.Dispose();
            _certificate.Dispose();
        }
    }
}
