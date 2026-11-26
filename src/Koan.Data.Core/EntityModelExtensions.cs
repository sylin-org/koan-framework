using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Sorting;
using Koan.Data.Core.Transfers;

using Koan.Data.Core.Model;

namespace Koan.Data.Core;

internal static class EntityLifecycleHolder<TEntity>
    where TEntity : class
{
    public static readonly EntityLifecycleBuilder<TEntity> Instance = new();
}

/// <summary>
/// C# 14 static and instance Entity operations delivered for every <see cref="IEntity"/> type.
/// </summary>
public static class EntityModelExtensions
{
    extension<TEntity>(TEntity entity) where TEntity : class, IEntity
    {
        /// <summary>Declares host-owned behavior around this entity's persistence lifecycle.</summary>
        public static EntityLifecycleBuilder<TEntity> Lifecycle => EntityLifecycleHolder<TEntity>.Instance;

        public static Task<TEntity?> Get<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.GetBoxed(id, ct);

        public static Task<IReadOnlyList<TEntity?>> Get<TKey>(IEnumerable<TKey> ids, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.GetManyBoxed(ids, ct);

        public static Task<TEntity?> Get<TKey>(TKey id, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.GetBoxed(id, partition, ct);

        public static Task<IReadOnlyList<TEntity?>> Get<TKey>(IEnumerable<TKey> ids, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.GetManyBoxed(ids, partition, ct);

        public static Task<IReadOnlyList<TEntity>> All(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.All(ct);

        public static Task<IReadOnlyList<TEntity>> All(QueryDefinition query, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.All(query, ct);

        public static Task<QueryResult<TEntity>> AllWithCount(QueryDefinition? query = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.AllWithCount(query, ct);

        public static Task<IReadOnlyList<TEntity>> All(string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.All(partition, ct);

        public static Task<IReadOnlyList<TEntity>> All(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.All(sort, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Query(predicate, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Query(predicate, query, ct);

        public static Task<QueryResult<TEntity>> QueryWithCount(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryWithCount(predicate, query, ct);

        /// <summary>Query via the JSON filter DSL (e.g. <c>{ "Tags": { "$in": ["x"] } }</c>). The string
        /// surface is the provider-agnostic DSL; for provider-native queries use <see cref="QueryRaw"/>.</summary>
        public static Task<IReadOnlyList<TEntity>> Query(string filterJson, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Query(filterJson, ct);

        public static Task<IReadOnlyList<TEntity>> Query(string filterJson, QueryDefinition? query, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Query(filterJson, query, ct);

        public static Task<QueryResult<TEntity>> QueryWithCount(string filterJson, QueryDefinition? query = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryWithCount(filterJson, query, ct);

        /// <summary>Provider-native query escape hatch (raw SQL/N1QL/etc.), gated by adapter support.</summary>
        public static Task<IReadOnlyList<TEntity>> QueryRaw(string providerQuery, object? parameters = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryRaw(providerQuery, parameters, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Query(predicate, sort, ct);

        public static IAsyncEnumerable<TEntity> AllStream(int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.AllStream(batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.AllStream(null, ct);

        public static IAsyncEnumerable<TEntity> AllStream(string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.AllStream(sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(string sort, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.AllStream(sort, null, ct);

        public static IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.AllStream(sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.AllStream(sort, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryStream(predicate, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.QueryStream(predicate, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryStream(predicate, sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.QueryStream(predicate, sort, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryStream(filterJson, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.QueryStream(filterJson, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryStream(filterJson, sort, batchSize, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(QueryDefinition query, int? batchSize = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.QueryStream(query, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, CancellationToken ct)
            => EntityShape<TEntity>.Current.Ops.QueryStream(filterJson, sort, null, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.FirstPage(size, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, string sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.FirstPage(size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.FirstPage(size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(page, size, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, string sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(page, size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(page, size, sort, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(order, after, size, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(order, after, size, predicate, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, QueryDefinition? query, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Page(order, after, size, query, ct);

        public static EntityCountAccessor<TEntity> Count => default;

        public static IBatchSet<TEntity> Batch() => EntityShape<TEntity>.Current.Ops.Batch();

        public static CopyTransferBuilder<TEntity> Copy()
            => EntityShape<TEntity>.Current.Ops.Copy();

        public static CopyTransferBuilder<TEntity> Copy(Expression<Func<TEntity, bool>> predicate)
            => EntityShape<TEntity>.Current.Ops.Copy(predicate ?? throw new ArgumentNullException(nameof(predicate)));

        public static MoveTransferBuilder<TEntity> Move()
            => EntityShape<TEntity>.Current.Ops.Move();

        public static MoveTransferBuilder<TEntity> Move(Expression<Func<TEntity, bool>> predicate)
            => EntityShape<TEntity>.Current.Ops.Move(predicate ?? throw new ArgumentNullException(nameof(predicate)));

        public static MirrorTransferBuilder<TEntity> Mirror(MirrorMode mode = MirrorMode.Push)
            => EntityShape<TEntity>.Current.Ops.Mirror(null, mode);

        public static MirrorTransferBuilder<TEntity> Mirror(Expression<Func<TEntity, bool>> predicate, MirrorMode mode = MirrorMode.Push)
            => EntityShape<TEntity>.Current.Ops.Mirror(predicate ?? throw new ArgumentNullException(nameof(predicate)), mode);

        public static Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(model, ct);

        public static Task<TEntity> Upsert(TEntity model, string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(model, partition, ct);

        /// <summary>Insert only if the identity is absent. Conflict returns no existing row.
        /// Null partition inherits; empty selects the default. An exception does not imply rollback.</summary>
        public static Task<MutationResult<TEntity>> Insert(TEntity model, string? partition = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Insert(model, partition, ct);

        /// <summary>Replace an existing row only while its stored state matches the guard. False means missing or conflict.</summary>
        public static Task<bool> ReplaceIf(TEntity model, Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.ReplaceIf(model, guard, partition, ct);

        public static Task<MutationResult<TEntity>> UpsertWithOutcome(TEntity model, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertWithOutcome(model, ct);

        /// <summary>Writes only when the caller's model differs from the current stored application value.</summary>
        public static Task<bool> UpsertIfChanged(TEntity model, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertIfChanged(model, ct);

        /// <summary>Partitioned form of <c>UpsertIfChanged(TEntity, CancellationToken)</c>.</summary>
        public static Task<bool> UpsertIfChanged(TEntity model, string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertIfChanged(model, partition, ct);

        public static Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertMany(models, ct);

        public static Task<int> UpsertMany(IEnumerable<TEntity> models, string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertMany(models, partition, ct);

        public static Task<bool> Remove<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.DeleteBoxed(id, ct);

        public static Task<MutationResult<TEntity>> RemoveWithOutcome<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.DeleteWithOutcomeBoxed(id, ct);

        public static Task<bool> Remove<TKey>(TKey id, QueryDefinition? options, CancellationToken ct = default)
            where TKey : notnull
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && !string.IsNullOrWhiteSpace(partition))
            {
                return EntityShape<TEntity>.Current.Ops.DeleteBoxed(id, partition, ct);
            }

            return EntityShape<TEntity>.Current.Ops.DeleteBoxed(id, ct);
        }

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.DeleteManyBoxed(ids, ct);

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, QueryDefinition? options, CancellationToken ct = default)
            where TKey : notnull
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && !string.IsNullOrWhiteSpace(partition))
            {
                return EntityShape<TEntity>.Current.Ops.DeleteManyBoxed(ids, partition, ct);
            }

            return EntityShape<TEntity>.Current.Ops.DeleteManyBoxed(ids, ct);
        }

        public static Task<bool> Remove<TKey>(TKey id, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.DeleteBoxed(id, partition, ct);

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.DeleteManyBoxed(ids, partition, ct);

        /// <summary>Remove all entities matching the repository-native <paramref name="query"/>.</summary>
        public static Task<int> RemoveByQuery(string query, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveByQuery(query, ct);

        /// <summary>Partitioned variant of <see cref="RemoveByQuery(string, CancellationToken)"/>.</summary>
        public static Task<int> RemoveByQuery(string query, string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveByQuery(query, partition, ct);

        public static Task<long> RemoveAll(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveAll(RemoveStrategy.Optimized, ct);

        public static Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveAll(strategy, ct);

        public static Task<long> RemoveAll(RemoveStrategy strategy, string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveAll(strategy, partition, ct);

        /// <summary>Partial-JSON patch (application/json): a null member follows <paramref name="nulls"/> (default SetNull).</summary>
        public static Task<TEntity?> Patch<TKey>(TKey id, object partial, PartialJsonNullPolicy? nulls = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.PatchBoxed(id, partial, nulls, ct);

        /// <summary>Merge patch (application/merge-patch+json): a null member follows <paramref name="nulls"/> (default SetDefault).</summary>
        public static Task<TEntity?> PatchMerge<TKey>(TKey id, object delta, MergePatchNullPolicy? nulls = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityShape<TEntity>.Current.Ops.PatchMergeBoxed(id, delta, nulls, ct);

        /// <summary>Indicates whether the current provider supports fast removal (TRUNCATE/DROP).</summary>
        public static bool SupportsFastRemove => EntityShape<TEntity>.Current.Ops.SupportsFastRemove;

        // Instance operations
        public Task<TEntity> Save(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(entity, ct);

        public Task<TEntity> Save(string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(entity, partition, ct);

        public Task<MutationResult<TEntity>> SaveWithOutcome(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.UpsertWithOutcome(entity, ct);

        public Task<bool> Remove(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveEntity(entity, ct);

        public Task<MutationResult<TEntity>> RemoveWithOutcome(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.RemoveEntityWithOutcome(entity, ct);

        /// <summary>
        /// Gets the single parent entity for this instance. Only works when the entity has exactly one parent relationship.
        /// Throws InvalidOperationException if the entity has no parents or multiple parents.
        /// </summary>
        public async Task<object> GetParent(CancellationToken ct = default)
        {
            var relationshipService = ResolveRelationshipService(entity);
            relationshipService.ValidateRelationshipCardinality(typeof(TEntity), "getparent");

            var parentRelationships = relationshipService.GetParentRelationships(typeof(TEntity));
            var (propertyName, parentType) = parentRelationships[0];

            var parentId = EntityShape<TEntity>.Current.GetPropertyGetter(propertyName)(entity);
            if (parentId is null) return null!;

            var result = await EntityShape.For(parentType).GetBoxedUntyped(parentId, ct).ConfigureAwait(false);
            return result ?? throw new InvalidOperationException($"Parent entity not found for {propertyName} = {parentId}");
        }

        /// <summary>
        /// Gets all parent entities for this instance as a dictionary.
        /// Key = property name, Value = parent entity or null.
        /// </summary>
        public async Task<Dictionary<string, object?>> GetParents(CancellationToken ct = default)
        {
            var relationshipService = ResolveRelationshipService(entity);
            var parentRelationships = relationshipService.GetParentRelationships(typeof(TEntity));
            var parents = new Dictionary<string, object?>();

            foreach (var (propertyName, parentType) in parentRelationships)
            {
                var parentId = EntityShape<TEntity>.Current.GetPropertyGetter(propertyName)(entity);
                if (parentId is not null)
                {
                    var parent = await EntityShape.For(parentType).GetBoxedUntyped(parentId, ct).ConfigureAwait(false);
                    parents[propertyName] = parent;
                }
                else
                {
                    parents[propertyName] = null;
                }
            }

            return parents;
        }

        /// <summary>
        /// Gets all children for this entity when it has exactly one child type.
        /// Throws InvalidOperationException if the entity has no children or multiple child types.
        /// </summary>
        public Task<IReadOnlyList<object>> GetChildren(CancellationToken ct = default)
            => entity.GetChildren(RelationshipQueryPolicy.Strict, ct);

        /// <summary>Gets the only child relationship using an explicit execution safety policy.</summary>
        public async Task<IReadOnlyList<object>> GetChildren(RelationshipQueryPolicy policy, CancellationToken ct = default)
        {
            var relationshipService = ResolveRelationshipService(entity);
            relationshipService.ValidateRelationshipCardinality(typeof(TEntity), "getchildren");

            var childTypes = relationshipService.GetAllChildTypes(typeof(TEntity));
            var childType = childTypes[0];

            var children = new List<object>();
            var childRelationships = relationshipService.GetChildRelationships(typeof(TEntity))
                .Where(x => x.ChildType == childType);
            foreach (var (referenceProperty, _) in childRelationships)
            {
                children.AddRange(await EntityShape<TEntity>.Current.Ops
                    .LoadChildrenUntyped(entity, childType, referenceProperty, policy, ct)
                    .ConfigureAwait(false));
            }
            return children.Distinct().ToList().AsReadOnly();
        }

        /// <summary>
        /// Gets the full relationship graph for this entity, including all parents and children.
        /// Returns a RelationshipGraph with selective enrichment - only this entity is enriched.
        /// </summary>
        public Task<RelationshipGraph<TEntity>> Relatives(CancellationToken ct = default)
            => entity.Relatives(RelationshipQueryPolicy.Strict, ct);

        /// <summary>
        /// Gets this Entity's direct relationship graph using an explicit execution safety policy for
        /// child edges. The same operation lifts to finite and asynchronous Entity sources.
        /// </summary>
        public Task<RelationshipGraph<TEntity>> Relatives(RelationshipQueryPolicy policy, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.LoadRelatives(entity, policy, ct);
    }

    extension<TEntity>(TEntity) where TEntity : class, IEntity<string>
    {
        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> Get(string id, CancellationToken ct = default)
            => Data<TEntity, string>.Get(id, ct);

        [OverloadResolutionPriority(1)]
        public static Task<IReadOnlyList<TEntity?>> Get(IEnumerable<string> ids, CancellationToken ct = default)
            => Data<TEntity, string>.GetMany(ids, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> Get(string id, string partition, CancellationToken ct = default)
            => Data<TEntity, string>.Get(id, partition, ct);

        [OverloadResolutionPriority(1)]
        public static Task<IReadOnlyList<TEntity?>> Get(IEnumerable<string> ids, string partition, CancellationToken ct = default)
            => Data<TEntity, string>.GetMany(ids, partition, ct);

        [OverloadResolutionPriority(1)]
        public static Task<bool> Remove(string id, CancellationToken ct = default)
            => Data<TEntity, string>.Delete(id, ct);

        [OverloadResolutionPriority(1)]
        public static async Task<MutationResult<TEntity>> RemoveWithOutcome(string id, CancellationToken ct = default)
            => await Data<TEntity, string>.DeleteWithOutcome(id, ct).ConfigureAwait(false);

        [OverloadResolutionPriority(1)]
        public static Task<bool> Remove(string id, QueryDefinition? options, CancellationToken ct = default)
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && !string.IsNullOrWhiteSpace(partition))
            {
                return Data<TEntity, string>.Delete(id, partition, ct);
            }

            return Data<TEntity, string>.Delete(id, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<int> Remove(IEnumerable<string> ids, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            return Data<TEntity, string>.DeleteMany(ids, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<int> Remove(IEnumerable<string> ids, QueryDefinition? options, CancellationToken ct = default)
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && !string.IsNullOrWhiteSpace(partition))
            {
                ArgumentNullException.ThrowIfNull(ids);
                return Data<TEntity, string>.DeleteMany(ids, partition, ct);
            }

            ArgumentNullException.ThrowIfNull(ids);
            return Data<TEntity, string>.DeleteMany(ids, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<bool> Remove(string id, string partition, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(partition)) throw new ArgumentException("Partition must be provided.", nameof(partition));
            return Data<TEntity, string>.Delete(id, partition, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<int> Remove(IEnumerable<string> ids, string partition, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (string.IsNullOrWhiteSpace(partition)) throw new ArgumentException("Partition must be provided.", nameof(partition));
            return Data<TEntity, string>.DeleteMany(ids, partition, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> Patch(string id, object partial, PartialJsonNullPolicy? nulls = null, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(partial);
            var applicator = new Patch.PartialJsonApplicator<TEntity>(
                partial,
                nulls ?? PartialJsonNullPolicy.SetNull);
            return Data<TEntity, string>.PatchCopy(id, applicator.ApplyToCopy, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> PatchMerge(string id, object delta, MergePatchNullPolicy? nulls = null, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(delta);
            var applicator = new Patch.MergePatchApplicator<TEntity>(
                delta,
                nulls ?? MergePatchNullPolicy.SetDefault);
            return Data<TEntity, string>.PatchCopy(id, applicator.ApplyToCopy, ct);
        }
    }

    internal static IRelationshipMetadata ResolveRelationshipService(IEntity entity)
        => entity is EntityBase eb ? eb.GetRelationshipService() : EntityBase.ResolveRelationshipService();
}

/// <summary>
/// Typed parent/child relationship navigation extensions over <see cref="IEntity"/>.
/// Kept as classic single-type-parameter extensions so <c>entity.GetChildren&lt;TChild&gt;()</c> and
/// <c>entity.GetParent&lt;TParent&gt;()</c> infer the receiver without colliding with C# 14 extension block arity.
/// </summary>
public static class EntityRelationshipNavigationExtensions
{
    /// <summary>
    /// Gets the parent entity of the specified type for this instance.
    /// Validates that exactly one relationship to TParent exists.
    /// </summary>
    public static async Task<TParent?> GetParent<TParent>(this IEntity entity, CancellationToken ct = default)
        where TParent : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var entityType = entity.GetType();
        var relationshipService = EntityModelExtensions.ResolveRelationshipService(entity);
        var parentRelationships = relationshipService.GetParentRelationships(entityType)
            .Where(x => x.ParentType == typeof(TParent))
            .ToList();

        if (parentRelationships.Count == 0)
            throw new InvalidOperationException($"{entityType.Name} has no parent relationship to {typeof(TParent).Name}");

        if (parentRelationships.Count > 1)
            throw new InvalidOperationException($"{entityType.Name} has multiple parent relationships to {typeof(TParent).Name}. Use GetParent<TParent>(propertyName) instead");

        var (propertyName, _) = parentRelationships[0];
        var parentId = EntityShape.For(entityType).GetPropertyGetter(propertyName)(entity);
        if (parentId is null) return null;

        return await EntityShape<TParent>.Current.Ops.GetBoxed(parentId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the parent entity of the specified type using the specified property name.
    /// No validation - allows explicit access to specific parent relationships.
    /// </summary>
    public static async Task<TParent?> GetParent<TParent>(this IEntity entity, string propertyName, CancellationToken ct = default)
        where TParent : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var parentId = EntityShape.For(entity.GetType()).GetPropertyGetter(propertyName)(entity);
        if (parentId is null) return null;

        return await EntityShape<TParent>.Current.Ops.GetBoxed(parentId, ct).ConfigureAwait(false);
    }

    /// <summary>Gets all children of the specified type for this entity.</summary>
    public static Task<IReadOnlyList<TChild>> GetChildren<TChild>(this IEntity entity, CancellationToken ct = default)
        where TChild : class, IEntity
        => entity.GetChildren<TChild>(RelationshipQueryPolicy.Strict, ct);

    /// <summary>Gets children of the specified type using an explicit execution safety policy.</summary>
    public static async Task<IReadOnlyList<TChild>> GetChildren<TChild>(this IEntity entity, RelationshipQueryPolicy policy, CancellationToken ct = default)
        where TChild : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var entityType = entity.GetType();
        var relationshipService = EntityModelExtensions.ResolveRelationshipService(entity);
        var childRelationships = relationshipService.GetChildRelationships(entityType)
            .Where(x => x.ChildType == typeof(TChild))
            .ToList();

        if (childRelationships.Count == 0)
            return new List<TChild>().AsReadOnly();

        var shape = EntityShape.For(entityType);
        var allChildren = new List<TChild>();
        foreach (var (referenceProperty, _) in childRelationships)
        {
            var children = await shape
                .LoadChildrenUntyped<TChild>(entity, referenceProperty, policy, ct)
                .ConfigureAwait(false);
            allChildren.AddRange(children);
        }

        return allChildren.AsReadOnly();
    }

    /// <summary>Gets children of the specified type using the specified reference property.</summary>
    public static Task<IReadOnlyList<TChild>> GetChildren<TChild>(this IEntity entity, string referenceProperty, CancellationToken ct = default)
        where TChild : class, IEntity
        => entity.GetChildren<TChild>(referenceProperty, RelationshipQueryPolicy.Strict, ct);

    /// <summary>Gets a named child edge using an explicit execution safety policy.</summary>
    public static Task<IReadOnlyList<TChild>> GetChildren<TChild>(this IEntity entity, string referenceProperty, RelationshipQueryPolicy policy, CancellationToken ct = default)
        where TChild : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        return EntityShape.For(entity.GetType()).LoadChildrenUntyped<TChild>(entity, referenceProperty, policy, ct);
    }

    /// <summary>
    /// Batch-loads the parent entities of type <typeparamref name="TParent"/> for a collection of entities
    /// using a single <c>Filter.In(...)</c> query.
    /// </summary>
    public static async Task<IReadOnlyDictionary<TEntity, TParent?>> LoadParents<TEntity, TParent>(
        this IEnumerable<TEntity> entities,
        string? propertyName = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        where TParent : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entities);
        var list = entities as IReadOnlyList<TEntity> ?? entities.ToList();
        var result = new Dictionary<TEntity, TParent?>(list.Count);
        if (list.Count == 0) return result;

        var shape = EntityShape<TEntity>.Current;
        var parentShape = EntityShape<TParent>.Current;

        Func<object, object?> getKey;
        Func<System.Collections.IEnumerable, CancellationToken, Task<IReadOnlyDictionary<object, object>>> loadByKeys;

        if (!string.IsNullOrWhiteSpace(propertyName))
        {
            var edge = shape.ParentEdges.FirstOrDefault(e => string.Equals(e.PropertyName, propertyName, StringComparison.Ordinal));
            if (edge is not null && edge.ParentType != typeof(TParent))
            {
                throw new InvalidOperationException(
                    $"Parent property '{typeof(TEntity).Name}.{propertyName}' targets '{edge.ParentType.Name}', not '{typeof(TParent).Name}'.");
            }
            getKey = edge?.GetKeyBoxed ?? shape.GetPropertyGetter(propertyName);
            loadByKeys = edge?.LoadByKeysAsync ?? ((keys, token) => parentShape.LoadByKeysUntyped(keys, token));
        }
        else
        {
            var matching = shape.ParentEdges.Where(e => e.ParentType == typeof(TParent)).ToList();
            if (matching.Count == 0)
                throw new InvalidOperationException($"{typeof(TEntity).Name} has no parent relationship to {typeof(TParent).Name}");
            if (matching.Count > 1)
                throw new InvalidOperationException($"{typeof(TEntity).Name} has multiple parent relationships to {typeof(TParent).Name}. Use LoadParents<TEntity, TParent>(propertyName) instead");
            getKey = matching[0].GetKeyBoxed;
            loadByKeys = matching[0].LoadByKeysAsync;
        }

        var keys = new List<object>(list.Count);
        var rowKeys = new object?[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            var entity = list[i] ?? throw new ArgumentNullException(nameof(entities), "Entity collection cannot contain null.");
            var rawKey = getKey(entity);
            if (rawKey is not null)
            {
                var coerced = parentShape.CoerceKeyObject(rawKey);
                rowKeys[i] = coerced;
                keys.Add(coerced);
            }
        }

        var parents = keys.Count == 0
            ? new Dictionary<object, object>()
            : await loadByKeys(keys, ct).ConfigureAwait(false);

        for (var i = 0; i < list.Count; i++)
        {
            var key = rowKeys[i];
            result[list[i]] = key is not null && parents.TryGetValue(key, out var parent)
                ? (TParent)parent
                : null;
        }

        return result;
    }

    /// <summary>
    /// Batch-loads the child entities of type <typeparamref name="TChild"/> for a collection of parent entities
    /// using a single <c>Filter.In(...)</c> query per edge.
    /// </summary>
    public static async Task<IReadOnlyDictionary<TEntity, IReadOnlyList<TChild>>> LoadChildren<TEntity, TChild>(
        this IEnumerable<TEntity> parents,
        string? referenceProperty = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        where TChild : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(parents);
        var parentList = parents as IReadOnlyList<TEntity> ?? parents.ToList();
        var result = new Dictionary<TEntity, IReadOnlyList<TChild>>(parentList.Count);
        if (parentList.Count == 0) return result;

        var parentShape = EntityShape<TEntity>.Current;
        var childShape = EntityShape<TChild>.Current;

        var edges = new List<(string PropertyName, Func<object, object?> GetKeyBoxed)>();
        if (!string.IsNullOrWhiteSpace(referenceProperty))
        {
            var edge = childShape.ParentEdges.FirstOrDefault(e =>
                e.ParentType == typeof(TEntity) && string.Equals(e.PropertyName, referenceProperty, StringComparison.Ordinal));
            edges.Add(edge is not null
                ? (edge.PropertyName, edge.GetKeyBoxed)
                : (referenceProperty, childShape.GetPropertyGetter(referenceProperty)));
        }
        else
        {
            foreach (var edge in childShape.ParentEdges)
            {
                if (edge.ParentType == typeof(TEntity))
                    edges.Add((edge.PropertyName, edge.GetKeyBoxed));
            }
        }

        if (edges.Count == 0)
        {
            foreach (var parent in parentList)
            {
                if (parent is null) throw new ArgumentNullException(nameof(parents), "Parent entity collection cannot contain null.");
                result[parent] = Array.Empty<TChild>();
            }
            return result;
        }

        var parentIds = new List<object?>(parentList.Count);
        var seenIds = new HashSet<object>();
        var parentIdPerRow = new object?[parentList.Count];
        for (var i = 0; i < parentList.Count; i++)
        {
            var parent = parentList[i] ?? throw new ArgumentNullException(nameof(parents), "Parent entity collection cannot contain null.");
            var id = parentShape.GetIdBoxed(parent);
            parentIdPerRow[i] = id;
            if (id is not null && seenIds.Add(id))
            {
                parentIds.Add(id);
            }
        }

        if (parentIds.Count == 0)
        {
            foreach (var parent in parentList)
                result[parent] = Array.Empty<TChild>();
            return result;
        }

        var buckets = new Dictionary<object, List<TChild>>(parentIds.Count);
        foreach (var id in seenIds)
            buckets[id] = new List<TChild>();

        foreach (var (propName, getChildKey) in edges)
        {
            var query = QueryDefinition.All.Where(
                Koan.Data.Abstractions.Filtering.Filter.In(propName, parentIds));
            var children = await childShape.Ops.All(query, ct).ConfigureAwait(false);
            foreach (var child in children)
            {
                var fk = getChildKey(child);
                if (fk is null) continue;
                var coerced = parentShape.CoerceKeyObject(fk);
                if (buckets.TryGetValue(coerced, out var bucket))
                {
                    if (edges.Count == 1 || !bucket.Contains(child))
                        bucket.Add(child);
                }
            }
        }

        for (var i = 0; i < parentList.Count; i++)
        {
            var id = parentIdPerRow[i];
            result[parentList[i]] = id is not null && buckets.TryGetValue(id, out var bucket)
                ? bucket.ToArray()
                : Array.Empty<TChild>();
        }

        return result;
    }
}

public static class EntityInstanceModelExtensions
{
    extension<TEntity>(TEntity entity) where TEntity : class, IEntity
    {
        public Task<TEntity> Upsert(CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(entity, ct);

        public Task<TEntity> Upsert(string partition, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Upsert(entity, partition, ct);

        public Task<MutationResult<TEntity>> Insert(string? partition = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.Insert(entity, partition, ct);

        public Task<bool> ReplaceIf(Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default)
            => EntityShape<TEntity>.Current.Ops.ReplaceIf(entity, guard, partition, ct);
    }
}
