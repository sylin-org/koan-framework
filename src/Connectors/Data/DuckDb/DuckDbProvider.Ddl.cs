using System.Data.Common;
using System.Globalization;
using DuckDB.NET.Data;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.DuckDb;

public sealed partial class DuckDbProvider : IRelationalDdl
{
    private const string CatalogYes = "YES";
    private const string SequenceDefault = "nextval(";

    public ConnectionUse ReadDdlConnectionUse => ConnectionUse.ReadOnly;
    public ConnectionUse WriteDdlConnectionUse => ConnectionUse.Dedicated;

    public bool IsMissingStoreError(Exception error) =>
        error is IOException; // the connector throws FileNotFoundException for an absent file; a driver failure is never "absent"

    public async Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var duckdb = (DuckDBConnection)connection;
        var tx = (DuckDBTransaction?)transaction;

        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        await using (var command = duckdb.CreateCommand())
        {
            command.Transaction = tx;
            command.CommandText = "SELECT column_name, data_type, is_nullable, column_default FROM information_schema.columns " +
                                  "WHERE table_schema = 'main' AND table_name = $name ORDER BY ordinal_position";
            command.Parameters.Add(new DuckDBParameter("name", table.Name));
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                var type = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var nullable = !reader.IsDBNull(2) &&
                               string.Equals(reader.GetString(2), CatalogYes, StringComparison.OrdinalIgnoreCase);
                var defaultValue = reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture);
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: nullable,
                    IsGenerated: defaultValue is not null &&
                                 defaultValue.TrimStart().StartsWith(SequenceDefault, StringComparison.OrdinalIgnoreCase),
                    IsProjected: false,
                    NativeType: type.Length == 0 ? null : type)
                {
                    Family = FamilyOf(type),
                    HasDefault = defaultValue is not null
                };
            }
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        if (columns.Count == 0) return null;

        var key = new List<string>();
        await using (var command = duckdb.CreateCommand())
        {
            command.Transaction = tx;
            // The PK columns come back as an ordered JSON array — identity parts in constraint order.
            command.CommandText = "SELECT to_json(constraint_column_names) FROM duckdb_constraints() " +
                                  "WHERE schema_name = 'main' AND table_name = $name AND constraint_type = 'PRIMARY KEY'";
            command.Parameters.Add(new DuckDBParameter("name", table.Name));
            var json = await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string;
            if (!string.IsNullOrWhiteSpace(json))
                key.AddRange(System.Text.Json.JsonSerializer.Deserialize<string[]>(json) ?? []);
        }

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = duckdb.CreateCommand())
        {
            idxCommand.Transaction = tx;
            idxCommand.CommandText = "SELECT index_name FROM duckdb_indexes() WHERE schema_name = 'main' AND table_name = $name ORDER BY index_name";
            idxCommand.Parameters.Add(new DuckDBParameter("name", table.Name));
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                indexes.Add(new RelationalIndexState(indexName, $"DROP INDEX {QuoteIdentifier(indexName)};"));
            }
        }

        return new RelationalTableShape(columns, key.ToArray(), [], indexes);
    }

    public string QualifyTable(RelationalTableDefinition table) =>
        QuoteIdentifier(table.Name);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table)
    {
        var statements = new List<SqlStatement>();
        var identity = table.Columns.Where(static column => column.IsIdentity).ToArray();
        // A single generated key becomes a sequence-backed column, which is DuckDB's server-side identity.
        // Anything else - a composite key, or one the application supplies - takes an ordinary PRIMARY KEY.
        var generated = identity.Length == 1 && identity[0].IsGenerated;
        var sequence = generated ? $"koan_seq_{table.Name}_{identity[0].Name}" : null;
        if (sequence is not null)
            statements.Add(new SqlStatement($"CREATE SEQUENCE IF NOT EXISTS {QuoteIdentifier(sequence)} START 1"));

        var definitions = table.Columns.Select(column => generated && column.IsIdentity
                ? $"{QuoteIdentifier(column.Name)} {StoreType(column)} PRIMARY KEY DEFAULT nextval({SqlLiteral.Quote(QuoteIdentifier(sequence!))})"
                : $"{QuoteIdentifier(column.Name)} {StoreType(column)}" +
                  (column.IsIdentity ? " NOT NULL" : string.Empty))
            .ToList();
        if (!generated)
            definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(QuoteIdentifier))})");
        statements.Add(new SqlStatement(
            $"CREATE TABLE IF NOT EXISTS {QuoteIdentifier(table.Name)} ({string.Join(", ", definitions)})"));
        return statements;
    }

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        // Never NOT NULL: DuckDB refuses to add one to a populated table without a default, and the only
        // columns this store declares NOT NULL are identity columns, which cannot arrive after the table.
        new($"ALTER TABLE {QuoteIdentifier(table.Name)} ADD COLUMN IF NOT EXISTS {QuoteIdentifier(column.Name)} {StoreType(column)}");

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index)
    {
        var expressions = index.Parts
            .Select(part => this.ReadPath(part.Path, MappingValueShape.Scalar, part.PhysicalType));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX IF NOT EXISTS " +
            $"{QuoteIdentifier(index.Name)} ON {QuoteIdentifier(table.Name)} ({string.Join(", ", expressions)})");
    }

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        new($"DROP INDEX IF EXISTS {QuoteIdentifier(index.Value)}");
}
