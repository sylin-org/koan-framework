using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using System.Net.Sockets;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Relational.Npgsql.Runtime;
using Npgsql;

namespace Koan.Data.Relational.Npgsql;

/// <summary>
/// Published PostgreSQL-wire <see cref="IRelationalConnector"/> (Rel §2, §5; RL8): owns one pooled
/// <see cref="NpgsqlDataSource"/> per normalized route through Core's <see cref="RouteHolder{TClient}"/>, opens
/// shared (pooled) or dedicated/read-only connections (each in a pool of its own), runs <see cref="OnOpen"/> initializers (shared by
/// PostgreSQL, CockroachDB, and PgVector), and exposes the Npgsql quoting and maintenance-probe helpers.
/// </summary>
public sealed class NpgsqlConnector : IRelationalConnector, IDisposable, IAsyncDisposable
{
    private const int DefaultCapacity = 64;
    private const string DefaultMaintenanceDatabase = "postgres";

    private readonly RouteHolder<RouteState> _holder;
    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);
    private int _disposed;

    public NpgsqlConnector(TimeProvider? time = null)
    {
        _holder = new RouteHolder<RouteState>(
            OpenRouteState,
            capacity: DefaultCapacity,
            time: time ?? TimeProvider.System);
    }

    /// <summary>The pooled <see cref="NpgsqlDataSource"/> held for <paramref name="route"/>.</summary>
    public NpgsqlDataSource DataSource(RelationalRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        return _holder.Hold(HolderKey(route)).DataSource;
    }

    /// <summary>Opens a connection for <paramref name="route"/> according to <paramref name="use"/>.</summary>
    public async ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        await using var lease = await _holder.Rent(HolderKey(route), ct).ConfigureAwait(false);
        var state = lease.Value;

        NpgsqlConnection connection = use switch
        {
            ConnectionUse.Shared => await state.DataSource.OpenConnectionAsync(ct).ConfigureAwait(false),
            ConnectionUse.Dedicated => await state.Dedicated.OpenConnectionAsync(ct).ConfigureAwait(false),
            ConnectionUse.ReadOnly => await state.ReadOnly.OpenConnectionAsync(ct).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(use), use, null)
        };

        try
        {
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

    /// <summary>Creates an un-opened connection synchronously for legacy connection-factory/read-lane paths.</summary>
    public NpgsqlConnection CreateConnection(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        return new NpgsqlConnection(NormalizeConnectionString(connectionString));
    }

    /// <summary>Quotes an identifier using PostgreSQL double-quote escaping.</summary>
    public static string Quote(string identifier) => NpgsqlDialectHelper.Quote(identifier);

    /// <summary>Canonical unit-of-work key for a PostgreSQL-wire route.</summary>
    public static string ResolveUnitKey(string connectionString, string? searchPath)
    {
        try
        {
            var builder = Build(connectionString);
            var database = string.IsNullOrWhiteSpace(builder.Database) ? builder.Username : builder.Database;
            var effectiveSearchPath = string.IsNullOrWhiteSpace(searchPath) ? builder.SearchPath : searchPath;
            var normalizedSchema = (effectiveSearchPath ?? string.Empty).Replace(" ", string.Empty).ToLowerInvariant();
            return $"{builder.Host?.ToLowerInvariant()}|{builder.Port}|{database?.ToLowerInvariant()}|{normalizedSchema}";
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
            var safe = new NpgsqlConnectionStringBuilder
            {
                Host = builder.Host,
                Port = builder.Port,
                Database = builder.Database,
                Username = builder.Username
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

    /// <summary>Rewrites <paramref name="connectionString"/> to point at the server's maintenance database.</summary>
    public static string MaintenanceConnectionString(
        string connectionString,
        string maintenanceDatabase = DefaultMaintenanceDatabase)
    {
        var builder = Build(connectionString);
        builder.Database = maintenanceDatabase;
        BoundMaintenancePool(builder);
        return builder.ConnectionString;
    }

    /// <summary>
    /// Shared server-reach probe against <paramref name="maintenanceDatabase"/> (RL8 Tiers ruling: asks whether
    /// the server and credentials answer, never failing because the target database awaits provisioning).
    /// </summary>
    public static async ValueTask<ProbeResult> ProbeMaintenance(
        string route,
        string maintenanceDatabase,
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
            maintenanceCs = MaintenanceConnectionString(route, maintenanceDatabase);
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
            await using var connection = new NpgsqlConnection(maintenanceCs);
            await connection.OpenAsync(ct).ConfigureAwait(false);
            await using var command = new NpgsqlCommand("SELECT 1", connection);
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false));
            return answer == 1
                ? ProbeResult.Reached($"{dialect.ProviderName} answered a read-only probe.")
                : ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    $"{dialect.ProviderName} answered the probe query unexpectedly.",
                    $"Point this route at a {dialect.ProviderName} server.");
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

            var detail = error is SocketException or NpgsqlException { InnerException: SocketException }
                ? $"{dialect.ProviderName} server did not answer."
                : $"{error.GetType().Name}: {Redactor.DeIdentify(error.Message)}";
            var correction = reason switch
            {
                AdapterReason.Unauthenticated => $"Check the configured credentials for {dialect.ProviderName}.",
                AdapterReason.Misconfigured => $"Correct the {dialect.ProviderName} connection string configuration.",
                _ => $"Ensure {dialect.ProviderName} is running and reachable."
            };
            return ProbeResult.Failed(reason, detail, correction);
        }
    }

    public static NpgsqlConnectionStringBuilder Build(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("postgres" or "postgresql" or "cockroach" or "cockroachdb"))
            return new NpgsqlConnectionStringBuilder(value);

        var cockroach = uri.Scheme is "cockroach" or "cockroachdb";
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.Port > 0 ? uri.Port : cockroach ? 26257 : 5432
        };
        // A local insecure CockroachDB node is the only silent default: a remote host keeps Npgsql's own SslMode.
        if (cockroach && uri.IsLoopback) builder.SslMode = SslMode.Disable;
        var user = uri.UserInfo.Split(':', 2);
        if (user.Length > 0 && user[0].Length > 0) builder.Username = Uri.UnescapeDataString(user[0]);
        if (user.Length > 1) builder.Password = Uri.UnescapeDataString(user[1]);
        if (uri.AbsolutePath.Length > 1) builder.Database = Uri.UnescapeDataString(uri.AbsolutePath[1..]);
        ApplyQuery(builder, uri.Query);
        return builder;
    }

    private static void ApplyQuery(NpgsqlConnectionStringBuilder builder, string query)
    {
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            var key = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
            var value = parts.Length > 1 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : string.Empty;
            try
            {
                // A URI spells keywords the libpq way (application_name); Npgsql spells them with spaces.
                var keyword = !builder.TryGetValue(key, out _) && key.Contains('_') ? key.Replace('_', ' ') : key;
                builder[keyword] = value;
            }
            catch (Exception error) when (error is ArgumentException or FormatException)
            {
                throw new ArgumentException(
                    $"The connection URI option '{key}' is not a PostgreSQL-wire connection option Npgsql accepts. " +
                    "Remove it from the URI or use a documented Npgsql keyword such as sslmode, search_path or timeout.",
                    nameof(query),
                    error);
            }
        }
    }

    private static string NormalizeConnectionString(string value)
        => Build(value).ConnectionString;

    /// <summary>
    /// Maintenance connections (probes, provisioning) pool in a small short-lived pool of their own: an unpooled
    /// connection per probe leaves one TCP socket in TIME_WAIT per call and exhausts ephemeral ports under load.
    /// </summary>
    internal static void BoundMaintenancePool(NpgsqlConnectionStringBuilder builder)
    {
        builder.Pooling = true;
        builder.MaxPoolSize = 4;
        builder.MinPoolSize = 0;
        builder.ConnectionPruningInterval = 5; // Npgsql refuses an idle lifetime shorter than the pruning interval (10 s by default).
        builder.ConnectionIdleLifetime = 5;
        builder.ApplicationName = "Koan.Maintenance";
    }

    private static ValueTask<RouteState> OpenRouteState(string holderKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var builder = Build(holderKey);
        var shared = builder.ConnectionString;
        var dataSource = new NpgsqlDataSourceBuilder(shared).Build();

        // Dedicated and read-only opens pool apart from the shared pool (a distinct ApplicationName keys a distinct
        // pool); Npgsql resets session state on return, so isolation holds without a socket per transaction.
        var dedicated = new NpgsqlDataSourceBuilder(Named(shared, "Koan.Dedicated")).Build();
        var readOnly = new NpgsqlDataSourceBuilder(Named(shared, "Koan.ReadOnly")).Build();
        return ValueTask.FromResult(new RouteState(dataSource, dedicated, readOnly));
    }

    private static string Named(string connectionString, string applicationName)
        => new NpgsqlConnectionStringBuilder(connectionString) { ApplicationName = applicationName }.ConnectionString;

    private static string HolderKey(RelationalRoute route) => NormalizeConnectionString(route.ConnectionString);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _holder.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _holder.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class RouteState(
        NpgsqlDataSource dataSource,
        NpgsqlDataSource dedicated,
        NpgsqlDataSource readOnly) : IDisposable, IAsyncDisposable
    {
        public NpgsqlDataSource DataSource { get; } = dataSource;
        public NpgsqlDataSource Dedicated { get; } = dedicated;
        public NpgsqlDataSource ReadOnly { get; } = readOnly;

        public void Dispose()
        {
            DataSource.Dispose();
            Dedicated.Dispose();
            ReadOnly.Dispose();
        }

        public async ValueTask DisposeAsync()
        {
            await DataSource.DisposeAsync().ConfigureAwait(false);
            await Dedicated.DisposeAsync().ConfigureAwait(false);
            await ReadOnly.DisposeAsync().ConfigureAwait(false);
        }
    }
}
