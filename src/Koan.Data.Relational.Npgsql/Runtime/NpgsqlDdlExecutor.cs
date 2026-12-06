using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// How a PostgreSQL-wire store executes schema changes over a <see cref="ConnectionUse.ReadOnly"/> reader,
/// an ambient unit of work, or a pooled <see cref="ConnectionUse.Shared"/> writer.
/// Every index name, drift decision, and stamp belongs to <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
public sealed class NpgsqlDdlExecutor(
    RelationalRoute route,
    NpgsqlConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect,
    bool verifyIndexes = false)
    : IRelationalDdlExecutor, IAsyncDisposable
{
    private readonly RelationalRoute _route = route ?? throw new ArgumentNullException(nameof(route));
    private readonly NpgsqlConnector _connector = connector ?? throw new ArgumentNullException(nameof(connector));
    private readonly RelationalTransactionManager _transactions = transactions ?? throw new ArgumentNullException(nameof(transactions));
    private readonly IRelationalDialect _dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));

    private NpgsqlConnection? _writer;
    private NpgsqlTransaction? _writerTransaction;
    private bool _ownsWriter;

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        var unit = _transactions.CurrentUnit(_route.UnitKey);
        NpgsqlConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (NpgsqlConnection)await _connector.Open(_route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (PostgresException error) when (error.SqlState == "3D000")
            {
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (NpgsqlConnection)unit!.Connection;
        var transaction = (NpgsqlTransaction?)unit?.Transaction;
        return await ((IRelationalDdl)_dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)_dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    public Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default) =>
        Execute(((IRelationalDdl)_dialect).AddColumn(table, column).Text, ct);

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var ddl = (IRelationalDdl)_dialect;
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
        Execute(((IRelationalDdl)_dialect).DropIndex(table, index).Text, ct);

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var column = _dialect.QuoteIdent(NpgsqlLexical.ColumnName);
        if (replace || await HasLexicalColumn(table, ct).ConfigureAwait(false))
            await Execute($"ALTER TABLE {Qualify(table)} DROP COLUMN IF EXISTS {column}", ct).ConfigureAwait(false);

        await Execute(
            $"ALTER TABLE {Qualify(table)} ADD COLUMN {column} tsvector " +
            $"GENERATED ALWAYS AS ({NpgsqlLexical.Vector(_dialect, lexical)}) STORED; " +
            $"CREATE INDEX IF NOT EXISTS {_dialect.QuoteIdent(lexical.Name)} " +
            $"ON {Qualify(table)} USING GIN ({column})",
            ct).ConfigureAwait(false);
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var unit = _transactions.CurrentUnit(_route.UnitKey);
        NpgsqlConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (NpgsqlConnection)await _connector.Open(_route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (PostgresException error) when (error.SqlState == "3D000")
            {
                return false;
            }
        }

        await using var _ = owned;
        var conn = owned ?? (NpgsqlConnection)unit!.Connection;
        var tx = (NpgsqlTransaction?)unit?.Transaction;
        if (!await HasLexicalColumn(conn, tx, table, ct).ConfigureAwait(false)) return false;
        await using var command = CreateCommand(
            conn,
            tx,
            "SELECT 1 FROM pg_indexes WHERE schemaname = @schema AND tablename = @table AND indexname = @name");
        command.Parameters.AddWithValue("schema", table.Schema);
        command.Parameters.AddWithValue("table", table.Name);
        command.Parameters.AddWithValue("name", lexical.Name);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    public async Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        var unit = _transactions.CurrentUnit(_route.UnitKey);
        NpgsqlConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (NpgsqlConnection)await _connector.Open(_route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (PostgresException error) when (error.SqlState == "3D000")
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }

        await using var _ = owned;
        return await RelationalStampStore.ReadStamps(
            owned ?? (NpgsqlConnection)unit!.Connection,
            (NpgsqlTransaction?)unit?.Transaction,
            _dialect,
            (IRelationalDdl)_dialect,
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
        var connection = await Writer(ct).ConfigureAwait(false);
        await RelationalStampStore.WriteStamp(
            connection,
            _writerTransaction,
            _dialect,
            (IRelationalDdl)_dialect,
            schema,
            slot,
            stamp,
            ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    private async Task<NpgsqlConnection> Writer(CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (_transactions.CurrentUnit(_route.UnitKey) is { } unit)
        {
            _writerTransaction = (NpgsqlTransaction)unit.Transaction;
            _ownsWriter = false;
            return _writer = (NpgsqlConnection)unit.Connection;
        }

        _ownsWriter = true;
        return _writer = (NpgsqlConnection)await _connector.Open(_route, ConnectionUse.Shared, ct).ConfigureAwait(false);
    }

    private async Task<bool> HasLexicalColumn(RelationalTableDefinition table, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        return await HasLexicalColumn(connection, _writerTransaction, table, ct).ConfigureAwait(false);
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

    private async Task<string?> IndexOwner(string schema, string name, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, _writerTransaction, """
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
        var connection = await Writer(ct).ConfigureAwait(false);
        await using var command = CreateCommand(connection, _writerTransaction, sql);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static NpgsqlCommand CreateCommand(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql)
    {
        var command = conn.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        return command;
    }

    private string Qualify(RelationalTableDefinition table) =>
        $"{_dialect.QuoteIdent(table.Schema)}.{_dialect.QuoteIdent(table.Name)}";
}
