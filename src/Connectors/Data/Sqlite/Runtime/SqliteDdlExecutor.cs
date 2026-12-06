using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Koan.Data.Relational.Transactions;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite.Runtime;

/// <summary>
/// How SQLite executes schema changes over a <see cref="ConnectionUse.ReadOnly"/> reader or an exclusive
/// <c>BEGIN IMMEDIATE</c> writer. Index naming, drift comparison, and stamps live in
/// <see cref="RelationalSchemaOrchestrator"/>.
/// </summary>
internal sealed class SqliteDdlExecutor(
    RelationalRoute route,
    SqliteConnector connector,
    RelationalTransactionManager transactions,
    IRelationalDialect dialect) : IRelationalDdlExecutor, IAsyncDisposable
{
    private SqliteConnection? _writer;
    private SqliteTransaction? _writerTransaction;
    private bool _ownsWriter;

    public async Task<RelationalTableShape?> Describe(RelationalTableDefinition table, CancellationToken ct = default)
    {
        // Inside an atomic commit (DATA-0158) the description reads the unit's own connection: a table the same scope
        // just created is visible only there, and a second connection would wait on the lock the unit holds.
        var unit = transactions.CurrentUnit(route.UnitKey);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (SqliteConnection)await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                return null;
            }
        }

        await using var _ = owned;
        var connection = owned ?? (SqliteConnection)unit!.Connection;
        var transaction = (SqliteTransaction?)unit?.Transaction;
        return await ((IRelationalDdl)dialect).Describe(connection, table, transaction, ct).ConfigureAwait(false);
    }

    public async Task Create(RelationalTableDefinition table, CancellationToken ct = default)
    {
        foreach (var statement in ((IRelationalDdl)dialect).CreateTable(table))
            await Execute(statement.Text, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a column the orchestrator found absent. Re-check and ALTER run inside one exclusive write transaction
    /// so concurrent hosts share the schema consistently.
    /// </summary>
    public async Task AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column, CancellationToken ct = default)
    {
        var type = dialect.StoreType(column);
        var statement = ((IRelationalDdl)dialect).AddColumn(table, column);
        await Exclusively(async connection =>
        {
            var held = await DeclaredType(connection, _writerTransaction, table.Name, column.Name, ct).ConfigureAwait(false);
            if (held is not null)
            {
                if (string.Equals(held.Trim(), type, StringComparison.OrdinalIgnoreCase)) return;
                throw new InvalidOperationException(
                    $"Column '{column.Name}' of {table} was added concurrently as '{held}', but this host expects '{type}'. " +
                    "Two replicas sharing one SQLite database disagree about the entity's shape; deploy one version of it.");
            }

            await Execute(statement.Text, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    private static async Task<string?> DeclaredType(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string table,
        string column,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"PRAGMA table_info({SqliteProvider.QuoteIdentifier(table)})";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) continue;
            return reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
        }
        return null;
    }

    public async Task CreateIndex(
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var ddl = (IRelationalDdl)dialect;
        var create = ddl.CreateIndex(table, index).Text;
        var drop = ddl.DropIndex(
            table,
            index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text;

        await Exclusively(async connection =>
        {
            var owner = await InspectOwner(connection, _writerTransaction, index.Name, ct).ConfigureAwait(false);
            if (owner is not null && !string.Equals(owner, table.Name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Index '{index.Name}' for {table} is already owned by SQLite table '{owner}'. SQLite index names are " +
                    "database-wide, so two entities cannot declare one name: give one of them another [Index(Name = ...)], " +
                    "or omit the name so Koan derives one from the table. If that table is a partition of this entity, the " +
                    $"index was built before each partition table took a copy of its own; drop it with DROP INDEX {dialect.QuoteIdent(index.Name)};");

            if (!replace && owner is not null) return;

            await Execute(replace && owner is not null ? $"{drop}; {create}" : create, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public Task DropIndex(
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default) =>
        Exclusively(_ => Execute(((IRelationalDdl)dialect).DropIndex(table, index).Text, ct), ct);

    public async Task CreateLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var expected = SqliteLexical.Objects(dialect, table, lexical);
        await Exclusively(async connection =>
        {
            var present = await ExistingLexicalObjects(connection, _writerTransaction, expected, ct)
                .ConfigureAwait(false);
            if (!replace && present.Count == expected.Count) return;

            var statements = new List<string>();
            foreach (var item in expected.Reverse())
                if (present.Contains(item.Name)) statements.Add(SqliteLexical.Drop(item.Name, item.Type));
            statements.AddRange(expected.Select(static item => item.Sql + ";"));
            await Execute(string.Join(" ", statements), ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    public async Task<bool> HasLexicalIndex(
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var expected = SqliteLexical.Objects(dialect, table, lexical);
        var unit = transactions.CurrentUnit(route.UnitKey);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (SqliteConnection)await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (SqliteException)
            {
                return false;
            }
        }
        await using var _ = owned;
        var present = await ExistingLexicalObjects(
            owned ?? (SqliteConnection)unit!.Connection,
            (SqliteTransaction?)unit?.Transaction,
            expected,
            ct).ConfigureAwait(false);
        return present.Count == expected.Count;
    }

    public async Task<IReadOnlyDictionary<string, string>?> ReadStamps(
        string schema,
        IReadOnlyList<string> slots,
        CancellationToken ct = default)
    {
        var unit = transactions.CurrentUnit(route.UnitKey);
        SqliteConnection? owned = null;
        if (unit is null)
        {
            try
            {
                owned = (SqliteConnection)await connector.Open(route, ConnectionUse.ReadOnly, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SqliteException or FileNotFoundException)
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }
        }
        await using var _ = owned;
        return await RelationalStampStore.ReadStamps(
            owned ?? (SqliteConnection)unit!.Connection,
            (SqliteTransaction?)unit?.Transaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slots,
            ct).ConfigureAwait(false);
    }

    public Task WriteStamp(
        string schema,
        string slot,
        string stamp,
        CancellationToken ct = default) =>
        Exclusively(connection => RelationalStampStore.WriteStamp(
            connection,
            _writerTransaction,
            dialect,
            (IRelationalDdl)dialect,
            schema,
            slot,
            stamp,
            ct), ct);

    private async Task Exclusively(Func<SqliteConnection, Task> step, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        if (_writerTransaction is not null)
        {
            await step(connection).ConfigureAwait(false);
            return;
        }

        await using var transaction = (SqliteTransaction)await connector.BeginTransaction(connection, immediate: true, ct)
            .ConfigureAwait(false);
        _writerTransaction = transaction;
        try
        {
            await step(connection).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writerTransaction = null;
        }
    }

    private static async Task<HashSet<string>> ExistingLexicalObjects(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        IReadOnlyList<(string Name, string Type, string Sql)> expected,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var names = new List<string>(expected.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            names.Add($"@n{index}");
            command.Parameters.AddWithValue($"@n{index}", expected[index].Name);
        }
        command.CommandText = $"SELECT name FROM sqlite_master WHERE name IN ({string.Join(", ", names)})";
        var present = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
            present.Add(reader.GetString(0));
        return present;
    }

    public async ValueTask DisposeAsync()
    {
        if (_writer is null) return;
        if (_ownsWriter) await _writer.DisposeAsync().ConfigureAwait(false);
        _writer = null;
        _writerTransaction = null;
    }

    private async Task<SqliteConnection> Writer(CancellationToken ct)
    {
        if (_writer is not null) return _writer;
        if (transactions.CurrentUnit(route.UnitKey) is { } unit)
        {
            _writerTransaction = (SqliteTransaction)unit.Transaction;
            _ownsWriter = false;
            return _writer = (SqliteConnection)unit.Connection;
        }
        if (route.Local is { IsInMemory: false } local)
            local.EnsureDirectory(isFile: true);
        _ownsWriter = true;
        return _writer = (SqliteConnection)await connector.Open(route, ConnectionUse.Shared, ct).ConfigureAwait(false);
    }

    private static async Task<string?> InspectOwner(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string index,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT tbl_name FROM sqlite_master WHERE type = 'index' AND name = @name";
        command.Parameters.AddWithValue("@name", index);
        return await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
    }

    private async Task Execute(string sql, CancellationToken ct)
    {
        var connection = await Writer(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = _writerTransaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
