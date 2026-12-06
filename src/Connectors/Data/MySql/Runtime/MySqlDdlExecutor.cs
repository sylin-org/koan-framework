using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using MySqlConnector;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// How MySQL executes schema changes over an open connection or ambient <see cref="Koan.Data.Relational.Transactions.RelationalUnit"/>.
/// Every index name, drift check, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class MySqlDdlExecutor : IRelationalDdlExecutor
{
    private const int DuplicateKeyNameError = 1061;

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

    public Task RebuildProjection(
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default) =>
        Execute($"ALTER TABLE {Qualify(table)} MODIFY COLUMN {Definition(column)}", ct);

    private string Definition(RelationalColumnDefinition column, bool forceUniqueString = false) =>
        ((MySqlProvider)_dialect).ColumnDefinition(column, forceUniqueString || IsUniqueProjectedString(column));

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var ddl = (IRelationalDdl)_dialect;
        if (replace)
        {
            var drop = ddl.DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            await Execute(drop.Text, ct).ConfigureAwait(false);
        }

        if (index.Unique && _uniqueProjectedPaths is null)
        {
            foreach (var part in index.Parts)
            {
                var column = MySqlProvider.ResolveColumn(table, part);
                if (column.IsProjected && MySqlProvider.IsStringLike(column.ClrType))
                {
                    await Execute(
                        $"ALTER TABLE {Qualify(table)} MODIFY COLUMN {Definition(column, forceUniqueString: true)}",
                        ct).ConfigureAwait(false);
                }
            }
        }

        try
        {
            await Execute(ddl.CreateIndex(table, index).Text, ct).ConfigureAwait(false);
        }
        catch (MySqlException error) when (!replace && error.Number == DuplicateKeyNameError)
        {
            // Another replica created the same index concurrently.
        }
    }

    public Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        Execute(((IRelationalDdl)_dialect).DropIndex(table, index).Text, ct);

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var column = _dialect.QuoteIdent(MySqlLexical.ColumnName);
        if (replace && await HasLexicalColumn(table, ct).ConfigureAwait(false))
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN {column}", ct).ConfigureAwait(false);

        if (!await HasLexicalColumn(table, ct).ConfigureAwait(false))
        {
            await Execute(
                $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} LONGTEXT " +
                $"GENERATED ALWAYS AS ({MySqlLexical.Text(_dialect, lexical)}) STORED",
                ct).ConfigureAwait(false);
        }

        if (!await HasFullTextIndex(table, lexical.Name, ct).ConfigureAwait(false))
        {
            await Execute(
                $"CREATE FULLTEXT INDEX {_dialect.QuoteIdent(lexical.Name)} ON {Qualify(table)} ({column})",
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
        CancellationToken ct = default) =>
        await RelationalStampStore.ReadStamps(
            _connection,
            _transaction,
            _dialect,
            (IRelationalDdl)_dialect,
            schema,
            slots,
            ct).ConfigureAwait(false);

    public Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default) =>
        RelationalStampStore.WriteStamp(
            _connection,
            _transaction,
            _dialect,
            (IRelationalDdl)_dialect,
            schema,
            slot,
            stamp,
            ct);

    private async Task<bool> HasLexicalColumn(RelationalTableDefinition table, CancellationToken ct)
    {
        await using var command = CreateCommand();
        command.CommandText = """
            SELECT 1
              FROM information_schema.columns
             WHERE table_schema = @database AND table_name = @table AND column_name = @column
             LIMIT 1
            """;
        command.Parameters.AddWithValue("database", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("column", MySqlLexical.ColumnName);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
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

    internal string Quoted(RelationalTableDefinition table, RelationalIndexPart part, bool unique) =>
        MySqlProvider.QuotedIndexPart(table, part, unique, IsUniqueProjectedString(MySqlProvider.ResolveColumn(table, part)));

    internal string StoreType(RelationalColumnDefinition column, bool forceUniqueString = false) =>
        MySqlProvider.StoreTypeFor(column, forceUniqueString || IsUniqueProjectedString(column));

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
        MySqlProvider.IsStringLike(column.ClrType) &&
        _uniqueProjectedPaths is not null &&
        _uniqueProjectedPaths.Contains(column.ProjectedFrom);
}
