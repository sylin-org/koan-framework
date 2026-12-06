using System.Data.Common;
using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// Shared Npgsql implementation of <see cref="IRelationalDdl"/> composed by PostgreSQL and CockroachDB providers
/// (Rel §2, §3).
/// </summary>
public static class NpgsqlDdl
{
    private const string CatalogYes = "YES";
    private const string CatalogAlways = "ALWAYS";
    private const string SequenceDefault = "nextval(";
    private const string CockroachRowIdDefault = "unique_rowid()";
    private const string CockroachHiddenRowIdColumn = "rowid";

    public static async Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        IRelationalDialect dialect,
        bool excludeCockroachRowId,
        DbTransaction? transaction = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(dialect);

        var npgsql = (NpgsqlConnection)connection;
        var tx = (NpgsqlTransaction?)transaction;
        await using var command = npgsql.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT c.column_name, c.udt_name, c.is_nullable, c.column_default, c.is_identity, c.is_generated, k.ordinal_position
              FROM information_schema.columns AS c
              LEFT JOIN information_schema.table_constraints AS t
                ON t.table_schema = c.table_schema
               AND t.table_name = c.table_name
               AND t.constraint_type = 'PRIMARY KEY'
              LEFT JOIN information_schema.key_column_usage AS k
                ON k.constraint_name = t.constraint_name
               AND k.table_schema = c.table_schema
               AND k.table_name = c.table_name
               AND k.column_name = c.column_name
             WHERE c.table_schema = @schema AND c.table_name = @table
             ORDER BY c.ordinal_position
            """;
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);

        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        var key = new List<(int Ordinal, string Name)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                var udtName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var nullable = !reader.IsDBNull(2) &&
                               string.Equals(reader.GetString(2), CatalogYes, StringComparison.OrdinalIgnoreCase);
                var defaultValue = reader.IsDBNull(3) ? null : reader.GetString(3);
                if (excludeCockroachRowId &&
                    string.Equals(name, CockroachHiddenRowIdColumn, StringComparison.OrdinalIgnoreCase) &&
                    defaultValue is not null &&
                    defaultValue.Contains(CockroachRowIdDefault, StringComparison.OrdinalIgnoreCase))
                    continue;

                var isIdentity = !reader.IsDBNull(4) &&
                                 string.Equals(reader.GetString(4), CatalogYes, StringComparison.OrdinalIgnoreCase);
                var isProjected = !reader.IsDBNull(5) &&
                                  string.Equals(reader.GetString(5), CatalogAlways, StringComparison.OrdinalIgnoreCase);
                var isGenerated = isIdentity || (defaultValue is not null &&
                    (defaultValue.TrimStart().StartsWith(SequenceDefault, StringComparison.OrdinalIgnoreCase) ||
                     defaultValue.Contains(CockroachRowIdDefault, StringComparison.OrdinalIgnoreCase)));
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: nullable,
                    IsGenerated: isGenerated,
                    IsProjected: isProjected,
                    NativeType: udtName.Length == 0 ? null : udtName)
                {
                    Family = dialect.FamilyOf(udtName),
                    HasDefault = defaultValue is not null
                };
                if (!reader.IsDBNull(6))
                    key.Add((Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture), name));
            }
        }

        if (columns.Count == 0) return null;

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = npgsql.CreateCommand())
        {
            idxCommand.Transaction = tx;
            idxCommand.CommandText = """
                SELECT i.relname
                  FROM pg_index AS x
                  JOIN pg_class AS i ON i.oid = x.indexrelid
                  JOIN pg_class AS t ON t.oid = x.indrelid
                  JOIN pg_namespace AS n ON n.oid = t.relnamespace
                 WHERE n.nspname = @schema AND t.relname = @table AND NOT x.indisprimary
                 ORDER BY i.relname
                """;
            idxCommand.Parameters.AddWithValue("schema", table.Schema);
            idxCommand.Parameters.AddWithValue("table", table.Name);
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                var drop = excludeCockroachRowId
                    ? $"DROP INDEX {Qualify(table, dialect)}@{dialect.QuoteIdent(indexName)};"
                    : $"DROP INDEX {dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(indexName)};";
                indexes.Add(new RelationalIndexState(indexName, drop));
            }
        }

        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            [],
            indexes);
    }

    public static string QualifyTable(RelationalTableDefinition table, IRelationalDialect dialect) =>
        Qualify(table, dialect);

    public static IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table, IRelationalDialect dialect)
    {
        var definitions = table.Columns
            .Select(column => $"{dialect.QuoteIdent(column.Name)} {dialect.StoreType(column)}" +
                              (column.IsIdentity && column.IsGenerated ? " GENERATED BY DEFAULT AS IDENTITY" : string.Empty) +
                              " NOT NULL")
            .ToList();
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(dialect.QuoteIdent))})");
        return
        [
            new SqlStatement($"CREATE SCHEMA IF NOT EXISTS {dialect.QuoteIdent(table.Schema)}"),
            new SqlStatement($"CREATE TABLE IF NOT EXISTS {Qualify(table, dialect)} ({string.Join(", ", definitions)})")
        ];
    }

    public static SqlStatement AddColumn(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        IRelationalDialect dialect) =>
        // Never NOT NULL: a populated table rejects one without a default, and the only columns this store
        // declares NOT NULL arrive with the table itself.
        new($"ALTER TABLE {Qualify(table, dialect)} ADD COLUMN IF NOT EXISTS {dialect.QuoteIdent(column.Name)} {dialect.StoreType(column)}");

    public static SqlStatement CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        IRelationalDialect dialect)
    {
        var terms = index.Parts.Select(part => part.Path.IsNested
            ? $"({dialect.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType)})"
            : dialect.QuoteIdent(part.Path.Name));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX " +
            $"{dialect.QuoteIdent(index.Name)} ON {Qualify(table, dialect)} ({string.Join(", ", terms)})");
    }

    public static SqlStatement DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        IRelationalDialect dialect,
        bool tableScoped) =>
        tableScoped
            ? new SqlStatement($"DROP INDEX IF EXISTS {Qualify(table, dialect)}@{dialect.QuoteIdent(index.Value)}")
            : new SqlStatement($"DROP INDEX IF EXISTS {dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(index.Value)}");

    public static bool IsMissingStoreError(Exception error) =>
        error is PostgresException { SqlState: "3D000" };

    public static async Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        IRelationalDdl ddl,
        IRelationalDialect dialect,
        bool verifyIndexes,
        bool replace,
        CancellationToken ct)
    {
        var npgsql = (NpgsqlConnection)connection;
        var tx = (NpgsqlTransaction?)transaction;
        var create = ddl.CreateIndex(table, index).Text;
        if (replace)
        {
            var drop = ddl.DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await ExecuteSql(npgsql, tx, $"{drop.Text}; {create}", ct).ConfigureAwait(false);
            return;
        }

        try
        {
            await ExecuteSql(npgsql, tx, create, ct).ConfigureAwait(false);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.DuplicateTable)
        {
            // A relation/index with this name already exists in the schema (or on this table from a concurrent replica).
            var owner = await IndexOwner(npgsql, tx, table.Schema, index.Name, ct).ConfigureAwait(false);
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

    public static async Task ExecuteCreateLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        IRelationalDialect dialect,
        bool replace,
        CancellationToken ct)
    {
        var npgsql = (NpgsqlConnection)connection;
        var tx = (NpgsqlTransaction?)transaction;
        var column = dialect.QuoteIdent(NpgsqlLexical.ColumnName);
        if (replace || await HasLexicalColumn(npgsql, tx, table, ct).ConfigureAwait(false))
            await ExecuteSql(npgsql, tx, $"ALTER TABLE {Qualify(table, dialect)} DROP COLUMN IF EXISTS {column}", ct)
                .ConfigureAwait(false);

        await ExecuteSql(
            npgsql,
            tx,
            $"ALTER TABLE {Qualify(table, dialect)} ADD COLUMN {column} tsvector " +
            $"GENERATED ALWAYS AS ({NpgsqlLexical.Vector(dialect, lexical)}) STORED; " +
            $"CREATE INDEX IF NOT EXISTS {dialect.QuoteIdent(lexical.Name)} " +
            $"ON {Qualify(table, dialect)} USING GIN ({column})",
            ct).ConfigureAwait(false);
    }

    public static async Task<bool> HasLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct)
    {
        var npgsql = (NpgsqlConnection)connection;
        var tx = (NpgsqlTransaction?)transaction;
        if (!await HasLexicalColumn(npgsql, tx, table, ct).ConfigureAwait(false)) return false;
        await using var command = CreateCommand(
            npgsql,
            tx,
            "SELECT 1 FROM pg_indexes WHERE schemaname = @schema AND tablename = @table AND indexname = @name");
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("name", lexical.Name);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private static async Task<bool> HasLexicalColumn(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        RelationalTableDefinition table,
        CancellationToken ct)
    {
        await using var command = CreateCommand(conn, tx, """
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

    private static async Task<string?> IndexOwner(
        NpgsqlConnection conn,
        NpgsqlTransaction? tx,
        string schema,
        string name,
        CancellationToken ct)
    {
        await using var command = CreateCommand(conn, tx, """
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

    private static async Task ExecuteSql(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        await using var command = CreateCommand(conn, tx, sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql)
    {
        var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private static string Qualify(RelationalTableDefinition table, IRelationalDialect dialect) =>
        $"{dialect.QuoteIdent(table.Schema)}.{dialect.QuoteIdent(table.Name)}";
}
