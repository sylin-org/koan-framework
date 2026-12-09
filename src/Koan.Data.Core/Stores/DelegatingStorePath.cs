using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Stores;

/// <summary>Forwards a store path so an interceptor overrides only the operations it observes.</summary>
internal abstract class DelegatingStorePath<TEntity, TKey>(IStorePath<TEntity, TKey> inner) : IStorePath<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    protected IStorePath<TEntity, TKey> Inner { get; } = inner;

    public virtual StorePathCapabilities<TEntity> Capabilities => Inner.Capabilities;

    public virtual IDisposable? Enter(DataOperationContext operation)
        => Inner.Enter(operation);

    public virtual Task EnsureReady(DataOperationContext operation, CancellationToken ct)
        => Inner.EnsureReady(operation, ct);

    public virtual CounterpartQueryTarget BindCounterpartTarget(DataOperationContext operation)
        => Inner.BindCounterpartTarget(operation);

    public virtual ValueTask<bool> IdentityIsStoreGenerated(DataOperationContext operation, CancellationToken ct)
        => Inner.IdentityIsStoreGenerated(operation, ct);

    public virtual bool TryComposeAnalytics(
        DataOperationContext operation,
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
        => Inner.TryComposeAnalytics(operation, question, parameterValues, scope, out sql, out corrective);

    public virtual Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct)
        => Inner.Get(operation, id, ct);

    public virtual Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct)
        => Inner.GetMany(operation, ids, ct);

    public virtual Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => Inner.Query(operation, query, ct);

    public virtual Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => Inner.Count(operation, query, ct);

    public virtual Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct)
        => Inner.QueryBoundedCandidates(operation, query, maxCandidates, ct);

    public virtual IAsyncEnumerable<TEntity> Scan(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => Inner.Scan(operation, query, ct);

    public virtual Task<object?> Aggregate(
        DataOperationContext operation,
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct)
        => Inner.Aggregate(operation, query, kind, field, resultType, ct);

    public virtual Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct)
        => Inner.QueryRaw(operation, query, parameters, shaping, ct);

    public virtual Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct)
        => Inner.CountRaw(operation, query, parameters, ct);

    public virtual Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct)
        => Inner.Search(operation, query, scope, ct);

    public virtual Task<long> Rebuild(DataOperationContext operation, CancellationToken ct)
        => Inner.Rebuild(operation, ct);

    public virtual Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct)
        => Inner.Status(operation, ct);

    public virtual Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct)
        => Inner.Execute<TResult>(operation, instruction, ct);

    public virtual Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Inner.Upsert(operation, call, model, ct);

    public virtual Task<int> UpsertMany(DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct)
        => Inner.UpsertMany(operation, call, models, ct);

    public virtual Task<MutationResult<TEntity, TKey>> Insert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Inner.Insert(operation, call, model, ct);

    public virtual Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Inner.UpsertWithOutcome(operation, call, model, ct);

    public virtual Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct)
        => Inner.ConditionalReplace(operation, call, model, guard, ct);

    public virtual Task<bool> Patch(
        DataOperationContext operation, StoreCall call, TKey id, IReadOnlyDictionary<string, object?> members, Filter? guard, CancellationToken ct)
        => Inner.Patch(operation, call, id, members, guard, ct);

    public virtual Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct)
        => Inner.Delete(operation, call, id, ct);

    public virtual Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct)
        => Inner.DeleteMany(operation, call, ids, ct);

    public virtual Task<bool> ConditionalDelete(DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct)
        => Inner.ConditionalDelete(operation, call, id, guard, ct);

    public virtual Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct)
        => Inner.ConditionalDeleteMany(operation, call, ids, guard, ct);

    public virtual Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct)
        => Inner.DeleteAll(operation, call, ct);

    public virtual Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct)
        => Inner.RemoveAll(operation, call, strategy, ct);

    public virtual IBatchSet<TEntity, TKey> CreateBatch() => Inner.CreateBatch();

    public virtual Task<BatchResult> SaveBatch(
        DataOperationContext operation,
        StoreCall call,
        IBatchSet<TEntity, TKey> batch,
        BatchOptions? options,
        CancellationToken ct)
        => Inner.SaveBatch(operation, call, batch, options, ct);
}
