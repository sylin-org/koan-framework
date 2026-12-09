using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.Sqlite.Runtime;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite;

public sealed partial class SqliteProvider : IRelationalDdl
{
    public ConnectionUse ReadDdlConnectionUse => ConnectionUse.ReadOnly;
    public ConnectionUse WriteDdlConnectionUse => ConnectionUse.Shared;
    public bool WrapWritesInImmediateTransaction => true;
    public bool IsMissingStoreError(Exception error) =>
        error is FileNotFoundException or SqliteException { SqliteErrorCode: Infrastructure.Constants.CantOpenCode };
    private const string WithoutRowid = "WITHOUT ROWID";
    private const string RowidAliasType = "INTEGER";
    private const long HiddenVirtualTableColumn = 1;
    private const long HiddenGeneratedVirtual = 2;
    private const long HiddenGeneratedStored = 3;

    public async Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var sqlite = (SqliteConnection)connection;
        var tx = (SqliteTransaction?)transaction;

        string? definition;
        await using (var command = sqlite.CreateCommand())
        {
            command.Transaction = tx;
            // Table names are case-insensitive in SQLite, as PRAGMA table_xinfo reads them.
            command.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @name COLLATE NOCASE";
            command.Parameters.AddWithValue("@name", table.Name);
            definition = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
        }
        var withoutRowid = definition is not null &&
                           string.Join(' ', definition.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                               .Contains(WithoutRowid, StringComparison.OrdinalIgnoreCase);

        var rows = new List<(string Name, string Declared, bool NotNull, bool HasDefault, long Key, long Hidden)>();
        await using (var command = sqlite.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = $"PRAGMA table_xinfo({QuoteIdentifier(table.Name)})";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // cid, name, type, notnull, dflt_value, pk, hidden. Hidden 1 is a virtual table's hidden column, which
                // is no column of the row; 2 and 3 are generated columns (virtual and stored).
                var hidden = reader.GetInt64(6);
                if (hidden == HiddenVirtualTableColumn) continue;
                rows.Add((
                    reader.GetString(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2).Trim(),
                    reader.GetInt64(3) != 0,
                    !reader.IsDBNull(4),
                    reader.GetInt64(5),
                    hidden));
            }
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        if (rows.Count == 0) return null;

        var keyCount = rows.Count(static row => row.Key > 0);
        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var rowid = row.Key == 1 && keyCount == 1 && !withoutRowid &&
                        string.Equals(row.Declared, RowidAliasType, StringComparison.OrdinalIgnoreCase);
            columns[row.Name] = new RelationalColumnState(
                row.Name,
                Nullable: !row.NotNull && row.Key == 0,
                IsGenerated: rowid,
                IsProjected: row.Hidden is HiddenGeneratedVirtual or HiddenGeneratedStored,
                NativeType: row.Declared.Length == 0 ? null : row.Declared)
            {
                Family = FamilyOf(row.Declared),
                HasDefault = row.HasDefault
            };
        }

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = sqlite.CreateCommand())
        {
            idxCommand.Transaction = tx;
            idxCommand.CommandText =
                "SELECT name FROM sqlite_master WHERE type = 'index' AND tbl_name = @name COLLATE NOCASE AND sql IS NOT NULL ORDER BY name";
            idxCommand.Parameters.AddWithValue("@name", table.Name);
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                indexes.Add(new RelationalIndexState(indexName, $"DROP INDEX {QuoteIdentifier(indexName)};"));
            }
        }

        return new RelationalTableShape(
            columns,
            rows.Where(static row => row.Key > 0).OrderBy(static row => row.Key).Select(static row => row.Name).ToArray(),
            [],
            indexes);
    }

    public string QualifyTable(RelationalTableDefinition table) =>
        QuoteIdentifier(table.Name);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table)
    {
        var identity = table.Columns.Where(static column => column.IsIdentity).ToArray();
        // A single generated key becomes SQLite's rowid alias, which is the only server-side identity it offers.
        // Anything else - a composite key, or one the application supplies - takes an ordinary PRIMARY KEY clause.
        var rowid = identity.Length == 1 && identity[0].IsGenerated;
        var definitions = table.Columns.Select(column => rowid && column.IsIdentity
                ? $"{QuoteIdentifier(column.Name)} INTEGER PRIMARY KEY AUTOINCREMENT"
                : $"{QuoteIdentifier(column.Name)} {StoreType(column)}" +
                  (column.IsIdentity ? " NOT NULL" : string.Empty))
            .ToList();
        if (!rowid)
            definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(QuoteIdentifier))})");
        return [new SqlStatement($"CREATE TABLE IF NOT EXISTS {QuoteIdentifier(table.Name)} ({string.Join(", ", definitions)})")];
    }

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        // Never NOT NULL: SQLite refuses to add one to a populated table without a default, and the only columns
        // this store declares NOT NULL are identity columns, which cannot arrive after the table does.
        new($"ALTER TABLE {QuoteIdentifier(table.Name)} ADD COLUMN {QuoteIdentifier(column.Name)} {StoreType(column)}");

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index)
    {
        var expressions = index.Parts
            .Select(part => this.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX " +
            $"{QuoteIdentifier(index.Name)} ON {QuoteIdentifier(table.Name)} ({string.Join(", ", expressions)})");
    }

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        new($"DROP INDEX IF EXISTS {QuoteIdentifier(index.Value)}");

    public async Task ExecuteAddColumn(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalColumnDefinition column,
        CancellationToken ct = default)
    {
        var sqlite = (SqliteConnection)connection;
        var tx = (SqliteTransaction?)transaction;
        var expectedType = StoreType(column);
        var held = await DeclaredType(sqlite, tx, table.Name, column.Name, ct).ConfigureAwait(false);
        if (held is not null)
        {
            if (string.Equals(held.Trim(), expectedType, StringComparison.OrdinalIgnoreCase)) return;
            throw new InvalidOperationException(
                $"Column '{column.Name}' of {table} was added concurrently as '{held}', but this host expects '{expectedType}'. " +
                "Two replicas sharing one SQLite database disagree about the entity's shape; deploy one version of it.");
        }

        await ExecuteNonQuery(sqlite, tx, AddColumn(table, column).Text, ct).ConfigureAwait(false);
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
        var sqlite = (SqliteConnection)connection;
        var tx = (SqliteTransaction?)transaction;
        var create = CreateIndex(table, index).Text;
        var drop = DropIndex(
            table,
            index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text;

        var owner = await InspectOwner(sqlite, tx, index.Name, ct).ConfigureAwait(false);
        if (owner is not null && !string.Equals(owner, table.Name, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Index '{index.Name}' for {table} is already owned by SQLite table '{owner}'. SQLite index names are " +
                "database-wide, so two entities cannot declare one name: give one of them another [Index(Name = ...)], " +
                "or omit the name so Koan derives one from the table. If that table is a partition of this entity, the " +
                $"index was built before each partition table took a copy of its own; drop it with DROP INDEX {QuoteIdentifier(index.Name)};");

        if (!replace && owner is not null) return;

        await ExecuteNonQuery(sqlite, tx, replace && owner is not null ? $"{drop}; {create}" : create, ct)
            .ConfigureAwait(false);
    }

    public async Task ExecuteCreateLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        bool replace = false,
        CancellationToken ct = default)
    {
        var sqlite = (SqliteConnection)connection;
        var tx = (SqliteTransaction?)transaction;
        var expected = SqliteLexical.Objects(this, table, lexical);
        var present = await ExistingLexicalObjects(sqlite, tx, expected, ct).ConfigureAwait(false);
        if (!replace && present.Count == expected.Count) return;

        var statements = new List<string>();
        foreach (var item in expected.Reverse())
            if (present.Contains(item.Name)) statements.Add(SqliteLexical.Drop(item.Name, item.Type));
        statements.AddRange(expected.Select(static item => item.Sql + ";"));
        await ExecuteNonQuery(sqlite, tx, string.Join(" ", statements), ct).ConfigureAwait(false);
    }

    public async Task<bool> HasLexicalIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical,
        CancellationToken ct = default)
    {
        var expected = SqliteLexical.Objects(this, table, lexical);
        var present = await ExistingLexicalObjects(
            (SqliteConnection)connection, (SqliteTransaction?)transaction, expected, ct).ConfigureAwait(false);
        return present.Count == expected.Count;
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
        command.CommandText = $"PRAGMA table_info({QuoteIdentifier(table)})";
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (!string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase)) continue;
            return reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
        }
        return null;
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

    private static async Task ExecuteNonQuery(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
