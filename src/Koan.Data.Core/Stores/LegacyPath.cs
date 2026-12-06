using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Analytics;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Pipeline;

namespace Koan.Data.Core.Stores;

/// <summary>
/// The store path to a legacy repository (adapter convergence D5b). A legacy store reads its operation and write values
/// from the one ambient frame (<see cref="LegacyStoreAmbient"/>), so this path sets the frame around each call: the
/// operation once per guarded operation (<see cref="Enter"/>), and the write values around each write. It is, with the
/// vector facade for its own plane, the only production setter of that frame. Capability discovery stays with the
/// pipeline; a capability member here is reached only after the pipeline found the capability.
/// </summary>
internal sealed class LegacyPath<TEntity, TKey>(IDataRepository<TEntity, TKey> store) : IStorePath<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public StorePathCapabilities<TEntity> Capabilities { get; } = new(
        store.GetType().Name,
        DataCapabilities.FromRepository(store, store.GetType().Name),
        Identity: store as IStoreGeneratedIdentity,
        Counterpart: store as ICounterpartQueryRepository,
        Analytics: store as IAnalyticsQueryComposer<TEntity>);

    /// <summary>The refusal for a structured read of a store that has no structured query.</summary>
    internal static NotSupportedException QueryUnsupported()
        => new($"The adapter backing {typeof(TEntity).Name} does not implement IQueryRepository.");

    private IQueryRepository<TEntity, TKey> Queries
        => store as IQueryRepository<TEntity, TKey> ?? throw QueryUnsupported();

    public IDisposable Enter(DataOperationContext operation) => CurrentDataOperation.Enter(operation);

    public Task EnsureReady(DataOperationContext operation, CancellationToken ct) => store.EnsureReady(ct);

    public ValueTask<bool> IdentityIsStoreGenerated(DataOperationContext operation, CancellationToken ct)
        => Capabilities.Identity is { } identity
            ? identity.IdentityIsStoreGenerated(ct)
            : ValueTask.FromResult(false);

    public bool TryComposeAnalytics(
        DataOperationContext operation,
        AnalyticsQuestion question,
        IReadOnlyDictionary<string, object?>? parameterValues,
        Filter? scope,
        out AnalyticsSql sql,
        out string? corrective)
    {
        if (Capabilities.Analytics is { } composer)
            return composer.TryCompose(question, parameterValues, scope, out sql, out corrective);
        sql = null!;
        corrective = null;
        return false;
    }

    // --- reads ---

    public Task<TEntity?> Get(DataOperationContext operation, TKey id, CancellationToken ct) => store.Get(id, ct);

    public Task<IReadOnlyList<TEntity?>> GetMany(DataOperationContext operation, IEnumerable<TKey> ids, CancellationToken ct)
        => store.GetMany(ids, ct);

    public Task<RepositoryQueryResult<TEntity>> Query(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => Queries.Query(query, ct);

    public Task<CountResult> Count(DataOperationContext operation, QueryDefinition query, CancellationToken ct)
        => Queries.Count(query, ct);

    public Task<BoundedQueryResult<TEntity>> QueryBoundedCandidates(
        DataOperationContext operation, QueryDefinition query, int maxCandidates, CancellationToken ct)
        => ((IBoundedQueryRepository<TEntity, TKey>)store).QueryBoundedCandidates(query, maxCandidates, ct);

    public IAsyncEnumerable<TEntity> Scan(
        DataOperationContext operation,
        QueryDefinition query,
        CancellationToken ct)
        => throw new InvalidOperationException("Legacy paths are streamed through the provider-bounded ordered stream coordinator.");

    public Task<object?> Aggregate(
        DataOperationContext operation,
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct)
        => ((IAggregateRepository<TEntity, TKey>)store).Aggregate(query, kind, field, resultType, ct);

    public Task<RepositoryQueryResult<TEntity>> QueryRaw(
        DataOperationContext operation, string query, object? parameters, QueryDefinition shaping, CancellationToken ct)
        => ((IRawQueryRepository<TEntity, TKey>)store).QueryRaw(query, parameters, shaping, ct);

    public Task<CountResult> CountRaw(DataOperationContext operation, string query, object? parameters, CancellationToken ct)
        => ((IRawQueryRepository<TEntity, TKey>)store).CountRaw(query, parameters, ct);

    public Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        DataOperationContext operation, LexicalQuery query, Filter? scope, CancellationToken ct)
        => ((ILexicalSearchRepository<TEntity, TKey>)store).Search(query, scope, ct);

    public Task<long> Rebuild(DataOperationContext operation, CancellationToken ct)
        => ((ILexicalSearchRepository<TEntity, TKey>)store).Rebuild(ct);

    public Task<LexicalIndexStatus> Status(DataOperationContext operation, CancellationToken ct)
        => ((ILexicalSearchRepository<TEntity, TKey>)store).Status(ct);

    public Task<TResult> Execute<TResult>(DataOperationContext operation, Instruction instruction, CancellationToken ct)
        => ((IInstructionExecutor<TEntity>)store).Execute<TResult>(instruction, ct);

    // --- writes: each runs inside the call's write values, entered immediately around the store call ---

    public Task<TEntity> Upsert(DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Stamped(call, (store, model, ct), static s => s.store.Upsert(s.model, s.ct));

    public Task<int> UpsertMany(DataOperationContext operation, StoreCall call, IEnumerable<TEntity> models, CancellationToken ct)
        => Stamped(call, (store, models, ct), static s => s.store.UpsertMany(s.models, s.ct));

    public Task<MutationResult<TEntity, TKey>> Insert(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Stamped(call, ((IInsertOnlyRepository<TEntity, TKey>)store, model, ct),
            static s => s.Item1.Insert(s.model, s.ct));

    public Task<MutationResult<TEntity, TKey>> UpsertWithOutcome(
        DataOperationContext operation, StoreCall call, TEntity model, CancellationToken ct)
        => Stamped(call, ((IMutationOutcomeRepository<TEntity, TKey>)store, model, ct),
            static s => s.Item1.UpsertWithOutcome(s.model, s.ct));

    public Task<bool> ConditionalReplace(
        DataOperationContext operation, StoreCall call, TEntity model, Filter guard, CancellationToken ct)
        => Stamped(call, ((IConditionalWriteRepository<TEntity, TKey>)store, model, guard, ct),
            static s => s.Item1.ConditionalReplace(s.model, s.guard, s.ct));

    public Task<bool> Delete(DataOperationContext operation, StoreCall call, TKey id, CancellationToken ct)
        => Stamped(call, (store, id, ct), static s => s.store.Delete(s.id, s.ct));

    public Task<int> DeleteMany(DataOperationContext operation, StoreCall call, IEnumerable<TKey> ids, CancellationToken ct)
        => Stamped(call, (store, ids, ct), static s => s.store.DeleteMany(s.ids, s.ct));

    public Task<bool> ConditionalDelete(
        DataOperationContext operation, StoreCall call, TKey id, Filter guard, CancellationToken ct)
        => Stamped(call, ((IConditionalDeleteRepository<TEntity, TKey>)store, id, guard, ct),
            static s => s.Item1.ConditionalDelete(s.id, s.guard, s.ct));

    public Task<int> ConditionalDeleteMany(
        DataOperationContext operation, StoreCall call, IReadOnlyList<TKey> ids, Filter guard, CancellationToken ct)
        => Stamped(call, ((IConditionalDeleteRepository<TEntity, TKey>)store, ids, guard, ct),
            static s => s.Item1.ConditionalDeleteMany(s.ids, s.guard, s.ct));

    public Task<int> DeleteAll(DataOperationContext operation, StoreCall call, CancellationToken ct)
        => Stamped(call, (store, ct), static s => s.store.DeleteAll(s.ct));

    public Task<long> RemoveAll(DataOperationContext operation, StoreCall call, RemoveStrategy strategy, CancellationToken ct)
        => Stamped(call, (store, strategy, ct), static s => s.store.RemoveAll(s.strategy, s.ct));

    public IBatchSet<TEntity, TKey> CreateBatch() => store.CreateBatch();

    public Task<BatchResult> SaveBatch(
        DataOperationContext operation,
        StoreCall call,
        IBatchSet<TEntity, TKey> batch,
        BatchOptions? options,
        CancellationToken ct)
        => Stamped(call, (batch, options, ct), static s => s.batch.Save(s.options, s.ct));

    /// <summary>
    /// Runs <paramref name="run"/> inside the call's write values: guarded values (with any overrides) enter a write
    /// scope; overrides alone enter an override scope; no values call the store directly.
    /// </summary>
    private static Task<T> Stamped<TState, T>(StoreCall call, TState state, Func<TState, Task<T>> run)
        => call.IsNone ? run(state) : StampedCore(call, state, run);

    private static async Task<T> StampedCore<TState, T>(StoreCall call, TState state, Func<TState, Task<T>> run)
    {
        using (call.Values is { } values
                   ? ManagedFieldWriteScope.Enter(values, call.Overrides)
                   : ManagedFieldWriteScope.EnterOverrides(call.Overrides!))
            return await run(state);
    }
}
