using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Connector.MySql.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational;
using MySqlConnector;

namespace Koan.Data.Connector.MySql;

/// <summary>
/// Published MySQL / MariaDB <see cref="IRelationalConnector"/> (Rel §2, §5; RL12): owns normalized connection strings
/// with found-rows semantics (<c>UseAffectedRows=false</c>), opens pooled (<see cref="ConnectionUse.Shared"/>) or
/// separately pooled (<see cref="ConnectionUse.Dedicated"/> / <see cref="ConnectionUse.ReadOnly"/>) <see cref="MySqlConnection"/>
/// instances, runs registered <see cref="OnOpen"/> hooks per route, and exposes unit-key, redaction, and
/// maintenance-probe helpers.
/// </summary>
public sealed class MySqlRelationalConnector : IRelationalConnector
{
    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);

    /// <summary>Opens a <see cref="MySqlConnection"/> for <paramref name="route"/> according to <paramref name="use"/>.</summary>
    public async ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        var connection = CreateConnection(route.ConnectionString, use);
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

    /// <summary>Creates an un-opened <see cref="MySqlConnection"/> from a connection string or <c>mysql://</c> URI.</summary>
    public MySqlConnection CreateConnection(string connectionString, ConnectionUse use = ConnectionUse.Shared)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = Build(connectionString);
        // Dedicated and read-only opens pool apart from the shared pool (a distinct ApplicationName keys a
        // distinct MySqlConnector pool); sessions reset on return, so isolation holds without a socket per use.
        if (use == ConnectionUse.Dedicated) builder.ApplicationName = "Koan.Dedicated";
        else if (use == ConnectionUse.ReadOnly) builder.ApplicationName = "Koan.ReadOnly";
        return new MySqlConnection(builder.ConnectionString);
    }

    /// <summary>
    /// Maintenance connections (probes, provisioning) pool in a small short-lived pool of their own: an unpooled
    /// connection per probe leaves one TCP socket in TIME_WAIT per call and exhausts ephemeral ports under load.
    /// </summary>
    internal static void BoundMaintenancePool(MySqlConnectionStringBuilder builder)
    {
        builder.Pooling = true;
        builder.MaximumPoolSize = 4;
        builder.MinimumPoolSize = 0;
        builder.ConnectionIdleTimeout = 5;
        builder.ApplicationName = "Koan.Maintenance";
    }

    /// <summary>Quotes a MySQL identifier using backtick escaping.</summary>
    public static string Quote(string identifier) => MySqlProvider.QuoteIdentifier(identifier);

    /// <summary>
    /// Normalizes a MySQL/MariaDB key-value connection string or <c>mysql://</c> URI into a
    /// <see cref="MySqlConnectionStringBuilder"/> enforcing found-rows semantics (<c>UseAffectedRows = false</c>).
    /// </summary>
    public static MySqlConnectionStringBuilder Build(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        MySqlConnectionStringBuilder builder;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Constants.Service, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                builder = new MySqlConnectionStringBuilder(value);
                builder.Port = builder.Port;
            }
            catch (ArgumentException error)
            {
                throw new ArgumentException(
                    "The MySQL connection string is neither a valid MySqlConnector key-value string nor a mysql:// URI.",
                    nameof(value), error);
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(uri.Host))
                throw new ArgumentException("A MySQL connection URI requires a host.", nameof(value));

            builder = new MySqlConnectionStringBuilder
            {
                Server = uri.Host,
                Port = checked((uint)(uri.Port > 0 ? uri.Port : 3306))
            };
            var user = uri.UserInfo.Split(':', 2);
            if (user.Length > 0 && user[0].Length > 0) builder.UserID = Uri.UnescapeDataString(user[0]);
            if (user.Length > 1) builder.Password = Uri.UnescapeDataString(user[1]);
            if (uri.AbsolutePath.Length > 1) builder.Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]);

            foreach (var item in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = item.Split('=', 2);
                var key = Uri.UnescapeDataString(pair[0]);
                var option = pair.Length == 1 ? "true" : Uri.UnescapeDataString(pair[1]);
                try { builder[key] = option; }
                catch (ArgumentException error)
                {
                    throw new ArgumentException(
                        $"MySQL connection URI option '{key}' is not recognized. Use a MySqlConnector connection-string keyword.",
                        nameof(value), error);
                }
            }
        }

        // Found-rows semantics (UseAffectedRows=false) ensure ConditionalReplace UPDATE distinguishes matched
        // unchanged rows (returns 1) from guard/missing mismatches (returns 0).
        builder.UseAffectedRows = false;
        return builder;
    }

    /// <summary>
    /// Canonical unit-of-work key for a MySQL route: 64-character SHA-256 hex digest fitting MySQL's 64-character
    /// <c>GET_LOCK</c> user-lock limit.
    /// </summary>
    public static string ResolveUnitKey(string connectionString)
    {
        try
        {
            var normalized = Build(connectionString).ConnectionString;
            return DataSourceRegistry.IdentityOf($"{Constants.Provider}\n{normalized}");
        }
        catch (ArgumentException)
        {
            return DataSourceRegistry.IdentityOf($"{Constants.Provider}\n{connectionString}");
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
            var safe = new MySqlConnectionStringBuilder
            {
                Server = builder.Server,
                Port = builder.Port,
                Database = builder.Database,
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

    /// <summary>Rewrites <paramref name="connectionString"/> to omit the database with pooling disabled.</summary>
    public static string MaintenanceConnectionString(string connectionString)
    {
        var builder = Build(connectionString);
        builder.Database = string.Empty;
        BoundMaintenancePool(builder);
        return builder.ConnectionString;
    }

    /// <summary>Returns whether the database named by <paramref name="connectionString"/> exists on the server.</summary>
    public static async Task<bool> DatabaseExists(string connectionString, CancellationToken ct = default)
    {
        var builder = Build(connectionString);
        var database = builder.Database;
        if (string.IsNullOrWhiteSpace(database))
            return false;

        builder.Database = string.Empty;
        BoundMaintenancePool(builder);
        await using var maintenance = new MySqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new MySqlCommand(
            "SELECT 1 FROM information_schema.schemata WHERE schema_name = @database LIMIT 1",
            maintenance);
        command.Parameters.AddWithValue("database", database);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    /// <summary>
    /// Server-reach probe without requiring the application database (RL12): verifies the server answers and
    /// credentials authenticate while allowing managed provisioning to create a missing database on first use.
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
            await using var connection = new MySqlConnection(maintenanceCs);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new MySqlCommand("SELECT 1", connection);
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
            return answer == 1
                ? ProbeResult.Reached("MySQL answered a read-only query.")
                : ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    "MySQL answered the probe query unexpectedly.",
                    "Point this route at a MySQL server.");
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
