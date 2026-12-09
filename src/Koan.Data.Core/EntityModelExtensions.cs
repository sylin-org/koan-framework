using System.ComponentModel.DataAnnotations;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Facets;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Core.Routing;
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
/// Type-scoped state-machine inspection facade exposed via <c>TEntity.States</c>.
/// </summary>
public readonly struct EntityStateStatics<TEntity>
    where TEntity : class, IEntity
{
    public bool IsDeclared
        => EntityStateMachineLookup.TryGetCatalog<TEntity>() is { StateMachines.Count: > 0 };

    public IReadOnlyList<EntityTransitionInfo> All
    {
        get
        {
            var catalog = EntityStateMachineLookup.TryGetCatalog<TEntity>();
            if (catalog is null || catalog.StateMachines.Count == 0) return [];
            return catalog.StateMachines.SelectMany(static sm => sm.Transitions).ToArray();
        }
    }

    public IReadOnlyList<EntityTransitionInfo> AllowedFrom<TState>(TState state)
    {
        var catalog = EntityStateMachineLookup.TryGetCatalog<TEntity>();
        if (catalog is null || catalog.StateMachines.Count == 0) return [];

        var result = new List<EntityTransitionInfo>();
        foreach (var machine in catalog.StateMachines)
        {
            var underlying = Nullable.GetUnderlyingType(machine.StateType);
            if (machine.StateType != typeof(TState) && underlying != typeof(TState))
                continue;

            foreach (var info in machine.Transitions)
            {
                if (info.FromStates.Any(f => Equals(f, state)))
                    result.Add(info);
            }
        }

        return result;
    }

    public async Task<IReadOnlyList<EntityTransitionInfo>> AllowedFor(TEntity instance, ClaimsPrincipal? user = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(instance);
        var catalog = EntityStateMachineLookup.TryGetCatalog<TEntity>(out var host);
        if (catalog is null || catalog.StateMachines.Count == 0) return [];

        var result = new List<EntityTransitionInfo>();
        // The gate is the host's that declared the catalog, the one its HTTP and MCP surfaces ask (O17); a host with no
        // evaluator gates nothing (O14).
        var evaluator = user is null ? null : host?.GetService(typeof(IEntityTransitionAccessEvaluator)) as IEntityTransitionAccessEvaluator;

        foreach (var machine in catalog.StateMachines)
        {
            var currentState = machine.ReadStateBoxed(instance);
            foreach (var info in machine.Transitions)
            {
                if (!info.FromStates.Any(f => Equals(f, currentState)))
                    continue;

                if (evaluator is not null && await evaluator.Decide(instance, info, user!, ct).ConfigureAwait(false) is not null)
                    continue;

                if (info.HasGuard && !machine.EvaluateGuardBoxed(info.Verb, currentState, instance, out _))
                    continue;

                result.Add(info);
            }
        }

        return result;
    }

    public EntityTransitionInfo? Find(string verb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);
        var catalog = EntityStateMachineLookup.TryGetCatalog<TEntity>();
        if (catalog is null || catalog.StateMachines.Count == 0) return null;

        var trimmed = verb.Trim();
        foreach (var machine in catalog.StateMachines)
        {
            foreach (var info in machine.Transitions)
            {
                if (string.Equals(info.Verb, trimmed, StringComparison.OrdinalIgnoreCase))
                    return info;
            }
        }

        return null;
    }
}

/// <summary>
/// Type-scoped search index inspection and rebuild facade exposed via <c>TEntity.SearchIndex</c>.
/// </summary>
public readonly struct EntitySearchIndexAccessor<TEntity>
    where TEntity : class, IEntity
{
    public Task<LexicalIndexStatus> Status(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.LexicalStatus(ct);

    public Task<long> Rebuild(CancellationToken ct = default)
        => EntityOperations<TEntity>.Current.LexicalRebuild(ct);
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

        /// <summary>Inspects the declarative state machine transitions declared on <typeparamref name="TEntity"/>.</summary>
        public static EntityStateStatics<TEntity> States => default;

        /// <summary>Inspects and rebuilds the native full-text search index declared on <typeparamref name="TEntity"/>.</summary>
        public static EntitySearchIndexAccessor<TEntity> SearchIndex => default;

        /// <summary>Inspects and backfills schema migrations (such as <c>[RenamedFrom]</c>) declared on <typeparamref name="TEntity"/>.</summary>
        public static EntitySchemaStatics<TEntity> Schema => default;

        public static Task<TEntity?> Get<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.GetBoxed(id, ct);

        public static Task<IReadOnlyList<TEntity?>> Get<TKey>(IEnumerable<TKey> ids, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.GetManyBoxed(ids, ct);

        public static Task<TEntity?> Get<TKey>(TKey id, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.GetBoxed(id, partition, ct);

        public static Task<IReadOnlyList<TEntity?>> Get<TKey>(IEnumerable<TKey> ids, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.GetManyBoxed(ids, partition, ct);

        public static Task<IReadOnlyList<TEntity>> All(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.All(ct);

        public static Task<IReadOnlyList<TEntity>> All(QueryDefinition query, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.All(query, ct);

        public static Task<QueryResult<TEntity>> AllWithCount(QueryDefinition? query = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.AllWithCount(query, ct);

        public static Task<IReadOnlyList<TEntity>> All(string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.All(partition, ct);

        public static Task<IReadOnlyList<TEntity>> All(Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.All(sort, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Query(predicate, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Query(predicate, query, ct);

        public static Task<QueryResult<TEntity>> QueryWithCount(Expression<Func<TEntity, bool>> predicate, QueryDefinition? query = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryWithCount(predicate, query, ct);

        /// <summary>Query via the JSON filter DSL (e.g. <c>{ "Tags": { "$in": ["x"] } }</c>). The string
        /// surface is the provider-agnostic DSL; for provider-native queries use <see cref="QueryRaw"/>.</summary>
        public static Task<IReadOnlyList<TEntity>> Query(string filterJson, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Query(filterJson, ct);

        public static Task<IReadOnlyList<TEntity>> Query(string filterJson, QueryDefinition? query, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Query(filterJson, query, ct);

        public static Task<QueryResult<TEntity>> QueryWithCount(string filterJson, QueryDefinition? query = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryWithCount(filterJson, query, ct);

        /// <summary>Provider-native query escape hatch (raw SQL/N1QL/etc.), gated by adapter support.</summary>
        public static Task<IReadOnlyList<TEntity>> QueryRaw(string providerQuery, object? parameters = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryRaw(providerQuery, parameters, ct);

        public static Task<IReadOnlyList<TEntity>> Query(Expression<Func<TEntity, bool>> predicate, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Query(predicate, sort, ct);

        /// <summary>
        /// Computes leave-one-out disjunctive facet value counts across <paramref name="dimensions"/> under
        /// <paramref name="baseFilter"/> and optional <paramref name="activeSelections"/>.
        /// </summary>
        public static Task<IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>>> FacetCounts(
            Filter? baseFilter,
            IReadOnlyDictionary<string, FacetDimension<TEntity>> dimensions,
            IReadOnlyDictionary<string, string?>? activeSelections = null,
            CancellationToken ct = default)
            => FacetQueryExecutor.Execute(
                static (query, token) => EntityOperations<TEntity>.Current.All(query, token),
                baseFilter,
                dimensions,
                activeSelections,
                ct);

        public static EntityScope<TEntity> Where(Expression<Func<TEntity, bool>> predicate)
            => new EntityScope<TEntity>().Where(predicate);

        public static EntityScope<TEntity> Where(string filterJson)
            => new EntityScope<TEntity>().Where(filterJson);

        public static EntityScope<TEntity> Where(Filter? filter)
            => new EntityScope<TEntity>().Where(filter);

        public static EntityScope<TEntity> InPartition(string? partition)
            => new EntityScope<TEntity>().InPartition(partition);

        public static EntityProjectionScope<TEntity, TResult> Select<TResult>(Expression<Func<TEntity, TResult>> selector)
            => new EntityScope<TEntity>().Select(selector);

        public static Task<bool> Exists(CancellationToken ct = default)
            => new EntityScope<TEntity>().Exists(ct);

        public static Task<bool> Exists(Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
            => new EntityScope<TEntity>().Where(predicate).Exists(ct);

        public static Task<bool> Exists(string filterJson, CancellationToken ct = default)
            => new EntityScope<TEntity>().Where(filterJson).Exists(ct);

        public static Task<int> Sum(Expression<Func<TEntity, int>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<int?> Sum(Expression<Func<TEntity, int?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<long> Sum(Expression<Func<TEntity, long>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<long?> Sum(Expression<Func<TEntity, long?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<float> Sum(Expression<Func<TEntity, float>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<float?> Sum(Expression<Func<TEntity, float?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<double> Sum(Expression<Func<TEntity, double>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<double?> Sum(Expression<Func<TEntity, double?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<decimal> Sum(Expression<Func<TEntity, decimal>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<decimal?> Sum(Expression<Func<TEntity, decimal?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Sum(selector, ct);

        public static Task<double> Avg(Expression<Func<TEntity, int>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<double?> Avg(Expression<Func<TEntity, int?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<double> Avg(Expression<Func<TEntity, long>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<double?> Avg(Expression<Func<TEntity, long?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<float> Avg(Expression<Func<TEntity, float>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<float?> Avg(Expression<Func<TEntity, float?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<double> Avg(Expression<Func<TEntity, double>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<double?> Avg(Expression<Func<TEntity, double?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<decimal> Avg(Expression<Func<TEntity, decimal>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<decimal?> Avg(Expression<Func<TEntity, decimal?>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Avg(selector, ct);

        public static Task<TValue?> Min<TValue>(Expression<Func<TEntity, TValue>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Min(selector, ct);

        public static Task<TValue?> Max<TValue>(Expression<Func<TEntity, TValue>> selector, CancellationToken ct = default)
            => new EntityScope<TEntity>().Max(selector, ct);

        public static Task<IReadOnlyList<TEntity>> Search(string query, int limit = 20, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Search(query, limit, scope: null, partition: null, minScore: null, ct);

        public static Task<IReadOnlyList<TEntity>> Search(string query, int limit, double minScore, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Search(query, limit, scope: null, partition: null, minScore, ct);

        public static Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit = 20, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.SearchScored(query, limit, scope: null, partition: null, minScore: null, ct);

        public static Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(string query, int limit, double minScore, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.SearchScored(query, limit, scope: null, partition: null, minScore, ct);

        public static Task<TEntity?> First(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.First(QueryDefinition.All, ct);

        public static IAsyncEnumerable<TEntity> AllStream(int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.AllStream(batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(CancellationToken ct)
            => EntityOperations<TEntity>.Current.AllStream(null, ct);

        public static IAsyncEnumerable<TEntity> AllStream(string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.AllStream(sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(string sort, CancellationToken ct)
            => EntityOperations<TEntity>.Current.AllStream(sort, null, ct);

        public static IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.AllStream(sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> AllStream(Action<ISortBuilder<TEntity>> sort, CancellationToken ct)
            => EntityOperations<TEntity>.Current.AllStream(sort, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryStream(predicate, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, CancellationToken ct)
            => EntityOperations<TEntity>.Current.QueryStream(predicate, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryStream(predicate, sort, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(Expression<Func<TEntity, bool>> predicate, string sort, CancellationToken ct)
            => EntityOperations<TEntity>.Current.QueryStream(predicate, sort, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryStream(filterJson, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, CancellationToken ct)
            => EntityOperations<TEntity>.Current.QueryStream(filterJson, null, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryStream(filterJson, sort, batchSize, ct);

        public static IAsyncEnumerable<TEntity> QueryStream(QueryDefinition query, int? batchSize = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.QueryStream(query, batchSize, ct);

        [OverloadResolutionPriority(1)]
        public static IAsyncEnumerable<TEntity> QueryStream(string filterJson, string sort, CancellationToken ct)
            => EntityOperations<TEntity>.Current.QueryStream(filterJson, sort, null, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.FirstPage(size, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, string sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.FirstPage(size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> FirstPage(int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.FirstPage(size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(page, size, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, string sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(page, size, sort, ct);

        public static Task<IReadOnlyList<TEntity>> Page(int page, int size, Action<ISortBuilder<TEntity>> sort, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(page, size, sort, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(order, after, size, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, Expression<Func<TEntity, bool>> predicate, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(order, after, size, predicate, ct);

        public static Task<KeysetPage<TEntity>> Page(Keyset<TEntity> order, KeysetKey? after, int size, QueryDefinition? query, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Page(order, after, size, query, ct);

        public static EntityCountAccessor<TEntity> Count => default;

        public static IBatchSet<TEntity> Batch() => EntityOperations<TEntity>.Current.Batch();

        public static CopyTransferBuilder<TEntity> Copy()
            => EntityOperations<TEntity>.Current.Copy();

        public static CopyTransferBuilder<TEntity> Copy(Expression<Func<TEntity, bool>> predicate)
            => EntityOperations<TEntity>.Current.Copy(predicate ?? throw new ArgumentNullException(nameof(predicate)));

        public static MoveTransferBuilder<TEntity> Move()
            => EntityOperations<TEntity>.Current.Move();

        public static MoveTransferBuilder<TEntity> Move(Expression<Func<TEntity, bool>> predicate)
            => EntityOperations<TEntity>.Current.Move(predicate ?? throw new ArgumentNullException(nameof(predicate)));

        public static MirrorTransferBuilder<TEntity> Mirror(MirrorMode mode = MirrorMode.Push)
            => EntityOperations<TEntity>.Current.Mirror(null, mode);

        public static MirrorTransferBuilder<TEntity> Mirror(Expression<Func<TEntity, bool>> predicate, MirrorMode mode = MirrorMode.Push)
            => EntityOperations<TEntity>.Current.Mirror(predicate ?? throw new ArgumentNullException(nameof(predicate)), mode);

        public static Task<TEntity> Upsert(TEntity model, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Upsert(model, ct);

        public static Task<TEntity> Upsert(TEntity model, string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Upsert(model, partition, ct);

        /// <summary>Insert only if the identity is absent. Conflict returns no existing row.
        /// Null partition inherits; empty selects the default. An exception does not imply rollback.</summary>
        public static Task<MutationResult<TEntity>> Insert(TEntity model, string? partition = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Insert(model, partition, ct);

        /// <summary>Replace an existing row only while its stored state matches the guard. False means missing or conflict.</summary>
        public static Task<bool> ReplaceIf(TEntity model, Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.ReplaceIf(model, guard, partition, ct);

        public static Task<MutationResult<TEntity>> UpsertWithOutcome(TEntity model, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertWithOutcome(model, ct);

        /// <summary>Writes only when the caller's model differs from the current stored application value.</summary>
        public static Task<bool> UpsertIfChanged(TEntity model, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertIfChanged(model, ct);

        /// <summary>Partitioned form of <c>UpsertIfChanged(TEntity, CancellationToken)</c>.</summary>
        public static Task<bool> UpsertIfChanged(TEntity model, string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertIfChanged(model, partition, ct);

        public static Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertMany(models, ct);

        public static Task<int> UpsertMany(IEnumerable<TEntity> models, string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertMany(models, partition, ct);

        /// <summary>Bulk-imports pre-populated entities under exact fidelity, preserving pre-computed states,
        /// timestamps, and <c>[Version]</c> tokens while still enforcing read-only storage policies.</summary>
        public static Task<int> Import(IEnumerable<TEntity> items, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Import(items, ct);

        /// <summary>Partition-scoped form of <c>Import(IEnumerable&lt;TEntity&gt;, CancellationToken)</c>.
        /// Null inherits ambient partition; empty string targets the base container.</summary>
        public static Task<int> Import(IEnumerable<TEntity> items, string? partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Import(items, partition, ct);

        public static Task<bool> Remove<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.DeleteBoxed(id, ct);

        public static Task<MutationResult<TEntity>> RemoveWithOutcome<TKey>(TKey id, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.DeleteWithOutcomeBoxed(id, ct);

        public static Task<bool> Remove<TKey>(TKey id, QueryDefinition? options, CancellationToken ct = default)
            where TKey : notnull
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && (partition == string.Empty || !string.IsNullOrWhiteSpace(partition)))
            {
                return EntityOperations<TEntity>.Current.DeleteBoxed(id, partition, ct);
            }

            return EntityOperations<TEntity>.Current.DeleteBoxed(id, ct);
        }

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.DeleteManyBoxed(ids, ct);

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, QueryDefinition? options, CancellationToken ct = default)
            where TKey : notnull
        {
            Koan.Data.Abstractions.Filtering.Filter.RequireRowOnly(options?.Filter, "Entity.Remove");
            if (options?.Partition is string partition && (partition == string.Empty || !string.IsNullOrWhiteSpace(partition)))
            {
                return EntityOperations<TEntity>.Current.DeleteManyBoxed(ids, partition, ct);
            }

            return EntityOperations<TEntity>.Current.DeleteManyBoxed(ids, ct);
        }

        public static Task<bool> Remove<TKey>(TKey id, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.DeleteBoxed(id, partition, ct);

        public static Task<int> Remove<TKey>(IEnumerable<TKey> ids, string partition, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.DeleteManyBoxed(ids, partition, ct);

        /// <summary>Remove all entities matching the repository-native <paramref name="query"/>.</summary>
        public static Task<int> RemoveByQuery(string query, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveByQuery(query, ct);

        /// <summary>Partitioned variant of <see cref="RemoveByQuery(string, CancellationToken)"/>.</summary>
        public static Task<int> RemoveByQuery(string query, string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveByQuery(query, partition, ct);

        public static Task<long> RemoveAll(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveAll(RemoveStrategy.Optimized, ct);

        public static Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveAll(strategy, ct);

        public static Task<long> RemoveAll(RemoveStrategy strategy, string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveAll(strategy, partition, ct);

        /// <summary>Partial-JSON patch (application/json): a null member follows <paramref name="nulls"/> (default SetNull).</summary>
        public static Task<TEntity?> Patch<TKey>(TKey id, object partial, PartialJsonNullPolicy? nulls = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.PatchBoxed(id, partial, nulls, ct);

        /// <summary>Merge patch (application/merge-patch+json): a null member follows <paramref name="nulls"/> (default SetDefault).</summary>
        public static Task<TEntity?> PatchMerge<TKey>(TKey id, object delta, MergePatchNullPolicy? nulls = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.PatchMergeBoxed(id, delta, nulls, ct);

        /// <summary>Mutates an existing entity through a typed <see cref="Mutation.EntityMutator{TEntity}"/>.</summary>
        public static Task<TEntity?> Mutate<TKey>(TKey id, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.MutateBoxed(id, configure, ct);

        /// <summary>Mutates an existing entity in <paramref name="partition"/> through a typed <see cref="Mutation.EntityMutator{TEntity}"/>.
        /// Null inherits ambient partition; empty string targets the base container.</summary>
        public static Task<TEntity?> Mutate<TKey>(TKey id, string? partition, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            where TKey : notnull
            => EntityOperations<TEntity>.Current.MutateBoxed(id, partition, configure, ct);

        /// <summary>Mutates an existing entity or inserts <paramref name="seed"/> with <paramref name="configure"/> applied when absent.</summary>
        public static Task<TEntity> MutateOrInsert<TKey>(TKey id, Func<TKey, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            where TKey : notnull
        {
            ArgumentNullException.ThrowIfNull(seed);
            return EntityOperations<TEntity>.Current.MutateOrInsertBoxed(id, key => seed((TKey)key), configure, ct);
        }

        /// <summary>Partition-scoped form of <c>MutateOrInsert&lt;TKey&gt;(TKey, Func&lt;TKey, TEntity&gt;, Action&lt;Mutation.EntityMutator&lt;TEntity&gt;&gt;, CancellationToken)</c>.
        /// Null inherits ambient partition; empty string targets the base container.</summary>
        public static Task<TEntity> MutateOrInsert<TKey>(TKey id, string? partition, Func<TKey, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            where TKey : notnull
        {
            ArgumentNullException.ThrowIfNull(seed);
            return EntityOperations<TEntity>.Current.MutateOrInsertBoxed(id, partition, key => seed((TKey)key), configure, ct);
        }

        /// <summary>Executes a declared state-machine transition on an existing <typeparamref name="TEntity"/>.</summary>
        public static Task<TEntity> Transition<TKey>(TKey id, string verb, Action<TEntity>? mutate = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition: null, user: null, mutate, ct);

        /// <summary>Executes a declared state-machine transition on an existing <typeparamref name="TEntity"/> in a partition.</summary>
        public static Task<TEntity> Transition<TKey>(TKey id, string verb, string partition, Action<TEntity>? mutate = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition, user: null, mutate, ct);

        /// <summary>Executes a declared state-machine transition on an existing <typeparamref name="TEntity"/> checking transition access for <paramref name="user"/>.</summary>
        public static Task<TEntity> Transition<TKey>(TKey id, string verb, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition: null, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);

        /// <summary>Executes a declared state-machine transition on an existing <typeparamref name="TEntity"/> in a partition checking transition access for <paramref name="user"/>.</summary>
        public static Task<TEntity> Transition<TKey>(TKey id, string verb, string partition, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            where TKey : notnull
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);

        /// <summary>Indicates whether the current provider supports fast removal (TRUNCATE/DROP).</summary>
        public static bool SupportsFastRemove => EntityOperations<TEntity>.Current.SupportsFastRemove;

        // Instance operations
        public Task<TEntity> Save(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Upsert(entity, ct);

        public Task<TEntity> Save(string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Upsert(entity, partition, ct);

        public Task<TEntity> Transition(string verb, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionInstance(entity, verb, partition: null, user: null, mutate, ct);

        public Task<TEntity> Transition(string verb, string partition, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionInstance(entity, verb, partition, user: null, mutate, ct);

        public Task<TEntity> Transition(string verb, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionInstance(entity, verb, partition: null, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);

        public Task<TEntity> Transition(string verb, string partition, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionInstance(entity, verb, partition, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);

        public Task<MutationResult<TEntity>> SaveWithOutcome(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.UpsertWithOutcome(entity, ct);

        public Task<bool> Remove(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveEntity(entity, ct);

        public Task<MutationResult<TEntity>> RemoveWithOutcome(CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.RemoveEntityWithOutcome(entity, ct);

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

            var parentId = EntityDescriptor.For<TEntity>().RequireMember(propertyName).Get(entity);
            if (parentId is null) return null!;

            var result = await EntityOperations.For(parentType).GetBoxedUntyped(parentId, ct).ConfigureAwait(false);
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
                var parentId = EntityDescriptor.For<TEntity>().RequireMember(propertyName).Get(entity);
                if (parentId is not null)
                {
                    var parent = await EntityOperations.For(parentType).GetBoxedUntyped(parentId, ct).ConfigureAwait(false);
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
                children.AddRange(await EntityOperations<TEntity>.Current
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
            => EntityOperations<TEntity>.Current.LoadRelatives(entity, policy, ct);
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
            if (options?.Partition is string partition && (partition == string.Empty || !string.IsNullOrWhiteSpace(partition)))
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
            if (options?.Partition is string partition && (partition == string.Empty || !string.IsNullOrWhiteSpace(partition)))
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
            if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
                throw new ArgumentException("Partition must be provided.", nameof(partition));
            return Data<TEntity, string>.Delete(id, partition, ct);
        }

        [OverloadResolutionPriority(1)]
        public static Task<int> Remove(IEnumerable<string> ids, string partition, CancellationToken ct = default)
        {
            ArgumentNullException.ThrowIfNull(ids);
            if (partition != string.Empty && string.IsNullOrWhiteSpace(partition))
                throw new ArgumentException("Partition must be provided.", nameof(partition));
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

        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> Mutate(string id, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            => Data<TEntity, string>.Mutate(id, configure, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity?> Mutate(string id, string? partition, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            => Data<TEntity, string>.Mutate(id, partition, configure, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> MutateOrInsert(string id, Func<string, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            => Data<TEntity, string>.MutateOrInsert(id, seed, configure, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> MutateOrInsert(string id, string? partition, Func<string, TEntity> seed, Action<Mutation.EntityMutator<TEntity>> configure, CancellationToken ct = default)
            => Data<TEntity, string>.MutateOrInsert(id, partition, seed, configure, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> Transition(string id, string verb, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition: null, user: null, mutate, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> Transition(string id, string verb, string partition, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition, user: null, mutate, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> Transition(string id, string verb, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition: null, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);

        [OverloadResolutionPriority(1)]
        public static Task<TEntity> Transition(string id, string verb, string partition, ClaimsPrincipal user, Action<TEntity>? mutate = null, CancellationToken ct = default)
            => EntityStateTransitionExecutor.TransitionById<TEntity>(id, verb, partition, user ?? throw new ArgumentNullException(nameof(user)), mutate, ct);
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
        var parentId = EntityDescriptor.For(entityType).RequireMember(propertyName).Get(entity);
        if (parentId is null) return null;

        return await EntityOperations<TParent>.Current.GetBoxed(parentId, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Gets the parent entity of the specified type using the specified property name.
    /// No validation - allows explicit access to specific parent relationships.
    /// </summary>
    public static async Task<TParent?> GetParent<TParent>(this IEntity entity, string propertyName, CancellationToken ct = default)
        where TParent : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        var parentId = EntityDescriptor.For(entity.GetType()).RequireMember(propertyName).Get(entity);
        if (parentId is null) return null;

        return await EntityOperations<TParent>.Current.GetBoxed(parentId, ct).ConfigureAwait(false);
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

        var shape = EntityOperations.For(entityType);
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
        return EntityOperations.For(entity.GetType()).LoadChildrenUntyped<TChild>(entity, referenceProperty, policy, ct);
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

        var descriptor = EntityDescriptor.For<TEntity>();
        var parentDescriptor = EntityDescriptor.For<TParent>();

        EntityMember keyMember;
        if (!string.IsNullOrWhiteSpace(propertyName))
        {
            keyMember = descriptor.RequireMember(propertyName);
            if (keyMember.Parent is { } declaredParent && declaredParent != typeof(TParent))
            {
                throw new InvalidOperationException(
                    $"Parent property '{typeof(TEntity).Name}.{propertyName}' targets '{declaredParent.Name}', not '{typeof(TParent).Name}'.");
            }
        }
        else
        {
            var matching = descriptor.Parents.Where(e => e.Parent == typeof(TParent)).ToList();
            if (matching.Count == 0)
                throw new InvalidOperationException($"{typeof(TEntity).Name} has no parent relationship to {typeof(TParent).Name}");
            if (matching.Count > 1)
                throw new InvalidOperationException($"{typeof(TEntity).Name} has multiple parent relationships to {typeof(TParent).Name}. Use LoadParents<TEntity, TParent>(propertyName) instead");
            keyMember = matching[0];
        }

        var keys = new List<object>(list.Count);
        var rowKeys = new object?[list.Count];
        for (var i = 0; i < list.Count; i++)
        {
            var entity = list[i] ?? throw new ArgumentNullException(nameof(entities), "Entity collection cannot contain null.");
            var rawKey = keyMember.Get(entity);
            if (rawKey is not null)
            {
                var coerced = parentDescriptor.CoerceKey(rawKey);
                rowKeys[i] = coerced;
                keys.Add(coerced);
            }
        }

        var parents = keys.Count == 0
            ? new Dictionary<object, object>()
            : await EntityOperations.For(typeof(TParent)).LoadByKeysUntyped(keys, ct).ConfigureAwait(false);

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

        var parentDescriptor = EntityDescriptor.For<TEntity>();
        var childDescriptor = EntityDescriptor.For<TChild>();

        var edges = new List<EntityMember>();
        if (!string.IsNullOrWhiteSpace(referenceProperty))
        {
            edges.Add(childDescriptor.RequireMember(referenceProperty));
        }
        else
        {
            foreach (var edge in childDescriptor.Parents)
            {
                if (edge.Parent == typeof(TEntity))
                    edges.Add(edge);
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
            var id = parentDescriptor.GetId(parent);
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

        foreach (var edge in edges)
        {
            var query = QueryDefinition.All.Where(
                Koan.Data.Abstractions.Filtering.Filter.In(edge.Name, parentIds));
            var children = await EntityOperations<TChild>.Current.All(query, ct).ConfigureAwait(false);
            foreach (var child in children)
            {
                var fk = edge.Get(child);
                if (fk is null) continue;
                var coerced = parentDescriptor.CoerceKey(fk);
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
            => EntityOperations<TEntity>.Current.Upsert(entity, ct);

        public Task<TEntity> Upsert(string partition, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Upsert(entity, partition, ct);

        public Task<MutationResult<TEntity>> Insert(string? partition = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.Insert(entity, partition, ct);

        public Task<bool> ReplaceIf(Expression<Func<TEntity, bool>> guard, string? partition = null, CancellationToken ct = default)
            => EntityOperations<TEntity>.Current.ReplaceIf(entity, guard, partition, ct);
    }
}

internal static class EntityStateTransitionExecutor
{
    private const int MaxCasAttempts = 16;

    public static async Task<TEntity> TransitionInstance<TEntity>(
        TEntity entity,
        string verb,
        string? partition,
        ClaimsPrincipal? user,
        Action<TEntity>? mutate,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        using var partitionScope = partition is null ? null : EntityContext.Partition(partition);
        var (catalog, host) = EntityStateMachineLookup.RequireCatalog<TEntity>();
        var shape = EntityOperations<TEntity>.Current;
        var id = EntityDescriptor.For<TEntity>().GetId(entity)
            ?? throw new InvalidOperationException($"Entity '{typeof(TEntity).Name}' must have an identity before transitioning.");

        // DATA-0184 (dogfood #5): the transition prepares, guards and persists a detached working copy. The caller's
        // instance changes only after the store commits, so a guard refusal, a validation failure or a lost CAS leaves
        // it exactly as it was: no mutate, stamp or state residue.
        if (!EntityContext.InTransaction
            && EntityContext.UncommittedScope is null
            && !DataOperationHorizon.IsInMutationHorizon
            && shape is IEntityTransitionOps<TEntity> tOps
            && tOps.Hold("entity-transition", ct) is { } hold)
        {
            using (await hold)
            {
                var stored = await shape.GetBoxed(id, ct).ConfigureAwait(false)
                    ?? throw new Refusal(Reason.Absent($"{typeof(TEntity).Name} '{id}' was not found."));

                if (EntityDescriptor.For<TEntity>().Version is { } vtHold)
                {
                    var callerVersion = vtHold.Get(entity);
                    var storedVersion = vtHold.Get(stored);
                    if (!IsInitialVersion(vtHold, callerVersion) && !Equals(storedVersion, callerVersion))
                    {
                        throw new Refusal(Reason.Conflict(
                            "concurrency",
                            $"Transition '{verb}' on {typeof(TEntity).Name} '{id}' conflicted with a concurrent update (expected version '{callerVersion}', actual '{storedVersion}')."));
                    }
                }

                var (expectedSm, expectedInfo, expectedFromState) = EntityStateMachineLookup.ResolveTransition(catalog, verb, entity);
                if (!Equals(expectedSm.ReadStateBoxed(stored), expectedFromState))
                {
                    throw new Refusal(Reason.Conflict(
                        Constants.Lifecycle.Transition,
                        $"Transition '{expectedInfo.Verb}' on {typeof(TEntity).Name} '{id}' conflicted with the stored state."));
                }

                var heldWorking = CloneForTransition(entity);
                var (heldSm, heldInfo, _) = await PrepareTransition(catalog, host, heldWorking, verb, user, mutate, ct).ConfigureAwait(false);
                using (heldSm.EnterTransitionDispatch(heldInfo.Verb))
                {
                    var saved = await shape.Upsert(heldWorking, ct).ConfigureAwait(false);
                    await EntityContext.Commit(CancellationToken.None).ConfigureAwait(false);
                    return AdoptCommitted(saved, entity);
                }
            }
        }

        var versionToken = EntityDescriptor.For<TEntity>().Version;
        var observedVersion = versionToken?.Get(entity);
        var working = CloneForTransition(entity);
        var (sm, info, fromState) = await PrepareTransition(catalog, host, working, verb, user, mutate, ct).ConfigureAwait(false);

        if (EntityContext.Current?.Deferring is null
            && shape is IEntityTransitionOps<TEntity> { SupportsConditionalReplace: true })
        {
            var guardExpr = BuildCasGuard<TEntity>(EntityDescriptor.For<TEntity>(), id, sm.StatePropertyName, fromState, versionToken, observedVersion);
            if (versionToken is not null)
                versionToken.Set(working, NextVersion(versionToken, observedVersion));

            try
            {
                bool replaced;
                using (sm.EnterTransitionDispatch(info.Verb))
                {
                    replaced = await shape.ReplaceIf(working, guardExpr, partition: null, ct).ConfigureAwait(false);
                }

                if (replaced)
                    return AdoptCommitted(working, entity);

                await ThrowCasConflict(shape, id, info.Verb, sm, fromState, versionToken, observedVersion, ct).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
                // Scoped reads or adapter constraints fall back to Upsert below; restore observed version so Upsert advances once.
                versionToken?.Set(working, observedVersion);
            }
        }

        using (sm.EnterTransitionDispatch(info.Verb))
        {
            if (EntityContext.UncommittedScope is not null)
            {
                // An uncommitted scope (a deferring transaction, an open hold, or an atomic commit dispatching what it
                // tracked) records this write by reference and makes it durable only at Commit. The guard already passed
                // on the working copy and a deferred write has no CAS to lose, so the caller's instance takes the prepared
                // values and is itself what the scope records: an edit the caller makes before Commit still persists.
                // A Rollback leaves the store untouched; the caller's instance keeps the prepared values (DATA-0184).
                CopyPersistedMembers(working, entity, entity.GetType());
                var recorded = await shape.Upsert(entity, ct).ConfigureAwait(false);
                return AdoptCommitted(recorded, entity);
            }

            var saved = await shape.Upsert(working, ct).ConfigureAwait(false);
            return AdoptCommitted(saved, entity);
        }
    }

    public static async Task<TEntity> TransitionById<TEntity>(
        object id,
        string verb,
        string? partition,
        ClaimsPrincipal? user,
        Action<TEntity>? mutate,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(verb);

        using var partitionScope = partition is null ? null : EntityContext.Partition(partition);
        var (catalog, host) = EntityStateMachineLookup.RequireCatalog<TEntity>();
        var shape = EntityOperations<TEntity>.Current;

        if (!EntityContext.InTransaction
            && EntityContext.UncommittedScope is null
            && !DataOperationHorizon.IsInMutationHorizon
            && shape is IEntityTransitionOps<TEntity> tOps
            && tOps.Hold("entity-transition", ct) is { } hold)
        {
            using (await hold)
            {
                var current = await shape.GetBoxed(id, ct).ConfigureAwait(false)
                    ?? throw new Refusal(Reason.Absent($"{typeof(TEntity).Name} '{id}' was not found."));
                var (sm, info, _) = await PrepareTransition(catalog, host, current, verb, user, mutate, ct).ConfigureAwait(false);
                using (sm.EnterTransitionDispatch(info.Verb))
                {
                    var saved = await shape.Upsert(current, ct).ConfigureAwait(false);
                    await EntityContext.Commit(CancellationToken.None).ConfigureAwait(false);
                    return saved;
                }
            }
        }

        if (EntityContext.Current?.Deferring is null
            && shape is IEntityTransitionOps<TEntity> { SupportsConditionalReplace: true })
        {
            var casSupported = true;
            var versionToken = EntityDescriptor.For<TEntity>().Version;
            IEntityStateMachineMetadata? lastMachine = null;
            object? lastFromState = null;
            object? lastObservedVersion = null;
            var lastVerb = verb;

            for (var attempt = 0; attempt < MaxCasAttempts; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                var current = await shape.GetBoxed(id, ct).ConfigureAwait(false)
                    ?? throw new Refusal(Reason.Absent($"{typeof(TEntity).Name} '{id}' was not found."));
                var observedVersion = versionToken?.Get(current);
                var (sm, info, fromState) = await PrepareTransition(catalog, host, current, verb, user, mutate, ct).ConfigureAwait(false);
                var guardExpr = BuildCasGuard<TEntity>(EntityDescriptor.For<TEntity>(), id, sm.StatePropertyName, fromState, versionToken, observedVersion);
                if (versionToken is not null)
                    versionToken.Set(current, NextVersion(versionToken, observedVersion));

                lastMachine = sm;
                lastFromState = fromState;
                lastObservedVersion = observedVersion;
                lastVerb = info.Verb;

                try
                {
                    bool replaced;
                    using (sm.EnterTransitionDispatch(info.Verb))
                    {
                        replaced = await shape.ReplaceIf(current, guardExpr, partition: null, ct).ConfigureAwait(false);
                    }

                    if (replaced)
                        return current;
                }
                catch (NotSupportedException)
                {
                    casSupported = false;
                    break;
                }
            }

            if (casSupported)
            {
                await ThrowCasConflict(shape, id, lastVerb, lastMachine!, lastFromState, versionToken, lastObservedVersion, ct).ConfigureAwait(false);
            }
        }

        {
            var current = await shape.GetBoxed(id, ct).ConfigureAwait(false)
                ?? throw new Refusal(Reason.Absent($"{typeof(TEntity).Name} '{id}' was not found."));
            var (sm, info, _) = await PrepareTransition(catalog, host, current, verb, user, mutate, ct).ConfigureAwait(false);
            using (sm.EnterTransitionDispatch(info.Verb))
            {
                return await shape.Upsert(current, ct).ConfigureAwait(false);
            }
        }
    }

    private static async Task<(IEntityStateMachineMetadata Machine, EntityTransitionInfo Info, object? FromState)> PrepareTransition<TEntity>(
        IEntityStateMachineCatalog catalog,
        IServiceProvider host,
        TEntity entity,
        string verb,
        ClaimsPrincipal? user,
        Action<TEntity>? mutate,
        CancellationToken ct)
        where TEntity : class
    {
        var (sm, info, fromState) = EntityStateMachineLookup.ResolveTransition(catalog, verb, entity);
        // The row the transition reads, before the mutate touches it, is the row its access decides on (O17).
        await EntityStateMachineLookup.CheckAccess(host, entity, info, user, ct).ConfigureAwait(false);

        mutate?.Invoke(entity);
        sm.ApplyStampBoxed(info.Verb, fromState, entity);
        sm.WriteStateBoxed(entity, info.ToState);

        // The guard evaluates the would-be entity. Callers always prepare a working copy (a detached clone of the
        // caller's instance, or a freshly loaded row), so a refusal discards the mutate, stamp and state with it.
        if (!sm.EvaluateGuardBoxed(info.Verb, fromState, entity, out var guardMessage))
        {
            throw new Refusal(Reason.Conflict(
                Constants.Lifecycle.Transition,
                guardMessage ?? $"Transition '{info.Verb}' on {typeof(TEntity).Name} was refused by its guard."));
        }

        return (sm, info, fromState);
    }

    /// <summary>
    /// A detached working copy of the caller's instance: every persisted member is deep-copied through the Entity
    /// document round-trip (<see cref="Polymorphism.EntityJsonSerialization"/>), so a mutate that edits a nested
    /// collection or object cannot reach the caller's graph; members the document does not carry keep the caller's
    /// values (shallow) so a guard still sees them.
    /// </summary>
    private static TEntity CloneForTransition<TEntity>(TEntity entity)
        where TEntity : class
    {
        var runtimeType = entity.GetType();
        var detached = Polymorphism.EntityJsonSerialization.MaterializeDocument(
            Polymorphism.EntityJsonSerialization.SerializeDocumentObject(entity),
            runtimeType);
        if (detached.GetType() != runtimeType)
        {
            throw new InvalidOperationException(
                $"Transition isolation could not detach '{runtimeType.FullName}': its document materialized as " +
                $"'{detached.GetType().FullName}'. Register the type in its Entity family so it round-trips exactly.");
        }

        var working = (TEntity)Pipeline.EntityCloner.ShallowClone(entity);
        CopyPersistedMembers(detached, working, runtimeType);
        return working;
    }

    /// <summary>
    /// Adopts the committed values onto the caller's instance once the store accepted the write, preserving
    /// <c>await entity.Transition(...); entity.State</c>, and returns the caller's instance.
    /// </summary>
    private static TEntity AdoptCommitted<TEntity>(TEntity committed, TEntity caller)
        where TEntity : class
    {
        if (ReferenceEquals(committed, caller)) return caller;
        var runtimeType = caller.GetType();
        if (!runtimeType.IsInstanceOfType(committed)) return committed;
        CopyPersistedMembers(committed, caller, runtimeType);
        return caller;
    }

    /// <summary>Copies every member the Entity document reads and writes, through the document contract's own
    /// accessors (no per-call reflection), from <paramref name="source"/> onto <paramref name="target"/>.</summary>
    private static void CopyPersistedMembers(object source, object target, Type runtimeType)
    {
        var options = Polymorphism.EntityJsonSerialization.GetBypassOptions(
            Polymorphism.EntityJsonSerialization.DocumentOptions,
            runtimeType);
        var typeInfo = options.GetTypeInfo(runtimeType);
        if (typeInfo.Kind != System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Object)
        {
            throw new NotSupportedException(
                $"State transitions on '{runtimeType.FullName}' need an object document contract to isolate the " +
                "caller's instance; a type-level JSON converter replaces it. Remove the converter from the Entity type.");
        }

        foreach (var property in typeInfo.Properties)
        {
            if (property.Get is not { } get || property.Set is not { } set) continue;
            set(target, get(source));
        }
    }

    private static async Task ThrowCasConflict<TEntity>(
        IEntityOperations<TEntity> shape,
        object id,
        string verb,
        IEntityStateMachineMetadata machine,
        object? fromState,
        EntityMember? versionToken,
        object? observedVersion,
        CancellationToken ct)
        where TEntity : class, IEntity
    {
        if (versionToken is not null && !IsInitialVersion(versionToken, observedVersion))
        {
            var stored = await shape.GetBoxed(id, ct).ConfigureAwait(false);
            if (stored is not null
                && Equals(machine.ReadStateBoxed(stored), fromState)
                && !Equals(versionToken.Get(stored), observedVersion))
            {
                throw new Refusal(Reason.Conflict(
                    "concurrency",
                    $"Transition '{verb}' on {typeof(TEntity).Name} '{id}' conflicted with a concurrent update (expected version '{observedVersion}', actual '{versionToken.Get(stored)}')."));
            }
        }

        throw new Refusal(Reason.Conflict(
            Constants.Lifecycle.Transition,
            $"Transition '{verb}' on {typeof(TEntity).Name} '{id}' conflicted with the stored state."));
    }

    private static Expression<Func<TEntity, bool>> BuildCasGuard<TEntity>(
        EntityDescriptor descriptor,
        object id,
        string statePropertyName,
        object? fromState,
        EntityMember? versionToken,
        object? observedVersion)
    {
        var param = Expression.Parameter(typeof(TEntity), "e");
        var idProp = Expression.Property(param, descriptor.Identity.Property);
        var coercedId = descriptor.CoerceKey(id);
        var idEq = EntityPredicate.Equal(idProp, Expression.Constant(coercedId, descriptor.KeyType));

        Expression guard = Expression.AndAlso(idEq, PropertyEquals(param, descriptor.RequireMember(statePropertyName), fromState));
        if (versionToken is not null && !IsInitialVersion(versionToken, observedVersion))
            guard = Expression.AndAlso(guard, PropertyEquals(param, versionToken, observedVersion));

        return Expression.Lambda<Func<TEntity, bool>>(guard, param);
    }

    private static BinaryExpression PropertyEquals(ParameterExpression param, EntityMember member, object? value)
    {
        var property = member.Property;

        Expression constant = value is null
            ? Expression.Constant(null, property.PropertyType)
            : Nullable.GetUnderlyingType(property.PropertyType) is { } underlying
                ? Expression.Convert(Expression.Constant(value, underlying), property.PropertyType)
                : Expression.Constant(value, property.PropertyType);

        return EntityPredicate.Equal(Expression.Property(param, property), constant);
    }

    private static bool IsInitialVersion(EntityMember token, object? value)
    {
        if (token.ClrType == typeof(long)) return value is not long l || l <= 0;
        if (token.ClrType == typeof(int)) return value is not int i || i <= 0;
        return value is not string s || string.IsNullOrEmpty(s);
    }

    // Mirrors PersistPreparedUpsert / EntityEndpointService: integral tokens count from 1, string tokens take a fresh UUIDv7.
    private static object NextVersion(EntityMember token, object? current)
    {
        if (token.ClrType == typeof(long))
            return current is long l && l > 0 ? checked(l + 1L) : 1L;
        if (token.ClrType == typeof(int))
            return current is int i && i > 0 ? checked(i + 1) : 1;
        return Guid.CreateVersion7().ToString("N");
    }
}
