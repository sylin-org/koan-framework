using System.Data.Common;
using FirebirdSql.Data.FirebirdClient;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Firebird.Infrastructure;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Relational;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Firebird;

public sealed partial class FirebirdProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalJsonPaths,
    IRelationalDatabaseCreation
{
    private static readonly StoreProfile Profile = new(maxParameters: 1_000);

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => Profile;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Rows;
    public UpsertShape Upsert => UpsertShape.UpdateOrInsertMatching;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string ReadOnlyBegin => string.Empty;

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public string StoreType(RelationalColumnDefinition column) =>
        StoreTypeOf(column.ClrType, column.IsIdentity, column.Shape == RelationalStorageShape.Structured);

    internal static string StoreTypeOf(Type clrType, bool identity, bool structured, bool indexed = false)
    {
        if (structured) return "BLOB SUB_TYPE TEXT";
        var type = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (type.IsEnum) type = typeof(string);
        if (type == typeof(bool)) return "BOOLEAN";
        if (type == typeof(byte) || type == typeof(sbyte) || type == typeof(short)) return "SMALLINT";
        if (type == typeof(ushort) || type == typeof(int)) return "INTEGER";
        if (type == typeof(uint) || type == typeof(long) || type == typeof(ulong) || type == typeof(TimeSpan)) return "BIGINT";
        if (type == typeof(float)) return "FLOAT";
        if (type == typeof(double)) return "DOUBLE PRECISION";
        if (type == typeof(decimal)) return "DECIMAL(38, 10)";
        if (type == typeof(Guid)) return "CHAR(16) CHARACTER SET OCTETS";
        if (type == typeof(DateTime)) return "TIMESTAMP";
        if (type == typeof(DateTimeOffset)) return "VARCHAR(35)";
        if (type == typeof(DateOnly)) return "VARCHAR(10)";
        if (type == typeof(TimeOnly)) return "VARCHAR(16)";
        if (type == typeof(byte[])) return "BLOB SUB_TYPE BINARY";
        return identity ? "VARCHAR(255)" : indexed ? "VARCHAR(512)" : "VARCHAR(8191)";
    }

    public RelationalColumnFamily FamilyOf(string nativeType)
    {
        if (string.IsNullOrEmpty(nativeType)) return RelationalColumnFamily.Unknown;
        var upper = nativeType.ToUpperInvariant();
        if (upper.Contains("BLOB SUB_TYPE TEXT", StringComparison.Ordinal)) return RelationalColumnFamily.Text;
        if (upper.Contains("BLOB", StringComparison.Ordinal) || upper.Contains("OCTETS", StringComparison.Ordinal))
            return RelationalColumnFamily.Binary;
        var head = upper.Split('(', 2)[0].Trim();
        return head switch
        {
            "SMALLINT" or "INTEGER" or "BIGINT" or "INT128" => RelationalColumnFamily.Integer,
            "FLOAT" or "DOUBLE PRECISION" => RelationalColumnFamily.Real,
            "DECIMAL" or "NUMERIC" or "DECFLOAT" => RelationalColumnFamily.Decimal,
            "BOOLEAN" => RelationalColumnFamily.Boolean,
            "DATE" => RelationalColumnFamily.Date,
            "TIME" or "TIME WITH TIME ZONE" => RelationalColumnFamily.Time,
            "TIMESTAMP" => RelationalColumnFamily.Timestamp,
            "TIMESTAMP WITH TIME ZONE" => RelationalColumnFamily.TimestampTz,
            "CHAR" or "VARCHAR" or "CSTRING" => RelationalColumnFamily.Text,
            _ => RelationalColumnFamily.Unknown
        };
    }

    // IRelationalHoldLock
    public ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default) =>
        // Firebird enforces exclusive write wait semantics through FbTransactionBehavior.Wait at transaction begin.
        ValueTask.CompletedTask;

    // IRelationalSavepoints
    public string Save(string name) => $"SAVEPOINT {name}";
    public string RollbackTo(string name) => $"ROLLBACK TO SAVEPOINT {name}";
    public string? Release(string name) => $"RELEASE SAVEPOINT {name}";

    // IRelationalJsonPaths (shadow-column projection capped at depth 1)
    public int MaxDepth => 1;
    public bool IndexesManagedFields => true;

    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null)
    {
        var column = !path.IsNested
            ? QuoteIdentifier(path.Name)
            : path.Segments.Count == 1
                ? QuoteIdentifier(path.Segments[0])
                : throw new NotSupportedException(
                    $"Firebird holds no JSON functions and mirrors only top-level scalars, so physical path '{path}' " +
                    "cannot be read as SQL. This adapter declares NestedPaths=false; a deeper read reaching the " +
                    "dialect is a filter-planning defect.");
        return string.IsNullOrEmpty(rowQualifier) ? column : $"{rowQualifier}.{column}";
    }

    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) =>
        throw new NotSupportedException(
            "Firebird has no JSON functions, so collection containment is not lowered to SQL. " +
            "Collection operators are excluded from this adapter's declared FilterSupport and answered by the framework floor.");

    public string JsonArrayLength(SqlOperand column) =>
        throw new NotSupportedException(
            "Firebird has no JSON functions, so collection size is not lowered to SQL. " +
            "Collection operators are excluded from this adapter's declared FilterSupport and answered by the framework floor.");

    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) =>
        throw new NotSupportedException(
            "Firebird has no JSON functions, so element matching inside a collection is not lowered to SQL. " +
            "Collection operators are excluded from this adapter's declared FilterSupport and answered by the framework floor.");

    public string? JsonArrayOrderTerm(
        SqlOperand arraySql,
        IReadOnlyList<string> elementSegments,
        bool max,
        bool descending,
        Type elementValueType) => null;

    public string Patch(SqlOperand column, FieldName path, string parameter) =>
        throw new NotSupportedException("Firebird has no JSON functions to patch a nested path in place.");

    // IRelationalDatabaseCreation
    public Task CreateDatabase(string connectionString, CancellationToken ct = default)
    {
        FbConnection.CreateDatabase(connectionString, pageSize: 16384, forcedWrites: true, overwrite: false);
        return Task.CompletedTask;
    }

    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
