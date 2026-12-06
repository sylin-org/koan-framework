using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using System.Net.Sockets;
using FirebirdSql.Data.FirebirdClient;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Koan.Data.Connector.Firebird.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational;
using Microsoft.Extensions.Hosting;

namespace Koan.Data.Connector.Firebird;

/// <summary>
/// Published Firebird <see cref="IRelationalConnector"/> (Rel §2, §5; RL13): normalizes connection strings and
/// <c>firebird://</c> URIs, opens pooled (<see cref="ConnectionUse.Shared"/>) or unpooled
/// (<see cref="ConnectionUse.Dedicated"/> / <see cref="ConnectionUse.ReadOnly"/>) <see cref="FbConnection"/>
/// instances, clears pooled database attachments on host disposal and schema drops so metadata locks do not leak
/// across hosts (R57), runs <see cref="OnOpen"/> initializers, and provides redaction and probe helpers.
/// </summary>
public sealed class FirebirdConnector : IRelationalConnector, IDisposable, IAsyncDisposable
{
    private const int IscIoError = 335544344;
    private const int DefaultPageSize = 16_384;

    private readonly RouteHolder<RouteState> _holder;
    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);
    private int _disposed;

    public FirebirdConnector(IHostEnvironment? _ = null, TimeProvider? time = null)
    {
        _holder = new RouteHolder<RouteState>(
            OpenRouteState,
            capacity: 32,
            time: time ?? TimeProvider.System);
    }

    /// <summary>Opens an <see cref="FbConnection"/> for <paramref name="route"/> according to <paramref name="use"/>.</summary>
    public async ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        var builder = Build(route.ConnectionString);
        if (use == ConnectionUse.Shared)
        {
            await using var lease = await _holder.Rent(builder.ConnectionString, ct).ConfigureAwait(false);
            var connection = new FbConnection(lease.Value.ConnectionString);
            return await OpenAndInitialize(connection, route, builder.ConnectionTimeout, ct).ConfigureAwait(false);
        }

        builder.Pooling = false;
        if (use == ConnectionUse.ReadOnly)
            builder.ConnectionTimeout = Math.Min(builder.ConnectionTimeout > 0 ? builder.ConnectionTimeout : 5, 5);
        var dedicated = new FbConnection(builder.ConnectionString);
        return await OpenAndInitialize(dedicated, route, builder.ConnectionTimeout, ct).ConfigureAwait(false);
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

    public ValueTask<DbTransaction> BeginTransaction(DbConnection connection, bool immediate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (!immediate)
            return connection.BeginTransactionAsync(ct);

        var options = new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Concurrency | FbTransactionBehavior.Write | FbTransactionBehavior.Wait,
            WaitTimeout = TimeSpan.FromSeconds(30)
        };
        return BeginWithOptions((FbConnection)connection, options, ct);
    }

    public ValueTask<DbTransaction> BeginReadOnlyTransaction(DbConnection connection, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var options = new FbTransactionOptions
        {
            TransactionBehavior = FbTransactionBehavior.Concurrency | FbTransactionBehavior.Read,
            WaitTimeout = TimeSpan.FromSeconds(5)
        };
        return BeginWithOptions((FbConnection)connection, options, ct);
    }

    /// <summary>Creates an un-opened <see cref="FbConnection"/> from a connection string or <c>firebird://</c> URI.</summary>
    public FbConnection CreateConnection(string connectionString, bool unpooled = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = Build(connectionString);
        if (unpooled) builder.Pooling = false;
        return new FbConnection(builder.ConnectionString);
    }

    /// <summary>Normalizes a key-value connection string or <c>firebird://</c> URI into builder form.</summary>
    public static FbConnectionStringBuilder Build(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Constants.Service, StringComparison.OrdinalIgnoreCase))
        {
            try { return new FbConnectionStringBuilder(value); }
            catch (ArgumentException error)
            {
                throw new ArgumentException(
                    "The Firebird connection string is neither a valid FirebirdClient key-value string nor a firebird:// URI.",
                    nameof(value), error);
            }
        }
        if (string.IsNullOrWhiteSpace(uri.Host))
            throw new ArgumentException("A Firebird connection URI requires a host.", nameof(value));

        var builder = new FbConnectionStringBuilder
        {
            DataSource = uri.Host,
            Port = uri.Port > 0 ? uri.Port : 3050,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.Length > 1 ? uri.AbsolutePath[1..] : string.Empty)
        };
        var user = uri.UserInfo.Split(':', 2);
        if (user.Length > 0 && user[0].Length > 0) builder.UserID = Uri.UnescapeDataString(user[0]);
        if (user.Length > 1) builder.Password = Uri.UnescapeDataString(user[1]);

        foreach (var item in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2);
            var key = Uri.UnescapeDataString(pair[0]);
            var option = pair.Length == 1 ? "true" : Uri.UnescapeDataString(pair[1]);
            try { builder[key] = option; }
            catch (ArgumentException error)
            {
                throw new ArgumentException(
                    $"Firebird connection URI option '{key}' is not recognized. Use a FirebirdClient connection-string keyword.",
                    nameof(value), error);
            }
        }
        return builder;
    }

    /// <summary>Canonical unit-of-work key for a Firebird route.</summary>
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
            var safe = new FbConnectionStringBuilder
            {
                DataSource = builder.DataSource,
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

    /// <summary>Clears any idle pooled Firebird attachments for <paramref name="connectionString"/> so DDL drops do not lock.</summary>
    public static void ClearPool(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString) ||
            string.Equals(connectionString.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            var builder = Build(connectionString);
            if (!builder.Pooling) return;
            using var connection = new FbConnection(builder.ConnectionString);
            FbConnection.ClearPool(connection);
        }
        catch (Exception ex) when (ex is ArgumentException or FbException or InvalidOperationException)
        {
        }
    }

    /// <summary>Creates the Firebird database file named by <paramref name="connectionString"/>.</summary>
    public static void CreateDatabase(string connectionString) =>
        FbConnection.CreateDatabase(Build(connectionString).ConnectionString, pageSize: DefaultPageSize, forcedWrites: true, overwrite: false);

    /// <summary>Returns whether the database named by <paramref name="connectionString"/> exists on the server.</summary>
    public static async Task<bool> DatabaseExists(string connectionString, CancellationToken ct = default)
    {
        var builder = Build(connectionString);
        builder.Pooling = false;
        builder.ConnectionTimeout = Math.Min(builder.ConnectionTimeout > 0 ? builder.ConnectionTimeout : 5, 5);
        await using var connection = new FbConnection(builder.ConnectionString);
        try
        {
            await OpenCancellable(connection, builder.ConnectionTimeout, ct).ConfigureAwait(false);
            return true;
        }
        catch (FbException error) when (IsDatabaseAbsent(error))
        {
            return false;
        }
    }

    /// <summary>
    /// Server-reach probe without requiring the target database file (RL13): verifies Firebird answers and
    /// credentials authenticate even when the database file returns <c>isc_io_error</c> before creation.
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

        FbConnectionStringBuilder builder;
        try
        {
            builder = Build(route);
            builder.Pooling = false;
            builder.ConnectionTimeout = Math.Min(builder.ConnectionTimeout > 0 ? builder.ConnectionTimeout : 5, 5);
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
            await using var connection = new FbConnection(builder.ConnectionString);
            await OpenCancellable(connection, builder.ConnectionTimeout, ct).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1 FROM RDB$DATABASE";
            var answer = Convert.ToInt32(await command.ExecuteScalarAsync(ct).WaitAsync(ct).ConfigureAwait(false));
            return answer == 1
                ? ProbeResult.Reached("Firebird answered a read-only query.")
                : ProbeResult.Failed(
                    AdapterReason.Unreachable,
                    "Firebird answered the probe query unexpectedly.",
                    "Point this route at a Firebird server.");
        }
        catch (FbException error) when (IsDatabaseAbsent(error))
        {
            return ProbeResult.Reached("Firebird answered; its database does not exist yet and is created on first use.");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe did not answer in the time given.",
                $"Ensure {dialect.ProviderName} is running and reachable at '{DisplayRoute(route)}'.");
        }
        catch (TimeoutException)
        {
            return ProbeResult.Failed(
                AdapterReason.Unreachable,
                $"{dialect.ProviderName} probe timed out.",
                $"Ensure {dialect.ProviderName} is running and reachable at '{DisplayRoute(route)}'.");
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

    internal static bool IsDatabaseAbsent(FbException error) =>
        error.ErrorCode == IscIoError ||
        error.Errors.Cast<FbError>().Any(static item => item.Number == IscIoError);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _holder.Dispose();
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<DbConnection> OpenAndInitialize(
        FbConnection connection,
        RelationalRoute route,
        int timeoutSeconds,
        CancellationToken ct)
    {
        try
        {
            await OpenCancellable(connection, timeoutSeconds, ct).ConfigureAwait(false);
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

    private static async Task OpenCancellable(FbConnection connection, int timeoutSeconds, CancellationToken ct)
    {
        using var timeoutCts = timeoutSeconds > 0
            ? new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds))
            : null;
        using var linkedCts = timeoutCts is not null
            ? CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token)
            : null;
        var effectiveCt = linkedCts?.Token ?? ct;

        await using var registration = effectiveCt.Register(static state =>
        {
            // Dispose on the ThreadPool so internal FirebirdClient handshake locks never block the timer/cancellation callback.
            ThreadPool.UnsafeQueueUserWorkItem(static c =>
            {
                try { c.Dispose(); }
                catch { }
            }, (FbConnection)state!, preferLocal: false);
        }, connection);

        try
        {
            await Task.Run(() => connection.OpenAsync(effectiveCt), CancellationToken.None)
                .WaitAsync(effectiveCt)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && timeoutCts?.IsCancellationRequested == true)
        {
            throw new TimeoutException($"Opening Firebird connection timed out after {timeoutSeconds}s.");
        }
    }

    private static async ValueTask<DbTransaction> BeginWithOptions(
        FbConnection connection,
        FbTransactionOptions options,
        CancellationToken ct) =>
        await connection.BeginTransactionAsync(options, ct).ConfigureAwait(false);

    private static ValueTask<RouteState> OpenRouteState(string key, CancellationToken ct) =>
        ValueTask.FromResult(new RouteState(key));

    private sealed class RouteState(string connectionString) : IDisposable
    {
        public string ConnectionString { get; } = connectionString;
        public void Dispose() => ClearPool(ConnectionString);
    }
}
