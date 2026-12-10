using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Koan.Core;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.Sqlite.Infrastructure;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.Sqlite;

/// <summary>
/// Published SQLite <see cref="IRelationalConnector"/> (Rel §2, §5; RL7): owns per-route normalized connection
/// strings and in-memory <c>LocalRoute</c> keeper leases through Core's <see cref="RouteHolder{TClient}"/>, applies
/// the configured connection posture on open, and runs registered <see cref="OnOpen"/> initializers (shared by
/// paired extensions such as SqliteVec).
/// </summary>
public sealed class SqliteConnector : IRelationalConnector, IDisposable, IAsyncDisposable
{
    private const string DefaultLocalPath = "data/koan.sqlite";

    private readonly ILogger<SqliteConnector> _logger;
    private readonly IOptions<SqliteOptions> _options;
    private readonly string _host = Guid.CreateVersion7().ToString("n");
    private readonly string? _contentRoot;
    private readonly RouteHolder<RouteState> _holder;
    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _poolStrings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _journalWarnings = new(StringComparer.Ordinal);
    private int _disposed;

    public SqliteConnector(
        ILogger<SqliteConnector> logger,
        IOptions<SqliteOptions> options,
        IHostEnvironment? environment = null,
        TimeProvider? time = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _contentRoot = environment?.ContentRootPath;
        _holder = new RouteHolder<RouteState>(
            OpenRouteState,
            capacity: Constants.MaximumMemorySources,
            time: time ?? TimeProvider.System);
    }

    /// <summary>Opens a connection for <paramref name="route"/> according to <paramref name="use"/>.</summary>
    public async ValueTask<DbConnection> Open(RelationalRoute route, ConnectionUse use, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        var holderKey = HolderKey(route);
        await using var lease = route.Local is { IsInMemory: true }
            ? null
            : await _holder.Rent(holderKey, ct).ConfigureAwait(false);
        var state = route.Local is { IsInMemory: true }
            ? _holder.Hold(holderKey)
            : lease!.Value;

        var connectionString = use == ConnectionUse.ReadOnly || route.Access == DataSourceAccess.ReadOnly
            ? state.ReadOnlyConnectionString
            : use == ConnectionUse.Dedicated
                ? state.DedicatedConnectionString
                : state.SharedConnectionString;

        var preserveJournalMode = route.PreserveHeader || use == ConnectionUse.ReadOnly;
        var connection = CreatePosturedConnection(connectionString, preserveJournalMode);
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

    /// <summary>Begins a local SQLite transaction (<c>BEGIN IMMEDIATE</c> when <paramref name="immediate"/>).</summary>
    public ValueTask<DbTransaction> BeginTransaction(DbConnection connection, bool immediate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return immediate
            ? ValueTask.FromResult<DbTransaction>(((SqliteConnection)connection).BeginTransaction(deferred: false))
            : connection.BeginTransactionAsync(ct);
    }

    /// <summary>
    /// Resolves connection string, <see cref="LocalRoute"/>, and canonical unit key without opening connections. Published
    /// so a paired store (SqliteVec) addresses the same database, keeper, and posture as the SQLite adapter.
    /// </summary>
    public RelationalRoute ResolveRoute(
        string connectionString,
        string source,
        DataSourceAccess access = DataSourceAccess.ReadWrite,
        StorageLifecycle storageLifecycle = StorageLifecycle.Managed)
    {
        if (!TryBuild(connectionString, out var builder))
        {
            // Defer throwing until Open/Probe runs so GetRepository/node declaration can surface the redacted parse failure cleanly.
            return new RelationalRoute(source, connectionString, $"{source}\n{connectionString}", access, storageLifecycle, Local: null);
        }

        if (IsMemory(builder))
        {
            var normalizedName = MemoryDatabaseName(source, builder);
            var unitKey = StoreIdentity(builder, source) ?? normalizedName;
            return new RelationalRoute(source, connectionString, unitKey, access, storageLifecycle,
                LocalRoute.InMemory(normalizedName));
        }

        if (string.IsNullOrWhiteSpace(builder.DataSource))
        {
            return new RelationalRoute(source, connectionString, connectionString, access, storageLifecycle, Local: null);
        }

        if (IsUri(builder.DataSource))
        {
            var unitKey = StoreIdentity(builder, source) ?? builder.ToString();
            return new RelationalRoute(source, connectionString, unitKey, access, storageLifecycle, Local: null);
        }

        var local = LocalRoute.Of(builder.DataSource, DefaultLocalPath, _contentRoot);
        var identity = StoreIdentity(builder, source) ?? local.Path;
        return new RelationalRoute(source, connectionString, identity, access, storageLifecycle, local);
    }

    private static bool TryBuild(string connectionString, out SqliteConnectionStringBuilder builder)
    {
        try
        {
            builder = new SqliteConnectionStringBuilder(connectionString);
            _ = builder.DataSource;
            _ = builder.Mode;
            return true;
        }
        catch
        {
            builder = null!;
            return false;
        }
    }

    /// <summary>Creates an un-opened connection synchronously for legacy diagnostics/direct read-lane helpers.</summary>
    internal SqliteConnection CreateConnection(
        string connectionString,
        string source,
        bool nonCreating = false,
        bool pooled = true,
        bool preserveJournalMode = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var route = ResolveRoute(connectionString, source);
        var state = _holder.Hold(HolderKey(route));
        var normalized = nonCreating
            ? state.ReadOnlyConnectionString
            : pooled
                ? state.SharedConnectionString
                : state.DedicatedConnectionString;
        return CreatePosturedConnection(normalized, preserveJournalMode || nonCreating);
    }

    /// <summary>The canonical database identity for <paramref name="connectionString"/> and <paramref name="source"/>.</summary>
    internal string? StoreIdentity(string connectionString, string source) =>
        StoreIdentity(Parse(connectionString), source);

    private string? StoreIdentity(SqliteConnectionStringBuilder builder, string source)
    {
        if (IsMemory(builder))
            return Koan.Data.Core.DataSourceRegistry.IdentityOf("memory\n" + source + "\n" + builder);
        if (string.IsNullOrWhiteSpace(builder.DataSource))
            return null;
        return Koan.Data.Core.DataSourceRegistry.IdentityOf(IsUri(builder.DataSource)
            ? "uri\n" + builder.DataSource
            : "file\n" + LocalRoute.Of(builder.DataSource, DefaultLocalPath, _contentRoot).Identity);
    }

    internal string AnchorDataSource(string dataSource)
        => LocalRoute.Of(dataSource, DefaultLocalPath, _contentRoot).Path;

    internal SqliteConnectionStringBuilder Parse(string connectionString)
    {
        try
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            _ = builder.DataSource;
            _ = builder.Mode;
            return builder;
        }
        catch (Exception error)
        {
            _logger.LogWarning("sqlite.connection parse-failed connection={Connection} error={Error}",
                Redactor.DeIdentify(connectionString), Redactor.DeIdentify(error.Message));
            throw;
        }
    }

    internal async ValueTask<bool> ProveDistinct(RelationalRoute first, RelationalRoute second, CancellationToken ct)
    {
        var a = Parse(first.ConnectionString);
        var b = Parse(second.ConnectionString);
        if (IsMemory(a) || IsMemory(b)) return true;
        if (string.IsNullOrWhiteSpace(a.DataSource) || string.IsNullOrWhiteSpace(b.DataSource) ||
            IsUri(a.DataSource) || IsUri(b.DataSource))
            return false;
        var pathA = first.Local?.Path ?? AnchorDataSource(a.DataSource);
        var pathB = second.Local?.Path ?? AnchorDataSource(b.DataSource);
        if (!File.Exists(pathA) || !File.Exists(pathB)) return true;

        await using var holder = await OpenExisting(pathA, ct).ConfigureAwait(false);
        await using var prober = await OpenExisting(pathB, ct).ConfigureAwait(false);
        await Run(holder, "BEGIN IMMEDIATE", ct).ConfigureAwait(false);
        try
        {
            try
            {
                await Run(prober, "BEGIN IMMEDIATE", ct, timeoutSeconds: 1).ConfigureAwait(false);
            }
            catch (SqliteException error) when (error.SqliteErrorCode is Constants.BusyCode or Constants.LockedCode)
            {
                return false;
            }
            await Run(prober, "ROLLBACK", ct).ConfigureAwait(false);
            return true;
        }
        finally
        {
            await Run(holder, "ROLLBACK", CancellationToken.None).ConfigureAwait(false);
        }

        static async Task<SqliteConnection> OpenExisting(string path, CancellationToken ct)
        {
            var connection = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadWrite,
                Pooling = false
            }.ToString());
            try
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);
                return connection;
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        static async Task Run(SqliteConnection connection, string sql, CancellationToken ct, int? timeoutSeconds = null)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            if (timeoutSeconds is { } seconds) command.CommandTimeout = seconds;
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    internal async ValueTask<string?> ReadMarker(RelationalRoute route, SqliteProvider provider, bool create, CancellationToken ct)
    {
        var builder = Parse(route.ConnectionString);
        if (!IsMemory(builder))
        {
            if (string.IsNullOrWhiteSpace(builder.DataSource)) return null;
            if (!IsUri(builder.DataSource))
            {
                var path = route.Local?.Path ?? AnchorDataSource(builder.DataSource);
                if (!File.Exists(path) && !create) return null;
                if (create) route.Local?.EnsureDirectory(isFile: true);
            }
        }

        await using var connection = await Open(route, create ? ConnectionUse.Dedicated : ConnectionUse.ReadOnly, ct)
            .ConfigureAwait(false);
        return await RelationalStampStore.ReadStoreMarker(
            connection,
            transaction: null,
            provider,
            provider,
            "main",
            create,
            ct).ConfigureAwait(false);
    }

    internal static async ValueTask<string?> ReadJournalMode(DbConnection connection, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode";
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    internal static int DriverTimeout(TimeSpan busyTimeout) =>
        (int)Math.Min(int.MaxValue, Math.Ceiling(busyTimeout.TotalSeconds));

    internal static string Spell(SqliteJournalMode mode) => mode.ToString().ToUpperInvariant();
    internal static string Spell(SqliteSynchronous level) => level.ToString().ToUpperInvariant();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _holder.Dispose();
        ClearPools();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        await _holder.DisposeAsync().ConfigureAwait(false);
        ClearPools();
    }

    private void ClearPools()
    {
        foreach (var cs in _poolStrings.Keys)
            SqliteConnection.ClearPool(new SqliteConnection(cs));
        _poolStrings.Clear();
    }

    private ValueTask<RouteState> OpenRouteState(string holderKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sep = holderKey.IndexOf('\n');
        var source = sep >= 0 ? holderKey[..sep] : Constants.DefaultSource;
        var raw = sep >= 0 ? holderKey[(sep + 1)..] : holderKey;

        var builder = Parse(raw);
        if (IsMemory(builder))
        {
            var memName = MemoryDatabaseName(source, builder);
            var memBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = memName,
                Mode = SqliteOpenMode.Memory,
                Cache = SqliteCacheMode.Shared,
                Pooling = false
            };
            var normalizedMem = memBuilder.ToString();
            var keeper = new SqliteConnection(normalizedMem);
            try { keeper.Open(); }
            catch { keeper.Dispose(); throw; }
            return ValueTask.FromResult(new RouteState(normalizedMem, normalizedMem, normalizedMem, keeper));
        }

        if (!string.IsNullOrWhiteSpace(builder.DataSource) && !IsUri(builder.DataSource))
            builder.DataSource = AnchorDataSource(builder.DataSource);

        var shared = builder.ToString();
        _poolStrings.TryAdd(shared, 0);

        var dedicatedBuilder = new SqliteConnectionStringBuilder(shared) { Pooling = false };
        var dedicated = dedicatedBuilder.ToString();

        var readOnlyBuilder = new SqliteConnectionStringBuilder(shared);
        if (!string.IsNullOrWhiteSpace(readOnlyBuilder.DataSource))
            readOnlyBuilder.Mode = SqliteOpenMode.ReadOnly;
        var readOnly = readOnlyBuilder.ToString();
        _poolStrings.TryAdd(readOnly, 0);

        return ValueTask.FromResult(new RouteState(shared, dedicated, readOnly, memoryKeeper: null));
    }

    private SqliteConnection CreatePosturedConnection(string connectionString, bool preserveJournalMode)
    {
        var connection = new SqliteConnection(connectionString);
        connection.DefaultTimeout = DriverTimeout(_options.Value.BusyTimeout);
        connection.StateChange += (sender, change) =>
        {
            if (change.CurrentState == ConnectionState.Open)
                ApplyPosture((SqliteConnection)sender!, preserveJournalMode);
        };
        return connection;
    }

    private void ApplyPosture(SqliteConnection connection, bool preserveJournalMode)
    {
        var posture = _options.Value;
        using (var pragmas = connection.CreateCommand())
        {
            pragmas.CommandText =
                $"PRAGMA busy_timeout = {(int)posture.BusyTimeout.TotalMilliseconds}; " +
                $"PRAGMA synchronous = {Spell(posture.Synchronous)};";
            pragmas.ExecuteNonQuery();
        }

        var builder = Parse(connection.ConnectionString);
        if (IsMemory(builder) || builder.Mode == SqliteOpenMode.ReadOnly || preserveJournalMode) return;
        var requested = Spell(posture.JournalMode);
        using var journal = connection.CreateCommand();
        journal.CommandText = $"PRAGMA journal_mode = {requested}";
        string? actual;
        try
        {
            actual = journal.ExecuteScalar() as string;
        }
        catch (SqliteException error) when (error.SqliteErrorCode == Constants.ReadOnlyCode)
        {
            return;
        }
        if (string.Equals(actual, requested, StringComparison.OrdinalIgnoreCase)) return;
        if (!_journalWarnings.TryAdd(connection.ConnectionString, 0)) return;
        _logger.LogWarning(
            "sqlite.posture journal-mode-refused requested={Requested} actual={Actual} connection={Connection}",
            requested,
            actual,
            Redactor.DeIdentify(connection.ConnectionString));
    }

    private string MemoryDatabaseName(string source, SqliteConnectionStringBuilder builder) =>
        "koan-" + Fingerprint(_host + "\n" + source + "\n" + builder);

    private static string HolderKey(RelationalRoute route) => $"{route.Source}\n{route.ConnectionString}";

    private static bool IsMemory(SqliteConnectionStringBuilder value) =>
        value.Mode == SqliteOpenMode.Memory ||
        string.Equals(value.DataSource, ":memory:", StringComparison.OrdinalIgnoreCase);

    private static bool IsUri(string value) => value.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..24];

    private sealed class RouteState(
        string sharedConnectionString,
        string dedicatedConnectionString,
        string readOnlyConnectionString,
        SqliteConnection? memoryKeeper) : IDisposable
    {
        public string SharedConnectionString { get; } = sharedConnectionString;
        public string DedicatedConnectionString { get; } = dedicatedConnectionString;
        public string ReadOnlyConnectionString { get; } = readOnlyConnectionString;

        public void Dispose() => memoryKeeper?.Dispose();
    }
}
