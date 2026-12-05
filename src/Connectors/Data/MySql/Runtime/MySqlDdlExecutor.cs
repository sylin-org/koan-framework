using System.Globalization;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Relational;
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
    private const int MaxIdentifierBytes = 64;
    private const int TextKeyPrefix = 255;

    private static readonly CompositionPolicy IndexNamePolicy =
        new("_", VerbatimParticleFormatter.Instance, MaxIdentifierBytes);

    private readonly MySqlConnection _connection;
    private readonly IRelationalDialect _dialect;
    private readonly MySqlTransaction? _transaction;
    private readonly HashSet<PhysicalPath>? _uniqueProjectedPaths;

    public MySqlDdlExecutor(
        MySqlConnection connection,
        IRelationalDialect dialect,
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

    public Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default) =>
        ((IRelationalDdl)_dialect).Describe(_connection, table, _transaction, ct);

    public Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var definitions = table.Columns.Select(column => Definition(column)).ToList();
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(_dialect.QuoteIdent))})");
        return Execute(
            $"CREATE TABLE IF NOT EXISTS {Qualify(table)} " +
            $"({string.Join(", ", definitions)}) ENGINE={MySqlProvider.RequiredEngine}",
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

    private string Definition(RelationalColumnDefinition column, bool forceUniqueString = false) =>
        ((MySqlProvider)_dialect).ColumnDefinition(column, forceUniqueString || IsUniqueProjectedString(column));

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
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {_dialect.QuoteIdent(name)} " +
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
        return new RelationalIndexState(name, $"DROP INDEX {_dialect.QuoteIdent(name)} ON {Qualify(table)};");
    }

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var column = _dialect.QuoteIdent(MySqlLexical.ColumnName);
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
                $"CREATE FULLTEXT INDEX {_dialect.QuoteIdent(indexName)} ON {Qualify(table)} ({column})",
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
        var name = _dialect.QuoteIdent(column.Name);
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

    private string Qualify(RelationalTableDefinition table) =>
        $"{_dialect.QuoteIdent(table.Schema)}.{_dialect.QuoteIdent(table.Name)}";

    private bool IsUniqueProjectedString(RelationalColumnDefinition column) =>
        column.IsProjected &&
        column.ProjectedFrom is not null &&
        IsStringLike(column.ClrType) &&
        _uniqueProjectedPaths is not null &&
        _uniqueProjectedPaths.Contains(column.ProjectedFrom);

    internal string StoreType(RelationalColumnDefinition column, bool forceUniqueString = false) =>
        MySqlProvider.StoreTypeFor(column, forceUniqueString || IsUniqueProjectedString(column));

    private static bool IsStringLike(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        return value == typeof(string) || value.IsEnum;
    }
}
