using System.Data.Common;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Relational.Orchestration;

/// <summary>
/// Session executing relational catalog inspection, DDL statements, and <c>__koan_store</c> stamps for
/// <see cref="IRelationalSchemaOrchestrator"/>.
/// </summary>
public interface IRelationalDdlSession : IAsyncDisposable
{
    Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default);
    Task Create(RelationalTableDefinition table, CancellationToken ct = default);
    Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default);

    Task RebuildProjection(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        throw new NotSupportedException($"Projected column '{column.Name}' on {table} cannot be rebuilt on this store.");

    Task CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index, bool replace = false, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task DropIndex(RelationalTableDefinition table, IndexName index, CancellationToken ct = default) =>
        Task.CompletedTask;

    Task CreateLexicalIndex(RelationalTableDefinition table, RelationalLexicalDefinition lexical, bool replace = false, CancellationToken ct = default) =>
        throw new NotSupportedException($"Lexical index '{lexical.Name}' on {table} is not supported by this store.");

    Task<bool> HasLexicalIndex(RelationalTableDefinition table, RelationalLexicalDefinition lexical, CancellationToken ct = default) =>
        Task.FromResult(false);

    Task<IReadOnlyDictionary<string, string>?> ReadStamps(string schema, IReadOnlyList<string> slots, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, string>?>(null);

    Task WriteStamp(string schema, string slot, string stamp, CancellationToken ct = default) =>
        Task.CompletedTask;

    ValueTask IAsyncDisposable.DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// Single layer-owned DDL session orchestrating connection lifecycle, ambient unit reuse, directory creation,
/// optional exclusive transactions, and serialization over <see cref="IRelationalConnector"/> and
/// <see cref="IRelationalDdl"/> (Rel §2).
/// </summary>
internal sealed class RelationalDdlSession : IRelationalDdlSession
{
    private readonly RelationalRoute _route;
    private readonly IRelationalConnector _connector;
    private readonly RelationalTransactionManager _transactions;
    private readonly IRelationalDialect _dialect;
    private readonly IRelationalDdl _ddl;

    private DbConnection? _writer;
    private DbTransaction? _writerTransaction;
    private bool _ownsWriter;

    public RelationalDdlSession(
        RelationalRoute route,
        IRelationalConnector connector,
        RelationalTransactionManager transactions,
        IRelationalDialect dialect)
    {
        _route = route ?? throw new ArgumentNullException(nameof(route));
        _connector = connector ?? throw new ArgumentNullException(nameof(connector));
        _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
        _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        _ddl = dialect as IRelationalDdl
            ?? throw new InvalidOperationException($"Dialect '{dialect.GetType().Name}' must implement {nameof(IRelationalDdl)}.");
    }

    public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default) =>
        Read((conn, tx, token) => _ddl.Describe(conn, table, tx, token), fallbackOnMissing: null, ct);

    public Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var statements = _ddl.CreateTable(table);
        return Write(async (conn, tx, token) =>
        {
            foreach (var statement in statements)
            {
                await using var command = conn.CreateCommand();
                command.Transaction = tx;
                command.CommandText = statement.Text;
                await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            }
        }, wrapImmediate: false, ct);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Write((conn, tx, token) => _ddl.ExecuteAddColumn(conn, tx, table, column, token), wrapImmediate: true, ct);

    public Task RebuildProjection(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Write((conn, tx, token) => _ddl.ExecuteRebuildProjection(conn, tx, table, column, token), wrapImmediate: true, ct);

    public Task CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index, bool replace = false, CancellationToken ct = default) =>
        Write((conn, tx, token) => _ddl.ExecuteCreateIndex(conn, tx, _route, table, index, replace, token), wrapImmediate: true, ct);

    public Task DropIndex(RelationalTableDefinition table, IndexName index, CancellationToken ct = default) =>
        Write((conn, tx, token) => _ddl.ExecuteDropIndex(conn, tx, _route, table, index, token), wrapImmediate: true, ct);

    public Task CreateLexicalIndex(RelationalTableDefinition table, RelationalLexicalDefinition lexical, bool replace = false, CancellationToken ct = default) =>
        Write((conn, tx, token) => _ddl.ExecuteCreateLexicalIndex(conn, tx, table, lexical, replace, token), wrapImmediate: true, ct);

    public Task<bool> HasLexicalIndex(RelationalTableDefinition table, RelationalLexicalDefinition lexical, CancellationToken ct = default) =>
        Read((conn, tx, token) => _ddl.HasLexicalIndex(conn, tx, table, lexical, token), fallbackOnMissing: false, ct);

    public Task<IReadOnlyDictionary<string, string>?> ReadStamps(string schema, IReadOnlyList<string> slots, CancellationToken ct = default) =>
        Read(
            async (conn, tx, token) => (IReadOnlyDictionary<string, string>?)await RelationalStampStore.ReadStamps(
                conn, tx, _dialect, _ddl, schema, slots, token).ConfigureAwait(false),
            fallbackOnMissing: new Dictionary<string, string>(StringComparer.Ordinal),
            ct);

    public Task WriteStamp(string schema, string slot, string stamp, CancellationToken ct = default) =>
        Write(
            (conn, tx, token) => RelationalStampStore.WriteStamp(conn, tx, _dialect, _ddl, schema, slot, stamp, token),
            wrapImmediate: true,
            ct);

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    private async Task<T> Read<T>(
        Func<DbConnection, DbTransaction?, CancellationToken, Task<T>> action,
        T fallbackOnMissing,
        CancellationToken ct)
    {
        if (_transactions.CurrentUnit(_route.UnitKey) is { } unit)
        {
            if (!_ddl.CatchMissingStoreOnRead)
                return await action(unit.Connection, unit.Transaction, ct).ConfigureAwait(false);
            try
            {
                return await action(unit.Connection, unit.Transaction, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (_ddl.IsMissingStoreError(error))
            {
                return fallbackOnMissing;
            }
        }

        if (_ddl.ReadDdlConnectionUse == ConnectionUse.ReadOnly)
        {
            DbConnection? owned = null;
            try
            {
                owned = await _connector.Open(_route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (_ddl.IsMissingStoreError(error))
            {
                if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
                return fallbackOnMissing;
            }

            await using var _ = owned;
            if (!_ddl.CatchMissingStoreOnRead)
                return await action(owned, null, ct).ConfigureAwait(false);
            try
            {
                return await action(owned, null, ct).ConfigureAwait(false);
            }
            catch (Exception error) when (_ddl.IsMissingStoreError(error))
            {
                return fallbackOnMissing;
            }
        }

        DbConnection connection;
        try
        {
            connection = await EnsureWriter(ensureDirectory: false, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (_ddl.IsMissingStoreError(error))
        {
            return fallbackOnMissing;
        }

        if (!_ddl.CatchMissingStoreOnRead)
            return await action(connection, _writerTransaction, ct).ConfigureAwait(false);
        try
        {
            return await action(connection, _writerTransaction, ct).ConfigureAwait(false);
        }
        catch (Exception error) when (_ddl.IsMissingStoreError(error))
        {
            return fallbackOnMissing;
        }
    }

    private async Task Write(
        Func<DbConnection, DbTransaction?, CancellationToken, Task> action,
        bool wrapImmediate,
        CancellationToken ct)
    {
        if (_transactions.CurrentUnit(_route.UnitKey) is { } unit)
        {
            await action(unit.Connection, unit.Transaction, ct).ConfigureAwait(false);
            return;
        }

        var gate = _ddl.SerializationGate;
        if (gate is not null) await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var connection = await EnsureWriter(ensureDirectory: true, ct).ConfigureAwait(false);
            if (!wrapImmediate || !_ddl.WrapWritesInImmediateTransaction || _writerTransaction is not null)
            {
                await action(connection, _writerTransaction, ct).ConfigureAwait(false);
                return;
            }

            await using var transaction = await _connector.BeginTransaction(connection, immediate: true, ct).ConfigureAwait(false);
            _writerTransaction = transaction;
            try
            {
                await action(connection, transaction, ct).ConfigureAwait(false);
                await transaction.CommitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                _writerTransaction = null;
            }
        }
        finally
        {
            gate?.Release();
        }
    }

    private async Task<DbConnection> EnsureWriter(bool ensureDirectory, CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (_transactions.CurrentUnit(_route.UnitKey) is { } unit)
        {
            _writerTransaction = unit.Transaction;
            _ownsWriter = false;
            return _writer = unit.Connection;
        }

        if (ensureDirectory &&
            _route.StorageLifecycle == StorageLifecycle.Managed &&
            _route.Access == DataSourceAccess.ReadWrite &&
            _route.Local is { IsInMemory: false } local)
        {
            local.EnsureDirectory(isFile: true);
        }

        var connection = await _connector.Open(_route, _ddl.WriteDdlConnectionUse, ct).ConfigureAwait(false);
        _ownsWriter = true;
        return _writer = connection;
    }
}
