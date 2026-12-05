using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.SqlServer.Infrastructure;
using Koan.Data.Connector.SqlServer.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Data.SqlClient;

namespace Koan.Data.Connector.SqlServer;

public sealed partial class SqlServerProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalSetParameter,
    IRelationalJsonPaths,
    IRelationalFastCount,
    IRelationalFastClear,
    IRelationalDatabaseCreation
{
    // Koan limits SQL Server statements at 2,000 bound parameters (under SqlClient's measured 2,098 hard limit).
    private static readonly StoreProfile Profile = new(maxParameters: 2_000);

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => Profile;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Top;
    public UpsertShape Upsert => UpsertShape.UpdateThenInsert;
    public ReturnShape Return => ReturnShape.OutputBeforeValues;
    public bool OrdersNullsFirstAscending => true;
    public string ReadOnlyBegin => string.Empty;

    public string EscapeLike(string fragment) => fragment
        .Replace("[", "[[]", StringComparison.Ordinal)
        .Replace("%", "[%]", StringComparison.Ordinal)
        .Replace("_", "[_]", StringComparison.Ordinal);

    public string StringMatch(SqlOperand column, FilterOperator op, string value, Func<object?, string> bind)
    {
        var escaped = EscapeLike(value);
        var pattern = op switch
        {
            FilterOperator.StartsWith => escaped + "%",
            FilterOperator.EndsWith => "%" + escaped,
            FilterOperator.Contains => "%" + escaped + "%",
            _ => throw new NotSupportedException($"Operator '{op}' is not a scalar string match.")
        };
        return $"({column.Sql} COLLATE {Constants.IdentityCollation} LIKE {bind(pattern)})";
    }

    public object? Bind(object? value, Type physicalType) => SqlServerDateTime.Exact(value);

    public bool CanIndexKey(Type physicalType)
    {
        var value = Nullable.GetUnderlyingType(physicalType) ?? physicalType;
        return value != typeof(string) && value != typeof(byte[]);
    }

    public string StoreType(RelationalColumnDefinition column)
    {
        if (column.Shape == RelationalStorageShape.Structured) return "nvarchar(max)";
        var value = Nullable.GetUnderlyingType(column.ClrType) ?? column.ClrType;
        if (value.IsEnum) value = typeof(string);
        if (column.IsProjected)
        {
            // Projected columns are AS <ReadPath> PERSISTED without an explicit column type, so SQL Server infers
            // these exact types from Cast(...) and JSON_VALUE(...).
            if (value == typeof(bool)) return "bit";
            if (value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
                value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong) ||
                value == typeof(TimeSpan)) return "bigint";
            if (value == typeof(float) || value == typeof(double) || value == typeof(decimal)) return "decimal(38,10)";
            return "nvarchar(4000)";
        }
        if (value == typeof(bool)) return "bit";
        if (value == typeof(byte) || value == typeof(sbyte) || value == typeof(short)) return "smallint";
        if (value == typeof(int) || value == typeof(ushort)) return "int";
        if (value == typeof(long) || value == typeof(uint) || value == typeof(TimeSpan)) return "bigint";
        if (value == typeof(float)) return "real";
        if (value == typeof(double)) return "float";
        if (value == typeof(decimal)) return "decimal(38,10)";
        if (value == typeof(Guid)) return "uniqueidentifier";
        if (value == typeof(DateTime)) return "datetime2";
        if (value == typeof(DateTimeOffset)) return "datetimeoffset";
        if (value == typeof(DateOnly)) return "date";
        if (value == typeof(TimeOnly)) return "time";
        if (value == typeof(byte[])) return "varbinary(max)";
        return column.IsIdentity ? $"nvarchar(450) COLLATE {Constants.IdentityCollation}" : "nvarchar(max)";
    }

    public RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrWhiteSpace(nativeType)) return RelationalColumnFamily.Unknown;
        var token = nativeType.Trim().Split(['(', ' '], 2, StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();
        return token switch
        {
            "json" => RelationalColumnFamily.Json,
            "char" or "varchar" or "text" or "nchar" or "nvarchar" or "ntext" or "xml" or "sysname" =>
                RelationalColumnFamily.Text,
            "bit" => RelationalColumnFamily.Boolean,
            "tinyint" or "smallint" or "int" or "bigint" => RelationalColumnFamily.Integer,
            "real" or "float" => RelationalColumnFamily.Real,
            "decimal" or "numeric" or "money" or "smallmoney" => RelationalColumnFamily.Decimal,
            "binary" or "varbinary" or "image" or "timestamp" or "rowversion" => RelationalColumnFamily.Binary,
            "uniqueidentifier" => RelationalColumnFamily.Uuid,
            "date" => RelationalColumnFamily.Date,
            "time" => RelationalColumnFamily.Time,
            "datetime" or "smalldatetime" or "datetime2" => RelationalColumnFamily.Timestamp,
            "datetimeoffset" => RelationalColumnFamily.TimestampTz,
            _ => RelationalColumnFamily.Unknown
        };
    }

    // IRelationalHoldLock
    public async ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default)
    {
        var lockTimeoutMs = Math.Max(0, (int)Math.Ceiling(timeout.TotalMilliseconds));
        await using var command = ((SqlConnection)connection).CreateCommand();
        command.CommandTimeout = Math.Max(30, (int)Math.Ceiling(timeout.TotalSeconds) + 5);
        command.CommandText =
            "DECLARE @rc int; " +
            "EXEC @rc = sp_getapplock @Resource = @key, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = @ms; " +
            "SELECT @rc;";
        command.Parameters.AddWithValue("@key", AppLockResource(unitKey));
        command.Parameters.AddWithValue("@ms", lockTimeoutMs);
        var rc = Convert.ToInt32(await command.ExecuteScalarAsync(ct).ConfigureAwait(false), CultureInfo.InvariantCulture);
        if (rc < 0)
            throw new TimeoutException($"Another held transaction kept the SQL Server store for {timeout}.");
    }

    // IRelationalSavepoints
    public string Save(string name) => $"SAVE TRANSACTION {name}";
    public string RollbackTo(string name) => $"ROLLBACK TRANSACTION {name}";
    public string? Release(string name) => null;

    // IRelationalSetParameter
    public bool CanBind(Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t == typeof(string) || t == typeof(char) || t == typeof(double) || t == typeof(float) ||
               t == typeof(decimal) || t == typeof(Guid) || t == typeof(DateTime) || t == typeof(DateTimeOffset) ||
               t == typeof(bool) || t == typeof(long) || t == typeof(int) || t == typeof(short) || t == typeof(byte);
    }

    public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
    {
        if (SqlServerJsonSet.Select(members, bind) is not { } set) return null;
        return negate
            ? $"NOT EXISTS (SELECT 1 FROM ({set}) koan_set(koan_value) WHERE koan_set.koan_value = {column.Sql})"
            : $"{column.Sql} IN ({set})";
    }

    public string? CollectionMemberOf(
        SqlOperand column,
        IReadOnlyList<object?> members,
        SetMatch match,
        Type elementType,
        Func<object?, string> bind)
    {
        if (SqlServerJsonSet.Select(members, bind) is not { } set) return null;
        var element = Element(elementType);
        var any = $"EXISTS (SELECT 1 FROM OPENJSON({column.Sql}) item WHERE {element} IN ({set}))";
        return match switch
        {
            SetMatch.Any => any,
            SetMatch.None => $"(NOT {any})",
            _ => $"(NOT EXISTS (SELECT 1 FROM ({set}) koan_set(koan_value) " +
                 $"WHERE koan_set.koan_value NOT IN (SELECT {element} FROM OPENJSON({column.Sql}) item WHERE {element} IS NOT NULL)))"
        };
    }

    // IRelationalJsonPaths
    public int MaxDepth => int.MaxValue;
    public bool ProjectsScalarColumns => true;
    public bool RewriteFreeIndexes => true;

    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var quoted = QuoteIdentifier(path.Name);
        var root = string.IsNullOrEmpty(rowQualifier) ? quoted : $"{rowQualifier}.{quoted}";
        if (!path.IsNested) return root;
        var jsonPath = RelationalJsonPath.Literal(path.Segments, storedSpelling: true);
        if (shape == MappingValueShape.Object || IsCollection(physicalType))
            return $"JSON_QUERY({root}, {jsonPath})";
        return Cast($"JSON_VALUE({root}, {jsonPath})", physicalType);
    }

    public string DocumentOperand(string readSql, Type physicalType) =>
        RelationalDocumentText.IsDateTime(physicalType) ? DateTimeOperand(readSql) : readSql;

    public object? DocumentComparand(object? value, Type physicalType) =>
        RelationalDocumentText.Comparand(value);

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        $"EXISTS (SELECT 1 FROM OPENJSON({column.Sql}) item WHERE {Element(elementType)} = {parameter})";

    public object? JsonArrayComparand(object? value, Type elementType) =>
        RelationalDocumentText.Comparand(value);

    public string JsonArrayLength(SqlOperand column) => $"(SELECT COUNT(1) FROM OPENJSON({column.Sql}))";

    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        $"EXISTS (SELECT 1 FROM OPENJSON(ISNULL({column.Sql}, N'[]')) item WHERE item.[value] COLLATE Latin1_General_BIN2 LIKE {patternParameter})";

    public string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType)
    {
        var value = Cast($"JSON_VALUE(koan_element.[value], {RelationalJsonPath.Literal(elementSegments, storedSpelling: true)})", elementValueType);
        if ((Nullable.GetUnderlyingType(elementValueType) ?? elementValueType).IsEnum)
            value = RelationalEnumOrder.Rank(value, elementValueType);
        var aggregate = $"(SELECT {(max ? "MAX" : "MIN")}({value}) FROM OPENJSON(ISNULL({arraySql.Sql}, N'[]')) AS koan_element)";
        return descending ? $"{aggregate} DESC" : $"{aggregate} ASC";
    }

    public string Patch(SqlOperand column, FieldName path, string parameter) =>
        $"JSON_MODIFY(COALESCE({column.Sql}, N'{{}}'), {RelationalJsonPath.Literal(path.Value.Split('.', StringSplitOptions.RemoveEmptyEntries), storedSpelling: true)}, {parameter})";

    // IRelationalFastCount
    public SqlStatement Estimate(ContainerName table) => new(
        $"SELECT SUM(p.row_count) FROM sys.dm_db_partition_stats p WHERE p.object_id = OBJECT_ID(N'{QuoteIdentifier(table.Value).Replace("'", "''", StringComparison.Ordinal)}') AND p.index_id IN (0, 1)");

    // IRelationalFastClear
    public SqlStatement Clear(ContainerName table) => new($"TRUNCATE TABLE {QuoteIdentifier(table.Value)}");

    // IRelationalDatabaseCreation
    public async Task CreateDatabase(string connectionString, CancellationToken ct = default)
    {
        var builder = new SqlConnectionStringBuilder(connectionString);
        var catalog = builder.InitialCatalog;
        builder.InitialCatalog = "master";
        await using var maintenance = new SqlConnection(builder.ConnectionString);
        await maintenance.OpenAsync(ct).ConfigureAwait(false);
        await using var create = new SqlCommand(
            $"IF DB_ID(N'{catalog.Replace("'", "''", StringComparison.Ordinal)}') IS NULL CREATE DATABASE [{catalog.Replace("]", "]]", StringComparison.Ordinal)}];",
            maintenance);
        await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static string QuoteIdentifier(string identifier) =>
        $"[{identifier.Replace("]", "]]", StringComparison.Ordinal)}]";

    internal static string AppLockResource(string unitKey) =>
        "koan:hold:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(unitKey))).ToLowerInvariant();

    private static string DateTimeOperand(string text)
    {
        var zone = $"(CASE WHEN RIGHT({text}, 1) = 'Z' THEN 1 " +
                   $"WHEN SUBSTRING({text}, LEN({text}) - 5, 1) IN ('+', '-') THEN 6 ELSE 0 END)";
        var fraction = $"(CASE WHEN SUBSTRING({text}, 20, 1) = '.' " +
                       $"THEN SUBSTRING({text}, 21, LEN({text}) - 20 - {zone}) ELSE '' END)";
        return $"(LEFT({text}, 19) + '.' + LEFT({fraction} + '0000000', 7))";
    }

    private string Element(Type elementType) => DocumentOperand(Cast("item.[value]", elementType), elementType);

    private static string Cast(string expression, Type type)
    {
        var value = Nullable.GetUnderlyingType(type) ?? type;
        if (value.IsEnum) value = typeof(string);
        if (value == typeof(bool)) return $"TRY_CONVERT(bit, {expression})";
        if (value == typeof(byte) || value == typeof(sbyte) || value == typeof(short) || value == typeof(ushort) ||
            value == typeof(int) || value == typeof(uint) || value == typeof(long) || value == typeof(ulong) ||
            value == typeof(TimeSpan)) return $"TRY_CONVERT(bigint, {expression})";
        if (value == typeof(float) || value == typeof(double) || value == typeof(decimal))
            return $"COALESCE(TRY_CONVERT(decimal(38, 10), {expression}), TRY_CONVERT(decimal(38, 10), TRY_CONVERT(float, {expression})))";
        return expression;
    }

    private static bool IsCollection(Type type) =>
        type != typeof(string) && type != typeof(byte[]) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type);
}
