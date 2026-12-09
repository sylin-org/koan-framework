using System.Globalization;
using System.Net.Sockets;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Relational.Npgsql.Runtime;

/// <summary>
/// Shared PostgreSQL-wire dialect rules used by <c>PostgresProvider</c> and <c>CockroachProvider</c> (Rel §2).
/// </summary>
public static class NpgsqlDialectHelper
{
    private static readonly (string NativeCode, FailureMeaning Meaning)[] FailureEntries =
    [
        (PostgresErrorCodes.UniqueViolation, new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)),
        (PostgresErrorCodes.SerializationFailure, AdapterFailureKind.Transient),
        (PostgresErrorCodes.DeadlockDetected, AdapterFailureKind.Transient),
        (PostgresErrorCodes.LockNotAvailable, AdapterFailureKind.Transient),
        ("28000", AdapterFailureKind.Unauthenticated),
        ("28P01", AdapterFailureKind.Unauthenticated),
        ("3D000", AdapterFailureKind.NotFound),
        ("08000", AdapterFailureKind.Unreachable),
        ("08001", AdapterFailureKind.Unreachable),
        ("08003", AdapterFailureKind.Unreachable),
        ("08004", AdapterFailureKind.Unreachable),
        ("08006", AdapterFailureKind.Unreachable),
        ("08007", AdapterFailureKind.Unreachable),
        ("08P01", AdapterFailureKind.Unreachable),
        ("57P01", AdapterFailureKind.Unreachable),
        ("57P02", AdapterFailureKind.Unreachable),
        ("57P03", AdapterFailureKind.Unreachable),
    ];

    public static readonly FailureMap Failures = new FailureMap(FailureEntries)
        .For<PostgresException>(
            static ex => string.IsNullOrEmpty(ex.SqlState) ? [] : [ex.SqlState],
            FailureEntries)
        .For<NpgsqlException>(
            static ex => ex is PostgresException ? [] : ex.InnerException is TimeoutException ? ["timeout"] : ["unreachable"],
            ("timeout", AdapterFailureKind.Timeout),
            ("unreachable", AdapterFailureKind.Unreachable))
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), new FailureMeaning(AdapterFailureKind.Unreachable)),
            (nameof(AdapterReason.Unauthenticated), new FailureMeaning(AdapterFailureKind.Unauthenticated)),
            (nameof(AdapterReason.MissingDependency), new FailureMeaning(AdapterFailureKind.NotFound)));

    // PostgreSQL accepts 65,535 parameters per statement.
    public static readonly StoreProfile Store = new(
        maxParameters: 65_535,
        failures: Failures,
        columnsLayout: true,
        schemaInvestigation: true);

    // Npgsql writes only UTC values into a timestamptz column, so Columns layout converts DateTime/DateTimeOffset
    // values bound to one through a UTC codec (DATA-0183).
    public static readonly RelationalForeignValueRules ForeignValues = new() { TimestampTzRequiresUtc = true };

    public static string Quote(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    public static SqlName Quote(ContainerName name) => new(Quote(name.Value));
    public static SqlName Quote(ColumnName name) => new(Quote(name.Value));
    public static SqlName Quote(IndexName name) => new(Quote(name.Value));
    public static string Parameter(int ordinal) => $"@p{ordinal}";
    public static string EscapeLike(string fragment) => fragment.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public static string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var quoted = Quote(path.Name);
        var root = string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
        if (!path.IsNested) return root;
        var literal = PathLiteral(path.Segments);
        if (shape == MappingValueShape.Object || IsCollection(physicalType)) return $"({root} #> {literal})";
        return Cast($"({root} #>> {literal})", physicalType);
    }

    public static string DocumentOperand(string readSql, Type physicalType) =>
        RelationalDocumentText.IsDateTime(physicalType)
            ? RelationalDocumentText.DateTimeOperand(readSql) + " COLLATE \"C\""
            : readSql;

    /// <summary>Npgsql has no parameter type for unsigned integers; they bind widened, as a filter on the member does.</summary>
    public static object? Bind(object? value) => Koan.Data.Relational.Mapping.RelationalUnsignedBinding.Widen(value);

    public static object? DocumentComparand(object? value, Type physicalType) =>
        RelationalDocumentText.Comparand(value);

    public static string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        $"EXISTS (SELECT 1 FROM {Elements(column.Sql)} item WHERE {Element(elementType)} = {parameter})";

    public static object? JsonArrayComparand(object? value, Type elementType) =>
        RelationalDocumentText.Comparand(value);

    public static string JsonArrayLength(SqlOperand column) => $"jsonb_array_length({column.Sql})";

    public static string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"EXISTS (SELECT 1 FROM jsonb_array_elements_text(CASE WHEN jsonb_typeof({column.Sql}) = 'array' THEN {column.Sql} ELSE '[]'::jsonb END) item WHERE item LIKE {patternParameter} ESCAPE '\\')";

    public static string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType)
    {
        var literal = PathLiteral(elementSegments);
        var value = Cast($"(koan_element.value #>> {literal})", elementValueType);
        if ((Nullable.GetUnderlyingType(elementValueType) ?? elementValueType).IsEnum)
            value = RelationalEnumOrder.Rank(value, elementValueType);
        var array = $"CASE WHEN jsonb_typeof({arraySql.Sql}) = 'array' THEN {arraySql.Sql} ELSE '[]'::jsonb END";
        var aggregate = $"(SELECT {(max ? "MAX" : "MIN")}({value}) FROM jsonb_array_elements({array}) AS koan_element(value))";
        return descending ? $"{aggregate} DESC NULLS LAST" : $"{aggregate} ASC NULLS FIRST";
    }

    public static string Patch(SqlOperand column, FieldName path, string parameter)
    {
        var segments = path.Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return $"jsonb_set(COALESCE({column.Sql}, '{{}}'::jsonb), {PathLiteral(segments)}, CAST({parameter} AS jsonb), true)";
    }

    public static string JsonParameterExpression(string parameter) => $"CAST({parameter} AS jsonb)";

    public static string PatchFromExcluded(SqlOperand currentExpr, SqlOperand excludedRoot, PhysicalPath path) =>
        $"jsonb_set({currentExpr.Sql}, {PathLiteral(path.Segments)}, COALESCE({excludedRoot.Sql} #> {PathLiteral(path.Segments)}, 'null'::jsonb), true)";

    public static bool CanBind(Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t == typeof(string) || t == typeof(char) || t == typeof(long) || t == typeof(int) || t == typeof(short) || t == typeof(byte) || t == typeof(sbyte) ||
               t == typeof(Guid) || t == typeof(decimal) || t == typeof(double) || t == typeof(float) ||
               t == typeof(bool) || t == typeof(TimeSpan) || t == typeof(DateOnly) || t == typeof(TimeOnly) ||
               t == typeof(DateTime) || t == typeof(DateTimeOffset);
    }

    public static string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
        => TypedArray(members) is { } array
            ? negate
                ? $"{column.Sql} <> ALL({bind(new SqlArrayParameter(array))})"
                : $"{column.Sql} = ANY({bind(new SqlArrayParameter(array))})"
            : null;

    public static string? CollectionMemberOf(
        SqlOperand column,
        IReadOnlyList<object?> members,
        SetMatch match,
        Type elementType,
        Func<object?, string> bind)
    {
        if (TypedArray(members) is not { } array) return null;
        var set = bind(new SqlArrayParameter(array));
        var element = Element(elementType);
        var any = $"EXISTS (SELECT 1 FROM {Elements(column.Sql)} item WHERE {element} = ANY({set}))";
        return match switch
        {
            SetMatch.Any => any,
            SetMatch.None => $"(NOT {any})",
            _ => $"(NOT EXISTS (SELECT 1 FROM unnest({set}) AS koan_set(v) " +
                 $"WHERE koan_set.v NOT IN (SELECT {element} FROM {Elements(column.Sql)} item WHERE item IS NOT NULL)))"
        };
    }

    public static Array? TypedArray(IReadOnlyList<object?> members) => members.Count == 0 ? null : members[0] switch
    {
        string => Typed<string>(members),
        long => Typed<long>(members),
        int => Typed<int>(members),
        short => Typed<short>(members),
        // PostgreSQL has no one-byte integer: a byte lives in a smallint, so a byte list binds as the smallint array.
        byte or sbyte => Widened<short>(members),
        // A char is stored as text (a column) or a JSON string (a document), so a char list binds as the text array.
        char => Text(members),
        Guid => Typed<Guid>(members),
        decimal => Typed<decimal>(members),
        double => Typed<double>(members),
        float => Typed<float>(members),
        bool => Typed<bool>(members),
        TimeSpan => Typed<TimeSpan>(members),
        DateOnly => Typed<DateOnly>(members),
        TimeOnly => Typed<TimeOnly>(members),
        DateTime first => Typed<DateTime>(members) is { } instants && instants.All(instant => instant.Kind == first.Kind)
            ? instants
            : null,
        DateTimeOffset => Typed<DateTimeOffset>(members) is { } offsets && offsets.All(static o => o.Offset == TimeSpan.Zero)
            ? offsets
            : null,
        _ => null
    };

    public static string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "jsonb";
        var value = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (value.IsEnum) value = typeof(string);
        if (value == typeof(short) || value == typeof(byte) || value == typeof(sbyte)) return "smallint";
        if (value == typeof(int) || value == typeof(ushort)) return "integer";
        if (value == typeof(long) || value == typeof(uint)) return "bigint";
        if (value == typeof(bool)) return "boolean";
        if (value == typeof(decimal)) return "numeric";
        if (value == typeof(float)) return "real";
        if (value == typeof(double)) return "double precision";
        if (value == typeof(Guid)) return "uuid";
        if (value == typeof(DateTime)) return "timestamp";
        if (value == typeof(DateTimeOffset)) return "timestamptz";
        if (value == typeof(DateOnly)) return "date";
        if (value == typeof(TimeOnly)) return "time";
        if (value == typeof(TimeSpan)) return "interval";
        if (value == typeof(byte[])) return "bytea";
        return "text";
    }

    public static RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrEmpty(nativeType)) return RelationalColumnFamily.Unknown;
        return nativeType.ToLowerInvariant() switch
        {
            "json" or "jsonb" => RelationalColumnFamily.Json,
            "text" or "varchar" or "character varying" or "bpchar" or "char" or "name" or "citext" or "xml" =>
                RelationalColumnFamily.Text,
            "bool" or "boolean" => RelationalColumnFamily.Boolean,
            "int2" or "int4" or "int8" or "oid" or "smallint" or "integer" or "bigint" => RelationalColumnFamily.Integer,
            "float4" or "float8" or "real" or "double precision" => RelationalColumnFamily.Real,
            "numeric" or "decimal" or "money" => RelationalColumnFamily.Decimal,
            "uuid" => RelationalColumnFamily.Uuid,
            "date" => RelationalColumnFamily.Date,
            "time" or "timetz" or "time without time zone" or "time with time zone" => RelationalColumnFamily.Time,
            "timestamp" or "timestamp without time zone" => RelationalColumnFamily.Timestamp,
            "timestamptz" or "timestamp with time zone" => RelationalColumnFamily.TimestampTz,
            "interval" => RelationalColumnFamily.Interval,
            "bytea" => RelationalColumnFamily.Binary,
            _ => RelationalColumnFamily.Unknown
        };
    }

    public static string SaveSavepoint(string name) => $"SAVEPOINT {name}";
    public static string RollbackSavepoint(string name) => $"ROLLBACK TO SAVEPOINT {name}";
    public static string ReleaseSavepoint(string name) => $"RELEASE SAVEPOINT {name}";
    public static SqlStatement ClearTable(ContainerName table) => new($"TRUNCATE TABLE {Quote(table.Value)}");

    public static async Task<bool> DatabaseExists(
        string connectionString,
        string maintenanceDatabase = "postgres",
        CancellationToken ct = default)
    {
        var builder = NpgsqlConnector.Build(connectionString);
        var database = builder.Database;
        if (string.IsNullOrWhiteSpace(database) ||
            string.Equals(database, maintenanceDatabase, StringComparison.OrdinalIgnoreCase))
            return true;

        builder.Database = maintenanceDatabase;
        NpgsqlConnector.BoundMaintenancePool(builder);
        await using var maintenance = new NpgsqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var check = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", maintenance)
        { Parameters = { new NpgsqlParameter { Value = database } } };
        return await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is not null;
    }

    public static Task CreateDatabase(string connectionString, CancellationToken ct = default) =>
        CreateDatabase(connectionString, "postgres", ct);

    public static async Task CreateDatabase(
        string connectionString,
        string maintenanceDatabase,
        CancellationToken ct = default)
    {
        var builder = NpgsqlConnector.Build(connectionString);
        var database = builder.Database;
        if (string.IsNullOrWhiteSpace(database))
            throw new InvalidOperationException(
                "PostgreSQL reported a missing database, but no database name is configured. Set Database in the source connection string before automatic provisioning.");
        builder.Database = maintenanceDatabase;
        NpgsqlConnector.BoundMaintenancePool(builder);
        await using var maintenance = new NpgsqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var check = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = $1", maintenance)
        { Parameters = { new NpgsqlParameter { Value = database } } };
        if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is null)
        {
            try
            {
                await using var create = new NpgsqlCommand($"CREATE DATABASE {Quote(database)}", maintenance);
                await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            catch (PostgresException race) when (race.SqlState == "42P04")
            {
                // Another provisioner created it concurrently.
            }
        }
    }

    public static string EscapePath(string value)
    {
        var plain = value.Length > 0 && !string.Equals(value, "NULL", StringComparison.OrdinalIgnoreCase);
        for (var i = 0; plain && i < value.Length; i++)
            plain = char.IsLetterOrDigit(value[i]) || value[i] == '_';
        return plain
            ? value
            : "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    public static string PathLiteral(IEnumerable<string> segments) =>
        SqlLiteral.Quote("{" + string.Join(',', segments.Select(EscapePath)) + "}");

    private static string Elements(string columnSql) =>
        $"jsonb_array_elements_text(CASE WHEN jsonb_typeof({columnSql}) = 'array' THEN {columnSql} ELSE '[]'::jsonb END)";

    private static string Element(Type elementType) =>
        (Nullable.GetUnderlyingType(elementType) ?? elementType) is var type && (type == typeof(double) || type == typeof(float))
            ? "(item)::double precision"
            : DocumentOperand(Cast("item", elementType), elementType);

    private static string Cast(string expression, Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        if (effective.IsEnum) effective = typeof(string);
        if (effective == typeof(bool)) return $"({expression})::boolean";
        if (effective == typeof(byte) || effective == typeof(sbyte) || effective == typeof(short) ||
            effective == typeof(ushort) || effective == typeof(int) || effective == typeof(uint) ||
            effective == typeof(long) || effective == typeof(ulong) || effective == typeof(TimeSpan))
            return $"({expression})::bigint";
        if (effective == typeof(float) || effective == typeof(double) || effective == typeof(decimal))
            return $"({expression})::numeric";
        return expression;
    }

    private static bool IsCollection(Type type) =>
        type != typeof(string) && type != typeof(byte[]) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);

    private static T[]? Widened<T>(IReadOnlyList<object?> members) where T : struct, IConvertible
    {
        var values = new T[members.Count];
        for (var index = 0; index < members.Count; index++)
        {
            if (members[index] is not (byte or sbyte)) return null;
            values[index] = (T)Convert.ChangeType(members[index], typeof(T), System.Globalization.CultureInfo.InvariantCulture);
        }
        return values;
    }

    private static string[]? Text(IReadOnlyList<object?> members)
    {
        var values = new string[members.Count];
        for (var index = 0; index < members.Count; index++)
        {
            if (members[index] is not char value) return null;
            values[index] = value.ToString();
        }
        return values;
    }

    private static T[]? Typed<T>(IReadOnlyList<object?> members)
    {
        var values = new T[members.Count];
        for (var index = 0; index < members.Count; index++)
        {
            if (members[index] is not T value) return null;
            values[index] = value;
        }
        return values;
    }
}
