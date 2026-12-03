using System.Runtime.CompilerServices;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapter.Sqlite.Infrastructure;
using Koan.Cache.Adapter.Sqlite.Options;
using Koan.Core;
using Koan.Core.Routes;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Cache.Adapter.Sqlite.Stores;

/// <summary>
/// Persistent local <see cref="ICacheStore"/> over SQLite: one table of records, each with the instant it is removed
/// at, and a tag table that cascades with its record (<see cref="ITagIndex"/>). Referencing this adapter elects it
/// over the built-in memory provider for the Local tier.
/// </summary>
[ProviderPriority(Constants.ProviderPriority)]
public sealed class SqliteCacheStore : ICacheStore, ITagIndex, IDisposable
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

    private readonly ILogger<SqliteCacheStore> _logger;
    private readonly LocalRoute _route;
    private readonly string _connectionString;
    private readonly object _initLock = new();
    private bool _initialized;

    public SqliteCacheStore(IOptions<SqliteCacheOptions> options, ILogger<SqliteCacheStore> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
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

    public void Dispose()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }

    private async Task<SqliteConnection> Open(CancellationToken ct)
    {
        EnsureInitialized();
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        return connection;
    }

    private void EnsureInitialized()
    {
        if (_initialized) return;
        lock (_initLock)
        {
            if (_initialized) return;
            _route.EnsureDirectory(isFile: true);
            using var connection = new SqliteConnection(_connectionString);
            connection.Open();
            using (var schema = connection.CreateCommand())
            {
                schema.CommandText = CreateSchemaSql;
                schema.ExecuteNonQuery();
            }

            using (var wal = connection.CreateCommand())
            {
                wal.CommandText = "PRAGMA journal_mode=WAL;";
                wal.ExecuteNonQuery();
            }

            _logger.LogDebug("SQLite cache database initialized at {DatabasePath}", _route.Path);
            _initialized = true;
        }
    }

    private static object Ticks(CacheDeadline? removeAt) => removeAt is { } deadline ? deadline.At.UtcTicks : DBNull.Value;
}
