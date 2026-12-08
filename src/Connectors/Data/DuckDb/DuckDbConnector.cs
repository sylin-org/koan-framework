using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using DuckDB.NET.Data;
using Koan.Core;
using Koan.Core.Routes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.DuckDb.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Connector.DuckDb;

/// <summary>
/// Published DuckDB <see cref="IRelationalConnector"/> (Rel §2, §5; RL10): anchors local file routes through Core's
/// <see cref="LocalRoute"/>, holds per-route normalized connection strings and host-private in-memory scratch database
/// keepers through Core's <see cref="RouteHolder{TClient}"/>, validates engine configuration and extension allow-lists
/// consistently across all connections on an instance, and runs registered <see cref="OnOpen"/> initializers.
/// </summary>
public sealed class DuckDbConnector : IRelationalConnector, IDisposable, IAsyncDisposable
{
    private const string DefaultLocalPath = "data/Koan.duckdb";

    private readonly ILogger<DuckDbConnector> _logger;
    private readonly IOptions<DuckDbOptions> _settings;
    private readonly string _host = Guid.CreateVersion7().ToString("n");
    private readonly string? _contentRoot;
    private readonly RouteHolder<RouteState> _holder;
    private readonly ConcurrentDictionary<string, ImmutableArray<Func<DbConnection, CancellationToken, ValueTask>>> _initializers =
        new(StringComparer.Ordinal);
    private int _disposed;

    public DuckDbConnector(
        ILogger<DuckDbConnector> logger,
        IOptions<DuckDbOptions> settings,
        IHostEnvironment? environment = null,
        TimeProvider? time = null)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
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

        if (use == ConnectionUse.ReadOnly && route.Local is { IsInMemory: false } local && !File.Exists(local.Path))
        {
            throw new FileNotFoundException(
                "The DuckDB database does not exist yet and the caller declined creation.",
                local.Path);
        }

        // DuckDB requires byte-identical engine config on every connection to the same file; ReadOnly fences via
        // SQL transaction (BEGIN TRANSACTION READ ONLY) rather than diverging the connection string.
        var connection = CreateValidatedConnection(state.ConnectionString);
        try
        {
            await connection.OpenAsync(ct).ConfigureAwait(false);
            // Once the file exists, the route holds it open: DuckDB then shares the loaded database with every later
            // connection instead of reloading the file's catalog on each open (about 44 ms cold, 3 ms warm).
            if (route.Local is { IsInMemory: false }) state.Keep(() => CreateValidatedConnection(state.ConnectionString));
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

    /// <summary>Creates an un-opened connection using the single normalized engine string for <paramref name="source"/>.</summary>
    public DbConnection CreateConnection(string connectionString, string source, bool nonCreating = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);

        var (stripped, modeMemory, readOnly) = StripSqliteOnlyKeys(connectionString);
        var path = DataSourceOf(stripped);
        string normalized;
        if (IsMemory(path) || modeMemory)
        {
            var holderKey = $"{source}\n{connectionString}";
            var state = _holder.Hold(holderKey);
            return CreateValidatedConnection(state.ConnectionString);
        }

        var local = IsUri(path) ? null : LocalRoute.Of(path, DefaultLocalPath, _contentRoot);
        if (nonCreating && local is not null && !File.Exists(local.Path))
        {
            throw new FileNotFoundException(
                "The DuckDB database does not exist yet and the caller declined creation.",
                local.Path);
        }

        normalized = AppendEngineConfig(local is not null ? ReplaceDataSourcePath(stripped, local.Path) : stripped, _settings.Value, readOnly);
        return CreateValidatedConnection(normalized);
    }

    internal RelationalRoute ResolveRoute(
        string connectionString,
        string source,
        DataSourceAccess access = DataSourceAccess.ReadWrite,
        StorageLifecycle storageLifecycle = StorageLifecycle.Managed)
    {
        var (stripped, modeMemory, _) = StripSqliteOnlyKeys(connectionString);
        var path = DataSourceOf(stripped);
        if (IsMemory(path) || modeMemory)
        {
            var memKey = DataSourceRegistry.IdentityOf($"memory\n{source}\n{stripped}");
            return new RelationalRoute(source, connectionString, memKey, access, storageLifecycle)
            {
                Local = LocalRoute.InMemory($"{source}\n{stripped}")
            };
        }

        if (IsUri(path))
        {
            var uriKey = DataSourceRegistry.IdentityOf($"uri\n{path}");
            return new RelationalRoute(source, connectionString, uriKey, access, storageLifecycle);
        }

        var local = LocalRoute.Of(path, DefaultLocalPath, _contentRoot);
        var fileKey = DataSourceRegistry.IdentityOf($"file\n{local.Path.ToUpperInvariant()}");
        return new RelationalRoute(source, connectionString, fileKey, access, storageLifecycle)
        {
            Local = local
        };
    }

    internal static (string Path, bool IsMemory) DescribeSource(string connectionString)
    {
        var (stripped, modeMemory, _) = StripSqliteOnlyKeys(connectionString);
        var path = DataSourceOf(stripped);
        return (path, modeMemory || IsMemory(path));
    }

    internal string AnchorDataSource(string dataSource)
        => LocalRoute.Of(dataSource, DefaultLocalPath, _contentRoot).Path;

    /// <summary>Strips SQLite-shaped pooling/cache keys before DuckDB sees a connection string (shared with analytics sink).</summary>
    public static string StripLocalKeys(string connectionString)
    {
        var kept = new List<string>();
        foreach (var part in SplitSegments(connectionString))
        {
            var separator = part.IndexOf('=');
            if (separator > 0)
            {
                var key = part[..separator].Trim();
                if (key.Equals("Cache", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Pooling", StringComparison.OrdinalIgnoreCase))
                    continue;
            }
            kept.Add(part);
        }
        return string.Join(';', kept);
    }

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

    private ValueTask<RouteState> OpenRouteState(string holderKey, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var sep = holderKey.IndexOf('\n');
        var source = sep >= 0 ? holderKey[..sep] : Constants.DefaultSource;
        var raw = sep >= 0 ? holderKey[(sep + 1)..] : holderKey;

        var (stripped, modeMemory, readOnly) = StripSqliteOnlyKeys(raw);
        var path = DataSourceOf(stripped);
        var settings = _settings.Value;

        if (IsMemory(path) || modeMemory)
        {
            var key = source + "\n" + stripped;
            var name = "koan-" + Fingerprint(_host + "\n" + key);
            var scratch = Path.Combine(
                string.IsNullOrWhiteSpace(_contentRoot) ? Path.GetTempPath() : _contentRoot,
                ".koan", "tmp", "duckdb", name + ".duckdb");
            var directory = Path.GetDirectoryName(scratch);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);

            var memNormalized = AppendEngineConfig($"Data Source={scratch}", settings, readOnly);
            var keeper = CreateValidatedConnection(memNormalized);
            try { keeper.Open(); }
            catch
            {
                keeper.Dispose();
                TryDelete(scratch);
                throw;
            }
            return ValueTask.FromResult(new RouteState(memNormalized, keeper, scratch));
        }

        var local = IsUri(path) ? null : LocalRoute.Of(path, DefaultLocalPath, _contentRoot);
        var baseCs = local is not null ? ReplaceDataSourcePath(stripped, local.Path) : stripped;
        var normalized = AppendEngineConfig(baseCs, settings, readOnly);
        return ValueTask.FromResult(new RouteState(normalized, memoryKeeper: null, scratchPath: null));
    }

    private DuckDBConnection CreateValidatedConnection(string normalized)
    {
        try
        {
            var builder = new DuckDBConnectionStringBuilder();
            foreach (var part in SplitSegments(normalized))
            {
                var separator = part.IndexOf('=');
                if (separator <= 0)
                    throw new InvalidOperationException($"Unrecognized connection string segment '{part}'.");
                builder[part[..separator].Trim()] = part[(separator + 1)..].Trim();
            }

            var extensions = _settings.Value.Extensions;
            if (extensions is { Count: > 0 })
                return new ExtensionLoadingConnection(normalized, [.. extensions], _settings.Value.AutoInstallExtensions);
            return new DuckDBConnection(normalized);
        }
        catch (Exception error)
        {
            _logger.LogWarning("duckdb.connection parse-failed connection={Connection} error={Error}",
                Redactor.DeIdentify(normalized), Redactor.DeIdentify(error.Message));
            throw;
        }
    }

    private static string ReplaceDataSourcePath(string connectionString, string anchoredPath)
    {
        var replaced = new List<string>();
        var found = false;
        foreach (var part in SplitSegments(connectionString))
        {
            var separator = part.IndexOf('=');
            if (!found && separator > 0)
            {
                var key = part[..separator].Trim();
                if (key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("DataSource", StringComparison.OrdinalIgnoreCase))
                {
                    replaced.Add($"{key}={anchoredPath}");
                    found = true;
                    continue;
                }
            }
            replaced.Add(part);
        }
        return found ? string.Join(';', replaced) : connectionString;
    }

    private static string AppendEngineConfig(string connectionString, DuckDbOptions settings, bool readOnly)
    {
        var parts = new List<string>(5);
        if (readOnly) parts.Add("access_mode=read_only");
        if (!string.IsNullOrWhiteSpace(settings.MemoryLimit)) parts.Add($"memory_limit={settings.MemoryLimit}");
        if (settings.Threads is { } threads) parts.Add($"threads={threads}");
        if (!string.IsNullOrWhiteSpace(settings.ExtensionDirectory)) parts.Add($"extension_directory={settings.ExtensionDirectory}");
        if (!settings.AutoInstallExtensions)
        {
            parts.Add("autoinstall_known_extensions=false");
            parts.Add("autoload_known_extensions=false");
        }
        return parts.Count == 0 ? connectionString : connectionString + ";" + string.Join(';', parts);
    }

    private static string DataSourceOf(string connectionString)
    {
        foreach (var part in SplitSegments(connectionString))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;
            var key = part[..separator].Trim();
            if (key.Equals("Data Source", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("DataSource", StringComparison.OrdinalIgnoreCase))
                return part[(separator + 1)..].Trim();
        }
        return string.Empty;
    }

    private static (string ConnectionString, bool ModeMemory, bool ReadOnly) StripSqliteOnlyKeys(string connectionString)
    {
        var kept = new List<string>();
        var modeMemory = false;
        var readOnly = false;
        foreach (var part in SplitSegments(connectionString))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) { kept.Add(part); continue; }
            var key = part[..separator].Trim();
            var value = part[(separator + 1)..].Trim();
            if (key.Equals("Mode", StringComparison.OrdinalIgnoreCase))
            {
                if (value.Equals("Memory", StringComparison.OrdinalIgnoreCase)) modeMemory = true;
                else if (value.Equals("ReadOnly", StringComparison.OrdinalIgnoreCase)) readOnly = true;
                else kept.Add(part);
                continue;
            }
            if (key.Equals("Cache", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("Pooling", StringComparison.OrdinalIgnoreCase))
                continue;
            kept.Add(part);
        }
        return (string.Join(';', kept), modeMemory, readOnly);
    }

    private static List<string> SplitSegments(string connectionString)
    {
        var segments = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        foreach (var character in connectionString)
        {
            if (character == '"') { inQuotes = !inQuotes; current.Append(character); }
            else if (character == ';' && !inQuotes)
            {
                if (current.Length > 0) segments.Add(current.ToString().Trim());
                current.Clear();
            }
            else current.Append(character);
        }
        if (current.Length > 0) segments.Add(current.ToString().Trim());
        return segments;
    }

    private static string HolderKey(RelationalRoute route) => $"{route.Source}\n{route.ConnectionString}";
    private static bool IsMemory(string path) => string.IsNullOrWhiteSpace(path) || path.Equals(":memory:", StringComparison.OrdinalIgnoreCase);
    private static bool IsUri(string value) => value.Contains("://", StringComparison.Ordinal);

    private static string Fingerprint(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant()[..24];

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private sealed class ExtensionLoadingConnection : DuckDBConnection
    {
        private readonly string[] _extensions;
        private readonly bool _autoInstall;

        public ExtensionLoadingConnection(string connectionString, string[] extensions, bool autoInstall) : base(connectionString)
        {
            _extensions = extensions;
            _autoInstall = autoInstall;
            foreach (var extension in _extensions)
                if (string.IsNullOrWhiteSpace(extension) || !extension.All(c => char.IsLetterOrDigit(c) || c == '_'))
                    throw new InvalidOperationException(
                        $"DuckDB extension name '{extension}' is not a plain identifier. Extensions are declared as names (sqlite_scanner, httpfs, iceberg), not expressions.");
        }

        public override void Open()
        {
            base.Open();
            try { Load(); }
            catch { Dispose(); throw; }
        }

        public override async Task OpenAsync(CancellationToken cancellationToken)
        {
            await base.OpenAsync(cancellationToken).ConfigureAwait(false);
            try { Load(); }
            catch { await DisposeAsync().ConfigureAwait(false); throw; }
        }

        private void Load()
        {
            foreach (var extension in _extensions)
            {
                using var command = CreateCommand();
                try
                {
                    if (_autoInstall)
                    {
                        command.CommandText = $"INSTALL {extension}";
                        command.ExecuteNonQuery();
                    }
                    command.CommandText = $"LOAD {extension}";
                    command.ExecuteNonQuery();
                }
                catch (Exception error)
                {
                    throw new InvalidOperationException(
                        $"DuckDB could not load the declared extension '{extension}': {error.Message}. " +
                        "Pre-install the extension and point Koan:Data:DuckDb:ExtensionDirectory at the binaries, " +
                        "or set Koan:Data:DuckDb:AutoInstallExtensions=true to allow runtime downloads (an air-gap decision).",
                        error);
                }
            }
        }
    }

    /// <summary>
    /// A route's normalized connection string and the connection that keeps its database loaded: an in-memory route's
    /// scratch keeper from the start, a file route's from its first successful open (so a read that declines creation
    /// never creates the file). Disposing the route (host disposal or idle eviction) releases the database.
    /// </summary>
    private sealed class RouteState(
        string connectionString,
        DuckDBConnection? memoryKeeper,
        string? scratchPath) : IDisposable
    {
        private DuckDBConnection? _keeper = memoryKeeper;
        private int _disposed;

        public string ConnectionString { get; } = connectionString;

        public void Keep(Func<DuckDBConnection> create)
        {
            if (Volatile.Read(ref _keeper) is not null || Volatile.Read(ref _disposed) == 1) return;
            var keeper = create();
            try { keeper.Open(); }
            catch
            {
                keeper.Dispose();
                return;
            }
            if (Interlocked.CompareExchange(ref _keeper, keeper, null) is not null)
            {
                keeper.Dispose();
                return;
            }
            // Disposed while opening: whichever side takes the keeper back disposes it, once.
            if (Volatile.Read(ref _disposed) == 1 && Interlocked.CompareExchange(ref _keeper, null, keeper) == keeper)
                keeper.Dispose();
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _disposed, 1);
            Interlocked.Exchange(ref _keeper, null)?.Dispose();
            if (!string.IsNullOrWhiteSpace(scratchPath)) TryDelete(scratchPath);
        }
    }
}
