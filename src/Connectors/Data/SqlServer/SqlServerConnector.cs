using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Koan.Data.Relational;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer;

/// <summary>
/// Published SQL Server <see cref="IRelationalConnector"/> (Rel §2, §5; RL11): owns normalized connection strings,
/// opens pooled (<see cref="ConnectionUse.Shared"/>) or unpooled (<see cref="ConnectionUse.Dedicated"/> /
/// <see cref="ConnectionUse.ReadOnly"/>) <see cref="SqlConnection"/> instances, runs registered <see cref="OnOpen"/>
/// hooks per route, and exposes SQL Server quoting, redaction, and maintenance-probe helpers.
/// </summary>
public sealed class SqlServerConnector : IRelationalConnector
{
    private const string MaintenanceDatabase = "master";

    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);

    /// <summary>Opens a <see cref="SqlConnection"/> for <paramref name="route"/> according to <paramref name="use"/>.</summary>
    public async ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        var connection = CreateConnection(route.ConnectionString, unpooled: use != ConnectionUse.Shared);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            if (_initializers.TryGetValue(route.UnitKey, out var initializers))
            {
                foreach (var initialize in initializers)
                    await initialize(connection, ct).ConfigureAwait(false);
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Registers a per-connection initializer run on every open for <paramref name="route"/>.</summary>
    public void OnOpen(RelationalRoute route, Func<DbConnection, CancellationToken, ValueTask> initializer)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(initializer);
        _initializers.AddOrUpdate(
            route.UnitKey,
            static (_, add) => [add],
            static (_, existing, add) => existing.Add(add),
            initializer);
    }

    /// <summary>Creates an un-opened <see cref="SqlConnection"/> from a connection string or <c>mssql://</c> URI.</summary>
    public SqlConnection CreateConnection(string connectionString, bool unpooled = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = Build(connectionString);
        if (unpooled) builder.Pooling = false;
        return new SqlConnection(builder.ConnectionString);
    }

    /// <summary>Quotes a SQL Server identifier using bracket escaping.</summary>
    public static string Quote(string identifier) => SqlServerProvider.QuoteIdentifier(identifier);

    /// <summary>Normalizes a SQL Server connection string or <c>mssql://</c> URI into a <see cref="SqlConnectionStringBuilder"/>.</summary>
    public static SqlConnectionStringBuilder Build(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Constants.Service, StringComparison.OrdinalIgnoreCase))
        {
            return new SqlConnectionStringBuilder(value);
        }

        var builder = new SqlConnectionStringBuilder
        {
            // Numeric loopback, never "localhost": SqlClient's pre-login handshake stalls for the dual-stack
            // resolution delay over ::1 (observed 15s connect timeouts), while 127.0.0.1 answers immediately.
            DataSource = $"{(uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) ? "127.0.0.1" : uri.Host)},{(uri.Port > 0 ? uri.Port : 1433)}"
        };
        var user = uri.UserInfo.Split(':', 2);
        if (user.Length > 0 && user[0].Length > 0) builder.UserID = Uri.UnescapeDataString(user[0]);
        if (user.Length > 1) builder.Password = Uri.UnescapeDataString(user[1]);
        if (uri.AbsolutePath.Length > 1) builder.InitialCatalog = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        return builder;
    }

    /// <summary>Canonical unit-of-work key for a SQL Server route.</summary>
    public static string ResolveUnitKey(string connectionString)
    {
        try
        {
            var builder = Build(connectionString);
            return $"{builder.DataSource?.ToLowerInvariant()}|{builder.InitialCatalog?.ToLowerInvariant()}";
        }
        catch (ArgumentException)
        {
            return connectionString;
        }
    }

    /// <summary>Redacted route display string without secrets.</summary>
    public static string DisplayRoute(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            return "auto";

        try
        {
            var builder = Build(connectionString);
            var safe = new SqlConnectionStringBuilder
            {
                DataSource = builder.DataSource,
                InitialCatalog = builder.InitialCatalog,
                UserID = builder.UserID
            };
            return safe.ConnectionString;
        }
        catch (ArgumentException)
        {
            return Redactor.DeIdentify(connectionString);
        }
    }

    /// <summary>Extracts the configured password from <paramref name="connectionString"/> when present.</summary>
    public static string? ExtractPassword(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            return null;

        try
        {
            var builder = Build(connectionString);
            return string.IsNullOrWhiteSpace(builder.Password) ? null : builder.Password;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Rewrites <paramref name="connectionString"/> to point at <c>master</c> with pooling disabled.</summary>
    public static string MaintenanceConnectionString(string connectionString)
    {
        var builder = Build(connectionString);
        builder.InitialCatalog = MaintenanceDatabase;
        builder.Pooling = false;
        return builder.ConnectionString;
    }

    /// <summary>Returns whether the database named by <paramref name="connectionString"/> exists on the server.</summary>
    public static async Task<bool> DatabaseExists(string connectionString, CancellationToken ct = default)
    {
        var builder = Build(connectionString);
        var catalog = builder.InitialCatalog;
        if (string.IsNullOrWhiteSpace(catalog) ||
            string.Equals(catalog, MaintenanceDatabase, StringComparison.OrdinalIgnoreCase))
            return true;

        builder.InitialCatalog = MaintenanceDatabase;
        builder.Pooling = false;
        await using var maintenance = new SqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(
            "SELECT CASE WHEN DB_ID(@name) IS NOT NULL THEN 1 ELSE 0 END;",
            maintenance);
        command.Parameters.AddWithValue("@name", catalog);
        return Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>
    /// Server-reach probe against <c>master</c> (RL11): verifies the server answers and credentials authenticate
    /// without failing when the target application database awaits provisioning.
    /// </summary>
    public static async ValueTask<ProbeResult> ProbeMaintenance(
        string route,
        IRelationalDialect dialect,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        if (ct.IsCancellationRequested)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {dialect.ProviderName} is running and reachable.");
        }

        string maintenanceCs;
        try
        {
            maintenanceCs = MaintenanceConnectionString(route);
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {dialect.ProviderName} is running and reachable.");
        }
        catch (Exception error) when (error is ArgumentException or FormatException)
        {
            return ProbeResult.Failed(
                AdapterReason.Misconfigured,
                $"Route configuration for '{dialect.ProviderName}' is invalid: {Redactor.DeIdentify(error.Message)}",
                $"Correct the {dialect.ProviderName} connection string configuration.");
        }

        try
        {
            await using var connection = new SqlConnection(maintenanceCs);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new SqlCommand("SELECT 1", connection);
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture);
            return answer == 1
                ? ProbeResult.Reached("SQL Server answered a read-only probe.")
                : ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    "SQL Server answered the probe query unexpectedly.",
                    "Point this route at a SQL Server server.");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {dialect.ProviderName} is running and reachable.");
        }
        catch (TimeoutException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe timed out.",
                $"Ensure {dialect.ProviderName} is running and reachable.");
        }
        catch (Exception error)
        {
            var reason = AdapterReason.Unreachable;
            if (dialect.Store.Failures is { } map)
            {
                var meaning = map.Classify(error, out _);
                if (meaning.Kind != AdapterFailureKind.Unknown)
                    reason = AdapterReason.From(meaning.Kind);
            }

            if (reason == AdapterReason.MissingDependency)
                reason = AdapterReason.Unreachable;

            return ProbeResult.Failed(
                reason,
                Redactor.DeIdentify(error.Message),
                $"Ensure {dialect.ProviderName} is running and reachable at '{DisplayRoute(route)}'.");
        }
    }
}
