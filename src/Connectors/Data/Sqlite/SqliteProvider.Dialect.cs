using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Sqlite.Infrastructure;
using Koan.Data.Connector.Sqlite.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.Sqlite;

namespace Koan.Data.Connector.Sqlite;

public sealed partial class SqliteProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalSetParameter,
    IRelationalJsonPaths,
    IRelationalFullText
{
    private const int LastScalar = 0x10FFFF;
    private const int FirstPastSurrogates = 0xE000;
    private const string CollateBinary = "COLLATE BINARY";

    // SQLite accepts 32,766 variables in a statement and allows one writer per database process.
    private static readonly (string NativeCode, FailureMeaning Meaning)[] FailureEntries =
    [
        (Constants.PrimaryKeyConstraint.ToString(CultureInfo.InvariantCulture),
            new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
        (Constants.UniqueConstraint.ToString(CultureInfo.InvariantCulture),
            new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
        (Constants.BusyCode.ToString(CultureInfo.InvariantCulture), AdapterFailureKind.Transient),
        (Constants.LockedCode.ToString(CultureInfo.InvariantCulture), AdapterFailureKind.Transient),
        ("14", AdapterFailureKind.Unreachable),
    ];

    private static readonly FailureMap FailureMapping = new FailureMap(FailureEntries)
        .For<SqliteException>(ReadSqliteCodes, FailureEntries)
        .For<DirectoryNotFoundException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable));

    private static readonly StoreProfile ProfileData = new(
        maxParameters: 32_766,
        singleWriterProcess: true,
        failures: FailureMapping,
        columnsLayout: true,
        schemaInvestigation: true);

    // Microsoft.Data.Sqlite writes decimal, Guid and temporal values bound to a TEXT column in a canonical text form
    // of its own, so the Columns layout (DATA-0183) may hold them in such a column without a codec.
    private static readonly RelationalForeignValueRules ForeignValueRules = new() { DriverWritesTextScalars = true };

    private static IEnumerable<string> ReadSqliteCodes(SqliteException error)
    {
        yield return error.SqliteExtendedErrorCode.ToString(CultureInfo.InvariantCulture);
        yield return error.SqliteErrorCode.ToString(CultureInfo.InvariantCulture);
    }

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => ProfileData;

    public object? EncodeScalar(object? value) => ComparableScalarEncoding.EncodeComparand(value);

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => true;
    public string ReadOnlyBegin => "PRAGMA query_only = ON";
    public string? ReadOnlyEnd => "PRAGMA query_only = OFF";
    public bool ReadOnlyRequiresTransaction => false;
    public RelationalForeignValueRules ForeignValues => ForeignValueRules;

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public string StringMatch(SqlOperand column, FilterOperator op, string value, Func<object?, string> bind)
    {
        if (op == FilterOperator.StartsWith && PrefixUpperBound(value) is { } upper)
            return $"({column.Sql} >= {bind(value)} {CollateBinary} AND {column.Sql} < {bind(upper)} {CollateBinary})";

        var literal = bind(value);
        return op switch
        {
            FilterOperator.StartsWith => $"(substr({column.Sql}, 1, length({literal})) = {literal})",
            FilterOperator.EndsWith => $"(substr({column.Sql}, length({column.Sql}) - length({literal}) + 1) = {literal})",
            FilterOperator.Contains => $"(instr({column.Sql}, {literal}) > 0)",
            _ => throw new NotSupportedException($"Operator '{op}' is not a scalar string match.")
        };
    }

    public string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "TEXT";
        var type = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (type == typeof(byte[])) return "BLOB";
        if (type == typeof(float) || type == typeof(double) || type == typeof(decimal)) return "REAL";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
            type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
            type == typeof(bool) || type == typeof(TimeSpan)) return "INTEGER";
        return "TEXT";
    }

    private static readonly string[] TextSpellings = ["CHAR", "CLOB", "TEXT", "GUID", "UUID", "DATE", "TIME", "JSON"];
    private static readonly string[] RealSpellings = ["REAL", "FLOA", "DOUB"];

    public RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrEmpty(nativeType)) return RelationalColumnFamily.Unknown;
        var type = nativeType.ToUpperInvariant();
        if (type.Contains("INT", StringComparison.Ordinal)) return RelationalColumnFamily.Integer;
        if (type.Contains("BOOL", StringComparison.Ordinal)) return RelationalColumnFamily.Boolean;
        if (TextSpellings.Any(spelling => type.Contains(spelling, StringComparison.Ordinal))) return RelationalColumnFamily.Text;
        if (type.Contains("BLOB", StringComparison.Ordinal)) return RelationalColumnFamily.Binary;
        if (RealSpellings.Any(spelling => type.Contains(spelling, StringComparison.Ordinal))) return RelationalColumnFamily.Real;
        return RelationalColumnFamily.Decimal;
    }

    // IRelationalHoldLock
    public async ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default)
    {
        var ms = Math.Max(0, (long)Math.Ceiling(timeout.TotalMilliseconds));
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA busy_timeout = {ms}";
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // IRelationalSavepoints
    public string Save(string name) => $"SAVEPOINT {name}";
    public string RollbackTo(string name) => $"ROLLBACK TO SAVEPOINT {name}";
    public string? Release(string name) => $"RELEASE SAVEPOINT {name}";

    // IRelationalSetParameter
    public bool CanBind(Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t == typeof(string) || t == typeof(char) || t == typeof(bool) || t == typeof(long) || t == typeof(int) ||
               t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) || t == typeof(ushort) || t == typeof(uint) ||
               t == typeof(double) || t == typeof(float) || t == typeof(Guid) || t == typeof(decimal) ||
               t == typeof(DateTime) || t == typeof(DateOnly);
    }

    public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
        => JsonSet(members) is { } json
            ? $"{column.Sql} {(negate ? "NOT IN" : "IN")} (SELECT value FROM json_each({bind(json)}))"
            : null;

    public string? CollectionMemberOf(
        SqlOperand column,
        IReadOnlyList<object?> members,
        SetMatch match,
        Type elementType,
        Func<object?, string> bind)
    {
        if (JsonSet(members) is not { } json) return null;
        var set = bind(json);
        var element = DocumentOperand("value", elementType);
        var any = $"EXISTS (SELECT 1 FROM json_each({column.Sql}) WHERE {element} IN (SELECT value FROM json_each({set})))";
        return match switch
        {
            SetMatch.Any => any,
            SetMatch.None => $"(NOT {any})",
            _ => $"(NOT EXISTS (SELECT 1 FROM json_each({set}) AS koan_set " +
                 $"WHERE koan_set.value NOT IN (SELECT {element} FROM json_each({column.Sql}) WHERE value IS NOT NULL)))"
        };
    }

    // IRelationalJsonPaths
    public int MaxDepth => int.MaxValue;
    public bool IndexesManagedFields => true;

    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var quoted = QuoteIdentifier(path.Name);
        var root = string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
        if (!path.IsNested) return root;
        var extracted = $"json_extract({root}, {RelationalJsonPath.Literal(path.Segments)})";
        var type = Nullable.GetUnderlyingType(physicalType) ?? physicalType;
        return IsNumeric(type) || type == typeof(bool) || type == typeof(TimeSpan)
            ? $"CAST({extracted} AS NUMERIC)"
            : extracted;
    }

    public string DocumentOperand(string readSql, Type physicalType) =>
        RelationalDocumentText.IsDateTime(physicalType) ? RelationalDocumentText.DateTimeOperand(readSql) : readSql;

    public object? DocumentComparand(object? value, Type physicalType) => RelationalDocumentText.Comparand(value);

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        $"EXISTS (SELECT 1 FROM json_each({column.Sql}) WHERE {DocumentOperand("value", elementType)} = {parameter})";

    public object? JsonArrayComparand(object? value, Type elementType) => RelationalDocumentText.Comparand(value) switch
    {
        decimal number => (double)number,
        var other => other
    };

    public string JsonArrayLength(SqlOperand column) => $"json_array_length({column.Sql})";

    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"EXISTS (SELECT 1 FROM json_each({column.Sql}) WHERE instr(value, {literalParameter}) > 0)";

    public string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType)
    {
        var extracted = $"json_extract(koan_element.value, {RelationalJsonPath.Literal(elementSegments)})";
        var type = Nullable.GetUnderlyingType(elementValueType) ?? elementValueType;
        var value = IsNumeric(type) || type == typeof(bool) || type == typeof(TimeSpan)
            ? $"CAST({extracted} AS NUMERIC)"
            : extracted;
        if (type.IsEnum) value = RelationalEnumOrder.Rank(value, type);
        var array = $"CASE WHEN json_type({arraySql.Sql}) = 'array' THEN {arraySql.Sql} ELSE '[]' END";
        var aggregate = $"(SELECT {(max ? "MAX" : "MIN")}({value}) FROM json_each({array}) AS koan_element)";
        return descending ? $"{aggregate} DESC" : $"{aggregate} ASC";
    }

    public string Patch(SqlOperand column, FieldName path, string parameter) =>
        $"json_set(COALESCE({column.Sql}, '{{}}'), {RelationalJsonPath.Literal(path.Value.Split('.', StringSplitOptions.RemoveEmptyEntries))}, json({parameter}))";

    public string JsonParameterExpression(string parameter) => $"json({parameter})";

    public string PatchFromExcluded(SqlOperand currentExpr, SqlOperand excludedRoot, PhysicalPath path)
    {
        var literal = RelationalJsonPath.Literal(path.Segments);
        return $"json_set({currentExpr.Sql}, {literal}, json({excludedRoot.Sql} -> {literal}))";
    }

    // IRelationalFullText
    public bool HasNativeSnippet => true;

    public string BuildSearchSql(
        RelationalFullTextTarget target,
        RelationalLexicalDefinition lexical,
        LexicalQuery query,
        string? whereSql,
        SqlParameters parameters,
        IRelationalDialect dialect)
    {
        var index = QuoteIdentifier(SqliteLexical.IndexName(target.Table));
        var select = $"SELECT {target.SelectQualified}, -bm25({index}) AS koan_score";
        if (query.Snippet is { } snippet)
        {
            select += $", snippet({index}, -1, @open, @close, @gap, @words) AS koan_snippet";
            parameters.Add("open", snippet.Open);
            parameters.Add("close", snippet.Close);
            parameters.Add("gap", "…");
            parameters.Add("words", snippet.Words);
        }
        parameters.Add("match", SqliteLexical.Match(query));
        return $"{select} FROM {index} JOIN {target.QualifiedTable} ON {target.QualifiedTable}.rowid = {index}.rowid " +
               $"WHERE {index} MATCH @match" + (whereSql is null ? string.Empty : $" AND ({whereSql})") +
               $" ORDER BY bm25({index}), {string.Join(", ", target.IdentityRoots.Select(root => $"{target.QualifiedTable}.{QuoteIdentifier(root)}"))}" +
               $" LIMIT {query.Limit} OFFSET {query.Offset}";
    }

    public string? BuildRebuildSql(RelationalFullTextTarget target, RelationalLexicalDefinition lexical)
    {
        var index = QuoteIdentifier(SqliteLexical.IndexName(target.Table));
        return $"INSERT INTO {index}({index}) VALUES ('rebuild')";
    }

    public string? BuildIndexedCountSql(RelationalFullTextTarget target, RelationalLexicalDefinition lexical) =>
        $"SELECT COUNT(1) FROM {QuoteIdentifier(SqliteLexical.DocumentSizeName(target.Table))}";

    public bool ShouldRetry(Exception exception, int attempt) =>
        exception is SqliteException { SqliteErrorCode: 17 } && attempt < 2;

    public string FormatMissingIndexError(
        Type entityType,
        string source,
        string provider,
        RelationalTableDefinition table,
        RelationalLexicalDefinition lexical) =>
        $"{entityType.Name} declares [Searchable] properties, but route '{source}' on provider " +
        $"'{provider}' does not hold its lexical index '{lexical.Name}' (the FTS5 table " +
        $"'{SqliteLexical.IndexName(table.Name)}', its source view and its triggers). Allow DDL on the route " +
        $"({Constants.Configuration.Keys.DdlPolicy}=AutoCreate) so the next use creates it, or create " +
        "the structures yourself.";

    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    internal static string? PrefixUpperBound(string prefix)
    {
        if (string.IsNullOrEmpty(prefix)) return null;
        if (System.Text.Rune.DecodeLastFromUtf16(prefix, out var last, out var consumed) != System.Buffers.OperationStatus.Done)
            return null;
        if (last.Value == LastScalar) return null;
        var next = last.Value + 1;
        if (!System.Text.Rune.IsValid(next)) next = FirstPastSurrogates;
        return string.Concat(prefix.AsSpan(0, prefix.Length - consumed), new System.Text.Rune(next).ToString());
    }

    internal static string? JsonSet(IReadOnlyList<object?> members)
    {
        if (members.Count == 0) return null;
        var json = new System.Text.StringBuilder(members.Count * 16).Append('[');
        for (var index = 0; index < members.Count; index++)
        {
            if (index > 0) json.Append(',');
            switch (members[index])
            {
                case string text: AppendString(json, text); break;
                case char character: AppendString(json, character.ToString()); break;
                case bool flag: json.Append(flag ? '1' : '0'); break;
                case long value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case int value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case short value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case byte value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case sbyte value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case ushort value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case uint value: json.Append(value.ToString(CultureInfo.InvariantCulture)); break;
                case double value when double.IsFinite(value): AppendReal(json, value); break;
                case float value when float.IsFinite(value): AppendReal(json, value); break;
                case Guid value: AppendString(json, value.ToString().ToUpperInvariant()); break;
                case decimal value: AppendString(json, value.ToString("0.0###########################", CultureInfo.InvariantCulture)); break;
                case DateTime value: AppendString(json, value.ToString(@"yyyy\-MM\-dd HH\:mm\:ss.FFFFFFF", CultureInfo.InvariantCulture).TrimEnd('.')); break;
                case DateOnly value: AppendString(json, value.ToString(@"yyyy\-MM\-dd", CultureInfo.InvariantCulture)); break;
                default: return null;
            }
        }
        return json.Append(']').ToString();
    }

    private static void AppendReal(System.Text.StringBuilder json, double value)
    {
        var text = value.ToString("R", CultureInfo.InvariantCulture);
        json.Append(text);
        if (text.IndexOfAny(['.', 'E', 'e']) < 0) json.Append(".0");
    }

    private static void AppendString(System.Text.StringBuilder json, string value) =>
        json.Append('"').Append(JsonEncodedText.Encode(value).ToString()).Append('"');

    private static bool IsNumeric(Type type) =>
        type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong) ||
        type == typeof(float) || type == typeof(double) || type == typeof(decimal);
}
