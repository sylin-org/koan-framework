using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer;

public sealed partial class SqlServerProvider : IRelationalDdl
{
    private const string TimestampType = "timestamp";
    private const string RowversionType = "rowversion";

    public async Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default)
    {
        var sqlConnection = (SqlConnection)connection;
        var tx = (SqlTransaction?)transaction;
        await using var command = sqlConnection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT c.name,
                   ty.name,
                   st.name,
                   c.is_nullable,
                   c.is_identity,
                   c.is_computed,
                   c.default_object_id,
                   ic.key_ordinal
              FROM sys.columns AS c
              JOIN sys.types AS ty ON ty.user_type_id = c.user_type_id
              LEFT JOIN sys.types AS st ON st.user_type_id = c.system_type_id
              LEFT JOIN sys.indexes AS i ON i.object_id = c.object_id AND i.is_primary_key = 1
              LEFT JOIN sys.index_columns AS ic
                ON ic.object_id = c.object_id AND ic.index_id = i.index_id AND ic.column_id = c.column_id
             WHERE c.object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@table), N'U')
             ORDER BY c.column_id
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
                var declaredType = reader.IsDBNull(1) ? string.Empty : reader.GetString(1).Trim();
                var systemType = reader.IsDBNull(2) ? declaredType : reader.GetString(2).Trim();
                var isRowversion = string.Equals(systemType, TimestampType, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(declaredType, RowversionType, StringComparison.OrdinalIgnoreCase);
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: reader.GetBoolean(3),
                    IsGenerated: reader.GetBoolean(4) || isRowversion,
                    IsProjected: reader.GetBoolean(5),
                    NativeType: declaredType.Length == 0 ? null : declaredType)
                {
                    Family = FamilyOf(systemType),
                    HasDefault = reader.GetInt32(6) != 0
                };
                if (!reader.IsDBNull(7)) key.Add((reader.GetByte(7), name));
            }
        }

        if (columns.Count == 0) return null;

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = sqlConnection.CreateCommand())
        {
            idxCommand.Transaction = tx;
            idxCommand.CommandText = """
                SELECT name
                  FROM sys.indexes
                 WHERE object_id = OBJECT_ID(QUOTENAME(@schema) + N'.' + QUOTENAME(@table), N'U')
                   AND is_primary_key = 0
                   AND name IS NOT NULL
                 ORDER BY name
                """;
            idxCommand.Parameters.AddWithValue("schema", table.Schema);
            idxCommand.Parameters.AddWithValue("table", table.Name);
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                indexes.Add(new RelationalIndexState(indexName, $"DROP INDEX {QuoteIdentifier(indexName)} ON {Qualify(table)};"));
            }
        }

        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            [],
            indexes);
    }

    public string QualifyTable(RelationalTableDefinition table) =>
        Qualify(table);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table)
    {
        var definitions = table.Columns.Select(ColumnDefinition).ToList();
        definitions.Add($"PRIMARY KEY NONCLUSTERED ({string.Join(", ", table.Identity.Select(QuoteIdentifier))})");
        return
        [
            new SqlStatement(
                $"IF SCHEMA_ID({SqlLiteral.Unicode(table.Schema)}) IS NULL EXEC({SqlLiteral.Unicode($"CREATE SCHEMA {QuoteIdentifier(table.Schema)}")}); " +
                $"IF OBJECT_ID({SqlLiteral.Unicode(Identifier(table))}, N'U') IS NULL CREATE TABLE {Qualify(table)} ({string.Join(", ", definitions)});")
        ];
    }

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        new($"ALTER TABLE {Qualify(table)} ADD {ColumnDefinition(column)}");

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index)
    {
        var columns = index.Parts.Select(part => Quoted(table, part));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(index.Name)} " +
            $"ON {Qualify(table)} ({string.Join(", ", columns)})");
    }

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        new($"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = {SqlLiteral.Unicode(index.Value)} AND object_id = OBJECT_ID({SqlLiteral.Unicode(Identifier(table))})) " +
            $"DROP INDEX {QuoteIdentifier(index.Value)} ON {Qualify(table)}");

    public async Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var create = CreateIndex(table, index).Text;
        string sql;
        if (replace)
        {
            var drop = DropIndex(
                table,
                index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token."));
            sql = $"{drop.Text}; {create}";
        }
        else
        {
            sql = $"IF NOT EXISTS (SELECT 1 FROM sys.indexes " +
                  $"WHERE name = {SqlLiteral.Unicode(index.Name)} AND object_id = OBJECT_ID({SqlLiteral.Unicode(Identifier(table))})) {create}";
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Quoted(RelationalTableDefinition table, RelationalIndexPart part)
    {
        if (!part.Path.IsNested) return QuoteIdentifier(part.Path.Name);
        var projected = table.Columns.FirstOrDefault(column => column.IsProjected && column.ProjectedFrom == part.Path)
            ?? throw new InvalidOperationException(
                $"Index part '{part.Path}' for {table} has no projected column to index. A declared index reads a " +
                "single scalar property, which this store always projects, so this is a mapping the schema owner " +
                "and this provider disagree about.");
        return QuoteIdentifier(projected.Name);
    }

    private string ColumnDefinition(RelationalColumnDefinition column)
    {
        // A projected column reads through the dialect, so its expression is the one queries emit. SQL Server
        // substitutes a persisted computed column for a matching JSON_VALUE only on that exact match.
        if (column.IsProjected)
        {
            var source = column.ProjectedFrom
                ?? throw new InvalidOperationException(
                    $"Projected column '{column.Name}' carries no source path to compute from.");
            return $"{QuoteIdentifier(column.Name)} AS " +
                   $"{Read(source, MappingValueShape.Scalar, column.ClrType)} PERSISTED";
        }

        var generated = column.IsIdentity && column.IsGenerated && IsNumeric(column.ClrType)
            ? " IDENTITY(1,1)"
            : string.Empty;
        return $"{QuoteIdentifier(column.Name)} {StoreType(column)}{generated} " +
               (column.IsIdentity ? "NOT NULL" : "NULL");
    }

    private static string Qualify(RelationalTableDefinition table) =>
        $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Name)}";

    private static string Identifier(RelationalTableDefinition table) =>
        $"{QuoteIdentifier(table.Schema)}.{QuoteIdentifier(table.Name)}";

    private static bool IsNumeric(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }
}
