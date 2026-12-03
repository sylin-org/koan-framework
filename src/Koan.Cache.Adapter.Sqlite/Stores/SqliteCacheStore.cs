using System.Globalization;
using System.Runtime.CompilerServices;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapter.Sqlite.Infrastructure;
using Koan.Cache.Adapter.Sqlite.Options;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Core.Routes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Cache.Adapter.Sqlite.Stores;

/// <summary>
/// Persistent local <see cref="ICacheStore"/> over SQLite: one table of records, each with the instant it is removed
/// at, and a tag table that cascades with its record (<see cref="ITagIndex"/>). A record past its instant stays until
/// the layer's sweep removes it (<see cref="IExpirySweep"/>). Referencing this adapter elects it
/// over the built-in memory provider for the Local tier.
/// </summary>
/// <remarks>
/// The store's node (under the pillar's <c>cache</c> node) opens the file and checks the record tables, then creates
/// what is missing through <see cref="ProvisioningGate"/>; until it is ready the layer does not call the store. A
/// failure is SQLite's own, which <see cref="Failures"/> classifies. The store has no probe: a local file has nothing to
/// reach before it is opened.
/// </remarks>
[ProviderPriority(Constants.ProviderPriority)]
public sealed class SqliteCacheStore : ICacheStore, ITagIndex, IExpirySweep, IDisposable
{
    private const string CreateSchemaSql = """
        CREATE TABLE IF NOT EXISTS cache_records (
            key TEXT PRIMARY KEY,
            record BLOB NOT NULL,
            remove_at INTEGER
        );

        CREATE TABLE IF NOT EXISTS cache_record_tags (
            entry_key TEXT NOT NULL,
            tag TEXT NOT NULL,
            PRIMARY KEY (entry_key, tag),
            FOREIGN KEY (entry_key) REFERENCES cache_records(key) ON DELETE CASCADE
        );

        CREATE INDEX IF NOT EXISTS idx_cache_records_remove_at ON cache_records(remove_at);
        CREATE INDEX IF NOT EXISTS idx_cache_record_tags_tag ON cache_record_tags(tag);
        """;

    // What SQLite's primary result codes mean (core layer 5.8). SQLITE_ERROR from this store's fixed statements means
    // the file no longer holds the record tables.
    private static readonly FailureMap Map = new FailureMap().For<SqliteException>(
        static error => [error.SqliteErrorCode.ToString(CultureInfo.InvariantCulture)],
        ("1", AdapterFailureKind.InvalidResponse),
        ("5", AdapterFailureKind.Transient),
        ("6", AdapterFailureKind.Transient),
        ("7", AdapterFailureKind.Overloaded),
        ("8", AdapterFailureKind.Forbidden),
        ("10", AdapterFailureKind.Unreachable),
        ("11", AdapterFailureKind.InvalidResponse),
        ("13", AdapterFailureKind.Overloaded),
        ("14", AdapterFailureKind.Unreachable),
        ("26", AdapterFailureKind.InvalidResponse));

    private static readonly (string Table, string[] Columns)[] Shape =
    [
        ("cache_records", ["key", "record", "remove_at"]),
        ("cache_record_tags", ["entry_key", "tag"])
    ];

    private readonly ILogger<SqliteCacheStore> _logger;
    private readonly AdapterGraph _graph;
    private readonly LocalRoute _route;
    private readonly string _connectionString;

    public SqliteCacheStore(IOptions<SqliteCacheOptions> options, AdapterGraph graph, ILogger<SqliteCacheStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _route = LocalRoute.Of(options.Value.DatabasePath, Constants.Configuration.DefaultDatabasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = _route.Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true
        }.ToString();
    }

    public string Name => Constants.ProviderId;
    public CacheStorePlacement Placement => CacheStorePlacement.Local;

    /// <inheritdoc />
    public FailureMap Failures => Map;

    /// <inheritdoc />
    public NodeDeclaration Declare(string id) => new(id, "cache")
    {
        Owner = this,
        Route = _route.Path,
        Steps =
        [
            new Step(InitializationTier.Validate, "cache.sqlite.validate", Validate),
            new Step(InitializationTier.Provision, "cache.sqlite.provision", Provision)
        ]
    };

    public async ValueTask<CacheRecord?> Read(CacheKeyName key, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT record, remove_at FROM cache_records WHERE key = @key";
        command.Parameters.AddWithValue("@key", key.Value);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
        var removeAt = reader.IsDBNull(1) ? (DateTimeOffset?)null : new DateTimeOffset(reader.GetInt64(1), TimeSpan.Zero);
        return new CacheRecord((byte[])reader[0], removeAt);
    }

    public async ValueTask Write(CacheKeyName key, ReadOnlyMemory<byte> record, CacheDeadline? removeAt, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO cache_records (key, record, remove_at) VALUES (@key, @record, @remove_at)
            ON CONFLICT(key) DO UPDATE SET record = excluded.record, remove_at = excluded.remove_at
            """;
        command.Parameters.AddWithValue("@key", key.Value);
        command.Parameters.AddWithValue("@record", record.ToArray());
        command.Parameters.AddWithValue("@remove_at", Ticks(removeAt));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask Expire(CacheKeyName key, CacheDeadline? removeAt, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE cache_records SET remove_at = @remove_at WHERE key = @key";
        command.Parameters.AddWithValue("@key", key.Value);
        command.Parameters.AddWithValue("@remove_at", Ticks(removeAt));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async ValueTask<bool> Remove(CacheKeyName key, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cache_records WHERE key = @key";
        command.Parameters.AddWithValue("@key", key.Value);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false) > 0;
    }

    public async ValueTask Index(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CacheDeadline? removeAt, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var transaction = connection.BeginTransaction();
        foreach (var tag in tags)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "INSERT OR IGNORE INTO cache_record_tags (entry_key, tag) VALUES (@key, @tag)";
            command.Parameters.AddWithValue("@key", key.Value);
            command.Parameters.AddWithValue("@tag", tag.Value);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
    }

    public async IAsyncEnumerable<CacheKeyName> Keys(CacheKeyName tag, [EnumeratorCancellation] CancellationToken ct)
    {
        // Read the keys and close the reader first: the caller removes records while it walks them, and the shared
        // cache locks a table another connection is still reading.
        var keys = new List<string>();
        await using (var connection = await Open(ct).ConfigureAwait(false))
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT entry_key FROM cache_record_tags WHERE tag = @tag";
            command.Parameters.AddWithValue("@tag", tag.Value);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false)) keys.Add(reader.GetString(0));
        }

        foreach (var key in keys) yield return new CacheKeyName(key);
    }

    public async ValueTask Unindex(CacheKeyName key, IReadOnlyCollection<CacheKeyName> tags, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        foreach (var tag in tags)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM cache_record_tags WHERE entry_key = @key AND tag = @tag";
            command.Parameters.AddWithValue("@key", key.Value);
            command.Parameters.AddWithValue("@tag", tag.Value);
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    public async ValueTask<int> RemoveExpired(DateTimeOffset now, CancellationToken ct)
    {
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM cache_records WHERE remove_at IS NOT NULL AND remove_at <= @now";
        command.Parameters.AddWithValue("@now", now.UtcTicks);
        return await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private async Task<SqliteConnection> Open(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    // Validate: changes nothing, and pools no connection that would hold the file after Dispose. A file that is not
    // there yet is fine (provision creates it); a table of another shape holds until the configuration changes.
    private async ValueTask<StepVerdict> Validate(CancellationToken ct)
    {
        if (!File.Exists(_route.Path)) return StepVerdict.Fine;
        var readOnly = new SqliteConnectionStringBuilder(_connectionString) { Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
        await using var connection = new SqliteConnection(readOnly);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        foreach (var (table, columns) in Shape)
        {
            var found = await Columns(connection, table, ct).ConfigureAwait(false);
            if (found.Count == 0 || found.SetEquals(columns)) continue;
            return StepVerdict.CouldNot(AdapterReason.Misconfigured,
                $"The cache database holds a '{table}' table of another shape ({string.Join(", ", found.Order(StringComparer.Ordinal))}).",
                "Point Koan:Cache:Adapters:Sqlite:DatabasePath at a new file, or delete this one: it holds only cache records.",
                untilChanged: true);
        }

        return StepVerdict.Fine;
    }

    // Provision: creates the file and the tables that are missing, through the gate.
    private async ValueTask<StepVerdict> Provision(CancellationToken ct)
    {
        var missing = !File.Exists(_route.Path);
        if (!missing)
        {
            await using var existing = await Open(ct).ConfigureAwait(false);
            foreach (var (table, _) in Shape)
                missing |= (await Columns(existing, table, ct).ConfigureAwait(false)).Count == 0;
        }

        // The file is the host's own cache, not shared infrastructure: the store consents (ledger, K4).
        if (missing && !ProvisioningGate.Allows(_graph, consent: true))
            return StepVerdict.CouldNot(AdapterReason.Misconfigured, "The cache database's tables are missing.", ProvisioningGate.Refusal,
                untilChanged: true);

        _route.EnsureDirectory(isFile: true);
        await using var connection = await Open(ct).ConfigureAwait(false);
        await using (var schema = connection.CreateCommand())
        {
            schema.CommandText = CreateSchemaSql;
            await schema.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode=WAL;";
            await wal.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (missing) _logger.LogDebug("SQLite cache database provisioned at {DatabasePath}", _route.Path);
        return StepVerdict.Fine;
    }

    private static async Task<HashSet<string>> Columns(SqliteConnection connection, string table, CancellationToken ct)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT name FROM pragma_table_info('{table}')";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false)) columns.Add(reader.GetString(0));
        return columns;
    }

    private static object Ticks(CacheDeadline? removeAt) => removeAt is { } deadline ? deadline.At.UtcTicks : DBNull.Value;

    private sealed class Step(InitializationTier tier, string id, Func<CancellationToken, ValueTask<StepVerdict>> run)
        : IInitializationStep
    {
        public InitializationTier Tier => tier;

        public int Order => 0;

        public string Id => id;

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => run(ct);
    }
}
