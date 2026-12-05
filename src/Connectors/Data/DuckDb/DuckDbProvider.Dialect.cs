using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.DuckDb.Infrastructure;
using Koan.Data.Connector.DuckDb.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.DuckDb;

public sealed partial class DuckDbProvider :
    IRelationalDialect,
    IRelationalJsonPaths
{
    // DuckDB accepts 30,000 parameters per statement and allows one writer per database process.
    private static readonly StoreProfile Profile = new(maxParameters: 30_000, singleWriterProcess: true);

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => Profile;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"$p{ordinal}";
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string ReadOnlyBegin => "BEGIN TRANSACTION READ ONLY";
    public bool StripParameterSigil => true;

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public object? Bind(object? value, Type physicalType) =>
        value is Enum enumValue ? EnumStorageEncoding.Format(enumValue) : value;

    public string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "JSON";
        var type = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (type == typeof(byte[])) return "BLOB";
        if (type == typeof(float)) return "REAL";
        if (type == typeof(double) || type == typeof(decimal)) return "DOUBLE";
        if (type == typeof(bool)) return "BOOLEAN";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)) return "SMALLINT";
        if (type == typeof(int) || type == typeof(uint)) return "INTEGER";
        if (type == typeof(long) || type == typeof(ulong) || type == typeof(TimeSpan)) return "BIGINT";
        if (type == typeof(DateTime)) return "TIMESTAMP";
        return "VARCHAR";
    }

    private static readonly string[] NestedTypePrefixes = ["STRUCT", "MAP", "UNION", "LIST"];

    public RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrEmpty(nativeType)) return RelationalColumnFamily.Unknown;
        var upper = nativeType.ToUpperInvariant();
        // A list, struct, map or union is no scalar family; a JSON value in one is read as text.
        if (upper.EndsWith(']') || NestedTypePrefixes.Any(prefix => upper.StartsWith(prefix, StringComparison.Ordinal)))
            return RelationalColumnFamily.Unknown;
        var head = upper.Split('(', 2)[0].Trim();
        return head switch
        {
            "JSON" => RelationalColumnFamily.Json,
            "VARCHAR" or "CHAR" or "BPCHAR" or "TEXT" or "STRING" => RelationalColumnFamily.Text,
            "BOOLEAN" or "BOOL" or "LOGICAL" => RelationalColumnFamily.Boolean,
            "TINYINT" or "SMALLINT" or "INTEGER" or "INT" or "BIGINT" or "HUGEINT" or "UTINYINT" or "USMALLINT" or
                "UINTEGER" or "UBIGINT" or "UHUGEINT" => RelationalColumnFamily.Integer,
            "DOUBLE" or "FLOAT" or "REAL" => RelationalColumnFamily.Real,
            "DECIMAL" or "NUMERIC" => RelationalColumnFamily.Decimal,
            "UUID" => RelationalColumnFamily.Uuid,
            "DATE" => RelationalColumnFamily.Date,
            "TIME" or "TIME WITH TIME ZONE" or "TIMETZ" => RelationalColumnFamily.Time,
            "TIMESTAMP WITH TIME ZONE" or "TIMESTAMPTZ" => RelationalColumnFamily.TimestampTz,
            "TIMESTAMP" or "DATETIME" or "TIMESTAMP_S" or "TIMESTAMP_MS" or "TIMESTAMP_NS" => RelationalColumnFamily.Timestamp,
            "INTERVAL" => RelationalColumnFamily.Interval,
            "BLOB" or "BYTEA" => RelationalColumnFamily.Binary,
            _ => RelationalColumnFamily.Unknown
        };
    }

    // IRelationalJsonPaths
    public int MaxDepth => int.MaxValue;
    public bool RewriteFreeIndexes => false;

    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var quoted = QuoteIdentifier(path.Name);
        var root = string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
        if (!path.IsNested) return root;
        var pathText = RelationalJsonPath.Literal(path.Segments);
        var type = Nullable.GetUnderlyingType(physicalType) ?? physicalType;
        return shape == MappingValueShape.Object
            ? $"({root} -> {pathText})"
            : IsNumeric(type) || type == typeof(TimeSpan)
                ? $"CAST({root} -> {pathText} AS DOUBLE)"
                : type == typeof(bool)
                    ? $"CAST({root} -> {pathText} AS BOOLEAN)"
                    : $"({root} ->> {pathText})";
    }

    public string DocumentOperand(string readSql, Type physicalType) =>
        RelationalDocumentText.IsDateTime(physicalType) ? RelationalDocumentText.DateTimeOperand(readSql) : readSql;

    public object? DocumentComparand(object? value, Type physicalType) =>
        RelationalDocumentText.Comparand(value);

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        $"EXISTS (SELECT 1 FROM json_each({column.Sql}, '$') AS koan_element WHERE koan_element.value = to_json({parameter}))";

    public string JsonArrayLength(SqlOperand column) => $"json_array_length({column.Sql})";

    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"EXISTS (SELECT 1 FROM json_each({column.Sql}, '$') AS koan_element WHERE (koan_element.value ->> '$') LIKE {patternParameter} ESCAPE '\\')";

    public string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType)
    {
        var pathText = RelationalJsonPath.Literal(elementSegments);
        var type = Nullable.GetUnderlyingType(elementValueType) ?? elementValueType;
        var extracted = $"json_extract(koan_element.value, {pathText})";
        var value = IsNumeric(type) || type == typeof(TimeSpan)
            ? $"CAST({extracted} AS DOUBLE)"
            : type == typeof(bool)
                ? $"CAST({extracted} AS BOOLEAN)"
                : $"json_extract_string(koan_element.value, {pathText})";
        if (type.IsEnum) value = RelationalEnumOrder.Rank(value, type);
        var array = $"CASE WHEN json_type({arraySql.Sql}) = 'ARRAY' THEN {arraySql.Sql} ELSE '[]' END";
        var aggregate = $"(SELECT {(max ? "MAX" : "MIN")}({value}) FROM json_each({array}, '$') AS koan_element)";
        return descending ? $"{aggregate} DESC NULLS LAST" : $"{aggregate} ASC NULLS FIRST";
    }

    public string Patch(SqlOperand column, FieldName path, string parameter) =>
        $"json_merge_patch(COALESCE({column.Sql}, '{{}}'), {PatchObject(path.Value.Split('.', StringSplitOptions.RemoveEmptyEntries), $"json({parameter})")})";

    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    internal static string PatchObject(IReadOnlyList<string> segments, string leaf)
    {
        var expression = leaf;
        for (var index = segments.Count - 1; index >= 0; index--)
            expression = $"json_object({RelationalJsonPath.SqlLiteral(segments[index])}, {expression})";
        return expression;
    }

    private static bool IsNumeric(Type type) =>
        type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
        type == typeof(float) || type == typeof(double) || type == typeof(decimal);
}
