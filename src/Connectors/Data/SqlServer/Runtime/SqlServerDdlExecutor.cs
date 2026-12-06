using System.Data.Common;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.SqlServer.Runtime;

/// <summary>
/// How SQL Server executes schema changes over an ambient unit connection or a dedicated unpooled connection via
/// <see cref="SqlServerConnector"/> and <see cref="RelationalTransactionManager"/>.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class SqlServerDdlExecutor(
    RelationalRoute route,
    SqlServerConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private DbConnection? _owned;

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        return await ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute(((IRelationalDdl)dialect).AddColumn(table, column).Text, ct);

    public Task CreateIndex(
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
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            return Execute($"{drop.Text}; {create}", ct);
        }

        return Execute(
            $"IF NOT EXISTS (SELECT 1 FROM sys.indexes " +
            $"WHERE name = {SqlLiteral.Unicode(index.Name)} AND object_id = OBJECT_ID({SqlLiteral.Unicode(Identifier(table))})) {create}",
            ct);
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
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        return await RelationalStampStore.ReadStamps(
            connection,
            transaction,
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
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        await RelationalStampStore.WriteStamp(
            connection,
            transaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slot,
            stamp,
            ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_owned is null) return;
        await _owned.DisposeAsync().ConfigureAwait(false);
        _owned = null;
    }

    private async ValueTask<(DbConnection Connection, DbTransaction? Transaction)> Session(CancellationToken ct)
    {
        if (transactions.CurrentUnit(route.UnitKey) is { } unit)
            return (unit.Connection, unit.Transaction);
        _owned ??= await connector.Open(route, ConnectionUse.Dedicated, ct).ConfigureAwait(false);
        return (_owned, null);
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Identifier(RelationalTableDefinition table) =>
        $"{SqlServerProvider.QuoteIdentifier(table.Schema)}.{SqlServerProvider.QuoteIdentifier(table.Name)}";
}
