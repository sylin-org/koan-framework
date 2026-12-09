using System.Data.Common;
using System.Globalization;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Firebird;

public sealed partial class FirebirdProvider : IRelationalDdl
{
    private const int OctetsCharacterSetId = 1;
    private const int IscRelationUnknown = 335544580; // table unknown
    private static readonly SemaphoreSlim DdlGate = new(1, 1);

    public SemaphoreSlim? SerializationGate => DdlGate;
    public bool CatchMissingStoreOnRead => true;
    public bool IsMissingStoreError(Exception error) =>
        error is FbException fb && (FirebirdConnector.IsDatabaseAbsent(fb) || HasNumber(fb, IscRelationUnknown));

    private static bool HasNumber(FbException error, int number) =>
        error.ErrorCode == number || error.Errors.Cast<FbError>().Any(item => item.Number == number);

    public Task<RelationalTableShape?> Describe(
        DbConnection connection,
        RelationalTableDefinition table,
        DbTransaction? transaction = null,
        CancellationToken ct = default) =>
        DescribeCore((FbConnection)connection, table, (FbTransaction?)transaction, ct);

    public string QualifyTable(RelationalTableDefinition table) =>
        QuoteIdentifier(table.Name);

    public IReadOnlyList<SqlStatement> CreateTable(RelationalTableDefinition table)
    {
        var identity = table.Columns.Where(static column => column.IsIdentity).ToArray();
        // A single store-generated integer key becomes an IDENTITY column; anything else takes an
        // ordinary PRIMARY KEY and the application supplies the value.
        var generated = identity.Length == 1 && identity[0].IsGenerated && IsIntegerType(identity[0].ClrType);
        var definitions = table.Columns.Select(column => ColumnDefinition(column, generated)).ToList();
        definitions.Add($"PRIMARY KEY ({string.Join(", ", table.Identity.Select(QuoteIdentifier))})");
        return [new SqlStatement($"CREATE TABLE {QuoteIdentifier(table.Name)} ({string.Join(", ", definitions)})")];
    }

    public SqlStatement AddColumn(RelationalTableDefinition table, RelationalColumnDefinition column) =>
        // Never NOT NULL: Firebird refuses to add one to a populated table, and the only columns this
        // store declares NOT NULL are identity columns, which cannot arrive after the table.
        new($"ALTER TABLE {QuoteIdentifier(table.Name)} ADD {ColumnDefinition(column, generatedIdentity: false)}");

    public SqlStatement CreateIndex(RelationalTableDefinition table, RelationalIndexDefinition index)
    {
        var parts = index.Parts.Select(part => ColumnFor(table, part));
        return new SqlStatement(
            $"CREATE {(index.Unique ? "UNIQUE " : string.Empty)}INDEX {QuoteIdentifier(index.Name)} " +
            $"ON {QuoteIdentifier(table.Name)} ({string.Join(", ", parts)})");
    }

    public SqlStatement DropIndex(RelationalTableDefinition table, IndexName index) =>
        new($"DROP INDEX {QuoteIdentifier(index.Value)}");

    public async Task ExecuteCreateIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        RelationalIndexDefinition index,
        bool replace = false,
        CancellationToken ct = default)
    {
        var owner = await IndexOwner(connection, transaction, index.Name, ct).ConfigureAwait(false);
        if (owner is not null)
        {
            if (!string.Equals(owner, table.Name, StringComparison.Ordinal))
                throw new InvalidOperationException(
                    $"Index '{index.Name}' for {table} was not created: Firebird index names are database-wide, and " +
                    $"'{index.Name}' already belongs to table '{owner}'.");
            if (!replace) return;

            FirebirdConnector.ClearPool(route.ConnectionString);
            await ExecuteNonQuery(
                connection,
                transaction,
                DropIndex(
                    table,
                    index.IssuedName ?? throw new InvalidOperationException($"Index '{index.Name}' carries no issued name token.")).Text,
                ct).ConfigureAwait(false);
        }

        await ExecuteNonQuery(connection, transaction, CreateIndex(table, index).Text, ct).ConfigureAwait(false);
    }

    public async Task ExecuteDropIndex(
        DbConnection connection,
        DbTransaction? transaction,
        RelationalRoute route,
        RelationalTableDefinition table,
        IndexName index,
        CancellationToken ct = default)
    {
        if (await IndexOwner(connection, transaction, index.Value, ct).ConfigureAwait(false) is null)
            return;

        FirebirdConnector.ClearPool(route.ConnectionString);
        await ExecuteNonQuery(connection, transaction, DropIndex(table, index).Text, ct).ConfigureAwait(false);
    }

    private static async Task<string?> IndexOwner(
        DbConnection connection,
        DbTransaction? transaction,
        string indexName,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT TRIM(RDB$RELATION_NAME) FROM RDB$INDICES WHERE TRIM(RDB$INDEX_NAME) = @name";
        var param = command.CreateParameter();
        param.ParameterName = "name";
        param.Value = indexName;
        command.Parameters.Add(param);
        return (await command.ExecuteScalarAsync(ct).ConfigureAwait(false) as string)?.TrimEnd();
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

    internal static string ColumnFor(RelationalTableDefinition table, RelationalIndexPart part)
    {
        if (part.Path.IsNested)
        {
            if (part.Path.Segments.Count > 1)
                throw new NotSupportedException(
                    $"Index part '{part.Path}' for {table} has {part.Path.Segments.Count} segments and no top-level " +
                    "shadow column. Firebird mirrors only single-segment scalars into shadow columns and cannot index " +
                    "nested multi-segment paths.");
            return QuoteIdentifier(part.Path.Segments[0]);
        }

        var column = table.Columns.FirstOrDefault(value =>
            string.Equals(value.Name, part.Path.Name, StringComparison.Ordinal));
        return column is null
            ? throw new InvalidOperationException(
                $"Index part '{part.Path}' for {table} has no physical column to index. Firebird indexes columns only, " +
                "so a declared index must read a flat or single-segment scalar property of the mapped table.")
            : QuoteIdentifier(column.Name);
    }

    internal static async Task<RelationalTableShape?> DescribeCore(
        FbConnection connection,
        RelationalTableDefinition table,
        FbTransaction? transaction,
        CancellationToken ct)
    {
        var columns = new Dictionary<string, RelationalColumnState?>(StringComparer.OrdinalIgnoreCase);
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT TRIM(rf.RDB$FIELD_NAME),
                       fld.RDB$FIELD_TYPE,
                       COALESCE(fld.RDB$FIELD_SUB_TYPE, 0),
                       COALESCE(fld.RDB$FIELD_SCALE, 0),
                       COALESCE(fld.RDB$CHARACTER_SET_ID, 0),
                       COALESCE(rf.RDB$NULL_FLAG, fld.RDB$NULL_FLAG, 0),
                       CASE WHEN rf.RDB$IDENTITY_TYPE IS NOT NULL THEN 1 ELSE 0 END,
                       CASE WHEN fld.RDB$COMPUTED_SOURCE IS NOT NULL THEN 1 ELSE 0 END,
                       CASE WHEN rf.RDB$DEFAULT_SOURCE IS NOT NULL OR fld.RDB$DEFAULT_SOURCE IS NOT NULL THEN 1 ELSE 0 END
                  FROM RDB$RELATION_FIELDS rf
                  JOIN RDB$FIELDS fld ON fld.RDB$FIELD_NAME = rf.RDB$FIELD_SOURCE
                 WHERE rf.RDB$RELATION_NAME = @name
                 ORDER BY rf.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var name = reader.GetString(0);
                var fieldType = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                var subType = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                var scale = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
                var charSetId = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
                var notNull = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture) != 0;
                var isGenerated = Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture) != 0;
                var isProjected = Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture) != 0;
                var hasDefault = Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture) != 0;
                var (nativeType, family) = ClassifyField(fieldType, subType, scale, charSetId);
                columns[name] = new RelationalColumnState(
                    name,
                    Nullable: !notNull,
                    IsGenerated: isGenerated,
                    IsProjected: isProjected,
                    NativeType: nativeType)
                {
                    Family = family,
                    HasDefault = hasDefault
                };
            }
        }

        // No relational store holds a table with no columns, so an empty catalogue is an absent table.
        if (columns.Count == 0) return null;

        var key = new List<(int Ordinal, string Name)>();
        await using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT TRIM(s.RDB$FIELD_NAME), s.RDB$FIELD_POSITION
                FROM RDB$RELATION_CONSTRAINTS rc
                JOIN RDB$INDEX_SEGMENTS s ON s.RDB$INDEX_NAME = rc.RDB$INDEX_NAME
                WHERE rc.RDB$RELATION_NAME = @name AND rc.RDB$CONSTRAINT_TYPE = 'PRIMARY KEY'
                ORDER BY s.RDB$FIELD_POSITION
                """;
            command.Parameters.Add("@name", table.Name);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                key.Add((reader.GetInt32(1), reader.GetString(0)));
        }

        var indexes = new List<RelationalIndexState>();
        await using (var idxCommand = connection.CreateCommand())
        {
            idxCommand.Transaction = transaction;
            idxCommand.CommandText = """
                SELECT TRIM(i.RDB$INDEX_NAME)
                  FROM RDB$INDICES i
                  LEFT JOIN RDB$RELATION_CONSTRAINTS rc
                    ON rc.RDB$INDEX_NAME = i.RDB$INDEX_NAME
                   AND rc.RDB$CONSTRAINT_TYPE = 'PRIMARY KEY'
                 WHERE TRIM(i.RDB$RELATION_NAME) = @name
                   AND rc.RDB$CONSTRAINT_NAME IS NULL
                 ORDER BY i.RDB$INDEX_NAME
                """;
            idxCommand.Parameters.Add("@name", table.Name);
            await using var reader = await idxCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var indexName = reader.GetString(0);
                indexes.Add(new RelationalIndexState(indexName, $"DROP INDEX {QuoteIdentifier(indexName)};"));
            }
        }

        return new RelationalTableShape(
            columns,
            key.OrderBy(static part => part.Ordinal).Select(static part => part.Name).ToArray(),
            [],
            indexes);
    }

    private string ColumnDefinition(RelationalColumnDefinition column, bool generatedIdentity)
    {
        var identity = column.IsIdentity && generatedIdentity ? " GENERATED BY DEFAULT AS IDENTITY" : string.Empty;
        return $"{QuoteIdentifier(column.Name)} {StoreType(column)}{identity}" +
               (column.IsIdentity ? " NOT NULL" : string.Empty);
    }

    private static (string? NativeType, RelationalColumnFamily Family) ClassifyField(
        int fieldType,
        int subType,
        int scale,
        int charSetId)
    {
        return fieldType switch
        {
            7 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("SMALLINT", RelationalColumnFamily.Integer),
            8 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("INTEGER", RelationalColumnFamily.Integer),
            16 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("BIGINT", RelationalColumnFamily.Integer),
            26 => scale < 0 || subType is 1 or 2
                ? (subType == 2 ? "DECIMAL" : "NUMERIC", RelationalColumnFamily.Decimal)
                : ("INT128", RelationalColumnFamily.Integer),
            10 => ("FLOAT", RelationalColumnFamily.Real),
            27 => ("DOUBLE PRECISION", RelationalColumnFamily.Real),
            24 or 25 => ("DECFLOAT", RelationalColumnFamily.Decimal),
            23 => ("BOOLEAN", RelationalColumnFamily.Boolean),
            12 => ("DATE", RelationalColumnFamily.Date),
            13 => ("TIME", RelationalColumnFamily.Time),
            28 => ("TIME WITH TIME ZONE", RelationalColumnFamily.Time),
            35 => ("TIMESTAMP", RelationalColumnFamily.Timestamp),
            29 => ("TIMESTAMP WITH TIME ZONE", RelationalColumnFamily.TimestampTz),
            14 => charSetId == OctetsCharacterSetId
                ? ("CHAR CHARACTER SET OCTETS", RelationalColumnFamily.Binary)
                : ("CHAR", RelationalColumnFamily.Text),
            37 => charSetId == OctetsCharacterSetId
                ? ("VARCHAR CHARACTER SET OCTETS", RelationalColumnFamily.Binary)
                : ("VARCHAR", RelationalColumnFamily.Text),
            40 => ("CSTRING", RelationalColumnFamily.Text),
            261 => subType == 1
                ? ("BLOB SUB_TYPE TEXT", RelationalColumnFamily.Text)
                : ("BLOB SUB_TYPE BINARY", RelationalColumnFamily.Binary),
            _ => (null, RelationalColumnFamily.Unknown)
        };
    }

    private static bool IsIntegerType(Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        return value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
               value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong);
    }
}
