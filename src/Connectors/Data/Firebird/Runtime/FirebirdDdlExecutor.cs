using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.Firebird.Runtime;

/// <summary>
/// How Firebird executes schema changes over an ambient unit connection or a dedicated unpooled connection via
/// <see cref="FirebirdConnector"/> and <see cref="RelationalTransactionManager"/>, serialized behind
/// <see cref="DdlGate"/> because concurrent transactional DDL deadlocks in Firebird.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class FirebirdDdlExecutor(
    RelationalRoute route,
    FirebirdConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private static readonly SemaphoreSlim DdlGate = new(1, 1);

    private DbConnection? _owned;

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        try
        {
            var (connection, transaction) = await Session(ct).ConfigureAwait(false);
            return await ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
        }
        catch (FbException)
        {
            return null;
        }
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var statements = ((IRelationalDdl)dialect).CreateTable(table);
        await RunDdl(async (connection, transaction, innerCt) =>
        {
            foreach (var statement in statements)
                await Execute(connection, transaction, statement.Text, innerCt).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
    {
        var sql = ((IRelationalDdl)dialect).AddColumn(table, column).Text;
        return RunDdl((connection, transaction, innerCt) => Execute(connection, transaction, sql, innerCt), ct);
    }

    public Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        return RunDdl(async (connection, transaction, innerCt) =>
        {
            var ddl = (IRelationalDdl)dialect;
            var owner = await IndexOwner(connection, transaction, index.Name, innerCt).ConfigureAwait(false);
            if (owner is not null)
            {
                if (!string.Equals(owner, table.Name, StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        $"Index '{index.Name}' for {table} was not created: Firebird index names are database-wide, and " +
                        $"'{index.Name}' already belongs to table '{owner}'.");
                if (!replace) return;

                FirebirdConnector.ClearPool(route.ConnectionString);
                await Execute(
                    connection,
                    transaction,
                    ddl.DropIndex(
                        table,
                        index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text,
                    innerCt).ConfigureAwait(false);
            }

            await Execute(connection, transaction, ddl.CreateIndex(table, index).Text, innerCt).ConfigureAwait(false);
        }, ct);
    }

    public Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default)
    {
        return RunDdl(async (connection, transaction, innerCt) =>
        {
            if (await IndexOwner(connection, transaction, index.Value, innerCt).ConfigureAwait(false) is null)
                return;

            FirebirdConnector.ClearPool(route.ConnectionString);
            await Execute(
                connection,
                transaction,
                ((IRelationalDdl)dialect).DropIndex(table, index).Text,
                innerCt).ConfigureAwait(false);
        }, ct);
    }

    public async Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        try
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
        catch (FbException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    public Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default)
    {
        return RunDdl((connection, transaction, innerCt) =>
            RelationalStampStore.WriteStamp(
                connection,
                transaction,
                dialect,
                (IRelationalDdl)dialect,
                schema,
                slot,
                stamp,
                innerCt), ct);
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

    private async Task RunDdl(Func<DbConnection, DbTransaction?, CancellationToken, Task> action, CancellationToken ct)
    {
        if (transactions.CurrentUnit(route.UnitKey) is { } unit)
        {
            await action(unit.Connection, unit.Transaction, ct).ConfigureAwait(false);
            return;
        }

        await DdlGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (connection, transaction) = await Session(ct).ConfigureAwait(false);
            await action(connection, transaction, ct).ConfigureAwait(false);
        }
        finally
        {
            DdlGate.Release();
        }
    }

    private static async Task<string?> IndexOwner(
        DbConnection connection,
        DbTransaction? transaction,
        string indexName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT TRIM(RDB$RELATION_NAME) FROM RDB$INDICES WHERE TRIM(RDB$INDEX_NAME) = @name";
        var param = command.CreateParameter();
        param.ParameterName = "name";
        param.Value = indexName;
        command.Parameters.Add(param);
        return (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string)?.TrimEnd();
    }

    private static async Task Execute(DbConnection connection, DbTransaction? transaction, string sql, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
