using System.Data.Common;
using System.Globalization;
using System.Net.Sockets;
using FirebirdSql.Data.FirebirdClient;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Failures;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Firebird.Infrastructure;
using Koan.Data.Connector.Firebird.Runtime;
using Koan.Data.Core;
using Koan.Data.Relational;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.Firebird;

public sealed partial class FirebirdProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalSetParameter,
    IRelationalJsonPaths,
    IRelationalDatabaseCreation
{
    private const int IscNoDup = 335544665;
    private const int IscUniqueKeyViolation = 335544349;

    // Strictly by Firebird ISC error codes, never by localized message text (Core C2 / DATA-0150).
    private static readonly (string NativeCode, FailureMeaning Meaning)[] FailureEntries =
    [
        ("335544665", new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)), // isc_no_dup
        ("335544349", new(AdapterFailureKind.Conflict, DataFailureKind.UniqueConflict)), // isc_unique_key_violation
        ("335544336", AdapterFailureKind.Transient), // isc_lock_conflict
        ("335544345", AdapterFailureKind.Transient), // isc_deadlock
        ("335544451", AdapterFailureKind.Transient), // isc_update_conflict
        ("335544472", AdapterFailureKind.Unauthenticated), // isc_login
        ("335544352", AdapterFailureKind.Forbidden), // isc_no_priv
        ("335544344", AdapterFailureKind.NotFound), // isc_io_error (missing database file)
        ("335544721", AdapterFailureKind.Unreachable), // isc_network_error
        ("335544726", AdapterFailureKind.Unreachable), // isc_net_read_err
        ("335544727", AdapterFailureKind.Unreachable), // isc_net_write_err
        ("335544421", AdapterFailureKind.Unreachable), // isc_connect_reject
        ("335544856", AdapterFailureKind.Unreachable), // isc_shutdown
    ];

    internal static readonly FailureMap FailureMapping = new FailureMap(FailureEntries)
        .For<FbException>(ReadFirebirdErrorCodes, FailureEntries)
        .For<SocketException>(AdapterFailureKind.Unreachable)
        .For<TimeoutException>(AdapterFailureKind.Timeout)
        .For<NodeNotReadyException>(
            static ex => ex.Reason is { } reason ? [reason.ToString()] : [],
            (nameof(AdapterReason.Unreachable), AdapterFailureKind.Unreachable),
            (nameof(AdapterReason.MissingDependency), AdapterFailureKind.NotFound),
            (nameof(AdapterReason.Unauthenticated), AdapterFailureKind.Unauthenticated));

    private static readonly StoreProfile ProfileData = new(
        maxParameters: 1_500,
        failures: FailureMapping,
        columnsLayout: true,
        schemaInvestigation: true);

    private static IEnumerable<string> ReadFirebirdErrorCodes(FbException exception)
    {
        if (exception.ErrorCode != 0)
            yield return exception.ErrorCode.ToString(CultureInfo.InvariantCulture);

        foreach (FbError error in exception.Errors)
        {
            if (error.Number != 0)
                yield return error.Number.ToString(CultureInfo.InvariantCulture);
        }
    }

    public string ProviderName => Constants.Provider;
    public StoreProfile Store => ProfileData;

    public SqlName Quote(ContainerName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(ColumnName name) => new(QuoteIdentifier(name.Value));
    public SqlName Quote(IndexName name) => new(QuoteIdentifier(name.Value));
    public string Parameter(int ordinal) => $"@p{ordinal}";
    public SelectShape Select => SelectShape.Rows;
    public UpsertShape Upsert => UpsertShape.UpdateOrInsertMatching;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string ReadOnlyBegin => string.Empty;

    public object? EncodeScalar(object? value) => ComparableScalarEncoding.EncodeComparand(value);

    public string EscapeLike(string fragment) => fragment
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    public string StoreType(RelationalColumnDefinition column) =>
        column.Name.StartsWith("__koan_", StringComparison.Ordinal)
            ? "VARCHAR(255)"
            : StoreTypeOf(column.ClrType, column.IsIdentity, column.Shape == RelationalStorageShape.Structured, column.IsIndexed);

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

    // IRelationalSetParameter
    public bool PreferInlineSetsUntilLimit => true;

    public bool CanBind(Type elementType)
    {
        var t = Nullable.GetUnderlyingType(elementType) ?? elementType;
        return t == typeof(string) || t == typeof(char) || t == typeof(bool) || t == typeof(byte) ||
               t == typeof(sbyte) || t == typeof(short) || t == typeof(ushort) || t == typeof(int) ||
               t == typeof(uint) || t == typeof(long) || t == typeof(ulong) || t == typeof(double) ||
               t == typeof(float) || t == typeof(decimal) || t == typeof(Guid) || t == typeof(DateTime) ||
               t == typeof(DateTimeOffset) || t == typeof(DateOnly) || t == typeof(TimeOnly) || t == typeof(TimeSpan);
    }

    public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind)
    {
        if (FirebirdSetParameter.TryFormatBoolPredicate(column.Sql, members, negate) is { } boolPredicate)
            return boolPredicate;
        if (FirebirdSetParameter.TryFormatStringPredicate(column.Sql, members, negate, bind) is { } stringPredicate)
            return stringPredicate;
        if (FirebirdSetParameter.Select(members, bind) is not { } set) return null;
        return negate
            ? $"{column.Sql} NOT IN ({set})"
            : $"{column.Sql} IN ({set})";
    }

    public string? CollectionMemberOf(
        SqlOperand column,
        IReadOnlyList<object?> members,
        SetMatch match,
        Type elementType,
        Func<object?, string> bind) => null;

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
        FirebirdConnector.CreateDatabase(connectionString);
        return Task.CompletedTask;
    }

    internal static string QuoteIdentifier(string identifier) =>
        $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
}
