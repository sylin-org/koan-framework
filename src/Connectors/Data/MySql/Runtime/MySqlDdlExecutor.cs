using System.Data.Common;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// How MySQL executes schema changes over an ambient unit connection or a dedicated unpooled connection via
/// <see cref="MySqlRelationalConnector"/> and <see cref="RelationalTransactionManager"/>.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class MySqlDdlExecutor(
    RelationalRoute route,
    MySqlRelationalConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private const int DuplicateKeyNameError = 1061;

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

    public async Task RebuildProjection(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default)
    {
        var dataType = await ColumnDataType(table, column.Name, ct).ConfigureAwait(false);
        var forceUniqueString = string.Equals(dataType, "varchar", StringComparison.OrdinalIgnoreCase);
        await Execute(
            $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {((MySqlProvider)dialect).ColumnDefinition(column, forceUniqueString)}",
            ct).ConfigureAwait(false);
    }

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var ddl = (IRelationalDdl)dialect;
        if (replace)
        {
            var drop = ddl.DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await Execute(drop.Text, ct).ConfigureAwait(false);
        }

        if (index.Unique)
        {
            foreach (var part in index.Parts)
            {
                var column = MySqlProvider.ResolveColumn(table, part);
                if (column.IsProjected && MySqlProvider.IsStringLike(column.ClrType))
                {
                    var dataType = await ColumnDataType(table, column.Name, ct).ConfigureAwait(false);
                    if (string.Equals(dataType, "longtext", StringComparison.OrdinalIgnoreCase))
                    {
                        await Execute(
                            $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {((MySqlProvider)dialect).ColumnDefinition(column, forceUniqueString: true)}",
                            ct).ConfigureAwait(false);
                    }
                }
            }
        }

        try
        {
            await Execute(ddl.CreateIndex(table, index).Text, ct).ConfigureAwait(false);
        }
        catch (MySqlConnector.MySqlException error) when (!replace && error.Number == DuplicateKeyNameError)
        {
            // Another replica created the same index concurrently.
        }
    }

    public Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        Execute(((IRelationalDdl)dialect).DropIndex(table, index).Text, ct);

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var column = dialect.QuoteIdent(MySqlLexical.ColumnName);
        if (replace && await HasLexicalColumn(table, ct).ConfigureAwait(false))
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN {column}", ct).ConfigureAwait(false);

        if (!await HasLexicalColumn(table, ct).ConfigureAwait(false))
        {
            await Execute(
                $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} LONGTEXT " +
                $"GENERATED ALWAYS AS ({MySqlLexical.Text(dialect, lexical)}) STORED",
                ct).ConfigureAwait(false);
        }

        if (!await HasFullTextIndex(table, lexical.Name, ct).ConfigureAwait(false))
        {
            await Execute(
                $"CREATE FULLTEXT INDEX {dialect.QuoteIdent(lexical.Name)} ON {Qualify(table)} ({column})",
                ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default) =>
        await HasLexicalColumn(table, ct).ConfigureAwait(false) &&
        await HasFullTextIndex(table, lexical.Name, ct).ConfigureAwait(false);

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

    private async Task<bool> HasLexicalColumn(RelationalTableDefinition table, CancellationToken ct)
    {
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        var dbParam = command.CreateParameter();
        dbParam.ParameterName = "database";
        dbParam.Value = table.Schema;
        command.Parameters.Add(dbParam);
        var tableParam = command.CreateParameter();
        tableParam.ParameterName = "table";
        tableParam.Value = table.Name;
        command.Parameters.Add(tableParam);
        var colParam = command.CreateParameter();
        colParam.ParameterName = "column";
        colParam.Value = MySqlLexical.ColumnName;
        command.Parameters.Add(colParam);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private async Task<bool> HasFullTextIndex(RelationalTableDefinition table, string indexName, CancellationToken ct)
    {
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT index_type
              FROM information_schema.statistics
             WHERE table_schema = @database AND table_name = @table AND index_name = @name
             LIMIT 1
            """;
        var dbParam = command.CreateParameter();
        dbParam.ParameterName = "database";
        dbParam.Value = table.Schema;
        command.Parameters.Add(dbParam);
        var tableParam = command.CreateParameter();
        tableParam.ParameterName = "table";
        tableParam.Value = table.Name;
        command.Parameters.Add(tableParam);
        var nameParam = command.CreateParameter();
        nameParam.ParameterName = "name";
        nameParam.Value = indexName;
        command.Parameters.Add(nameParam);
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is string type && string.Equals(type, "FULLTEXT", StringComparison.OrdinalIgnoreCase);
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

    private async Task<string?> ColumnDataType(RelationalTableDefinition table, string columnName, CancellationToken ct)
    {
        var (connection, transaction) = await Session(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT data_type
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        var dbParam = command.CreateParameter();
        dbParam.ParameterName = "database";
        dbParam.Value = table.Schema;
        command.Parameters.Add(dbParam);
        var tableParam = command.CreateParameter();
        tableParam.ParameterName = "table";
        tableParam.Value = table.Name;
        command.Parameters.Add(tableParam);
        var colParam = command.CreateParameter();
        colParam.ParameterName = "column";
        colParam.Value = columnName;
        command.Parameters.Add(colParam);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private string Qualify(RelationalTableDefinition table) =>
        $"{dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(table.Name)}";
}
