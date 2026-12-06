using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// How a PostgreSQL-wire store executes schema changes over an open connection or ambient transaction.
/// Every index name, drift decision, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class NpgsqlDdlExecutor(
    NpgsqlConnection connection,
    IRelationalDialect dialect,
    bool verifyIndexes = false,
    NpgsqlTransaction? transaction = null)
    : IRelationalDdlExecutor
{
    private NpgsqlCommand CreateCommand(string sql)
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
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await Execute($"{drop.Text}; {create}", ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await Execute(create, ct).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DuplicateTable)
        {
            // A relation/index with this name already exists in the schema (or on this table from a concurrent replica).
            var owner = await IndexOwner(table.Schema, index.Name, ct).ConfigureAwait(false);
            if (verifyIndexes && owner is not null && !string.Equals(owner, table.Name, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Index '{index.Name}' for {table} was not created: PostgreSQL index names are unique per schema, and " +
                    $"'{index.Name}' already belongs to table '{owner}'. Give the index a name unique across the " +
                    "schema's tables, or omit [Index(Name)] so Koan derives one from the table.",
                    error);
            }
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
        var column = dialect.QuoteIdent(NpgsqlLexical.ColumnName);
        if (replace || await HasLexicalColumn(table, ct).ConfigureAwait(false))
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN IF EXISTS {column}", ct).ConfigureAwait(false);

        await Execute(
            $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} tsvector " +
            $"GENERATED ALWAYS AS ({NpgsqlLexical.Vector(dialect, lexical)}) STORED; " +
            $"CREATE INDEX IF NOT EXISTS {dialect.QuoteIdent(lexical.Name)} " +
            $"ON {Qualify(table)} USING GIN ({column})",
            ct).ConfigureAwait(false);
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        if (!await HasLexicalColumn(table, ct).ConfigureAwait(false)) return false;
        await using var command = CreateCommand(
            "SELECT 1 FROM pg_indexes WHERE schemaname = @schema AND tablename = @table AND indexname = @name");
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("name", lexical.Name);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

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

    private async Task<bool> HasLexicalColumn(RelationalTableDefinition table, CancellationToken ct)
    {
        await using var command = CreateCommand("""
            SELECT 1
              FROM pg_attribute AS a
              JOIN pg_class AS c ON c.oid = a.attrelid
              JOIN pg_namespace AS n ON n.oid = c.relnamespace
             WHERE n.nspname = @schema AND c.relname = @table AND a.attname = @column AND NOT a.attisdropped
            """);
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("column", NpgsqlLexical.ColumnName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private async Task<string?> IndexOwner(string schema, string name, CancellationToken ct)
    {
        await using var command = CreateCommand("""
            SELECT t.relname
              FROM pg_class AS c
              JOIN pg_namespace AS n ON n.oid = c.relnamespace
              JOIN pg_index AS i ON i.indexrelid = c.oid
              JOIN pg_class AS t ON t.oid = i.indrelid
             WHERE n.nspname = @schema AND c.relname = @name
             LIMIT 1
            """);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("name", name);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private string Qualify(RelationalTableDefinition table) =>
        $"{dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(table.Name)}";
}
