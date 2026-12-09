using System.Net.Sockets;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Orchestration;
using Koan.Core.Routes;
using Koan.Core.Security;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Koan.Mongo;

/// <summary>
/// The shared MongoDB backend node in the host's graph (ARCH-0151, document §5): owns the node declaration,
/// connection-string parsing, server probe (<c>ping</c> bounded only by the caller's token), and canonical
/// <see cref="FailureMap"/> shared by MongoDB adapters.
/// </summary>
public sealed class MongoAdapter : IAdapterProbe
{
    /// <summary>The node's id in the host's graph.</summary>
    public const string NodeId = "mongo";

    private const string Correction =
        "Start MongoDB at this address, or configure ConnectionStrings:Mongo with a reachable endpoint.";

    /// <summary>The canonical failure classification map for MongoDB driver exceptions.</summary>
    public static FailureMap Failures { get; } = new FailureMap()
        .For<MongoWriteException>(
            static error => error.WriteError?.Category == ServerErrorCategory.DuplicateKey ? ["11000"] : [],
            ("11000", AdapterFailureKind.Conflict))
        .For<MongoBulkWriteException>(
            static error => error.WriteErrors.Any(static item => item.Category == ServerErrorCategory.DuplicateKey) ? ["11000"] : [],
            ("11000", AdapterFailureKind.Conflict))
        .For<MongoAuthenticationException>(AdapterFailureKind.Unauthenticated)
        .For<MongoConnectionException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<MongoCommandException>(
            static error => [error.Code.ToString(System.Globalization.CultureInfo.InvariantCulture)],
            ("13", AdapterFailureKind.Unauthenticated),
            ("18", AdapterFailureKind.Unauthenticated),
            ("50", AdapterFailureKind.Timeout),
            ("11000", AdapterFailureKind.Conflict))
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated),
            (nameof(AdapterReason.Misconfigured), AdapterFailureKind.InvalidRequest),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.Unreachable));

    /// <summary>Declares the shared MongoDB node for <paramref name="connectionString"/>.</summary>
    public NodeDeclaration Declare(string? connectionString)
    {
        var usesAuto = IsAuto(connectionString);
        string? route = usesAuto ? "auto" : connectionString!.Trim();
        string? password = null;
        if (!usesAuto && TrySanitizeRoute(connectionString!, out var sanitized, out var extractedPassword))
        {
            route = sanitized;
            password = extractedPassword;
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
                    Infrastructure.Constants.Configuration.StandardConnectionString + " (password)",
                    password)
            }
        };
    }

    /// <inheritdoc />
    public ValueTask<ProbeResult> Probe(string route, CancellationToken ct) => Ask(route, ct);

    /// <summary>Parses a MongoDB connection string into a route with any embedded password redacted.</summary>
    public static bool TrySanitizeRoute(string connectionString, out string sanitizedRoute, out string? password)
    {
        try
        {
            var builder = new MongoUrlBuilder(connectionString);
            password = string.IsNullOrEmpty(builder.Password) ? null : builder.Password;
            builder.Username = null;
            builder.Password = null;
            sanitizedRoute = builder.ToString();
            return true;
        }
        catch (Exception ex) when (ex is MongoConfigurationException or ArgumentException or FormatException)
        {
            sanitizedRoute = connectionString;
            password = null;
            return false;
        }
    }

    /// <summary>Parses the canonical lower-cased server list from a MongoDB connection string for store identity.</summary>
    public static string? TryParseServers(string connectionString)
    {
        try
        {
            return string.Join(",", MongoUrl.Create(connectionString).Servers
                .Select(static server => $"{server.Host}:{server.Port}".ToLowerInvariant())
                .Order(StringComparer.Ordinal));
        }
        catch (Exception ex) when (ex is MongoConfigurationException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The shared MongoDB probe for the node and discovery: sends <c>ping</c> bounded only by <paramref name="ct"/>.</summary>
    internal static async ValueTask<ProbeResult> Ask(string route, CancellationToken ct)
    {
        if (IsAuto(route))
        {
            return ProbeResult.Failed(
                AdapterReason.MissingDependency,
                "MongoDB route is set to 'auto' and no backing instance was discovered.",
                Correction);
        }

        MongoUrl url;
        MongoClientSettings settings;
        try
        {
            url = MongoUrl.Create(route);
            settings = MongoClientSettings.FromUrl(url);
        }
        catch (Exception ex) when (ex is MongoConfigurationException or ArgumentException or FormatException)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                Redactor.DeIdentify(ex.Message),
                Correction);
        }

        if (url.Scheme == MongoDB.Driver.Core.Configuration.ConnectionStringScheme.MongoDB &&
            url.Servers.Count() == 1)
        {
            var server = url.Servers.First();
            try
            {
                using var tcp = new TcpClient();
                await tcp.ConnectAsync(server.Host, server.Port, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"MongoDB endpoint did not answer before the timeout.",
                    Correction);
            }
            catch (Exception ex)
            {
                return ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"MongoDB endpoint is unreachable: {Redactor.DeIdentify(ex.Message)}",
                    Correction);
            }
        }

        // Rely exclusively on the caller's token for waiting so HostClock stays deterministic.
        settings.ServerSelectionTimeout = TimeSpan.FromMinutes(5);
        settings.ConnectTimeout = TimeSpan.FromMinutes(5);
        settings.SocketTimeout = TimeSpan.FromMinutes(5);

        try
        {
            using var client = new MongoClient(settings);
            var databaseName = string.IsNullOrWhiteSpace(url.DatabaseName) ? "admin" : url.DatabaseName;
            _ = await client.GetDatabase(databaseName)
                .RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: ct)
                .WaitAsync(ct)
                .ConfigureAwait(false);
            return ProbeResult.Reached("MongoDB answered a ping.");
        }
        catch (MongoAuthenticationException ex)
        {
            return ProbeResult.Failed(
                AdapterReason.Unauthenticated,
                $"MongoDB rejected authentication: {Redactor.DeIdentify(ex.Message)}",
                Correction);
        }
        catch (MongoCommandException ex) when (ex.Code is 13 or 18)
        {
            return ProbeResult.Failed(
                AdapterReason.Unauthenticated,
                $"MongoDB requires authentication ({ex.CodeName}).",
                Correction);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                "MongoDB endpoint did not answer before the timeout.",
                Correction);
        }
        catch (Exception ex)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"MongoDB endpoint is unreachable: {Redactor.DeIdentify(ex.Message)}",
                Correction);
        }
    }

    internal static bool IsAuto(string? value)
        => string.IsNullOrWhiteSpace(value) ||
           string.Equals(value.Trim(), Infrastructure.Constants.Configuration.Auto, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Whether <paramref name="value"/> is a route the host's graph resolves at reach: <c>auto</c> or an explicit intent
    /// such as <c>zen-garden://mongo</c>. A client is opened only on the node's resolved route.
    /// </summary>
    internal static bool IsUnresolved(string? value) => IsAuto(value) || ServiceIntent.Is(value);
}
