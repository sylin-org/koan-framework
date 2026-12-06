using System.Data.Common;
using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.MySql.Runtime;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using MySqlConnector;

namespace Koan.Data.Connector.MySql;

public sealed partial class MySqlProvider : IRelationalDdl
{
    internal const string RequiredEngine = "InnoDB";
    private const int TextKeyPrefix = 255;
    private const int DuplicateKeyNameError = 1061;

    public async Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var mysql = (MySqlConnection)connection;
        var tx = (MySqlTransaction?)transaction;

        string? engine;
        bool isMariaDb;
        await using (var probe = mysql.CreateCommand())
        {
            probe.Transaction = tx;
            probe.CommandText =
                "SELECT engine, VERSION() FROM information_schema.tables " +
                "WHERE table_schema=@database AND table_name=@table LIMIT 1";
            probe.Parameters.AddWithValue("database", table.Schema);
            probe.Parameters.AddWithValue("table", table.Name);
            await using var reader = await probe.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
            engine = Convert.ToString(reader.GetValue(0));
            isMariaDb = (Convert.ToString(reader.GetValue(1)) ?? string.Empty)
                .Contains("MariaDB", StringComparison.OrdinalIgnoreCase);
        }
        if (engine is null) return null;

        await using var command = mysql.CreateCommand();
        command.Transaction = tx;
        // MariaDB implements its JSON alias as LONGTEXT plus an exact json_valid(column) check and
        // reports LONGTEXT through information_schema.columns. Preserve that semantic distinction:
        // an ordinary LONGTEXT must not satisfy a structured mapping merely because its collation matches.
        var jsonAlias = isMariaDb
            ? """
              EXISTS (
                  SELECT 1
                    FROM information_schema.check_constraints AS cc
                   WHERE cc.constraint_schema = c.table_schema
                     AND cc.table_name = c.table_name
                     AND REPLACE(REPLACE(LOWER(cc.check_clause), '`', ''), ' ', '') =
                         CONCAT('json_valid(', LOWER(c.column_name), ')')
              )
              """
            : "FALSE";
        command.CommandText = $"""
            SELECT c.column_name, c.column_type, c.is_nullable,
                   c.character_set_name, c.collation_name, c.extra, pk.ordinal_position,
                   c.column_comment, {jsonAlias} AS is_json_alias,
                   c.column_default, c.data_type, c.generation_expression
              FROM information_schema.columns AS c
              LEFT JOIN information_schema.key_column_usage AS pk
                ON pk.table_schema = c.table_schema
               AND pk.table_name = c.table_name
               AND pk.column_name = c.column_name
               AND pk.constraint_name = 'PRIMARY'
             WHERE c.table_schema = @database AND c.table_name = @table
             ORDER BY c.ordinal_position
            """;
        command.Parameters.AddWithValue("database", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);

        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        var key = new List<(int Ordinal, string Name)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var extra = Convert.ToString(reader.GetValue(5)) ?? string.Empty;
                var name = reader.GetString(0);
                var columnType = reader.GetString(1);
                var isJson = Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture);
                var dataType = reader.IsDBNull(10) ? string.Empty : reader.GetString(10).Trim();
                var generationExpression = reader.IsDBNull(11) ? null : reader.GetString(11);
                var nativeType = isJson
                    ? "json"
                    : Native(
                        columnType,
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.IsDBNull(4) ? null : reader.GetString(4));
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase),
                    IsGenerated: extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                    IsProjected: extra.Contains("stored generated", StringComparison.OrdinalIgnoreCase) ||
                                 extra.Contains("virtual generated", StringComparison.OrdinalIgnoreCase) ||
                                 !string.IsNullOrEmpty(generationExpression),
                    NativeType: nativeType,
                    ProjectionStamp: RelationalProjectionStamp.Parse(reader.IsDBNull(7) ? null : reader.GetString(7)))
                {
                    Family = ClassifyFamily(isJson, columnType, dataType),
                    HasDefault = !reader.IsDBNull(9)
                };
                if (!reader.IsDBNull(6))
                    key.Add((Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture), name));
            }
        }
        if (columns.Count == 0) return null;

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = mysql.CreateCommand())
        {
            idxCommand.Transaction = tx;
            idxCommand.CommandText = """
                SELECT DISTINCT index_name
                  FROM information_schema.statistics
                 WHERE table_schema = @database AND table_name = @table AND index_name <> 'PRIMARY'
                 ORDER BY index_name
                """;
            idxCommand.Parameters.AddWithValue("database", table.Schema);
            idxCommand.Parameters.AddWithValue("table", table.Name);
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                indexes.Add(new RelationalIndexState(indexName, $"DROP INDEX {QuoteIdentifier(indexName)} ON {Qualify(table)};"));
            }
        }

        // The engine is a container fact no neutral column model can carry, and Koan's guarantees here - row
        // locking, transactional DDL rollback - are InnoDB's, not MySQL's in general.
        var incompatible = string.Equals(engine, RequiredEngine, StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<string>()
            : [$"Table {table} must use the {RequiredEngine} engine; found {engine}."];
        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            incompatible,
            indexes);
    }

    public string QualifyTable(RelationalTableDefinition table) =>
        Qualify(table);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table)
    {
        var definitions = table.Columns.Select(column => ColumnDefinition(column)).ToList();
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(QuoteIdentifier))})");
        return
        [
            new SqlStatement(
                $"CREATE TABLE IF NOT EXISTS {Qualify(table)} ({string.Join(", ", definitions)}) ENGINE={RequiredEngine}")
        ];
    }

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        new($"ALTER TABLE {Qualify(table)} ADD COLUMN {ColumnDefinition(column)}");

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index)
    {
        var columns = index.Parts.Select(part => QuotedIndexPart(table, part, index.Unique));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(index.Name)} " +
            $"ON {Qualify(table)} ({string.Join(", ", columns)})");
    }

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        new($"DROP INDEX {QuoteIdentifier(index.Value)} ON {Qualify(table)}");

    public async Task ExecuteRebuildProjection(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default)
    {
        var dataType = await ColumnDataType(connection, transaction, table, column.Name, ct).ConfigureAwait(false);
        var forceUniqueString = string.Equals(dataType, "varchar", StringComparison.OrdinalIgnoreCase);
        await ExecuteNonQuery(
            connection,
            transaction,
            $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {ColumnDefinition(column, forceUniqueString)}",
            ct).ConfigureAwait(false);
    }

    public async Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        if (replace)
        {
            var drop = DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await ExecuteNonQuery(connection, transaction, drop.Text, ct).ConfigureAwait(false);
        }

        if (index.Unique)
        {
            foreach (var part in index.Parts)
            {
                var column = ResolveColumn(table, part);
                if (column.IsProjected && IsStringLike(column.ClrType))
                {
                    var dataType = await ColumnDataType(connection, transaction, table, column.Name, ct).ConfigureAwait(false);
                    if (string.Equals(dataType, "longtext", StringComparison.OrdinalIgnoreCase))
                    {
                        await ExecuteNonQuery(
                            connection,
                            transaction,
                            $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {ColumnDefinition(column, forceUniqueString: true)}",
                            ct).ConfigureAwait(false);
                    }
                }
            }
        }

        try
        {
            await ExecuteNonQuery(connection, transaction, CreateIndex(table, index).Text, ct).ConfigureAwait(false);
        }
        catch (MySqlException error) when (!replace && error.Number == DuplicateKeyNameError)
        {
            // Another replica created the same index concurrently.
        }
    }

    public async Task ExecuteCreateLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var column = QuoteIdentifier(MySqlLexical.ColumnName);
        if (replace && await HasLexicalColumn(connection, transaction, table, ct).ConfigureAwait(false))
            await ExecuteNonQuery(connection, transaction, $"ALTER TABLE {Qualify(table)} DROP COLUMN {column}", ct)
                .ConfigureAwait(false);

        if (!await HasLexicalColumn(connection, transaction, table, ct).ConfigureAwait(false))
        {
            await ExecuteNonQuery(
                connection,
                transaction,
                $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} LONGTEXT " +
                $"GENERATED ALWAYS AS ({MySqlLexical.Text(this, lexical)}) STORED",
                ct).ConfigureAwait(false);
        }

        if (!await HasFullTextIndex(connection, transaction, table, lexical.Name, ct).ConfigureAwait(false))
        {
            await ExecuteNonQuery(
                connection,
                transaction,
                $"CREATE FULLTEXT INDEX {QuoteIdentifier(lexical.Name)} ON {Qualify(table)} ({column})",
                ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> HasLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default) =>
        await HasLexicalColumn(connection, transaction, table, ct).ConfigureAwait(false) &&
        await HasFullTextIndex(connection, transaction, table, lexical.Name, ct).ConfigureAwait(false);

    private static async Task<bool> HasLexicalColumn(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        AddParam(command, "database", table.Schema);
        AddParam(command, "table", table.Name);
        AddParam(command, "column", MySqlLexical.ColumnName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    private static async Task<bool> HasFullTextIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        string indexName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT index_type
              FROM information_schema.statistics
             WHERE table_schema = @database AND table_name = @table AND index_name = @name
             LIMIT 1
            """;
        AddParam(command, "database", table.Schema);
        AddParam(command, "table", table.Name);
        AddParam(command, "name", indexName);
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is string type && string.Equals(type, "FULLTEXT", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<string?> ColumnDataType(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        string columnName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT data_type
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        AddParam(command, "database", table.Schema);
        AddParam(command, "table", table.Name);
        AddParam(command, "column", columnName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private static void AddParam(DbCommand command, string name, object value)
    {
        var param = command.CreateParameter();
        param.ParameterName = name;
        param.Value = value;
        command.Parameters.Add(param);
    }

    private static async Task ExecuteNonQuery(
        DbConnection connection,
        DbTransaction? transaction,
        string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static string QuotedIndexPart(
        RelationalTableDefinition table,
        RelationalIndexPart part,
        bool unique,
        bool forceUniqueString = false)
    {
        var column = ResolveColumn(table, part);
        var name = QuoteIdentifier(column.Name);
        var storeType = StoreTypeFor(
            column,
            forceUniqueString || (unique && column.IsProjected && IsStringLike(column.ClrType)));
        if (storeType is not ("longtext" or "longblob")) return name;
        if (unique)
            throw new NotSupportedException(
                $"MySQL cannot enforce a unique index over unbounded {storeType} column '{column.Name}' on {table} " +
                "without silent prefix truncation.");
        return $"{name}({TextKeyPrefix})";
    }

    internal static RelationalColumnDefinition ResolveColumn(RelationalTableDefinition table, RelationalIndexPart part) =>
        (part.Path.IsNested
            ? table.Columns.FirstOrDefault(value => value.IsProjected && value.ProjectedFrom == part.Path)
            : table.Columns.FirstOrDefault(value =>
                string.Equals(value.Name, part.Path.Name, StringComparison.Ordinal)))
        ?? throw new InvalidOperationException(
            $"Index part '{part.Path}' for {table} has no column to index. A declared index reads a single "
            + "scalar property, which this store either holds physically or projects, so this is a mapping "
            + "the schema owner and this provider disagree about.");

    internal static bool IsStringLike(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        return value == typeof(string) || value.IsEnum;
    }

    internal string ColumnDefinition(RelationalColumnDefinition column, bool forceUniqueString = false)
    {
        if (column.IsProjected)
        {
            var source = column.ProjectedFrom
                ?? throw new InvalidOperationException(
                    $"Projected column '{column.Name}' carries no source path to compute from.");
            // The generated expression is the dialect's own read, so the column holds exactly what a query
            // computing the same value would produce.
            var expression = Read(source, MappingValueShape.Scalar, column.ClrType);
            var stamp = RelationalProjectionStamp.For(this, column);
            return $"{QuoteIdentifier(column.Name)} {StoreTypeFor(column, forceUniqueString)} " +
                   $"GENERATED ALWAYS AS ({expression}) STORED COMMENT {SqlLiteral.Quote($"{RelationalProjectionStamp.Prefix}{stamp}", backslashEscapes: true)}";
        }

        var generated = column.IsIdentity && column.IsGenerated && IsInteger(column.ClrType)
            ? " AUTO_INCREMENT"
            : string.Empty;
        return $"{QuoteIdentifier(column.Name)} {StoreTypeFor(column, forceUniqueString)}{generated} " +
               (column.IsIdentity ? "NOT NULL" : "NULL");
    }

    private static string Qualify(RelationalTableDefinition table) =>
        $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Name)}";

    private static string Native(string columnType, string? characterSet, string? collation) =>
        characterSet is null
            ? columnType
            : $"{columnType} CHARACTER SET {characterSet} COLLATE {collation ?? "<none>"}";

    private static bool IsInteger(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }
}
