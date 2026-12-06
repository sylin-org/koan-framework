using System.Data.Common;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Relational.Linq;

namespace Koan.Data.Relational;

/// <summary>Held-transaction exclusive lock capability (Rel §4, behind <c>IHeldTransactionProvider</c>).</summary>
public interface IRelationalHoldLock
{
    ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default);
    ValueTask Release(DbConnection connection, string unitKey, CancellationToken ct = default) => ValueTask.CompletedTask;

    ValueTask Acquire(DbConnection connection, DbTransaction? transaction, string unitKey, TimeSpan timeout, CancellationToken ct = default)
        => Acquire(connection, unitKey, timeout, ct);
    ValueTask Release(DbConnection connection, DbTransaction? transaction, string unitKey, CancellationToken ct = default)
        => Release(connection, unitKey, ct);
}

/// <summary>SQL savepoint mechanism used for nested read fences inside an ambient transaction unit (Rel §4).</summary>
public interface IRelationalSavepoints
{
    string Save(string name);
    string RollbackTo(string name);
    string? Release(string name);
}

/// <summary>Single-parameter set binding mechanism behind bulk reads and unbounded IN/collection filters (Rel §4).</summary>
public interface IRelationalSetParameter
{
    /// <summary>
    /// When true, <c>In</c>/<c>Nin</c> lists bind per-member parameters while the statement fits within
    /// <see cref="StoreProfile.MaxParameters"/>, moving only as many sets as needed (largest first) to
    /// <see cref="MemberOf"/> when the statement would otherwise exceed its parameter bound (DATA-0162).
    /// </summary>
    bool PreferInlineSetsUntilLimit => false;

    bool CanBind(Type elementType);
    string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind);
    string? CollectionMemberOf(SqlOperand column, IReadOnlyList<object?> members, SetMatch match, Type elementType, Func<object?, string> bind);
}

/// <summary>Structured path extraction, JSON array predicates, and partial-write patching (Rel §4).</summary>
public interface IRelationalJsonPaths
{
    int MaxDepth { get; }
    bool ProjectsScalarColumns => false;
    bool StampsProjections => false;
    bool RewriteFreeIndexes => true;
    bool IndexesManagedFields => false;
    bool PatchBindsTypedScalars => false;

    string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null);
    string DocumentOperand(string readSql, Type physicalType) => readSql;
    object? DocumentComparand(object? value, Type physicalType) => value;
    string JsonArrayContains(SqlOperand column, string parameter, Type elementType);
    object? JsonArrayComparand(object? value, Type elementType) => value;
    string JsonArrayLength(SqlOperand column);
    string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter);
    string? JsonArrayOrderTerm(SqlOperand array, IReadOnlyList<string> elementSegments, bool max, bool descending, Type elementValueType) => null;
    string Patch(SqlOperand column, FieldName path, string parameter);
    string Patch(SqlOperand column, FieldName path, string parameter, bool isJsonFragment)
        => Patch(column, path, parameter);

    /// <summary>SQL expression wrapping a serialized JSON parameter when writing a structured root column or path.</summary>
    string JsonParameterExpression(string parameter) => parameter;

    /// <summary>Merges a nested JSON path from an <c>excluded</c> upsert row into <paramref name="currentExpr"/>.</summary>
    string PatchFromExcluded(SqlOperand currentExpr, SqlOperand excludedRoot, PhysicalPath path) =>
        throw new NotSupportedException($"Nested conflict path merge is not implemented for '{path}'.");
}

/// <summary>Fast approximate row-count estimate statement (Rel §4, behind <c>IFastCount</c>).</summary>
public interface IRelationalFastCount
{
    SqlStatement Estimate(ContainerName table);
    SqlStatement Estimate(SqlName qualifiedTable, ContainerName table) => Estimate(table);
}

/// <summary>Fast container clear statement such as <c>TRUNCATE TABLE</c> (Rel §4, behind <c>IFastClear</c>).</summary>
public interface IRelationalFastClear
{
    SqlStatement Clear(ContainerName table);
    SqlStatement Clear(SqlName qualifiedTable, ContainerName table) => Clear(table);
}

/// <summary>Server database creation step executed during source provisioning (Rel §4).</summary>
public interface IRelationalDatabaseCreation
{
    Task CreateDatabase(string connectionString, CancellationToken ct = default);
}

/// <summary>Native insert-vs-update mutation outcome clause (Rel §4, e.g. PostgreSQL <c>xmax = 0</c>).</summary>
public interface IRelationalMutationOutcome
{
    string OutcomeClause { get; }
}
