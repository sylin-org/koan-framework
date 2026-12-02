using System.Collections;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Selection;
using Koan.Data.Core.Sorting;
using Koan.Data.Core.Transfers;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Model;

/// <summary>Resolved storage binding annotations declared on an entity type.</summary>
public sealed record EntityStorageBinding(
    string? Name,
    string? Namespace,
    StorageNamingStyle? NamingStyle);

/// <summary>Compiled metadata and batched parent loader for a <see cref="ParentAttribute"/> property.</summary>
public sealed record CompiledParentEdge(
    string PropertyName,
    Type ParentType,
    Func<object, object?> GetKeyBoxed,
    Func<IEnumerable, CancellationToken, Task<IReadOnlyDictionary<object, object>>> LoadByKeysAsync)
{
    public Type? ParentKeyType { get; init; }
    public DeleteBehavior OnDelete { get; init; }
}

/// <summary>Compiled metadata and foreign-key accessors for a child <see cref="ParentAttribute"/> edge.</summary>
public sealed record CompiledChildEdge(
    Type ChildType,
    Type ChildKeyType,
    string ReferenceProperty,
    DeleteBehavior OnDelete,
    Func<object, object?> GetForeignKeyBoxed,
    Action<object, object?>? SetForeignKeyBoxed);

/// <summary>Compiled metadata and accessors for an optimistic concurrency token property.</summary>
public sealed record VersionTokenSpec(
    string PropertyName,
    Type PropertyType,
    Func<object, object?> GetBoxed,
    Action<object, object?> SetBoxed);

/// <summary>
/// Non-key-generic runtime operations bridge for a concrete <see cref="IEntity"/> type.
/// Dispatches directly to <see cref="Data{TEntity, TKey}"/> with zero runtime reflection per call.
/// </summary>
public interface IEntityOperations<TEntity>
    where TEntity : class, IEntity
{
    Task<TEntity?> GetBoxed(object id, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity?>> GetManyBoxed(IEnumerable ids, CancellationToken ct = default);
    Task<TEntity?> GetBoxed(object id, string partition, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity?>> GetManyBoxed(IEnumerable ids, string partition, CancellationToken ct = default);

    Task<IReadOnlyList<TEntity>> All(CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> All(QueryDefinition query, CancellationToken ct = default);
    Task<QueryResult<TEntity>> AllWithCount(QueryDefinition? query = null, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> All(string partition, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> All(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default);

    Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query, CancellationToken ct = default);
    Task<QueryResult<TEntity>> QueryWithCount(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query = null, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Query(string filterJson, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Query(string filterJson, QueryDefinition? query, CancellationToken ct = default);
    Task<QueryResult<TEntity>> QueryWithCount(string filterJson, QueryDefinition? query = null, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> QueryRaw(string providerQuery, object? parameters = null, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default);
    Task<TEntity?> First(QueryDefinition query, CancellationToken ct = default);

    IAsyncEnumerable<TEntity> AllStream(int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> AllStream(string sort, int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, int? batchSize = null, CancellationToken ct = default);

    IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> QueryStream(string filterJson, int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, int? batchSize = null, CancellationToken ct = default);
    IAsyncEnumerable<TEntity> QueryStream(QueryDefinition query, int? batchSize = null, CancellationToken ct = default);

    Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> FirstPage(int size, string sort, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> FirstPage(int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Page(int page, int size, string sort, CancellationToken ct = default);
    Task<IReadOnlyList<TEntity>> Page(int page, int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default);
    Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default);
    Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default);
    Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, QueryDefinition? query, CancellationToken ct = default);

    Task<long> Count(CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default);
    Task<long> Count(Expression<Func<TEntity, bool>> predicate, CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default);
    Task<long> Count(QueryDefinition query, CancellationToken ct = default);
    Task<long> Count(string partition, CountStrategy strategy = CountStrategy.Exact, CancellationToken ct = default);

    Task<TResult> Aggregate<TResult>(QueryDefinition query, ScalarAggregateKind kind, FieldPath field, CancellationToken ct = default);

    IBatchSet<TEntity> Batch();
    CopyTransferBuilder<TEntity> Copy(Expression<Func<TEntity, bool>>? predicate = null);
    MoveTransferBuilder<TEntity> Move(Expression<Func<TEntity, bool>>? predicate = null);
    MirrorTransferBuilder<TEntity> Mirror(Expression<Func<TEntity, bool>>? predicate = null, MirrorMode mode = MirrorMode.Push);

    Task<TEntity> Upsert(TEntity model, CancellationToken ct = default);
    Task<TEntity> Upsert(TEntity model, string partition, CancellationToken ct = default);
    Task<MutationResult<TEntity>> Insert(TEntity model, string? partition = null, CancellationToken ct = default);
    Task<bool> ReplaceIf(TEntity model, Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default);
    Task<MutationResult<TEntity>> UpsertWithOutcome(TEntity model, CancellationToken ct = default);
    Task<bool> UpsertIfChanged(TEntity model, CancellationToken ct = default);
    Task<bool> UpsertIfChanged(TEntity model, string partition, CancellationToken ct = default);
    Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default);
    Task<int> UpsertMany(IEnumerable<TEntity> models, string partition, CancellationToken ct = default);
    Task<int> Import(IEnumerable<TEntity> items, CancellationToken ct = default);
    Task<int> Import(IEnumerable<TEntity> items, string? partition, CancellationToken ct = default);

    Task<bool> DeleteBoxed(object id, CancellationToken ct = default);
    Task<MutationResult<TEntity>> DeleteWithOutcomeBoxed(object id, CancellationToken ct = default);
    Task<bool> DeleteBoxed(object id, string partition, CancellationToken ct = default);
    Task<int> DeleteManyBoxed(IEnumerable ids, CancellationToken ct = default);
    Task<int> DeleteManyBoxed(IEnumerable ids, string partition, CancellationToken ct = default);
    Task<int> RemoveByQuery(string query, CancellationToken ct = default);
    Task<int> RemoveByQuery(string query, string partition, CancellationToken ct = default);
    Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default);
    Task<long> RemoveAll(RemoveStrategy strategy, string partition, CancellationToken ct = default);
    Task<long> RemoveWhere(Filter? filter, string? partition = null, CancellationToken ct = default);

    Task<TEntity?> PatchBoxed(object id, object partial, PartialJsonNullPolicy? nulls = null, CancellationToken ct = default);
    Task<TEntity?> PatchMergeBoxed(object id, object delta, MergePatchNullPolicy? nulls = null, CancellationToken ct = default);
    Task<TEntity?> MutateBoxed(object id, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default);
    Task<TEntity?> MutateBoxed(object id, string? partition, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default);
    Task<TEntity> MutateOrInsertBoxed(object id, Func<object, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default);
    Task<TEntity> MutateOrInsertBoxed(object id, string? partition, Func<object, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default);

    bool SupportsFastRemove { get; }

    Task<bool> RemoveEntity(TEntity entity, CancellationToken ct = default);
    Task<MutationResult<TEntity>> RemoveEntityWithOutcome(TEntity entity, CancellationToken ct = default);
    Task<int> RemoveEntities(IEnumerable<TEntity> entities, CancellationToken ct = default);
    Task<int> SaveReplacing(IEnumerable<TEntity> models, CancellationToken ct = default);
    Task<TEntity?> Top(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default);

    Task<IReadOnlyList<TChild>> LoadChildren<TChild>(TEntity parent, string referenceProperty, RelationshipQueryPolicy policy, CancellationToken ct = default)
        where TChild : class, IEntity;
    Task<IReadOnlyList<object>> LoadChildrenUntyped(TEntity parent, Type childType, string referenceProperty, RelationshipQueryPolicy policy, CancellationToken ct = default);
    Task<RelationshipGraph<TEntity>> LoadRelatives(TEntity entity, RelationshipQueryPolicy policy, CancellationToken ct = default);
    Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadRelativesMany(IEnumerable<TEntity> entities, RelationshipQueryPolicy policy, CancellationToken ct = default);
    Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadRelativesMany(IEnumerable<TEntity> entities, RelationshipQueryPolicy policy, IReadOnlyList<string>? includeEdges, CancellationToken ct = default);
    IAsyncEnumerable<RelationshipGraph<TEntity>> LoadRelativesStream(IAsyncEnumerable<TEntity> entities, RelationshipQueryPolicy policy, CancellationToken ct = default);

    Task<IReadOnlyList<TEntity>> Search(string query, int limit = 20, Filter? scope = null, string? partition = null, double? minScore = null, CancellationToken ct = default);
    Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit = 20, Filter? scope = null, string? partition = null, double? minScore = null, CancellationToken ct = default);

    Task<long> LexicalRebuild(CancellationToken ct = default);
    Task<LexicalIndexStatus> LexicalStatus(CancellationToken ct = default);
}

internal interface IEntityTransitionOps<TEntity>
{
    Transactions.TransactionHold? Hold(string name, CancellationToken ct);
    bool SupportsConditionalReplace { get; }
    IAsyncEnumerable<TEntity> BulkRead(int? batchSize = null, CancellationToken ct = default);
    string ResolveProviderName();
    /// <summary>The catalog-only schema investigation of the Entity on its active route (DATA-0183).</summary>
    Task<Koan.Data.Abstractions.Diagnostics.SchemaInvestigationReport> InvestigateSchema(CancellationToken ct);
}

/// <summary>
/// Makes the Entity's repository ready (its table exists) without naming its key type, so boot provisioning reaches
/// every Entity through the generated <see cref="EntityOperations{TEntity, TKey}"/> instead of a closed generic method
/// built at run time, which NativeAOT cannot provide for a value-type key.
/// </summary>
internal interface IEntityRepositoryReadiness
{
    Task EnsureRepositoryReady(IServiceProvider services, CancellationToken ct);
}

internal sealed partial class EntityOperations<TEntity, TKey> : IEntityOperations<TEntity>, IEntityTransitionOps<TEntity>, IEntityRepositoryReadiness
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public Task EnsureRepositoryReady(IServiceProvider services, CancellationToken ct)
        => services.GetRequiredService<IDataService>().GetRepository<TEntity, TKey>().EnsureReady(ct);

    private readonly EntityShape _shape;

    public EntityOperations(EntityShape shape)
        => _shape = shape;

    private TKey Coerce(object id)
        => id is TKey typed ? typed : (TKey)_shape.CoerceKeyObject(id);

    private IEnumerable<TKey> CoerceMany(IEnumerable ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids is IEnumerable<TKey> typed) return typed;
        var list = new List<TKey>();
        foreach (var id in ids)
        {
            if (id is null) throw new ArgumentNullException(nameof(ids), "Entity identifier collection cannot contain null.");
            list.Add(Coerce(id));
        }
        return list;
    }

    public Task<TEntity?> GetBoxed(object id, CancellationToken ct = default)
        => Data<TEntity, TKey>.Get(Coerce(id), ct);

    public Task<IReadOnlyList<TEntity?>> GetManyBoxed(IEnumerable ids, CancellationToken ct = default)
        => Data<TEntity, TKey>.GetMany(CoerceMany(ids), ct);

    public Task<TEntity?> GetBoxed(object id, string partition, CancellationToken ct = default)
        => Data<TEntity, TKey>.Get(Coerce(id), partition, ct);

    public Task<IReadOnlyList<TEntity?>> GetManyBoxed(IEnumerable ids, string partition, CancellationToken ct = default)
        => Data<TEntity, TKey>.GetMany(CoerceMany(ids), partition, ct);

    public Task<IReadOnlyList<TEntity>> All(CancellationToken ct = default)
        => Data<TEntity, TKey>.All(ct);

    public Task<IReadOnlyList<TEntity>> All(QueryDefinition query, CancellationToken ct = default)
        => Data<TEntity, TKey>.All(query, ct);

    public Task<QueryResult<TEntity>> AllWithCount(QueryDefinition? query = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.AllWithCount(query, ct);

    public Task<IReadOnlyList<TEntity>> All(string partition, CancellationToken ct = default)
        => Data<TEntity, TKey>.All(partition, ct);

    public Task<IReadOnlyList<TEntity>> All(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.All(sort, ct);

    public Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
        => Data<TEntity, TKey>.Query(predicate, ct);

    public Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query, CancellationToken ct = default)
        => Data<TEntity, TKey>.Query(predicate, query, ct);

    public Task<QueryResult<TEntity>> QueryWithCount(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryWithCount(predicate, query, ct);

    public Task<IReadOnlyList<TEntity>> Query(string filterJson, CancellationToken ct = default)
        => Data<TEntity, TKey>.Query(filterJson, ct);

    public Task<IReadOnlyList<TEntity>> Query(string filterJson, QueryDefinition? query, CancellationToken ct = default)
        => Data<TEntity, TKey>.Query(filterJson, query, ct);

    public Task<QueryResult<TEntity>> QueryWithCount(string filterJson, QueryDefinition? query = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryWithCount(filterJson, query, ct);

    public Task<IReadOnlyList<TEntity>> QueryRaw(string providerQuery, object? parameters = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryRaw(providerQuery, parameters, null, ct);

    public Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.Query(predicate, sort, ct);

    public Task<TEntity?> First(QueryDefinition query, CancellationToken ct = default)
        => Data<TEntity, TKey>.First(query, ct);

    public IAsyncEnumerable<TEntity> AllStream(int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.AllStream(batchSize, ct);

    public IAsyncEnumerable<TEntity> AllStream(string sort, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.AllStream(sort, batchSize, ct);

    public IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.AllStream(sort, batchSize, ct);

    public IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryStream(predicate, batchSize, ct);

    public IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryStream(predicate, sort, batchSize, ct);

    public IAsyncEnumerable<TEntity> QueryStream(string filterJson, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryStream(filterJson, batchSize, ct);

    public IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryStream(filterJson, sort, batchSize, ct);

    public IAsyncEnumerable<TEntity> QueryStream(QueryDefinition query, int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.QueryStream(query, batchSize, ct);

    public Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default)
        => Data<TEntity, TKey>.FirstPage(size, ct);

    public Task<IReadOnlyList<TEntity>> FirstPage(int size, string sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.FirstPage(size, sort, ct);

    public Task<IReadOnlyList<TEntity>> FirstPage(int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.FirstPage(size, sort, ct);

    public Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(page, size, ct);

    public Task<IReadOnlyList<TEntity>> Page(int page, int size, string sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(page, size, sort, ct);

    public Task<IReadOnlyList<TEntity>> Page(int page, int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(page, size, sort, ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(order, after, size, ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(order, after, size, predicate, ct);

    public Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, QueryDefinition? query, CancellationToken ct = default)
        => Data<TEntity, TKey>.Page(order, after, size, query, ct);

    public Task<long> Count(CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default)
        => Data<TEntity, TKey>.Count(strategy, ct);

    public Task<long> Count(Expression<Func<TEntity, bool>> predicate, CountStrategy strategy = CountStrategy.Optimized, CancellationToken ct = default)
        => Data<TEntity, TKey>.Count(predicate, strategy, ct);

    public Task<long> Count(QueryDefinition query, CancellationToken ct = default)
        => Data<TEntity, TKey>.Count(query, ct);

    public Task<long> Count(string partition, CountStrategy strategy = CountStrategy.Exact, CancellationToken ct = default)
        => Data<TEntity, TKey>.Count(partition, strategy, ct);

    public Task<TResult> Aggregate<TResult>(QueryDefinition query, ScalarAggregateKind kind, FieldPath field, CancellationToken ct = default)
        => Data<TEntity, TKey>.Aggregate<TResult>(query, kind, field, ct);

    public IAsyncEnumerable<TEntity> BulkRead(int? batchSize = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.BulkRead(predicate: null, batchSize, onMaterialized: null, ct);

    public string ResolveProviderName()
        => Data<TEntity, TKey>.ResolveProviderName();

    public Task<Koan.Data.Abstractions.Diagnostics.SchemaInvestigationReport> InvestigateSchema(CancellationToken ct)
        => Data<TEntity, TKey>.InvestigateSchema(ct);

    public IBatchSet<TEntity> Batch() => Data<TEntity, TKey>.Batch();

    public CopyTransferBuilder<TEntity> Copy(Expression<Func<TEntity, bool>>? predicate = null)
        => new(predicate is null ? Data<TEntity, TKey>.Copy() : Data<TEntity, TKey>.Copy(predicate));

    public MoveTransferBuilder<TEntity> Move(Expression<Func<TEntity, bool>>? predicate = null)
        => new(predicate is null ? Data<TEntity, TKey>.Move() : Data<TEntity, TKey>.Move(predicate));

    public MirrorTransferBuilder<TEntity> Mirror(Expression<Func<TEntity, bool>>? predicate = null, MirrorMode mode = MirrorMode.Push)
        => new(predicate is null ? Data<TEntity, TKey>.Mirror(mode) : Data<TEntity, TKey>.Mirror(predicate, mode));

    public Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        return Data<TEntity, TKey>.Upsert(model, ct);
    }

    public Task<TEntity> Upsert(TEntity model, string partition, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
            throw new ArgumentException("Partition must be provided.", nameof(partition));
        return Data<TEntity, TKey>.Upsert(model, partition, ct);
    }

    public async Task<MutationResult<TEntity>> Insert(TEntity model, string? partition = null, CancellationToken ct = default)
        => await Data<TEntity, TKey>.Insert(model, partition, ct).ConfigureAwait(false);

    public Task<bool> ReplaceIf(TEntity model, Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.ReplaceIf(model, guard, partition, ct);

    public async Task<MutationResult<TEntity>> UpsertWithOutcome(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        return await Data<TEntity, TKey>.UpsertWithOutcome(model, ct).ConfigureAwait(false);
    }

    public async Task<bool> UpsertIfChanged(TEntity model, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        var prior = await Data<TEntity, TKey>.Get(model.Id, ct).ConfigureAwait(false);
        if (prior is not null && SameValue(prior, model)) return false;
        await Data<TEntity, TKey>.Upsert(model, ct).ConfigureAwait(false);
        return true;
    }

    public async Task<bool> UpsertIfChanged(TEntity model, string partition, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
            throw new ArgumentException("Partition must be provided.", nameof(partition));
        var prior = await Data<TEntity, TKey>.Get(model.Id, partition, ct).ConfigureAwait(false);
        if (prior is not null && SameValue(prior, model)) return false;
        await Data<TEntity, TKey>.Upsert(model, partition, ct).ConfigureAwait(false);
        return true;
    }

    public Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        return Data<TEntity, TKey>.UpsertMany(models, ct);
    }

    public Task<int> UpsertMany(IEnumerable<TEntity> models, string partition, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
            throw new ArgumentException("Partition must be provided.", nameof(partition));
        return Data<TEntity, TKey>.UpsertMany(models, partition, ct);
    }

    public Task<int> Import(IEnumerable<TEntity> items, CancellationToken ct = default)
        => Data<TEntity, TKey>.Import(items, ct);

    public Task<int> Import(IEnumerable<TEntity> items, string? partition, CancellationToken ct = default)
        => Data<TEntity, TKey>.Import(items, partition, ct);

    public Task<bool> DeleteBoxed(object id, CancellationToken ct = default)
        => Data<TEntity, TKey>.Delete(Coerce(id), ct);

    public async Task<MutationResult<TEntity>> DeleteWithOutcomeBoxed(object id, CancellationToken ct = default)
        => await Data<TEntity, TKey>.DeleteWithOutcome(Coerce(id), ct).ConfigureAwait(false);

    public Task<bool> DeleteBoxed(object id, string partition, CancellationToken ct = default)
    {
        if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
            throw new ArgumentException("Partition must be provided.", nameof(partition));
        return Data<TEntity, TKey>.Delete(Coerce(id), partition, ct);
    }

    public Task<int> DeleteManyBoxed(IEnumerable ids, CancellationToken ct = default)
        => Data<TEntity, TKey>.DeleteMany(CoerceMany(ids), ct);

    public Task<int> DeleteManyBoxed(IEnumerable ids, string partition, CancellationToken ct = default)
    {
        if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
            throw new ArgumentException("Partition must be provided.", nameof(partition));
        return Data<TEntity, TKey>.DeleteMany(CoerceMany(ids), partition, ct);
    }

    public async Task<int> RemoveByQuery(string query, CancellationToken ct = default)
    {
        var items = await Data<TEntity, TKey>.Query(query, ct).ConfigureAwait(false);
        return await Data<TEntity, TKey>.DeleteMany(items.Select(e => e.Id), ct).ConfigureAwait(false);
    }

    public async Task<int> RemoveByQuery(string query, string partition, CancellationToken ct = default)
    {
        using var _ = Data<TEntity, TKey>.WithPartition(partition);
        var items = await Data<TEntity, TKey>.Query(query, ct).ConfigureAwait(false);
        return await Data<TEntity, TKey>.DeleteMany(items.Select(e => e.Id), partition, ct).ConfigureAwait(false);
    }

    public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
        => Data<TEntity, TKey>.RemoveAll(strategy, ct);

    public Task<long> RemoveAll(RemoveStrategy strategy, string partition, CancellationToken ct = default)
        => Data<TEntity, TKey>.RemoveAll(strategy, partition, ct);

    public Task<long> RemoveWhere(Filter? filter, string? partition = null, CancellationToken ct = default)
        => Data<TEntity, TKey>.DeleteWhere(filter, partition, ct);

    public Task<TEntity?> PatchBoxed(object id, object partial, PartialJsonNullPolicy? nulls = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(partial);
        var applicator = new Patch.PartialJsonApplicator<TEntity>(
            partial,
            nulls ?? PartialJsonNullPolicy.SetNull);
        return Data<TEntity, TKey>.PatchCopy(Coerce(id), applicator.ApplyToCopy, ct);
    }

    public Task<TEntity?> PatchMergeBoxed(object id, object delta, MergePatchNullPolicy? nulls = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(delta);
        var applicator = new Patch.MergePatchApplicator<TEntity>(
            delta,
            nulls ?? MergePatchNullPolicy.SetDefault);
        return Data<TEntity, TKey>.PatchCopy(Coerce(id), applicator.ApplyToCopy, ct);
    }

    public Task<TEntity?> MutateBoxed(object id, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
        => Data<TEntity, TKey>.Mutate(Coerce(id), configure, ct);

    public Task<TEntity?> MutateBoxed(object id, string? partition, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
        => Data<TEntity, TKey>.Mutate(Coerce(id), partition, configure, ct);

    public Task<TEntity> MutateOrInsertBoxed(object id, Func<object, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(seed);
        return Data<TEntity, TKey>.MutateOrInsert(Coerce(id), key => seed(key), configure, ct);
    }

    public Task<TEntity> MutateOrInsertBoxed(object id, string? partition, Func<object, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(seed);
        return Data<TEntity, TKey>.MutateOrInsert(Coerce(id), partition, key => seed(key), configure, ct);
    }

    public bool SupportsFastRemove
        => Data<TEntity, TKey>.Capabilities.Has(Abstractions.Capabilities.DataCaps.Write.FastRemove);

    public bool SupportsConditionalReplace
        => Data<TEntity, TKey>.Capabilities.Has(Abstractions.Capabilities.DataCaps.Write.ConditionalReplace);

    public Transactions.TransactionHold? Hold(string name, CancellationToken ct)
        => Data<TEntity, TKey>.Hold(name, ct);

    public Task<bool> RemoveEntity(TEntity entity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return Data<TEntity, TKey>.Delete(entity.Id, ct);
    }

    public async Task<MutationResult<TEntity>> RemoveEntityWithOutcome(TEntity entity, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return await Data<TEntity, TKey>.DeleteWithOutcome(entity.Id, ct).ConfigureAwait(false);
    }

    public Task<int> RemoveEntities(IEnumerable<TEntity> entities, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return Data<TEntity, TKey>.DeleteMany(entities.Select(m => m.Id), ct);
    }

    public async Task<int> SaveReplacing(IEnumerable<TEntity> models, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(models);
        var existing = await Data<TEntity, TKey>.All(ct).ConfigureAwait(false);
        if (existing.Count > 0)
        {
            await Data<TEntity, TKey>.DeleteMany(existing.Select(e => e.Id), ct).ConfigureAwait(false);
        }
        return await Data<TEntity, TKey>.UpsertMany(models, ct).ConfigureAwait(false);
    }

    public Task<TEntity?> Top(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
        => Data<TEntity, TKey>.Top(sort, ct);

    public async Task<IReadOnlyList<TChild>> LoadChildren<TChild>(
        TEntity parent,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        where TChild : class, IEntity
    {
        var rows = await LoadChildRows(typeof(TChild), parent.Id, referenceProperty, policy, ct).ConfigureAwait(false);
        return rows.Cast<TChild>().ToArray();
    }

    public async Task<IReadOnlyList<object>> LoadChildrenUntyped(
        TEntity parent,
        Type childType,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
    {
        var rows = await LoadChildRows(childType, parent.Id, referenceProperty, policy, ct).ConfigureAwait(false);
        return rows.ToArray();
    }

    public async Task<RelationshipGraph<TEntity>> LoadRelatives(
        TEntity entity,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var loader = AppHost.GetRequiredService<RelationshipGraphLoader>("relationship graph loading");
        var source = EntityCardinality.One(entity, ct);
        await foreach (var graph in loader.Load<TEntity, TKey>(source, policy, ct).ConfigureAwait(false))
        {
            return graph;
        }

        throw new InvalidOperationException($"Relationship graph loading returned no result for {typeof(TEntity).Name}.");
    }

    public Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadRelativesMany(
        IEnumerable<TEntity> entities,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        => LoadRelativesMany(entities, policy, includeEdges: null, ct);

    public async Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadRelativesMany(
        IEnumerable<TEntity> entities,
        RelationshipQueryPolicy policy,
        IReadOnlyList<string>? includeEdges,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(policy);

        var loader = AppHost.GetRequiredService<RelationshipGraphLoader>("relationship graph loading");
        var source = EntityCardinality.Many(GuardNonNull(entities), ct);
        var included = includeEdges is { Count: > 0 }
            ? new HashSet<string>(includeEdges, StringComparer.Ordinal)
            : null;
        var results = new List<RelationshipGraph<TEntity>>();
        await foreach (var graph in loader.Load<TEntity, TKey>(source, policy, included, ct).ConfigureAwait(false))
        {
            results.Add(graph);
        }

        return results;
    }

    public IAsyncEnumerable<RelationshipGraph<TEntity>> LoadRelativesStream(
        IAsyncEnumerable<TEntity> entities,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entities);
        ArgumentNullException.ThrowIfNull(policy);

        var loader = AppHost.GetRequiredService<RelationshipGraphLoader>("relationship graph loading");
        var source = EntityCardinality.Stream(GuardNonNullStream(entities, ct), ct);
        return loader.Load<TEntity, TKey>(source, policy, ct);
    }

    public Task<IReadOnlyList<TEntity>> Search(
        string query,
        int limit = 20,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default)
        => Data<TEntity, TKey>.Search(query, limit, scope, partition, minScore, ct);

    public Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(
        string query,
        int limit = 20,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default)
        => Data<TEntity, TKey>.SearchScored(query, limit, scope, partition, minScore, ct);

    public Task<long> LexicalRebuild(CancellationToken ct = default)
        => Data<TEntity, TKey>.LexicalRebuild(ct);

    public Task<LexicalIndexStatus> LexicalStatus(CancellationToken ct = default)
        => Data<TEntity, TKey>.LexicalStatus(ct);

    private static IEnumerable<TEntity> GuardNonNull(IEnumerable<TEntity> entities)
    {
        foreach (var entity in entities)
        {
            yield return entity ?? throw new InvalidOperationException(
                $"The Entity relationship source yielded null for {typeof(TEntity).Name}.");
        }
    }

    private static async IAsyncEnumerable<TEntity> GuardNonNullStream(
        IAsyncEnumerable<TEntity> entities,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var entity in entities.WithCancellation(ct).ConfigureAwait(false))
        {
            yield return entity ?? throw new InvalidOperationException(
                $"The Entity relationship source yielded null for {typeof(TEntity).Name}.");
        }
    }

    // The child's own generated operations close the (parent, child) pair: the parent's (TEntity, TKey) flow in as
    // statically known type arguments, so no generic method is built at run time (ARCH-0150).
    private static async Task<IReadOnlyList<object>> LoadChildRows(
        Type childType,
        TKey parentId,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
    {
        var executor = AppHost.GetRequiredService<IRelationshipQueryExecutor>("relationship child loading");
        var byParent = await EntityShape.For(childType).KeyErased.LoadByParentIds<TEntity, TKey>(
            executor, [parentId], referenceProperty, policy, ct).ConfigureAwait(false);
        return byParent.TryGetValue(parentId, out var children)
            ? children
            : Array.Empty<object>();
    }

    private static bool SameValue(TEntity left, TEntity right)
    {
        try
        {
            return string.Equals(
                System.Text.Json.JsonSerializer.Serialize(left, left.GetType()),
                System.Text.Json.JsonSerializer.Serialize(right, right.GetType()),
                StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Compiled, cached metadata and identity/property accessors for one Koan <see cref="IEntity"/> CLR type.
/// </summary>
public abstract class EntityShape
{
    private static readonly ConditionalWeakTable<Type, EntityShape> Cache = new();
    private static readonly AsyncLocal<LegacyReadTracker?> CurrentLegacyTracker = new();
    private static readonly ConditionalWeakTable<IKoanRuntimeFactRecorder, ConcurrentDictionary<(Type, string, string), byte>> EmittedDriftFacts = new();
    private static readonly ConditionalWeakTable<IKoanRuntimeFactRecorder, ConcurrentDictionary<Type, byte>> EmittedAliasFacts = new();

    private readonly ConcurrentDictionary<string, Func<object, object?>> _propertyGetters = new(StringComparer.Ordinal);
    private readonly Func<string, Func<object, object?>?>? _generatedGetterLookup;
    private readonly IReadOnlyDictionary<string, IReadOnlyList<string>> _priorNamesByProperty;
    private readonly Lazy<PropertyInfo> _idProperty;
    private readonly bool _hasSoftDeleteAttribute;
    private readonly Lazy<IReadOnlyList<IndexSpec>> _indexes;
    private readonly Lazy<IReadOnlyList<ProjectedProperty>> _projectedProperties;
    private readonly Lazy<LexicalSpec?> _lexicalSpec;
    private readonly Lazy<ClassifiedPropertyBag> _classifiedFields;
    private readonly Lazy<StorageOptimizationInfo> _storageOptimization;
    private readonly Lazy<IReadOnlyList<CompiledParentEdge>> _parentEdges;
    private readonly Lazy<IReadOnlyList<CompiledChildEdge>> _childEdges;
    private readonly Lazy<EntityValidationPlan> _validationPlan;
    private readonly Lazy<VersionTokenSpec?> _versionToken;

    private protected EntityShape(Type entityType)
    {
        EntityType = entityType;
        var descriptor = EntityRootDescriptor.For(entityType);
        KeyType = descriptor.KeyType;
        RootType = descriptor.RootType;
        VariantType = descriptor.VariantType;
        IsRoot = descriptor.IsRoot;
        IsVariant = descriptor.IsVariant;

        var idSpec = AggregateMetadata.GetIdSpec(entityType)
            ?? throw new InvalidOperationException($"Entity '{entityType.FullName}' does not expose an identifier property.");
        _idProperty = new Lazy<PropertyInfo>(idSpec.Prop);
        IdPropertyName = idSpec.Prop.Name;
        GetIdBoxed = CompileGetter(entityType, idSpec.Prop);
        SetIdBoxed = CompileSetter(entityType, idSpec.Prop);
        EnsureIdentity = BuildEnsureIdentity(KeyType, GetIdBoxed, SetIdBoxed);

        DeclaredDataSource = entityType.GetCustomAttribute<DataSourceAttribute>(inherit: false)?.Name;
        DeclaredAdapter = entityType.GetCustomAttribute<DataAdapterAttribute>(inherit: true)?.Provider
            ?? entityType.GetCustomAttribute<SourceAdapterAttribute>(inherit: true)?.Provider;

        var storageAttr = entityType.GetCustomAttribute<StorageAttribute>(inherit: true);
        var storageNameAttr = entityType.GetCustomAttribute<StorageNameAttribute>(inherit: true);
        var storageNamingAttr = entityType.GetCustomAttribute<StorageNamingAttribute>(inherit: false);
        StorageBinding = storageAttr is not null || storageNameAttr is not null || storageNamingAttr is not null
            ? new EntityStorageBinding(
                storageNameAttr?.Name ?? storageAttr?.Name,
                storageAttr?.Namespace,
                storageNamingAttr?.Style)
            : null;

        var traits = ResolveTraits(entityType);
        _hasSoftDeleteAttribute = (traits & EntityTraitKind.SoftDelete) != 0;
        IsAudited = (traits & EntityTraitKind.Audited) != 0;
        StreamsChanges = (traits & EntityTraitKind.StreamsChanges) != 0
            || entityType.IsDefined(typeof(StreamChangesAttribute), inherit: true);

        _indexes = new Lazy<IReadOnlyList<IndexSpec>>(() => IndexMetadata.GetIndexes(EntityType));
        _projectedProperties = new Lazy<IReadOnlyList<ProjectedProperty>>(() => ProjectionResolver.Get(EntityType));
        _lexicalSpec = new Lazy<LexicalSpec?>(() => LexicalMetadata.Get(EntityType));
        _classifiedFields = new Lazy<ClassifiedPropertyBag>(() => new ClassifiedPropertyBag(EntityType));
        _storageOptimization = new Lazy<StorageOptimizationInfo>(() =>
            StorageOptimizationExtensions.GetStorageOptimization(EntityType, KeyType));
        _parentEdges = new Lazy<IReadOnlyList<CompiledParentEdge>>(() => BuildParentEdges(EntityType));
        _childEdges = new Lazy<IReadOnlyList<CompiledChildEdge>>(() => BuildChildEdges(EntityType));
        _validationPlan = new Lazy<EntityValidationPlan>(() =>
            EntityValidationPlan.Compile(EntityType, IdPropertyName, CompileGetter));
        _versionToken = new Lazy<VersionTokenSpec?>(() => BuildVersionToken(EntityType));
        RenamedAliases = BuildRenamedAliases(EntityType);
        _priorNamesByProperty = BuildPriorNameLookup(RenamedAliases);
    }

    private protected EntityShape(Type entityType, in GeneratedEntityShapeFields fields)
    {
        EntityType = entityType;
        KeyType = fields.KeyType;
        RootType = fields.RootType;
        VariantType = fields.VariantType;
        IsVariant = VariantType is not null;
        IsRoot = !entityType.IsAbstract && !IsVariant && entityType == RootType;

        _idProperty = new Lazy<PropertyInfo>(() =>
            AggregateMetadata.GetIdSpec(EntityType)?.Prop
            ?? throw new InvalidOperationException($"Entity '{EntityType.FullName}' does not expose an identifier property."));
        IdPropertyName = fields.IdPropertyName;
        GetIdBoxed = fields.GetIdBoxed;
        SetIdBoxed = fields.SetIdBoxed;
        EnsureIdentity = BuildEnsureIdentity(KeyType, GetIdBoxed, SetIdBoxed);

        DeclaredDataSource = fields.DeclaredDataSource;
        DeclaredAdapter = fields.DeclaredAdapter;
        StorageBinding = fields.StorageBinding;

        _hasSoftDeleteAttribute = (fields.Traits & EntityTraitKind.SoftDelete) != 0;
        IsAudited = (fields.Traits & EntityTraitKind.Audited) != 0;
        StreamsChanges = (fields.Traits & EntityTraitKind.StreamsChanges) != 0;
        _generatedGetterLookup = fields.PropertyGetterLookup;

        _indexes = new Lazy<IReadOnlyList<IndexSpec>>(() => IndexMetadata.GetIndexes(EntityType));
        _projectedProperties = new Lazy<IReadOnlyList<ProjectedProperty>>(() => ProjectionResolver.Get(EntityType));
        _lexicalSpec = new Lazy<LexicalSpec?>(() => LexicalMetadata.Get(EntityType));
        _classifiedFields = new Lazy<ClassifiedPropertyBag>(() => new ClassifiedPropertyBag(EntityType));
        _storageOptimization = new Lazy<StorageOptimizationInfo>(() =>
            StorageOptimizationExtensions.GetStorageOptimization(EntityType, KeyType));
        _parentEdges = new Lazy<IReadOnlyList<CompiledParentEdge>>(() => BuildParentEdges(EntityType));
        _childEdges = new Lazy<IReadOnlyList<CompiledChildEdge>>(() => BuildChildEdges(EntityType));
        _validationPlan = new Lazy<EntityValidationPlan>(() =>
            EntityValidationPlan.Compile(EntityType, IdPropertyName, CompileGetter));
        _versionToken = new Lazy<VersionTokenSpec?>(() => BuildVersionToken(EntityType));
        RenamedAliases = fields.RenamedAliases is { Count: > 0 } aliases
            ? aliases
            : Array.Empty<RenamedPropertyAlias>();
        _priorNamesByProperty = BuildPriorNameLookup(RenamedAliases);
    }

    private static EntityTraitKind ResolveTraits(Type entityType)
    {
        var traits = EntityTraitKind.None;
        foreach (var attr in entityType.GetCustomAttributes(inherit: true))
        {
            if (attr is IEntityTraitAttribute traitAttr)
            {
                traits |= traitAttr.Traits;
            }
        }
        return traits;
    }

    public Type EntityType { get; }
    public Type KeyType { get; }
    public Type RootType { get; }
    public Type? VariantType { get; }
    public bool IsRoot { get; }
    public bool IsVariant { get; }
    public string IdPropertyName { get; }
    public PropertyInfo IdProperty => _idProperty.Value;
    public Func<object, object?> GetIdBoxed { get; }
    public Action<object, object?>? SetIdBoxed { get; }
    public Action<object> EnsureIdentity { get; }
    public string? DeclaredDataSource { get; }
    public string? DeclaredAdapter { get; }
    public EntityStorageBinding? StorageBinding { get; }
    public bool IsSoftDelete => _hasSoftDeleteAttribute || OperationOverrideRegistry.ForDelete(EntityType) is not null;
    public bool IsAudited { get; }
    public bool StreamsChanges { get; }

    public StorageOptimizationInfo StorageOptimization => _storageOptimization.Value;
    public IReadOnlyList<IndexSpec> Indexes => _indexes.Value;
    public IReadOnlyList<ProjectedProperty> ProjectedProperties => _projectedProperties.Value;
    public LexicalSpec? LexicalSpec => _lexicalSpec.Value;
    public ClassifiedPropertyBag ClassifiedFields => _classifiedFields.Value;
    public IReadOnlyList<CompiledParentEdge> ParentEdges => _parentEdges.Value;
    public IReadOnlyList<CompiledChildEdge> ChildEdges => _childEdges.Value;
    public bool HasOnDeletePolicies => ChildEdges.Any(static edge => edge.OnDelete != DeleteBehavior.None);
    internal EntityValidationPlan ValidationPlan => _validationPlan.Value;
    public VersionTokenSpec? VersionToken => _versionToken.Value;
    public IReadOnlyList<RenamedPropertyAlias> RenamedAliases { get; }
    public bool HasRenamedMembers => RenamedAliases.Count > 0;

    public IReadOnlyList<string> GetPriorNames(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        return _priorNamesByProperty.TryGetValue(propertyName, out var priors)
            ? priors
            : Array.Empty<string>();
    }

    public static void NotifyLegacyAliasRead(Type entityType, string canonicalPropertyName, string priorName)
        => NotifyLegacyAliasReadCore(entityType, canonicalPropertyName, priorName, instance: null);

    internal static void NotifyLegacyAliasRead(Type entityType, string canonicalPropertyName, string priorName, object? instance)
        => NotifyLegacyAliasReadCore(entityType, canonicalPropertyName, priorName, instance);

    internal static LegacyReadTracker EnterLegacyReadTracker()
    {
        var prior = CurrentLegacyTracker.Value;
        var tracker = new LegacyReadTracker(prior);
        CurrentLegacyTracker.Value = tracker;
        return tracker;
    }

    internal static void PublishAliasesFact(EntityShape shape)
    {
        if (!shape.HasRenamedMembers) return;
        var recorder = AppHost.Current?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
        if (recorder is null) return;
        PublishAliasesFactCore(recorder, shape);
    }

    private static void PublishAliasesFactCore(IKoanRuntimeFactRecorder recorder, EntityShape shape)
    {
        if (!EmittedAliasFacts.GetOrCreateValue(recorder).TryAdd(shape.EntityType, 0)) return;
        var entityFullName = shape.EntityType.FullName ?? shape.EntityType.Name;
        var aliasDesc = string.Join(", ", shape.RenamedAliases.Select(static a => $"{a.PropertyName}<-{string.Join('|', a.PriorNames)}"));
        recorder.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SchemaAliases,
            KoanFactKind.Capability,
            KoanFactState.Observed,
            $"schema:{entityFullName}",
            $"Entity {shape.EntityType.Name} declares {shape.RenamedAliases.Count} [RenamedFrom] alias mapping(s): {aliasDesc}.",
            Infrastructure.Constants.Diagnostics.Reasons.RenamedFromAliases,
            null,
            "Koan.Data.Core.Model",
            entityFullName));
    }

    private static void NotifyLegacyAliasReadCore(Type entityType, string canonicalPropertyName, string priorName, object? instance)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrEmpty(canonicalPropertyName);
        ArgumentException.ThrowIfNullOrEmpty(priorName);

        if (CurrentLegacyTracker.Value is { } tracker)
        {
            if (instance is not null)
                tracker.MarkInstance(instance);
            else
                tracker.MarkUnattributedHit();
        }

        var recorder = AppHost.Current?.GetService(typeof(IKoanRuntimeFactRecorder)) as IKoanRuntimeFactRecorder;
        if (recorder is null) return;

        if (TryFor(entityType, out var shape) && shape.HasRenamedMembers)
            PublishAliasesFactCore(recorder, shape);

        var key = (entityType, canonicalPropertyName, priorName);
        if (!EmittedDriftFacts.GetOrCreateValue(recorder).TryAdd(key, 0)) return;

        var entityFullName = entityType.FullName ?? entityType.Name;
        recorder.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SchemaDrift,
            KoanFactKind.Capability,
            KoanFactState.Observed,
            $"schema:{entityFullName}:{canonicalPropertyName}",
            $"Entity {entityType.Name}.{canonicalPropertyName} read from legacy alias '{priorName}'.",
            Infrastructure.Constants.Diagnostics.Reasons.LegacyAliasRead,
            $"Run {entityType.Name}.Schema.Backfill() to rewrite legacy records to '{canonicalPropertyName}'.",
            "Koan.Data.Core.Model",
            $"{entityFullName}:{canonicalPropertyName}:{priorName}"));
    }

    internal sealed class LegacyReadTracker : IDisposable
    {
        private readonly LegacyReadTracker? _prior;
        private readonly object _gate = new();
        private HashSet<object>? _dirtyInstances;
        private int _unattributedHits;
        private int _disposed;

        internal LegacyReadTracker(LegacyReadTracker? prior)
            => _prior = prior;

        public bool HasUnattributedHit => Volatile.Read(ref _unattributedHits) != 0;

        public bool HasAnyHit
        {
            get
            {
                if (HasUnattributedHit) return true;
                lock (_gate) return _dirtyInstances is { Count: > 0 };
            }
        }

        public void MarkInstance(object instance)
        {
            lock (_gate)
            {
                _dirtyInstances ??= new HashSet<object>(ReferenceEqualityComparer.Instance);
                _dirtyInstances.Add(instance);
            }
        }

        public void MarkUnattributedHit()
            => Interlocked.Exchange(ref _unattributedHits, 1);

        public bool IsInstanceMarked(object instance)
        {
            lock (_gate) return _dirtyInstances is not null && _dirtyInstances.Contains(instance);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && ReferenceEquals(CurrentLegacyTracker.Value, this))
            {
                CurrentLegacyTracker.Value = _prior;
            }
        }
    }

    public static EntityShape For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Cache.GetValue(entityType, Create);
    }

    public static bool TryFor(Type entityType, out EntityShape shape)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (!typeof(IEntity).IsAssignableFrom(entityType))
        {
            shape = null!;
            return false;
        }

        try
        {
            shape = For(entityType);
            return true;
        }
        catch (InvalidOperationException)
        {
            shape = null!;
            return false;
        }
    }

    public Func<object, object?> GetPropertyGetter(string propertyName)
    {
        ArgumentException.ThrowIfNullOrEmpty(propertyName);
        return _propertyGetters.GetOrAdd(propertyName, name =>
        {
            if (_generatedGetterLookup?.Invoke(name) is { } generated)
                return generated;

            var prop = EntityType.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                ?? throw new ArgumentException($"Property '{name}' not found on type '{EntityType.Name}'", nameof(propertyName));
            return CompileGetter(EntityType, prop);
        });
    }

    public object CoerceKey<TInput>(TInput key) where TInput : notnull
        => CoerceKeyObject(key);

    public object CoerceKeyObject(object key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (KeyType.IsInstanceOfType(key)) return key;
        if (KeyType == typeof(string)) return key.ToString() ?? "";
        if (KeyType == typeof(Guid))
        {
            if (key is string gs && Guid.TryParse(gs, out var parsedGuid)) return parsedGuid;
        }
        if (KeyType == typeof(long))
        {
            if (key is int i) return (long)i;
            if (key is short s) return (long)s;
            if (key is byte b) return (long)b;
            if (key is sbyte sb) return (long)sb;
            if (key is uint ui) return (long)ui;
            if (key is ushort us) return (long)us;
        }
        if (KeyType == typeof(int))
        {
            if (key is short s) return (int)s;
            if (key is byte b) return (int)b;
            if (key is sbyte sb) return (int)sb;
            if (key is ushort us) return (int)us;
            if (key is long l && l is >= int.MinValue and <= int.MaxValue) return (int)l;
        }
        if (KeyType == typeof(short))
        {
            if (key is byte b) return (short)b;
            if (key is sbyte sb) return (short)sb;
            if (key is int i && i is >= short.MinValue and <= short.MaxValue) return (short)i;
            if (key is long l && l is >= short.MinValue and <= short.MaxValue) return (short)l;
        }
        if (KeyType.IsEnum)
        {
            if (key is string es && Enum.TryParse(KeyType, es, ignoreCase: true, out var enumValue) && enumValue is not null)
                return enumValue;
            if (key is IConvertible)
                return Enum.ToObject(KeyType, key);
        }
        if (key is string raw && TryParseKey(raw, out var parsed) && parsed is not null)
        {
            return parsed;
        }
        if (key is IConvertible && KeyType.IsPrimitive)
        {
            return Convert.ChangeType(key, KeyType, CultureInfo.InvariantCulture);
        }

        throw new InvalidOperationException(
            $"Key of type '{key.GetType().FullName}' cannot be coerced to '{EntityType.Name}' key type '{KeyType.FullName}'.");
    }

    public bool TryParseKey(string? raw, out object? key)
    {
        if (raw is null)
        {
            key = null;
            return false;
        }

        if (KeyType == typeof(string))
        {
            key = raw;
            return true;
        }

        if (KeyType == typeof(Guid))
        {
            if (Guid.TryParse(raw, out var guid)) { key = guid; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(int))
        {
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i)) { key = i; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(long))
        {
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l)) { key = l; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(short))
        {
            if (short.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) { key = s; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(byte))
        {
            if (byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b)) { key = b; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(uint))
        {
            if (uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ui)) { key = ui; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(ulong))
        {
            if (ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ul)) { key = ul; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(ushort))
        {
            if (ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var us)) { key = us; return true; }
            key = null;
            return false;
        }

        if (KeyType == typeof(sbyte))
        {
            if (sbyte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sb)) { key = sb; return true; }
            key = null;
            return false;
        }

        if (KeyType.IsEnum)
        {
            return Enum.TryParse(KeyType, raw, ignoreCase: true, out key);
        }

        var converter = TypeDescriptor.GetConverter(KeyType);
        if (converter.CanConvertFrom(typeof(string)))
        {
            try
            {
                key = converter.ConvertFromInvariantString(raw);
                return key is not null;
            }
            catch
            {
                key = null;
                return false;
            }
        }

        key = null;
        return false;
    }

    public string? FormatKey(object? key)
        => key switch
        {
            null => null,
            string s => s,
            Guid g => g.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => key.ToString()
        };

    internal abstract Task<object?> GetBoxedUntyped(object id, CancellationToken ct = default);

    /// <summary>The catalog-only schema investigation of the Entity on its active route (DATA-0183), for callers that
    /// hold only its <see cref="Type"/>.</summary>
    internal abstract Task<Koan.Data.Abstractions.Diagnostics.SchemaInvestigationReport> InvestigateSchemaUntyped(CancellationToken ct);

    /// <summary>Makes the Entity's repository ready on its active route without naming its key type (NativeAOT-safe).</summary>
    internal abstract Task EnsureRepositoryReadyUntyped(IServiceProvider services, CancellationToken ct);

    internal abstract Task<IReadOnlyDictionary<object, object>> LoadByKeysUntyped(IEnumerable keys, CancellationToken ct = default);

    internal abstract Task<IReadOnlyList<TChild>> LoadChildrenUntyped<TChild>(
        IEntity parent,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        where TChild : class, IEntity;

    internal abstract Task<IReadOnlyList<EntitySearchHit>> SearchBoxed(
        string query,
        int limit,
        Filter? scope,
        string? partition,
        double? minScore,
        CancellationToken ct = default);

    /// <summary>
    /// The Entity's generated <see cref="EntityOperations{TEntity, TKey}"/> behind its key-erased contract (ARCH-0150):
    /// every caller that holds only the Entity's <see cref="Type"/> reaches the key-typed Data surface through it, never
    /// through a generic method or type closed at run time.
    /// </summary>
    internal abstract IEntityKeyErasedOperations KeyErased { get; }

    /// <summary>
    /// The Entity's operations object, for a caller that already names the key type statically and casts it to a
    /// key-typed contract such as <see cref="IEntityVariantRepositoryFactory{TKey}"/>.
    /// </summary>
    internal abstract object KeyedOperations { get; }

    /// <summary>Executes an instruction against the Entity's routed repository without naming the Entity statically.</summary>
    internal abstract Task<TResult> ExecuteInstructionUntyped<TResult>(IDataService data, Instruction instruction, CancellationToken ct);

    /// <summary>
    /// Parses a textual identifier into the Entity's key type (string, <see cref="Guid"/>, integral, enum, or a type with
    /// a string <see cref="TypeConverter"/>), boxed. Throws <see cref="FormatException"/> when <paramref name="raw"/> is not
    /// a valid key, so an HTTP or MCP surface can map it to a bad request (ARCH-0150).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public object ParseKeyBoxed(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (TryParseKey(raw, out var key) && key is not null) return key;
        throw new FormatException(
            $"'{raw}' is not a valid identifier for '{EntityType.Name}': its key type is '{KeyType.Name}'.");
    }

    /// <summary>
    /// Converts a boxed identifier into the Entity's key type: a string is parsed as <see cref="ParseKeyBoxed(string)"/>
    /// parses it, and any other value is coerced as <see cref="CoerceKeyObject"/> coerces it (ARCH-0150).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public object ParseKeyBoxed(object key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key is string raw ? ParseKeyBoxed(raw) : CoerceKeyObject(key);
    }

    /// <summary>
    /// The Entity's routed repository, <c>IDataRepository&lt;TEntity, TKey&gt;</c>, boxed: what
    /// <see cref="IDataService.GetRepository{TEntity, TKey}"/> returns for this Entity, reached without naming
    /// <c>TKey</c>. Test it against a key-erased capability (for example <c>ITtlPurgeableRepository</c> or
    /// <c>IInstructionExecutor&lt;TEntity&gt;</c>) or cast it inside an <see cref="IEntityKeyVisitor{TResult}"/> (ARCH-0150).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public object GetRepositoryUntyped(IDataService data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return KeyErased.GetRepository(data);
    }

    /// <summary>
    /// Calls <paramref name="visitor"/> with the Entity's own <c>(TEntity, TKey)</c> as static type arguments. This is the
    /// NativeAOT-safe replacement for <c>MakeGenericMethod(entityType, keyType)</c> and
    /// <c>MakeGenericType(definition, entityType, keyType)</c>: the instantiation is reached from the operations the
    /// registry source generator creates for the Entity, so its native code exists for a value-type key too (ARCH-0150).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public TResult Accept<TResult>(IEntityKeyVisitor<TResult> visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        return KeyErased.Accept(visitor);
    }

    /// <summary>The facade's read-scope diagnostic for the Entity on its active route, without naming its key type.</summary>
    internal Axes.IAxisScopeDiagnostics GetScopeDiagnosticsUntyped(IDataService data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return KeyErased.GetScopeDiagnostics(data);
    }

    /// <summary>
    /// The corrective refusal for an Entity whose operations were not generated at compile time when the runtime cannot
    /// build <c>EntityOperations&lt;TEntity, TKey&gt;</c> itself: a value-type key without dynamic code (NativeAOT).
    /// <c>null</c> when the reflective fallback is safe. A <see cref="NotSupportedException"/>: this runtime cannot build
    /// the code, which is what the boot pre-flight classifies as missing runtime code and refuses rather than skips.
    /// </summary>
    internal static NotSupportedException? RefuseReflectiveOperations(Type entityType, Type keyType, bool dynamicCodeSupported)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(keyType);
        if (dynamicCodeSupported || !keyType.IsValueType) return null;
        return new NotSupportedException(
            $"Entity '{entityType.FullName}' has the value-type key '{keyType.Name}', but its shape was not generated at " +
            $"compile time, and this runtime cannot build EntityOperations<{entityType.Name}, {keyType.Name}> without " +
            "dynamic code (NativeAOT). Compile the assembly that declares the Entity with the Koan registry source " +
            "generator (Koan.Core.Registry.Generators) so its module initializer registers the shape through " +
            "EntityShapeRegistry.Register<TEntity, TKey>().");
    }

    private static EntityShape Create(Type entityType)
    {
        if (!typeof(IEntity).IsAssignableFrom(entityType))
        {
            throw new InvalidOperationException($"Type '{entityType.FullName}' is not a Koan Entity.");
        }

        if (EntityShapeRegistry.TryGetFactory(entityType, out var factory))
        {
            return factory();
        }

        var closed = typeof(EntityShape<>).MakeGenericType(entityType);
        try
        {
            return (EntityShape)Activator.CreateInstance(closed, nonPublic: true)!;
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            // Callers see the constructor's own failure (the ARCH-0150 refusal, an invalid key), not a reflection wrapper.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException);
            throw;
        }
    }

    private static Func<object, object?> CompileGetter(Type entityType, PropertyInfo prop)
    {
        var param = Expression.Parameter(typeof(object), "entity");
        var cast = Expression.Convert(param, entityType);
        var access = Expression.Property(cast, prop);
        var boxed = Expression.Convert(access, typeof(object));
        return Expression.Lambda<Func<object, object?>>(boxed, param).Compile();
    }

    private static Action<object, object?>? CompileSetter(Type entityType, PropertyInfo prop)
    {
        var setter = prop.GetSetMethod(nonPublic: true);
        if (setter is null) return null;

        var entityParam = Expression.Parameter(typeof(object), "entity");
        var valueParam = Expression.Parameter(typeof(object), "value");
        var castEntity = Expression.Convert(entityParam, entityType);
        var castValue = Expression.Convert(valueParam, prop.PropertyType);
        var call = Expression.Call(castEntity, setter, castValue);
        return Expression.Lambda<Action<object, object?>>(call, entityParam, valueParam).Compile();
    }

    private static Action<object> BuildEnsureIdentity(
        Type keyType,
        Func<object, object?> getId,
        Action<object, object?>? setId)
    {
        if (setId is null) return static _ => { };

        if (keyType == typeof(string))
        {
            return entity =>
            {
                if (getId(entity) is not string s || string.IsNullOrWhiteSpace(s))
                {
                    setId(entity, StringId.New());
                }
            };
        }

        if (keyType == typeof(Guid))
        {
            return entity =>
            {
                if (getId(entity) is Guid g && g == default)
                {
                    setId(entity, Guid.CreateVersion7());
                }
            };
        }

        return static _ => { };
    }

    private static IReadOnlyList<CompiledParentEdge> BuildParentEdges(Type entityType)
    {
        var edges = new List<CompiledParentEdge>();
        var nullability = new NullabilityInfoContext();
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
            var attr = prop.GetCustomAttribute<ParentAttribute>(inherit: true);
            if (attr is null) continue;

            ValidateParentEdge(entityType, prop, attr, nullability);
            var getter = CompileGetter(entityType, prop);
            var parentType = attr.ParentType;
            var parentKeyType = EntityRootDescriptor.For(parentType).KeyType;
            edges.Add(new CompiledParentEdge(
                prop.Name,
                parentType,
                getter,
                (keys, ct) => For(parentType).LoadByKeysUntyped(keys, ct))
            {
                ParentKeyType = parentKeyType,
                OnDelete = attr.OnDelete
            });
        }

        return edges.AsReadOnly();
    }

    private static IReadOnlyList<CompiledChildEdge> BuildChildEdges(Type parentType)
    {
        var edges = new List<CompiledChildEdge>();
        var nullability = new NullabilityInfoContext();
        var assemblies = AssemblyCache.Instance.GetAllAssemblies();
        if (!assemblies.Contains(parentType.Assembly))
            assemblies = [.. assemblies, parentType.Assembly];

        foreach (var assembly in assemblies)
        {
            Type?[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types; }
            catch { continue; }

            foreach (var type in types)
            {
                if (type is not { IsClass: true, IsAbstract: false, ContainsGenericParameters: false }) continue;
                if (!typeof(IEntity).IsAssignableFrom(type)) continue;

                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (!prop.CanRead || prop.GetIndexParameters().Length > 0) continue;
                    var attr = prop.GetCustomAttribute<ParentAttribute>(inherit: true);
                    if (attr is null || attr.ParentType != parentType) continue;

                    ValidateParentEdge(type, prop, attr, nullability);
                    var childKeyType = EntityRootDescriptor.For(type).KeyType;
                    edges.Add(new CompiledChildEdge(
                        type,
                        childKeyType,
                        prop.Name,
                        attr.OnDelete,
                        CompileGetter(type, prop),
                        CompileSetter(type, prop)));
                }
            }
        }

        return edges.AsReadOnly();
    }

    private static void ValidateParentEdge(Type childType, PropertyInfo prop, ParentAttribute attr, NullabilityInfoContext nullability)
    {
        if (attr.OnDelete != DeleteBehavior.SetNull) return;
        if (!prop.CanWrite)
            throw new InvalidOperationException(
                $"[Parent] with DeleteBehavior.SetNull on '{childType.Name}.{prop.Name}' requires a writable property.");

        if (prop.PropertyType.IsValueType)
        {
            if (Nullable.GetUnderlyingType(prop.PropertyType) is null)
                throw new InvalidOperationException(
                    $"[Parent] with DeleteBehavior.SetNull on '{childType.Name}.{prop.Name}' requires a nullable property (found '{prop.PropertyType.Name}').");
            return;
        }

        if (nullability.Create(prop).WriteState == NullabilityState.NotNull)
            throw new InvalidOperationException(
                $"[Parent] with DeleteBehavior.SetNull on '{childType.Name}.{prop.Name}' requires a nullable property.");
    }

    private static VersionTokenSpec? BuildVersionToken(Type entityType)
    {
        PropertyInfo? tokenProp = null;
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0) continue;
            var hasVersion = prop.IsDefined(typeof(VersionAttribute), inherit: true)
                || prop.IsDefined(typeof(ConcurrencyTokenAttribute), inherit: true)
                || prop.IsDefined(typeof(ConcurrencyCheckAttribute), inherit: true);
            if (!hasVersion) continue;

            if (tokenProp is not null)
                throw new InvalidOperationException(
                    $"Entity '{entityType.FullName}' declares multiple [Version]/[ConcurrencyCheck] properties ('{tokenProp.Name}' and '{prop.Name}'). Only one concurrency token property is supported.");
            tokenProp = prop;
        }

        if (tokenProp is null) return null;

        if (tokenProp.PropertyType != typeof(long)
            && tokenProp.PropertyType != typeof(int)
            && tokenProp.PropertyType != typeof(string))
        {
            throw new InvalidOperationException(
                $"Concurrency token property '{entityType.Name}.{tokenProp.Name}' has unsupported type '{tokenProp.PropertyType.Name}'. Supported types are long, int, and string.");
        }

        var setter = CompileSetter(entityType, tokenProp)
            ?? throw new InvalidOperationException(
                $"Concurrency token property '{entityType.Name}.{tokenProp.Name}' must declare a setter.");
        if (!tokenProp.CanRead)
            throw new InvalidOperationException(
                $"Concurrency token property '{entityType.Name}.{tokenProp.Name}' must be readable.");

        return new VersionTokenSpec(
            tokenProp.Name,
            tokenProp.PropertyType,
            CompileGetter(entityType, tokenProp),
            setter);
    }

    private static IReadOnlyList<RenamedPropertyAlias> BuildRenamedAliases(Type entityType)
    {
        var list = new List<RenamedPropertyAlias>();
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0) continue;
            var attrs = prop.GetCustomAttributes<RenamedFromAttribute>(inherit: true);
            List<string>? priors = null;
            HashSet<string>? seen = null;
            foreach (var attr in attrs)
            {
                if (string.IsNullOrWhiteSpace(attr.PriorName)) continue;
                priors ??= new List<string>();
                seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (seen.Add(attr.PriorName))
                    priors.Add(attr.PriorName);
            }
            if (priors is { Count: > 0 })
                list.Add(new RenamedPropertyAlias(prop.Name, priors.AsReadOnly()));
        }
        return list.Count == 0 ? Array.Empty<RenamedPropertyAlias>() : list.AsReadOnly();
    }

    private static IReadOnlyDictionary<string, IReadOnlyList<string>> BuildPriorNameLookup(IReadOnlyList<RenamedPropertyAlias> aliases)
    {
        if (aliases.Count == 0)
            return new Dictionary<string, IReadOnlyList<string>>(0, StringComparer.OrdinalIgnoreCase);

        var map = new Dictionary<string, IReadOnlyList<string>>(aliases.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var alias in aliases)
        {
            if (alias.PriorNames.Count > 0)
                map[alias.PropertyName] = alias.PriorNames;
        }
        return map;
    }
}

/// <summary>Typed compiled shape for <typeparamref name="TEntity"/>.</summary>
public sealed class EntityShape<TEntity> : EntityShape
    where TEntity : class, IEntity
{
    public static EntityShape<TEntity> Current { get; } = (EntityShape<TEntity>)For(typeof(TEntity));

    private EntityShape()
        : base(typeof(TEntity))
    {
        // The reflective fallback serves an Entity the registry source generator did not see (a test type, a dynamic
        // assembly). Without dynamic code it is kept only where the closed type shares canonical reference-type code;
        // a value-type key is refused with the wiring it needs (ARCH-0150).
        if (RefuseReflectiveOperations(typeof(TEntity), KeyType, RuntimeFeature.IsDynamicCodeSupported) is { } refusal)
            throw refusal;
        var opsType = typeof(EntityOperations<,>).MakeGenericType(typeof(TEntity), KeyType);
        Ops = (IEntityOperations<TEntity>)Activator.CreateInstance(opsType, this)!;
    }

    internal EntityShape(in GeneratedEntityShapeSpec<TEntity> spec, Func<EntityShape, IEntityOperations<TEntity>> opsFactory)
        : base(typeof(TEntity), new GeneratedEntityShapeFields(
            spec.KeyType,
            spec.RootType,
            spec.VariantType,
            spec.IdPropertyName,
            spec.GetIdBoxed,
            spec.SetIdBoxed,
            spec.DeclaredDataSource,
            spec.DeclaredAdapter,
            spec.StorageBinding,
            spec.Traits,
            spec.PropertyGetterLookup,
            spec.RenamedAliases))
    {
        Ops = opsFactory(this);
    }

    public IEntityOperations<TEntity> Ops { get; }

    /// <summary>
    /// Whether the Entity's active route replaces a row atomically under a guard (<c>write.conditionalReplace</c>), read
    /// without naming the key type, so a single-generic surface (HTTP, MCP) can choose a compare-and-set transition
    /// (DATA-0184, ARCH-0150). A framework seam, not application surface.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool SupportsConditionalReplace
        => Ops is IEntityTransitionOps<TEntity> { SupportsConditionalReplace: true };

    /// <summary>
    /// A held transaction on the Entity's own route (<c>Data&lt;TEntity, TKey&gt;.Hold</c>) without naming the key type;
    /// <c>null</c> when the route cannot hold one (DATA-0184, ARCH-0150). A framework seam, not application surface.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public Transactions.TransactionHold? Hold(string name, CancellationToken ct = default)
        => Ops is IEntityTransitionOps<TEntity> transitions ? transitions.Hold(name, ct) : null;

    public Lifecycle.EntityLifecycleBuilder<TEntity> Lifecycle => EntityLifecycleHolder<TEntity>.Instance;

    internal override async Task<object?> GetBoxedUntyped(object id, CancellationToken ct = default)
        => await Ops.GetBoxed(id, ct).ConfigureAwait(false);

    internal override Task<Koan.Data.Abstractions.Diagnostics.SchemaInvestigationReport> InvestigateSchemaUntyped(CancellationToken ct)
        => new EntitySchemaStatics<TEntity>().Investigate(ct);

    internal override Task EnsureRepositoryReadyUntyped(IServiceProvider services, CancellationToken ct)
        => Ops is IEntityRepositoryReadiness readiness
            ? readiness.EnsureRepositoryReady(services, ct)
            : throw new InvalidOperationException(
                $"{typeof(TEntity).Name}'s entity operations cannot make its repository ready; its shape was built without " +
                "Koan's entity operations.");

    internal override async Task<IReadOnlyDictionary<object, object>> LoadByKeysUntyped(IEnumerable keys, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var distinct = new List<object?>();
        var seen = new HashSet<object>();
        foreach (var key in keys)
        {
            if (key is null) continue;
            var coerced = CoerceKeyObject(key);
            if (seen.Add(coerced))
            {
                distinct.Add(coerced);
            }
        }

        if (distinct.Count == 0)
        {
            return new Dictionary<object, object>();
        }

        var rows = await Ops.All(
            QueryDefinition.All.Where(Filter.In(IdPropertyName, distinct)),
            ct).ConfigureAwait(false);
        var map = new Dictionary<object, object>(rows.Count);
        foreach (var row in rows)
        {
            var id = GetIdBoxed(row);
            if (id is not null)
            {
                map[id] = row;
            }
        }

        return map;
    }

    internal override Task<IReadOnlyList<TChild>> LoadChildrenUntyped<TChild>(
        IEntity parent,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        => Ops.LoadChildren<TChild>((TEntity)parent, referenceProperty, policy, ct);

    internal override async Task<IReadOnlyList<EntitySearchHit>> SearchBoxed(
        string query,
        int limit,
        Filter? scope,
        string? partition,
        double? minScore,
        CancellationToken ct = default)
    {
        var hits = await Ops.SearchScored(query, limit, scope, partition, minScore, ct).ConfigureAwait(false);
        return hits.Select(static h => new EntitySearchHit(h.Entity, h.Score, h.Snippet)).ToArray();
    }

    internal override IEntityKeyErasedOperations KeyErased
        => Ops as IEntityKeyErasedOperations
           ?? throw new InvalidOperationException(
               $"{typeof(TEntity).Name}'s entity operations cannot be reached without naming its key type; its shape " +
               "was built without Koan's entity operations.");

    internal override object KeyedOperations => Ops;

    internal override Task<TResult> ExecuteInstructionUntyped<TResult>(IDataService data, Instruction instruction, CancellationToken ct)
        => data.Execute<TEntity, TResult>(instruction, ct);
}
