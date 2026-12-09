using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DuckDB.NET.Data;
using DuckDB.NET.Native;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.DuckDb.Infrastructure;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.DuckDb;

public sealed partial class DuckDbProvider :
    IRelationalDialect,
    IRelationalSetParameter,
    IRelationalJsonPaths
{
    private static readonly (string NativeCode, FailureMeaning Meaning)[] FailureEntries =
    [
        // The driver reports one `Constraint` type for every constraint kind, so the kind is read from the
        // driver's own wording (ConstraintKind); only a key or unique violation is a UniqueConflict.
        (ConstraintCode(ConstraintKinds.Unique), new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
        (ConstraintCode(ConstraintKinds.NotNull), AdapterFailureKind.Conflict),
        (ConstraintCode(ConstraintKinds.Check), AdapterFailureKind.Conflict),
        (ConstraintCode(ConstraintKinds.ForeignKey), AdapterFailureKind.Conflict),
        (nameof(DuckDBErrorType.Constraint), AdapterFailureKind.Conflict),
        (nameof(DuckDBErrorType.Transaction), AdapterFailureKind.Transient),
        (nameof(DuckDBErrorType.Io), AdapterFailureKind.Unreachable),
        (nameof(DuckDBErrorType.Connection), AdapterFailureKind.Unreachable),
        (nameof(DuckDBErrorType.Permission), AdapterFailureKind.Forbidden),
    ];

    internal static readonly FailureMap FailureMapping = new FailureMap(FailureEntries)
        .For<DuckDBException>(ReadDuckDbCodes, FailureEntries)
        .For<FileNotFoundException>(AdapterFailureKind.Unreachable)
        .For<DirectoryNotFoundException>(AdapterFailureKind.Unreachable)
        .For<IOException>(AdapterFailureKind.Unreachable)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), new FailureMeaning(AdapterFailureKind.Unreachable)),
            (nameof(AdapterReason.MissingDependency), new FailureMeaning(AdapterFailureKind.NotFound)));

    private static class ConstraintKinds
    {
        public const string Unique = "unique";
        public const string NotNull = "not-null";
        public const string Check = "check";
        public const string ForeignKey = "foreign-key";
    }

    private static string ConstraintCode(string kind) => $"{nameof(DuckDBErrorType.Constraint)}:{kind}";

    private static IEnumerable<string> ReadDuckDbCodes(DuckDBException error)
    {
        if (error.ErrorType == DuckDBErrorType.Constraint && ConstraintKind(error.Message) is { } kind)
            yield return ConstraintCode(kind);
        yield return error.ErrorType.ToString();
    }

    /// <summary>The kind of constraint a DuckDB constraint error names, or null when the wording names none.</summary>
    internal static string? ConstraintKind(string? message)
    {
        if (string.IsNullOrEmpty(message)) return null;
        if (message.Contains("NOT NULL", StringComparison.OrdinalIgnoreCase)) return ConstraintKinds.NotNull;
        if (message.Contains("CHECK constraint", StringComparison.OrdinalIgnoreCase)) return ConstraintKinds.Check;
        if (message.Contains("foreign key", StringComparison.OrdinalIgnoreCase)) return ConstraintKinds.ForeignKey;
        if (message.Contains("primary key", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("unique", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase)) return ConstraintKinds.Unique;
        return null;
    }

    // DuckDB accepts 30,000 parameters per statement and allows one writer per database process.
    private static readonly StoreProfile ProfileData = new(
        maxParameters: 30_000,
        singleWriterProcess: true,
        failures: FailureMapping,
        columnsLayout: true,
        schemaInvestigation: true);

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => ProfileData;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"$p{ordinal}";
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string ReadOnlyBegin => "BEGIN TRANSACTION READ ONLY";
    public bool ReadOnlyRequiresTransaction => false;
    public bool SupportsBatchedStatements => false;
    public bool StripParameterSigil => true;

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public object? Bind(object? value, Type physicalType) =>
        value is Enum enumValue ? EnumStorageEncoding.Format(enumValue) : value;

    public object? EncodeScalar(object? value) => value is Guid guid
        ? guid.ToString("D", CultureInfo.InvariantCulture)
        : ComparableScalarEncoding.EncodeComparand(value);

    public object? Read(object? raw, Type physicalType)
    {
        if (raw is UnmanagedMemoryStream stream)
        {
            using var _ = stream;
            if (stream.CanSeek) stream.Seek(0, SeekOrigin.Begin);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }
        return raw;
    }

    public object? ReadColumn(DbDataReader reader, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(reader);
        return string.Equals(reader.GetDataTypeName(ordinal), "TimestampTz", StringComparison.OrdinalIgnoreCase)
            ? reader.GetFieldValue<DateTimeOffset>(ordinal)
            : Read(reader.GetValue(ordinal), typeof(object));
    }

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

    // IRelationalSetParameter
    // Lists bind per member while the statement fits its parameter bound; the framework lowers the largest to one JSON value past it.
    public bool PreferInlineSetsUntilLimit => true;

    public bool CanBind(Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t == typeof(string) || t == typeof(char) || t == typeof(bool) || t == typeof(long) || t == typeof(int) ||
               t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort) || t == typeof(uint) ||
               t == typeof(double) || t == typeof(float) || t == typeof(Guid) || t == typeof(decimal) ||
               t == typeof(DateTime) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(DateTimeOffset);
    }

    public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
        => JsonSet(members) is { } set
            ? $"{column.Sql} {(negate ? "NOT IN" : "IN")} (SELECT {set.SetElementSql} FROM json_each(json({bind(set.Json)}), '$') AS koan_set)"
            : null;

    public string? CollectionMemberOf(
        SqlOperand column,
        IReadOnlyList<object?> members,
        SetMatch match,
        Type elementType,
        Func<object?, string> bind)
    {
        if (JsonSet(members) is not { } set) return null;
        var setParam = bind(set.Json);
        var array = $"CASE WHEN json_type({column.Sql}) = 'ARRAY' THEN {column.Sql} ELSE '[]' END";
        var element = JsonElementExpression("koan_element.value", elementType);
        var any = $"EXISTS (SELECT 1 FROM json_each({array}, '$') AS koan_element WHERE {element} IN (SELECT {set.SetElementSql} FROM json_each(json({setParam}), '$') AS koan_set))";
        return match switch
        {
            SetMatch.Any => any,
            SetMatch.None => $"(NOT {any})",
            _ => $"(NOT EXISTS (SELECT 1 FROM json_each(json({setParam}), '$') AS koan_set " +
                 $"WHERE {set.SetElementSql} NOT IN (SELECT {element} FROM json_each({array}, '$') AS koan_element WHERE {element} IS NOT NULL)))"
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

    public object? JsonArrayComparand(object? value, Type elementType) => RelationalDocumentText.Comparand(value) switch
    {
        decimal number => (double)number,
        var other => other
    };

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType)
    {
        var array = $"CASE WHEN json_type({column.Sql}) = 'ARRAY' THEN {column.Sql} ELSE '[]' END";
        var element = JsonElementExpression("koan_element.value", elementType);
        return $"EXISTS (SELECT 1 FROM json_each({array}, '$') AS koan_element WHERE {element} = {parameter})";
    }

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

    public string JsonParameterExpression(string parameter) => $"json({parameter})";

    public string PatchFromExcluded(SqlOperand currentExpr, SqlOperand excludedRoot, PhysicalPath path)
    {
        var patch = PatchObject(path.Segments, $"json_extract({excludedRoot.Sql}, {RelationalJsonPath.Literal(path.Segments)})");
        return $"json_merge_patch({currentExpr.Sql}, {patch})";
    }

    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    internal static string PatchObject(IReadOnlyList<string> segments, string leaf)
    {
        var expression = leaf;
        for (var index = segments.Count - 1; index >= 0; index--)
            expression = $"json_object({SqlLiteral.Quote(segments[index])}, {expression})";
        return expression;
    }

    private static string JsonElementExpression(string valueSql, Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        if (t == typeof(DateTime))
            return RelationalDocumentText.DateTimeOperand($"({valueSql} ->> '$')");
        if (t == typeof(bool))
            return $"TRY_CAST({valueSql} AS BOOLEAN)";
        if (t == typeof(byte) || t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) ||
            t == typeof(int) || t == typeof(uint) || t == typeof(long) || t == typeof(TimeSpan))
            return $"TRY_CAST({valueSql} AS BIGINT)";
        if (t == typeof(float) || t == typeof(double) || t == typeof(decimal))
            return $"TRY_CAST({valueSql} AS DOUBLE)";
        return $"({valueSql} ->> '$')";
    }

    private enum SetCategory { Text, Guid, Bool, Integral, Real, DateTime, DateOnly, TimeOnly, DateTimeOffset }

    private static (string Json, string SetElementSql)? JsonSet(IReadOnlyList<object?> members)
    {
        if (members.Count == 0) return null;
        var firstCategory = CategorizeSetMember(members[0]);
        if (firstCategory is null) return null;

        var json = new StringBuilder(members.Count * 16).Append('[');
        for (var index = 0; index < members.Count; index++)
        {
            if (index > 0) json.Append(',');
            var member = members[index];
            if (CategorizeSetMember(member) != firstCategory) return null;

            switch (member)
            {
                case string text: AppendJsonString(json, text); break;
                case char ch: AppendJsonString(json, ch.ToString()); break;
                case Guid guid: AppendJsonString(json, guid.ToString("D", CultureInfo.InvariantCulture)); break;
                case bool flag: json.Append(flag ? "true" : "false"); break;
                case byte v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case sbyte v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case short v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case ushort v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case int v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case uint v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case long v: json.Append(v.ToString(CultureInfo.InvariantCulture)); break;
                case float v when float.IsFinite(v): AppendJsonReal(json, v); break;
                case double v when double.IsFinite(v): AppendJsonReal(json, v); break;
                case decimal v: AppendJsonReal(json, (double)v); break;
                case DateTime dt:
                    AppendJsonString(json, dt.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                    break;
                case DateOnly d:
                    AppendJsonString(json, d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    break;
                case TimeOnly t:
                    AppendJsonString(json, t.ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture));
                    break;
                case DateTimeOffset dto:
                    AppendJsonString(json, dto.ToString("yyyy-MM-ddTHH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture));
                    break;
                default: return null;
            }
        }

        var setElementSql = firstCategory.Value switch
        {
            SetCategory.Text => "(koan_set.value ->> '$')",
            SetCategory.Guid => "CAST((koan_set.value ->> '$') AS UUID)",
            SetCategory.Bool => "TRY_CAST(koan_set.value AS BOOLEAN)",
            SetCategory.Integral => "TRY_CAST(koan_set.value AS BIGINT)",
            SetCategory.Real => "TRY_CAST(koan_set.value AS DOUBLE)",
            SetCategory.DateTime => "CAST((koan_set.value ->> '$') AS TIMESTAMP)",
            SetCategory.DateOnly => "CAST((koan_set.value ->> '$') AS DATE)",
            SetCategory.TimeOnly => "CAST((koan_set.value ->> '$') AS TIME)",
            SetCategory.DateTimeOffset => "CAST((koan_set.value ->> '$') AS TIMESTAMPTZ)",
            _ => null!
        };
        return (json.Append(']').ToString(), setElementSql);
    }

    private static SetCategory? CategorizeSetMember(object? value) => value switch
    {
        string or char => SetCategory.Text,
        Guid => SetCategory.Guid,
        bool => SetCategory.Bool,
        byte or sbyte or short or ushort or int or uint or long => SetCategory.Integral,
        float f when float.IsFinite(f) => SetCategory.Real,
        double d when double.IsFinite(d) => SetCategory.Real,
        decimal => SetCategory.Real,
        DateTime => SetCategory.DateTime,
        DateOnly => SetCategory.DateOnly,
        TimeOnly => SetCategory.TimeOnly,
        DateTimeOffset => SetCategory.DateTimeOffset,
        _ => null
    };

    private static void AppendJsonReal(StringBuilder json, double value)
    {
        if (value == 0.0)
        {
            json.Append("0.0");
            return;
        }
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        json.Append(text);
        if (text.IndexOfAny(['.', 'E', 'e']) < 0) json.Append(".0");
    }

    private static void AppendJsonString(StringBuilder json, string value) =>
        json.Append('"').Append(JsonEncodedText.Encode(value).ToString()).Append('"');

    private static bool IsNumeric(Type type) =>
        type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
        type == typeof(float) || type == typeof(double) || type == typeof(decimal);
}
