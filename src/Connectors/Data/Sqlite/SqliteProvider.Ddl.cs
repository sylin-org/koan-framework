using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite;

public sealed partial class SqliteProvider : IRelationalDdl
{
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
}
