using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Koan.Core.Security;
using StackExchange.Redis;

namespace Koan.Redis;

/// <summary>
/// The shared Redis backend as a node in the host's graph (ARCH-0151, core layer 2): what the core layer sees of it is
/// its probe, its profile and its failure map. Data, cache and vector keep their own contracts over the connections
/// <see cref="Connections.RedisConnectionProvider"/> holds.
/// </summary>
/// <remarks>
/// The probe speaks RESP itself: it opens one socket, sends <c>PING</c> and reads one reply line, bounded only by the
/// token it is given, so its wait runs on the clock that token was made on. It never presents the password: a server
/// that asks for one answers <c>NOAUTH</c>, which proves it is there, and the reach tier then accepts the node when it
/// holds a credential.
/// </remarks>
public sealed class RedisAdapter : IAdapterProbe
{
    /// <summary>The node's id in the host's graph.</summary>
    public const string NodeId = "redis";

    private const int ReplyLimit = 512;
    private static readonly byte[] Ping = "*1\r\n$4\r\nPING\r\n"u8.ToArray();

    private const string Correction =
        "Start Redis at this address, or configure ConnectionStrings:Redis with a reachable endpoint.";

    // The server's error codes: the first word of an error reply.
    private static readonly (string NativeCode, FailureMeaning Meaning)[] ServerCodes =
    [
        ("NOAUTH", AdapterFailureKind.Unauthenticated),
        ("WRONGPASS", AdapterFailureKind.Unauthenticated),
        ("NOPERM", AdapterFailureKind.Forbidden),
        ("READONLY", AdapterFailureKind.Forbidden),
        ("LOADING", AdapterFailureKind.Transient),
        ("BUSY", AdapterFailureKind.Overloaded),
        ("OOM", AdapterFailureKind.Overloaded),
        ("MASTERDOWN", AdapterFailureKind.Unreachable)
    ];

    /// <summary>
    /// What Redis's failures mean, for every family on the shared backend (core layer 5.8): an error reply's code (the
    /// first word of a <c>-ERR</c> style reply), as the probe reads it or as the client throws it in a
    /// <see cref="RedisServerException"/>, and the client's own connection and timeout failures. Each family's store or
    /// adapter declares this map; none keeps a copy.
    /// </summary>
    public static FailureMap Failures { get; } = new FailureMap(ServerCodes)
        .For<RedisServerException>(static error => [error.Message.Split(' ', 2)[0]], ServerCodes)
        .For<RedisConnectionException>(AdapterFailureKind.Unreachable)
        .For<RedisTimeoutException>(AdapterFailureKind.Timeout);

    /// <summary>
    /// The node for <paramref name="connectionString"/>: its route is the connection string without the password, or
    /// <c>auto</c> to discover; the password is its optional credential; the profile bounds a probe and first use by
    /// 5 s on the host clock.
    /// </summary>
    public NodeDeclaration Declare(string connectionString)
    {
        string route;
        string? password = null;
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
        {
            route = "auto";
        }
        else
        {
            var options = ConfigurationOptions.Parse(connectionString);
            password = options.Password;
            route = options.ToString(includePassword: false);
        }

        return new NodeDeclaration(NodeId, NodeId)
        {
            Provider = NodeId,
            Route = route,
            DiscoveryService = Infrastructure.Constants.Discovery.ServiceName,
            Owner = this,
            Profile = new AdapterProfile
            {
                Timeout = TimeSpan.FromSeconds(5),
                Credential = CredentialResolver.Optional.FromOptions(
                    Infrastructure.Constants.Configuration.StandardConnectionString + " (password)", password)
            }
        };
    }

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => Ask(route, ct);

    /// <summary>The one Redis probe, for the node and for discovery: <c>PING</c> on the route's first endpoint.</summary>
    internal static async ValueTask<ProbeResult> Ask(string route, CancellationToken ct)
    {
        ConfigurationOptions options;
        try
        {
            options = ConfigurationOptions.Parse(route);
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, "The Redis connection string could not be parsed.",
                "Use StackExchange.Redis configuration syntax, for example 'localhost:6379'.");
        }

        var (host, port) = options.EndPoints.FirstOrDefault() switch
        {
            DnsEndPoint dns => (dns.Host, dns.Port == 0 ? 6379 : dns.Port),
            IPEndPoint ip => (ip.Address.ToString(), ip.Port == 0 ? 6379 : ip.Port),
            _ => (null, 0)
        };
        if (host is null)
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, "The Redis connection string names no endpoint.",
                "Name the server, for example 'localhost:6379'.");
        }

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, ct).ConfigureAwait(false);
            Stream stream = client.GetStream();
            if (options.Ssl)
            {
                var ssl = new SslStream(stream, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(
                    new SslClientAuthenticationOptions { TargetHost = options.SslHost ?? host }, ct).ConfigureAwait(false);
                stream = ssl;
            }

            await using var session = stream;
            await session.WriteAsync(Ping, ct).ConfigureAwait(false);
            var reply = await ReadLine(session, ct).ConfigureAwait(false);
            if (reply.StartsWith('+')) return ProbeResult.Reached("Redis answered a ping.");
            if (reply.StartsWith('-'))
            {
                var code = reply[1..].Split(' ', 2)[0];
                var kind = Failures.Classify(code).Kind;
                var reason = kind == AdapterFailureKind.Unknown ? AdapterReason.Unreachable : AdapterReason.From(kind);
                return ProbeResult.Failed(reason, $"Redis answered the ping with {code}.",
                    reason == AdapterReason.Unauthenticated
                        ? "Configure the Redis password in the connection string (password=...)."
                        : Correction);
            }

            return ProbeResult.Failed(AdapterReason.Unreachable, "The server at this address did not answer as Redis.",
                Correction);
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, Correction);
        }
    }

    // One reply line, without its CRLF; at most ReplyLimit bytes.
    private static async Task<string> ReadLine(Stream stream, CancellationToken ct)
    {
        var buffer = new byte[ReplyLimit];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), ct).ConfigureAwait(false);
            if (read == 0) break;
            length += read;
            var end = Array.IndexOf(buffer, (byte)'\n', 0, length);
            if (end >= 0) return Encoding.UTF8.GetString(buffer, 0, end).TrimEnd('\r');
        }

        return Encoding.UTF8.GetString(buffer, 0, length);
    }
}
