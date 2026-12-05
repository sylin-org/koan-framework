using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// How a PostgreSQL-wire store spells a schema, a table and a column. Every decision behind these words belongs
/// to the schema orchestrator; this speaks over a connection the repository has already opened, for one schema
/// operation. Connecting here creates nothing, so the repository can open before consent is settled.
/// </summary>
/// <param name="connection">The connection the repository opened for this schema operation.</param>
/// <param name="dialect">The dialect whose read each index expression repeats.</param>
/// <param name="verifyIndexes">
/// PostgreSQL index names are schema-wide and truncated to 63 bytes, so each index is named to fit and each created
/// index is confirmed in the catalog (NK-056, DATA-0146). CockroachDB scopes index names to their table and does not
/// truncate, so it passes false and keeps the names as declared.
/// </param>
/// <param name="partitioned">
/// Whether the table is a partition of its entity, so that a declared index name, shared by every partition table, is
/// qualified to belong to this one.
/// </param>
/// <param name="transaction">Optional transaction to enlist DDL commands in.</param>
internal sealed class NpgsqlDdlExecutor(
    NpgsqlConnection connection,
    IRelationalDialect dialect,
    bool verifyIndexes = false,
    bool partitioned = false,
    NpgsqlTransaction? transaction = null)
    : IRelationalDdlExecutor
{
    private readonly Dictionary<string, string> _claimed = new(StringComparer.Ordinal);

    private NpgsqlCommand CreateCommand(string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default) =>
        dialect is IRelationalDdl ddl
            ? ddl.Describe(connection, table, transaction, ct)
            : NpgsqlDdl.Describe(connection, table, dialect, excludeCockroachRowId: !verifyIndexes, transaction, ct);

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var statements = dialect is IRelationalDdl ddl
            ? ddl.CreateTable(table)
            : NpgsqlDdl.CreateTable(table, dialect);
        foreach (var statement in statements)
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute((dialect is IRelationalDdl ddl ? ddl.AddColumn(table, column) : NpgsqlDdl.AddColumn(table, column, dialect)).Text, ct);

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        var name = verifyIndexes ? NpgsqlIndexNames.Name(table, index, partitioned) : index.Name;
        var effective = verifyIndexes ? NpgsqlIndexNames.Claim(_claimed, table, name) : name;
        // The indexed term is the dialect's own read, so it is the expression queries emit. PostgreSQL uses an
        // expression index only on an exact match, so a spelling of its own here would build an index the
        // planner never chooses. Every cast this dialect produces - boolean, bigint, numeric - is immutable,
        // which is what makes the expression indexable at all.
        var terms = index.Parts.Select(part => part.Path.IsNested
            ? $"({dialect.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType)})"
            : dialect.QuoteIdent(part.Path.Name));
        await Execute(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX IF NOT EXISTS " +
            $"{dialect.QuoteIdent(effective)} ON {Qualify(table)} ({string.Join(", ", terms)})",
            ct).ConfigureAwait(false);
        // IF NOT EXISTS skips on any index of that name in the schema, whatever table or keys it has, so the catalog is
        // asked what the name now holds.
        if (verifyIndexes)
            NpgsqlIndexNames.Verify(table, index, effective, await Catalog(table.Schema, effective, ct).ConfigureAwait(false));
    }

    public async Task<RelationalIndexState?> FindIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        // The catalog lookup is the same one DATA-0142's verification uses, so it is only asked where that holds:
        // PostgreSQL, whose index names are schema-wide.
        if (!verifyIndexes) return null;
        var name = NpgsqlIndexNames.Effective(NpgsqlIndexNames.Name(table, index, partitioned));
        var found = await Catalog(table.Schema, name, ct).ConfigureAwait(false);
        return found.Any(entry => string.Equals(entry.Table, table.Name, StringComparison.Ordinal))
            ? new RelationalIndexState(name, $"DROP INDEX {dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(name)};")
            : null;
    }

    /// <summary>
    /// Adds the stored generated <c>tsvector</c> column and its GIN index (<see cref="NpgsqlLexical"/>), or replaces
    /// the column when its recorded recipe differs from the declaration. The server computes the column for every row
    /// the table already holds, so the index is current as soon as it exists.
    /// </summary>
    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var column = dialect.QuoteIdent(NpgsqlLexical.ColumnName);
        var stamp = NpgsqlLexical.Stamp(dialect, lexical);
        var held = await LexicalStamp(table, ct).ConfigureAwait(false);
        if (held is not null && !string.Equals(held, stamp, StringComparison.Ordinal))
        {
            // Dropping the column drops the index that depends on it; both are built again below.
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN {column}", ct).ConfigureAwait(false);
            held = null;
        }
        if (held is null)
            await Execute(
                $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} tsvector " +
                $"GENERATED ALWAYS AS ({NpgsqlLexical.Vector(dialect, lexical)}) STORED; " +
                $"COMMENT ON COLUMN {Qualify(table)}.{column} IS '{stamp.Replace("'", "''", StringComparison.Ordinal)}'",
                ct).ConfigureAwait(false);
        await Execute(
            $"CREATE INDEX IF NOT EXISTS {dialect.QuoteIdent(NpgsqlLexical.IndexName(table))} " +
            $"ON {Qualify(table)} USING GIN ({column})",
            ct).ConfigureAwait(false);
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var held = await LexicalStamp(table, ct).ConfigureAwait(false);
        if (!string.Equals(held, NpgsqlLexical.Stamp(dialect, lexical), StringComparison.Ordinal)) return false;
        await using var command = CreateCommand(
            "SELECT 1 FROM pg_indexes WHERE schemaname = @schema AND tablename = @table AND indexname = @name");
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("name", NpgsqlLexical.IndexName(table));
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    /// <summary>The recipe recorded on the lexical column, or <see langword="null"/> when the table has no such column.</summary>
    private async Task<string?> LexicalStamp(RelationalTableDefinition table, CancellationToken ct)
    {
        await using var command = CreateCommand("""
            SELECT coalesce(col_description(c.oid, a.attnum), '')
              FROM pg_attribute AS a
              JOIN pg_class AS c ON c.oid = a.attrelid
              JOIN pg_namespace AS n ON n.oid = c.relnamespace
             WHERE n.nspname = @schema AND c.relname = @table AND a.attname = @column AND NOT a.attisdropped
            """);
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("column", NpgsqlLexical.ColumnName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private async Task<IReadOnlyList<NpgsqlIndexNames.CatalogEntry>> Catalog(string schema, string name, CancellationToken ct)
    {
        await using var command = CreateCommand("""
            SELECT t.relname, i.indisunique, i.indnkeyatts
              FROM pg_class AS c
              JOIN pg_namespace AS n ON n.oid = c.relnamespace
              JOIN pg_index AS i ON i.indexrelid = c.oid
              JOIN pg_class AS t ON t.oid = i.indrelid
             WHERE n.nspname = @schema AND c.relname = @name
            """);
        command.Parameters.AddWithValue("schema", schema);
        command.Parameters.AddWithValue("name", name);
        var entries = new List<NpgsqlIndexNames.CatalogEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            entries.Add(new(reader.GetString(0), reader.GetBoolean(1), Convert.ToInt32(reader.GetValue(2))));
        return entries;
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private string Qualify(RelationalTableDefinition table) =>
        $"{dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(table.Name)}";
}
