using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Stores;

/// <summary>
/// The record pipeline's way to its store (adapter convergence D5b): every store call the pipeline makes, each told the
/// operation it serves and, for a write, the values it stamps. The pipeline keeps discovering what its store can do; it
/// reaches the store only through this path, which hands the store those inputs explicitly (D5c).
/// </summary>
internal interface IStorePath<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    StorePathCapabilities<TEntity> Capabilities { get; }

    /// <summary>Makes <paramref name="operation"/> the one in flight until the returned scope is disposed.</summary>
    IDisposable? Enter(DataOperationContext operation);

    Task EnsureReady(DataOperationContext operation, CancellationToken ct);

    ValueTask<bool> IdentityIsStoreGenerated(DataOperationContext operation, CancellationToken ct);

    /// <summary>The counterpart target of the operation's container; the store must offer counterpart queries.</summary>
    CounterpartQueryTarget BindCounterpartTarget(DataOperationContext operation);

    bool TryComposeAnalytics(
        DataOperationContext operation,
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective);

    // --- reads ---

    Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct);

    Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct);

    Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct);

    Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct);

    Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct);

    IAsyncEnumerable<TEntity> Scan(DataOperationContext operation, QueryDefinition query, CancellationToken ct);

    Task<object?> Aggregate(
        DataOperationContext operation,
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct);

    Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct);

    Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct);

    Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct);

    Task<long> Rebuild(DataOperationContext operation, CancellationToken ct);

    Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct);

    Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct);

    // --- writes ---

    Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct);

    Task<int> UpsertMany(DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct);

    Task<MutationResult<TEntity, TKey>> Insert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct);

    Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct);

    Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct);

    Task<bool> Patch(
        DataOperationContext operation, StoreCall call, TKey id, IReadOnlyDictionary<string, object?> members, Filter? guard, CancellationToken ct)
        => throw new NotSupportedException($"Store path '{Capabilities.Name}' does not support partial writes.");

    Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct);

    Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct);

    Task<bool> ConditionalDelete(DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct);

    Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct);

    Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct);

    Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct);

    /// <summary>The store's native batch: a pure execution plan, built before any operation is guarded (its execution
    /// capabilities are read before Save), so it takes no operation.</summary>
    IBatchSet<TEntity, TKey> CreateBatch();

    Task<BatchResult> SaveBatch(
        DataOperationContext operation,
        StoreCall call,
        IBatchSet<TEntity, TKey> batch,
        BatchOptions? options,
        CancellationToken ct);
}
