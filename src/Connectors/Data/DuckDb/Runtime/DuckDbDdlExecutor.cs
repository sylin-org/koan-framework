using System.Data.Common;
using DuckDB.NET.Data;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.DuckDb.Runtime;

/// <summary>
/// How DuckDB executes schema changes over a non-creating reader or writer connection via
/// <see cref="DuckDbConnector"/> and <see cref="RelationalTransactionManager"/>.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class DuckDbDdlExecutor(
    RelationalRoute route,
    DuckDbConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private DbConnection? _writer;
    private DbTransaction? _writerTransaction;
    private bool _ownsWriter;

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var unit = transactions.CurrentUnit(route.UnitKey);
        DbConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or DuckDBException)
            {
                if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? unit!.Connection;
        var transaction = unit?.Transaction;
        return await ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute(((IRelationalDdl)dialect).AddColumn(table, column).Text, ct);

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var ddl = (IRelationalDdl)dialect;
        var create = ddl.CreateIndex(table, index).Text;
        if (replace)
        {
            var drop = ddl.DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text;
            await Execute(drop, ct).ConfigureAwait(false);
        }
        await Execute(create, ct).ConfigureAwait(false);
    }

    public Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        Execute(((IRelationalDdl)dialect).DropIndex(table, index).Text, ct);

    public async Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        var unit = transactions.CurrentUnit(route.UnitKey);
        DbConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or IOException or DuckDBException)
            {
                if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false);
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        await using var _ = owned;
        return await RelationalStampStore.ReadStamps(
            owned ?? unit!.Connection,
            unit?.Transaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slots,
            ct).ConfigureAwait(false);
    }

    public async Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await RelationalStampStore.WriteStamp(
            connection,
            _writerTransaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slot,
            stamp,
            ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    private async Task<DbConnection> Writer(CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (transactions.CurrentUnit(route.UnitKey) is { } unit)
        {
            _writerTransaction = unit.Transaction;
            _ownsWriter = false;
            return _writer = unit.Connection;
        }

        if (route.StorageLifecycle == StorageLifecycle.Managed &&
            route.Access == DataSourceAccess.ReadWrite &&
            route.Local is { IsInMemory: false } local)
        {
            local.EnsureDirectory(isFile: true);
        }

        var connection = await connector.Open(route, ConnectionUse.Dedicated, ct).ConfigureAwait(false);
        _ownsWriter = true;
        return _writer = connection;
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = _writerTransaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
