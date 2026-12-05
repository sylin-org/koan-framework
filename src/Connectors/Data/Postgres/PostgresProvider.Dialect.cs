using System.Buffers.Binary;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.Postgres.Infrastructure;
using Koan.Data.Relational;
using Koan.Data.Relational.Ado;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Npgsql.Runtime;
using Koan.Data.Relational.Orchestration;
using Npgsql;

namespace Koan.Data.Connector.Postgres;

public sealed partial class PostgresProvider :
    IRelationalDialect,
    IRelationalHoldLock,
    IRelationalSavepoints,
    IRelationalSetParameter,
    IRelationalJsonPaths,
    IRelationalFastClear,
    IRelationalDatabaseCreation,
    IRelationalMutationOutcome,
    IRelationalFullText
{
    public string ProviderName => Constants.Provider;
    public StoreProfile Store => NpgsqlDialectHelper.Store;

    public SqlName Quote(ContainerName name) => NpgsqlDialectHelper.Quote(name);
    public SqlName Quote(ColumnName name) => NpgsqlDialectHelper.Quote(name);
    public SqlName Quote(IndexName name) => NpgsqlDialectHelper.Quote(name);
    public string Parameter(int ordinal) => NpgsqlDialectHelper.Parameter(ordinal);
    public SelectShape Select => SelectShape.Limit;
    public UpsertShape Upsert => UpsertShape.OnConflict;
    public ReturnShape Return => ReturnShape.ReturningTail;
    public bool OrdersNullsFirstAscending => false;
    public string EscapeLike(string fragment) => NpgsqlDialectHelper.EscapeLike(fragment);
    public string ReadOnlyBegin => "SET TRANSACTION READ ONLY";
    public string StoreType(RelationalColumnDefinition column) => NpgsqlDialectHelper.StoreType(column);
    public RelationalColumnFamily FamilyOf(string nativeType) => NpgsqlDialectHelper.FamilyOf(nativeType);
    public RelationalForeignValueRules ForeignValues => NpgsqlDialectHelper.ForeignValues;

    // IRelationalHoldLock
    public async ValueTask Acquire(DbConnection connection, string unitKey, TimeSpan timeout, CancellationToken ct = default)
    {
        var lockTimeoutMs = Math.Max(1, (int)Math.Ceiling(timeout.TotalMilliseconds));
        await using var command = ((NpgsqlConnection)connection).CreateCommand();
        command.CommandTimeout = Math.Max(30, (int)Math.Ceiling(timeout.TotalSeconds) + 5);
        command.CommandText = $"SET LOCAL lock_timeout = '{lockTimeoutMs}ms'; SELECT pg_advisory_xact_lock(@lockKey)";
        command.Parameters.AddWithValue("lockKey", AdvisoryLockKey(unitKey));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // IRelationalSavepoints
    public string Save(string name) => NpgsqlDialectHelper.SaveSavepoint(name);
    public string RollbackTo(string name) => NpgsqlDialectHelper.RollbackSavepoint(name);
    public string? Release(string name) => NpgsqlDialectHelper.ReleaseSavepoint(name);

    // IRelationalSetParameter
    public bool CanBind(Type elementType) => NpgsqlDialectHelper.CanBind(elementType);
    public string? MemberOf(SqlOperand column, IReadOnlyList<object?> members, bool negate, Func<object?, string> bind) =>
        NpgsqlDialectHelper.MemberOf(column, members, negate, bind);
    public string? CollectionMemberOf(SqlOperand column, IReadOnlyList<object?> members, SetMatch match, Type elementType, Func<object?, string> bind) =>
        NpgsqlDialectHelper.CollectionMemberOf(column, members, match, elementType, bind);

    // IRelationalJsonPaths
    public int MaxDepth => int.MaxValue;
    public bool IndexesManagedFields => true;
    public string Read(PhysicalPath path, MappingValueShape shape, Type physicalType, string? rowQualifier = null) =>
        NpgsqlDialectHelper.Read(path, shape, physicalType, rowQualifier);
    public string DocumentOperand(string readSql, Type physicalType) => NpgsqlDialectHelper.DocumentOperand(readSql, physicalType);
    public object? DocumentComparand(object? value, Type physicalType) => NpgsqlDialectHelper.DocumentComparand(value, physicalType);
    public string JsonArrayContains(SqlOperand column, string parameter, Type elementType) => NpgsqlDialectHelper.JsonArrayContains(column, parameter, elementType);
    public object? JsonArrayComparand(object? value, Type elementType) => NpgsqlDialectHelper.JsonArrayComparand(value, elementType);
    public string JsonArrayLength(SqlOperand column) => NpgsqlDialectHelper.JsonArrayLength(column);
    public string JsonArrayElementLike(SqlOperand column, string patternParameter, string literalParameter) => NpgsqlDialectHelper.JsonArrayElementLike(column, patternParameter, literalParameter);
    public string? JsonArrayOrderTerm(SqlOperand array, IReadOnlyList<string> elementSegments, bool max, bool descending, Type elementValueType) =>
        NpgsqlDialectHelper.JsonArrayOrderTerm(array, elementSegments, max, descending, elementValueType);
    public string Patch(SqlOperand column, FieldName path, string parameter) => NpgsqlDialectHelper.Patch(column, path, parameter);

    // IRelationalFastClear
    public SqlStatement Clear(ContainerName table) => NpgsqlDialectHelper.ClearTable(table);

    // IRelationalDatabaseCreation
    public Task CreateDatabase(string connectionString, CancellationToken ct = default) =>
        NpgsqlDialectHelper.CreateDatabase(connectionString, ct);

    // IRelationalMutationOutcome
    public string OutcomeClause => "(xmax = 0)";

    // IRelationalFullText
    public bool HasNativeSnippet => NpgsqlFullText.Instance.HasNativeSnippet;
    public string BuildSearchSql<TEntity, TKey>(RelationalEntityPlan<TEntity, TKey> plan, RelationalLexicalDefinition lexical, LexicalQuery query, string? whereSql, SqlParameters parameters, IRelationalDialect dialect)
        where TEntity : class, IEntity<TKey> where TKey : notnull =>
        NpgsqlFullText.Instance.BuildSearchSql(plan, lexical, query, whereSql, parameters, dialect);
    public string? BuildRebuildSql<TEntity, TKey>(RelationalEntityPlan<TEntity, TKey> plan, RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey> where TKey : notnull =>
        NpgsqlFullText.Instance.BuildRebuildSql(plan, lexical);
    public string? BuildIndexedCountSql<TEntity, TKey>(RelationalEntityPlan<TEntity, TKey> plan, RelationalLexicalDefinition lexical)
        where TEntity : class, IEntity<TKey> where TKey : notnull =>
        NpgsqlFullText.Instance.BuildIndexedCountSql(plan, lexical);
    public bool ShouldRetry(Exception exception, int attempt) => NpgsqlFullText.Instance.ShouldRetry(exception, attempt);
    public string FormatMissingIndexError(Type entityType, string source, string provider, RelationalTableDefinition table, RelationalLexicalDefinition lexical) =>
        NpgsqlFullText.Instance.FormatMissingIndexError(entityType, source, provider, table, lexical);

    internal static long AdvisoryLockKey(string unitKey)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(unitKey));
        return BinaryPrimitives.ReadInt64LittleEndian(hash);
    }
}
