using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer.Runtime;

/// <summary>
/// How SQL Server executes schema changes over an open connection or ambient transaction.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class SqlServerDdlExecutor(
    SqlConnection connection,
    IRelationalDialect dialect,
    SqlTransaction? transaction = null) : IRelationalDdlExecutor
{
    private SqlCommand CreateCommand(string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default) =>
        ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct);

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
            $"WHERE name = N'{Literal(index.Name)}' AND object_id = OBJECT_ID(N'{Identifier(table)}')) {create}",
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
        CancellationToken ct = default) =>
        await RelationalStampStore.ReadStamps(
            connection,
            transaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slots,
            ct).ConfigureAwait(false);

    public Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default) =>
        RelationalStampStore.WriteStamp(
            connection,
            transaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slot,
            stamp,
            ct);

    private async Task Execute(string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Literal(string value) => value.Replace("'", "''", StringComparison.Ordinal);

    private static string Identifier(RelationalTableDefinition table) =>
        Literal($"{SqlServerProvider.QuoteIdentifier(table.Schema)}.{SqlServerProvider.QuoteIdentifier(table.Name)}");
}
