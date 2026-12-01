using System.Globalization;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Relational.Orchestration;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// How MySQL spells a table, a column and a generated column. Every decision behind these words belongs to the
/// schema orchestrator; this speaks over a connection the repository has already opened (or the ambient
/// <see cref="Koan.Data.Relational.Transactions.RelationalUnit"/>), for one schema operation.
///
/// <para>This is the one store that describes its own columns well enough to compare them, so it is the one that
/// judges them: a character set is invisible to a CLR type, and this adapter was catching that drift before the
/// seam existed.</para>
/// </summary>
internal sealed class MySqlDdlExecutor : IRelationalDdlExecutor
{
    private const string RequiredEngine = "InnoDB";
    private const int MaxIdentifierBytes = 64;
    private const int TextKeyPrefix = 255;
    private const string UniqueProjectedStringType = "varchar(512) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin";
    private const string StampPrefix = "koan-gen:";

    private static readonly CompositionPolicy IndexNamePolicy =
        new("_", VerbatimParticleFormatter.Instance, MaxIdentifierBytes);

    private readonly MySqlConnection _connection;
    private readonly MySqlDialect _dialect;
    private readonly MySqlTransaction? _transaction;
    private readonly HashSet<PhysicalPath>? _uniqueProjectedPaths;

    public MySqlDdlExecutor(
        MySqlConnection connection,
        MySqlDialect dialect,
        MySqlTransaction? transaction = null,
        MappingPlan? mapping = null)
    {
        _connection = connection;
        _dialect = dialect;
        _transaction = transaction;
        if (mapping is not null)
        {
            _uniqueProjectedPaths = mapping.Indexes
                .Where(static index => index.Unique && !index.Primary)
                .SelectMany(static index => index.Bindings)
                .Select(static binding => binding.PhysicalPath)
                .ToHashSet();
        }
    }

    internal static string IndexName(RelationalIndexDefinition index) =>
        IdentifierComposer.Compose(index.Name, [], IndexNamePolicy);

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        string? engine;
        bool isMariaDb;
        await using (var probe = CreateCommand())
        {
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

        await using var command = CreateCommand();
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
                   c.column_comment, {jsonAlias} AS is_json_alias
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
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase),
                    IsGenerated: extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                    IsProjected: extra.Contains("stored generated", StringComparison.OrdinalIgnoreCase),
                    NativeType: Convert.ToBoolean(reader.GetValue(8))
                        ? "json"
                        : Native(
                            reader.GetString(1),
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4)),
                    ProjectionStamp: Stamp(reader.IsDBNull(7) ? null : reader.GetString(7)));
                if (!reader.IsDBNull(6)) key.Add((Convert.ToInt32(reader.GetValue(6)), name));
            }
        }
        if (columns.Count == 0) return null;

        // The engine is a container fact no neutral column model can carry, and Koan's guarantees here - row
        // locking, transactional DDL rollback - are InnoDB's, not MySQL's in general.
        var incompatible = string.Equals(engine, RequiredEngine, StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<string>()
            : [$"Table {table} must use the {RequiredEngine} engine; found {engine}."];
        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            incompatible);
    }

    /// <summary>
    /// The table as the catalog holds it, for binding a table Koan did not create (DATA-0183): extends
    /// <see cref="Describe"/> with <c>COLUMN_DEFAULT</c>, <c>DATA_TYPE</c>, <c>GENERATION_EXPRESSION</c>, and the
    /// neutral column family.
    /// </summary>
    public async Task<RelationalTableShape?> DescribeCatalog(RelationalTableDefinition table, CancellationToken ct = default)
    {
        string? engine;
        bool isMariaDb;
        await using (var probe = CreateCommand())
        {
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

        await using var command = CreateCommand();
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
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: string.Equals(reader.GetString(2), "YES", StringComparison.OrdinalIgnoreCase),
                    IsGenerated: extra.Contains("auto_increment", StringComparison.OrdinalIgnoreCase),
                    IsProjected: extra.Contains("stored generated", StringComparison.OrdinalIgnoreCase) ||
                                 extra.Contains("virtual generated", StringComparison.OrdinalIgnoreCase) ||
                                 !string.IsNullOrEmpty(generationExpression),
                    NativeType: isJson
                        ? "json"
                        : Native(
                            columnType,
                            reader.IsDBNull(3) ? null : reader.GetString(3),
                            reader.IsDBNull(4) ? null : reader.GetString(4)),
                    ProjectionStamp: Stamp(reader.IsDBNull(7) ? null : reader.GetString(7)))
                {
                    Family = FamilyOf(isJson, dataType, columnType),
                    HasDefault = !reader.IsDBNull(9)
                };
                if (!reader.IsDBNull(6)) key.Add((Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture), name));
            }
        }
        if (columns.Count == 0) return null;

        var incompatible = string.Equals(engine, RequiredEngine, StringComparison.OrdinalIgnoreCase)
            ? Array.Empty<string>()
            : [$"Table {table} must use the {RequiredEngine} engine; found {engine}."];
        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            incompatible);
    }

    internal static RelationalColumnFamily FamilyOf(bool isJsonAlias, string dataType, string columnType)
    {
        if (isJsonAlias) return RelationalColumnFamily.Json;
        if (string.Equals(columnType, "tinyint(1)", StringComparison.OrdinalIgnoreCase))
            return RelationalColumnFamily.Boolean;
        if (dataType.Length == 0) return RelationalColumnFamily.Unknown;
        return dataType.ToLowerInvariant() switch
        {
            "json" => RelationalColumnFamily.Json,
            "varchar" or "char" or "text" or "tinytext" or "mediumtext" or "longtext" or "enum" or "set" =>
                RelationalColumnFamily.Text,
            "boolean" or "bool" => RelationalColumnFamily.Boolean,
            "bit" => string.Equals(columnType, "bit(1)", StringComparison.OrdinalIgnoreCase)
                ? RelationalColumnFamily.Boolean
                : RelationalColumnFamily.Binary,
            "tinyint" or "smallint" or "mediumint" or "int" or "integer" or "bigint" or "year" =>
                RelationalColumnFamily.Integer,
            "float" or "double" or "real" => RelationalColumnFamily.Real,
            "decimal" or "numeric" => RelationalColumnFamily.Decimal,
            "binary" or "varbinary" or "blob" or "tinyblob" or "mediumblob" or "longblob" =>
                RelationalColumnFamily.Binary,
            "uuid" => RelationalColumnFamily.Uuid,
            "date" => RelationalColumnFamily.Date,
            "time" => RelationalColumnFamily.Time,
            "datetime" or "timestamp" => RelationalColumnFamily.Timestamp,
            _ => RelationalColumnFamily.Unknown
        };
    }

    /// <summary>
    /// Compares in MySQL's own vocabulary, because a CLR type cannot see a character set and this adapter has
    /// always caught that. Both sides are rendered the same way, so the comparison is symmetric; a collation the
    /// expectation does not name is one the mapping does not care about.
    /// </summary>
    public bool ColumnMatches(RelationalColumnDefinition expected, RelationalColumnState actual)
    {
        if (actual.NativeType is null) return false;
        var (wantType, wantCharacterSet, wantCollation) = Split(StoreType(expected));
        var (haveType, haveCharacterSet, haveCollation) = Split(actual.NativeType);
        // MySQL stores a boolean as tinyint(1) and reports it that way, so the expectation is read back the same.
        if (string.Equals(wantType, "boolean", StringComparison.OrdinalIgnoreCase)) wantType = "tinyint(1)";
        if (expected.IsProjected && !string.Equals(actual.ProjectionStamp, ExpectedStamp(expected), StringComparison.Ordinal))
            return false;
        return string.Equals(Normalize(haveType), Normalize(wantType), StringComparison.Ordinal) &&
               (wantCharacterSet is null ||
                string.Equals(haveCharacterSet, wantCharacterSet, StringComparison.OrdinalIgnoreCase)) &&
               (wantCollation is null ||
                string.Equals(haveCollation, wantCollation, StringComparison.OrdinalIgnoreCase)) &&
               // MySQL constrains its key and nothing else, which is what Create writes and so what a table
               // Koan owns must hold.
               actual.Nullable != expected.IsIdentity;
    }

    public Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var definitions = table.Columns.Select(column => Definition(column)).ToList();
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(MySqlDialect.Quote))})");
        return Execute(
            $"CREATE TABLE IF NOT EXISTS {Qualify(table)} " +
            $"({string.Join(", ", definitions)}) ENGINE={RequiredEngine}",
            ct);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute($"ALTER TABLE {Qualify(table)} ADD COLUMN {Definition(column)}", ct);

    /// <summary>
    /// One statement: MySQL restates a generated column in place and rebuilds every index over it, so the
    /// indexes the old expression had quietly retired come back with it.
    /// </summary>
    public Task RebuildProjection(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        Execute($"ALTER TABLE {Qualify(table)} MODIFY COLUMN {Definition(column)}", ct);

    private string Definition(RelationalColumnDefinition column, bool forceUniqueString = false)
    {
        if (column.IsProjected)
        {
            var source = column.ProjectedFrom
                ?? throw new InvalidOperationException(
                    $"Projected column '{column.Name}' carries no source path to compute from.");
            // The generated expression is the dialect's own read, so the column holds exactly what a query
            // computing the same value would produce.
            var expression = _dialect.Read(source, MappingValueShape.Scalar, column.ClrType);
            return $"{MySqlDialect.Quote(column.Name)} {StoreType(column, forceUniqueString)} " +
                   $"GENERATED ALWAYS AS ({expression}) STORED COMMENT '{StampPrefix}{Fingerprint(expression)}'";
        }

        var generated = column.IsIdentity && column.IsGenerated && IsInteger(column.ClrType)
            ? " AUTO_INCREMENT"
            : string.Empty;
        return $"{MySqlDialect.Quote(column.Name)} {StoreType(column, forceUniqueString)}{generated} " +
               (column.IsIdentity ? "NOT NULL" : "NULL");
    }

    /// <summary>
    /// A declared index is built over the columns the store already computes, not over a repeated expression.
    ///
    /// <para>MySQL cannot index a JSON expression directly; a generated column is the supported route, and this
    /// store already holds one per mapped scalar.</para>
    /// </summary>
    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        var name = IndexName(index);

        // MySQL has no CREATE INDEX IF NOT EXISTS and no procedural IF outside a routine, so existence is a
        // question asked before the statement rather than a clause inside it. Verify uniqueness and column count
        // so a name collision with a non-equivalent index fails loudly instead of silently passing.
        await using (var probe = CreateCommand())
        {
            probe.CommandText = """
                SELECT MIN(non_unique), COUNT(*)
                  FROM information_schema.statistics
                 WHERE table_schema = @database AND table_name = @table AND index_name = @name
                """;
            probe.Parameters.AddWithValue("database", table.Schema);
            probe.Parameters.AddWithValue("table", table.Name);
            probe.Parameters.AddWithValue("name", name);
            await using var reader = await probe.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var count = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                if (count > 0)
                {
                    var existingUnique = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture) == 0;
                    if (index.Unique != existingUnique)
                        throw new InvalidOperationException(
                            $"Index '{index.Name}' for {table} declares Unique={index.Unique}, but the existing MySQL index " +
                            $"'{name}' on that table has Unique={existingUnique}. Resolve the difference with an explicit migration; " +
                            "Koan does not drop or replace existing indexes.");
                    if (count != index.Parts.Count)
                        throw new InvalidOperationException(
                            $"Index '{index.Name}' for {table} declares {index.Parts.Count} key(s), but the existing MySQL index " +
                            $"'{name}' on that table has {count}. Resolve the difference with an explicit migration; " +
                            "Koan does not drop or replace existing indexes.");
                    return;
                }
            }
        }

        // If the executor was constructed without a MappingPlan, ensure projected string columns backing a UNIQUE
        // index are sized as varchar(512) binary rather than silently truncating uniqueness at 255 characters.
        if (index.Unique && _uniqueProjectedPaths is null)
        {
            foreach (var part in index.Parts)
            {
                var column = ResolveColumn(table, part);
                if (column.IsProjected && IsStringLike(column.ClrType))
                {
                    await Execute(
                        $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {Definition(column, forceUniqueString: true)}",
                        ct).ConfigureAwait(false);
                }
            }
        }

        var columns = index.Parts.Select(part => Quoted(table, part, index.Unique));
        await Execute(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {MySqlDialect.Quote(name)} " +
            $"ON {Qualify(table)} ({string.Join(", ", columns)})",
            ct).ConfigureAwait(false);
    }

    public async Task<RelationalIndexState?> FindIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        CancellationToken ct = default)
    {
        var name = IndexName(index);
        await using var probe = CreateCommand();
        probe.CommandText = """
            SELECT 1 FROM information_schema.statistics
             WHERE table_schema = @database AND table_name = @table AND index_name = @name
             LIMIT 1
            """;
        probe.Parameters.AddWithValue("database", table.Schema);
        probe.Parameters.AddWithValue("table", table.Name);
        probe.Parameters.AddWithValue("name", name);
        if (await probe.ExecuteScalarAsync(ct).ConfigureAwait(false) is null) return null;
        return new RelationalIndexState(name, $"DROP INDEX {MySqlDialect.Quote(name)} ON {Qualify(table)};");
    }

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var column = MySqlDialect.Quote(MySqlLexical.ColumnName);
        var indexName = MySqlLexical.IndexName(table);
        var stamp = MySqlLexical.Stamp(_dialect, lexical);
        var held = await LexicalStamp(table, ct).ConfigureAwait(false);
        if (held is not null && !string.Equals(held, stamp, StringComparison.Ordinal))
        {
            // Dropping the generated column drops the FULLTEXT index on it; both are recreated below.
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN {column}", ct).ConfigureAwait(false);
            held = null;
        }
        if (held is null)
        {
            await Execute(
                $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} LONGTEXT " +
                $"GENERATED ALWAYS AS ({MySqlLexical.Text(_dialect, lexical)}) STORED " +
                $"COMMENT '{stamp.Replace("'", "''", StringComparison.Ordinal)}'",
                ct).ConfigureAwait(false);
        }
        if (!await HasFullTextIndex(table, indexName, ct).ConfigureAwait(false))
        {
            await Execute(
                $"CREATE FULLTEXT INDEX {MySqlDialect.Quote(indexName)} ON {Qualify(table)} ({column})",
                ct).ConfigureAwait(false);
        }
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var held = await LexicalStamp(table, ct).ConfigureAwait(false);
        if (!string.Equals(held, MySqlLexical.Stamp(_dialect, lexical), StringComparison.Ordinal))
            return false;
        return await HasFullTextIndex(table, MySqlLexical.IndexName(table), ct).ConfigureAwait(false);
    }

    private async Task<string?> LexicalStamp(RelationalTableDefinition table, CancellationToken ct)
    {
        await using var command = CreateCommand();
        command.CommandText = """
            SELECT column_comment
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        command.Parameters.AddWithValue("database", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("column", MySqlLexical.ColumnName);
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is null or DBNull ? null : Convert.ToString(result, CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private async Task<bool> HasFullTextIndex(RelationalTableDefinition table, string indexName, CancellationToken ct)
    {
        await using var command = CreateCommand();
        command.CommandText = """
            SELECT index_type
              FROM information_schema.statistics
             WHERE table_schema = @database AND table_name = @table AND index_name = @name
             LIMIT 1
            """;
        command.Parameters.AddWithValue("database", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("name", indexName);
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is string type && string.Equals(type, "FULLTEXT", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The column that holds an indexed value. A part that reads inside the structured root is served by the
    /// projected column the store already computes for it, which is the column reads resolve through; anything
    /// else is a physical column of its own.
    /// </summary>
    internal string Quoted(RelationalTableDefinition table, RelationalIndexPart part, bool unique)
    {
        var column = ResolveColumn(table, part);
        var name = MySqlDialect.Quote(column.Name);
        var storeType = StoreType(column, forceUniqueString: unique && column.IsProjected && IsStringLike(column.ClrType));
        if (storeType is not ("longtext" or "longblob")) return name;
        if (unique)
            throw new NotSupportedException(
                $"MySQL cannot enforce a unique index over unbounded {storeType} column '{column.Name}' on {table} " +
                "without silent prefix truncation.");
        return $"{name}({TextKeyPrefix})";
    }

    private static RelationalColumnDefinition ResolveColumn(RelationalTableDefinition table, RelationalIndexPart part) =>
        (part.Path.IsNested
            ? table.Columns.FirstOrDefault(value => value.IsProjected && value.ProjectedFrom == part.Path)
            : table.Columns.FirstOrDefault(value =>
                string.Equals(value.Name, part.Path.Name, StringComparison.Ordinal)))
        ?? throw new InvalidOperationException(
            $"Index part '{part.Path}' for {table} has no column to index. A declared index reads a single "
            + "scalar property, which this store either holds physically or projects, so this is a mapping "
            + "the schema owner and this executor disagree about.");

    private MySqlCommand CreateCommand()
    {
        var command = _connection.CreateCommand();
        command.Transaction = _transaction;
        return command;
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        await using var command = CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Qualify(RelationalTableDefinition table) =>
        $"{MySqlDialect.Quote(table.Schema)}.{MySqlDialect.Quote(table.Name)}";

    private string ExpectedStamp(RelationalColumnDefinition column)
    {
        var source = column.ProjectedFrom;
        return source is null
            ? string.Empty
            : Fingerprint(_dialect.Read(source, MappingValueShape.Scalar, column.ClrType));
    }

    private static string Fingerprint(string expression) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(expression)))[..12].ToLowerInvariant();

    private static string? Stamp(string? comment) =>
        comment is not null && comment.StartsWith(StampPrefix, StringComparison.Ordinal)
            ? comment[StampPrefix.Length..]
            : null;

    private static string Native(string columnType, string? characterSet, string? collation) =>
        characterSet is null
            ? columnType
            : $"{columnType} CHARACTER SET {characterSet} COLLATE {collation ?? "<none>"}";

    private static (string Type, string? CharacterSet, string? Collation) Split(string spelling)
    {
        const string marker = " CHARACTER SET ";
        var at = spelling.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return (spelling, null, null);
        var suffix = spelling[(at + marker.Length)..].Split(" COLLATE ", 2, StringSplitOptions.TrimEntries);
        return (spelling[..at], suffix[0], suffix.Length == 2 ? suffix[1] : null);
    }

    private static string Normalize(string value)
    {
        var normalized = string.Concat(value.Where(static character => !char.IsWhiteSpace(character)))
            .ToLowerInvariant();

        // MariaDB still reports legacy integer display widths (for example int(11)); MySQL 8.4
        // reports the same storage type as int. Width never changes integer range or representation.
        // Keep tinyint(1), however, because BOOLEAN is intentionally read back through that spelling.
        foreach (var integer in new[] { "tinyint", "smallint", "mediumint", "bigint", "integer", "int" })
        {
            var prefix = integer + "(";
            if (!normalized.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var close = normalized.IndexOf(')', prefix.Length);
            if (close < 0 || !normalized[prefix.Length..close].All(char.IsAsciiDigit)) break;
            if (integer == "tinyint" && normalized[prefix.Length..close] == "1") break;
            normalized = integer + normalized[(close + 1)..];
            break;
        }

        return normalized;
    }

    private bool IsUniqueProjectedString(RelationalColumnDefinition column) =>
        column.IsProjected &&
        column.ProjectedFrom is not null &&
        IsStringLike(column.ClrType) &&
        _uniqueProjectedPaths is not null &&
        _uniqueProjectedPaths.Contains(column.ProjectedFrom);

    internal string StoreType(RelationalColumnDefinition column, bool forceUniqueString = false)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "json";
        var value = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (value.IsEnum) value = typeof(string);
        if (value == typeof(bool)) return "boolean";
        if (value == typeof(byte)) return "tinyint unsigned";
        if (value == typeof(sbyte)) return "tinyint";
        if (value == typeof(short)) return "smallint";
        if (value == typeof(ushort)) return "smallint unsigned";
        if (value == typeof(int)) return "int";
        if (value == typeof(uint)) return "int unsigned";
        if (value == typeof(long) || value == typeof(TimeSpan)) return "bigint";
        if (value == typeof(ulong)) return "bigint unsigned";
        if (value == typeof(float)) return "float";
        if (value == typeof(double)) return "double";
        if (value == typeof(decimal)) return "decimal(65,30)";
        if (value == typeof(Guid)) return "char(36)";
        if (value == typeof(DateTime)) return "datetime(6)";
        if (value == typeof(DateTimeOffset)) return "varchar(35)";
        if (value == typeof(DateOnly)) return "date";
        if (value == typeof(TimeOnly)) return "time(6)";
        if (value == typeof(byte[])) return "longblob";
        if (column.IsIdentity) return "varchar(255) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin";
        if (column.IsProjected && (forceUniqueString || IsUniqueProjectedString(column)))
            return UniqueProjectedStringType;
        return "longtext";
    }

    private static bool IsStringLike(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        return value == typeof(string) || value.IsEnum;
    }

    private static bool IsInteger(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }
}
