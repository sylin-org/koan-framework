using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Web.Hooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Web.Endpoints;

/// <summary>
/// AN-leak (docs/assessment/09 §10) — governed relationship expansion for the agent/HTTP read path.
///
/// Domain <c>Entity&lt;T,K&gt;.Relatives()</c> traversal is app-authority: it deliberately has no HTTP
/// request predicates. Reusing it on the agent/HTTP path would let a caller read a visible parent and
/// receive related rows a direct query of that type would hide (WEB-0068).
///
/// This expander resolves each edge as a <em>governed</em> query through the related type's own
/// visibility pipeline: it runs the related type's <see cref="IRequestOptionsHook{TEntity}"/>s for the
/// same request (principal + headers), AND-composes the contributed predicates with the foreign-key
/// filter, and hands the normalized query to the shared capability-aware executor. An edge inherits its resolved query's
/// projection (DECIDED #1); a related row hidden by predicate produces no count, no field name, no
/// existence signal (walled-means-silent, §9.4). The domain API remains app-authority while both paths
/// share Data.Core's bounded backend negotiation.
///
/// MCP rides the same <see cref="IEntityEndpointService{TEntity}"/>, so fixing the endpoint fixes
/// every transport — the governance is not duplicated per transport (the AN3 lesson).
/// </summary>
internal static class GovernedRelationshipExpander
{
    public static async Task<RelationshipGraph<TEntity>> ExpandAsync<TEntity, TKey>(
        TEntity entity,
        TKey entityId,
        EntityRequestContext context,
        ICollection<Func<bool>>? retainedEvidence = null,
        IReadOnlySet<string>? targets = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var graphs = await ExpandManyAsync<TEntity, TKey>([(entity, entityId)], context, retainedEvidence, targets);
        return graphs[0];
    }

    public static async Task<IReadOnlyList<RelationshipGraph<TEntity>>> ExpandManyAsync<TEntity, TKey>(
        IReadOnlyList<(TEntity Entity, TKey Id)> roots,
        EntityRequestContext context,
        ICollection<Func<bool>>? retainedEvidence = null,
        IReadOnlySet<string>? targets = null)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (roots.Count == 0) return Array.Empty<RelationshipGraph<TEntity>>();

        targets ??= context.Options.IncludeRelationships ? null : context.Options.RelationshipTargets;

        var services = context.Services;
        var metadata = services.GetRequiredService<IRelationshipMetadata>();
        var ct = context.CancellationToken;
        var graphs = roots.Select(root => new RelationshipGraph<TEntity> { Entity = root.Entity }).ToArray();
        var evidence = new List<Func<bool>>();

        // Parents: a relationship foreign key on the root resolves to the parent type, gated by the
        // parent type's own visibility predicates. A null FK keeps the existing present-with-null shape
        // (the relationship simply isn't set); a walled or missing parent is omitted — the FK scalar
        // already lives on the root row, so omission discloses nothing new (T-parent, walled-means-silent).
        foreach (var (propertyName, parentType) in metadata.GetParentRelationships(typeof(TEntity)))
        {
            if (!MatchesParentTarget(targets, propertyName, parentType))
                continue;

            var parentShape = EntityShape.For(parentType);
            var foreignKeys = roots.Select(root => ReadForeignKey(root.Entity, propertyName)).ToArray();
            var coercedKeys = new object?[foreignKeys.Length];
            var ids = new List<object>(foreignKeys.Length);
            var seen = new HashSet<object>();
            for (var index = 0; index < foreignKeys.Length; index++)
            {
                var rawKey = foreignKeys[index];
                if (rawKey is null) continue;
                var coerced = parentShape.CoerceKeyObject(rawKey);
                coercedKeys[index] = coerced;
                if (seen.Add(coerced)) ids.Add(coerced);
            }

            // ARCH-0150: the parent's (TParent, TParentKey) arrive as static type arguments from its generated operations.
            var parents = await parentShape.Accept(new ParentResolver(services, context, ids, evidence, ct));
            for (var index = 0; index < roots.Count; index++)
            {
                var coercedKey = coercedKeys[index];
                if (coercedKey is null)
                {
                    graphs[index].Parents[propertyName] = null;
                    continue;
                }
                if (parents.TryGetValue(coercedKey, out var parent))
                    graphs[index].Parents[propertyName] = parent;
            }
        }

        // Children: each (referenceProperty, childType) edge resolves to a governed query of the child
        // type filtered by FK in the root-id set, AND-composed with the child's visibility predicates and
        // negotiated once per edge for the whole root batch. An edge that resolves to zero
        // visible rows is omitted entirely — no empty-but-present edge that would leak the relationship.
        foreach (var (referenceProperty, childType) in metadata.GetChildRelationships(typeof(TEntity)))
        {
            if (!MatchesChildTarget(targets, referenceProperty, childType))
                continue;

            var childShape = EntityShape.For(childType);
            // ARCH-0150: the child's (TChild, TChildKey) arrive as static type arguments from its generated operations.
            var rowsByParent = await childShape.Accept(new ChildResolver<TEntity, TKey>(
                services, context, referenceProperty, roots.Select(root => root.Id).ToArray(), evidence, ct));
            for (var index = 0; index < roots.Count; index++)
            {
                if (!rowsByParent.TryGetValue(roots[index].Id, out var rows) || rows.Count == 0)
                    continue;

                var graph = graphs[index];
                var childTypeName = childType.Name;
                if (!graph.Children.TryGetValue(childTypeName, out var byProperty))
                {
                    byProperty = new Dictionary<string, IReadOnlyList<object>>();
                    graph.Children[childTypeName] = byProperty;
                }

                byProperty[referenceProperty] = rows;
            }
        }

        if (evidence.Any(check => !check()))
            throw new NotSupportedException("Relationship query authorization evidence changed before graph projection.");
        if (retainedEvidence is not null)
            foreach (var check in evidence) retainedEvidence.Add(check);
        return graphs;
    }

    private static bool MatchesParentTarget(IReadOnlySet<string>? targets, string fkPropertyName, Type parentType)
    {
        if (targets is null || targets.Count == 0) return true;
        if (ContainsIgnoreCase(targets, fkPropertyName)) return true;
        if (ContainsIgnoreCase(targets, parentType.Name)) return true;

        if (fkPropertyName.EndsWith("Id", StringComparison.OrdinalIgnoreCase) && fkPropertyName.Length > 2)
        {
            if (ContainsIgnoreCase(targets, fkPropertyName[..^2])) return true;
        }
        else if (fkPropertyName.EndsWith("Key", StringComparison.OrdinalIgnoreCase) && fkPropertyName.Length > 3)
        {
            if (ContainsIgnoreCase(targets, fkPropertyName[..^3])) return true;
        }

        return false;
    }

    private static bool MatchesChildTarget(IReadOnlySet<string>? targets, string referenceProperty, Type childType)
    {
        if (targets is null || targets.Count == 0) return true;
        var name = childType.Name;
        if (ContainsIgnoreCase(targets, name)) return true;
        if (ContainsIgnoreCase(targets, name + "s")) return true;
        if (ContainsIgnoreCase(targets, name + "es")) return true;
        if (name.EndsWith("y", StringComparison.OrdinalIgnoreCase) && name.Length > 1
            && ContainsIgnoreCase(targets, name[..^1] + "ies"))
            return true;
        if (ContainsIgnoreCase(targets, $"{name}.{referenceProperty}")) return true;
        return false;
    }

    private static bool ContainsIgnoreCase(IReadOnlySet<string> targets, string candidate)
    {
        if (targets.Contains(candidate)) return true;
        foreach (var target in targets)
        {
            if (string.Equals(target, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static async Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> ResolveVisibleChildrenAsync<TParent, TParentKey, TChild, TChildKey>(
        IServiceProvider services,
        EntityRequestContext rootContext,
        string referenceProperty,
        IReadOnlyCollection<TParentKey> parentIds,
        ICollection<Func<bool>> retainedEvidence,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
        where TChild : class, IEntity<TChildKey>
        where TChildKey : notnull
    {
        var relatedContext = await ResolveVisibilityContext<TChild>(services, rootContext, ct);
        if (relatedContext is null)
        {
            // The child type's options pipeline short-circuited (denied) — the whole edge is walled.
            return new Dictionary<TParentKey, IReadOnlyList<object>>();
        }

        var fkProp = typeof(TChild).GetProperty(referenceProperty, BindingFlags.Public | BindingFlags.Instance)
            ?? throw new ArgumentException(
                $"Relationship reference property '{referenceProperty}' was not found on {typeof(TChild).FullName}.",
                nameof(referenceProperty));
        var fkUnderlyingType = Nullable.GetUnderlyingType(fkProp.PropertyType) ?? fkProp.PropertyType;

        var visibility = relatedContext.Options.Filter;
        var options = services.GetRequiredService<IOptions<EntityEndpointOptions>>().Value;
        var policy = new RelationshipQueryPolicy
        {
            MaxResults = options.RelationshipMaxResults,
            MaxFallbackCandidates = options.RelationshipFallbackMaxCandidates
        };

        if (typeof(TParentKey) == typeof(TChildKey) && fkUnderlyingType == typeof(TParentKey))
        {
            return await LoadSameKeyChildrenAsync<TParent, TParentKey, TChild, TChildKey>(
                services, rootContext, relatedContext, referenceProperty, parentIds, visibility, policy, retainedEvidence, ct);
        }

        var distinctParentIds = parentIds.Distinct().ToArray();
        if (distinctParentIds.Length == 0)
            return new Dictionary<TParentKey, IReadOnlyList<object>>();

        var fkValues = distinctParentIds
            .Select(id => CoerceForeignKeyValue(id, fkUnderlyingType))
            .ToArray();

        var fkFilter = fkValues.Length == 1
            ? Filter.Eq(referenceProperty, fkValues[0])
            : Filter.In(referenceProperty, fkValues);
        var combinedFilter = Filter.And(fkFilter, visibility);
        var query = QueryDefinition.All.Where(Filter.Snapshot(combinedFilter));
        var proof = EndpointReadProof<TChild, TChildKey>.Prepare(relatedContext, query);

        var result = await Data<TChild, TChildKey>.QueryWithoutCount(query, ct, policy.MaxResults);
        if (result.ExceededSafetyLimit)
        {
            throw new RelationshipQueryRejectedException(
                typeof(TParent).Name,
                typeof(TChild).Name,
                referenceProperty,
                "data",
                "result-limit",
                $"Narrow the relationship or raise its explicit result limit above {policy.MaxResults}.",
                policy.MaxResults);
        }

        if (proof is not null)
        {
            if (!proof.Bind(result.ReadEvidence, result.Items))
                throw new NotSupportedException("The child query authorization evidence changed before relationship projection.");
            retainedEvidence.Add(() => proof.IsValid(relatedContext, result.Items));
        }

        var parentShape = EntityShape<TParent>.Current;
        var buckets = distinctParentIds.ToDictionary(id => id, _ => new List<object>());
        foreach (var item in result.Items)
        {
            var rawFk = fkProp.GetValue(item);
            if (rawFk is null) continue;
            var coercedParentKey = (TParentKey)parentShape.CoerceKeyObject(rawFk);
            if (buckets.TryGetValue(coercedParentKey, out var bucket))
                bucket.Add(item);
        }

        return buckets.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<object>)pair.Value.ToArray());
    }

    // Parent and child share one key type here (the caller checked). The four-argument executor overload is what the
    // same-key overload delegates to, so the edge loads identically without closing a generic method at run time.
    private static async Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> LoadSameKeyChildrenAsync<TParent, TParentKey, TChild, TChildKey>(
        IServiceProvider services,
        EntityRequestContext rootContext,
        EntityRequestContext relatedContext,
        string referenceProperty,
        IReadOnlyCollection<TParentKey> parentIds,
        Filter? visibility,
        RelationshipQueryPolicy policy,
        ICollection<Func<bool>> retainedEvidence,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
        where TChild : class, IEntity<TChildKey>
        where TChildKey : notnull
    {
        var proof = EndpointReadProof<TChild, TChildKey>.Prepare(relatedContext,
            QueryDefinition.All.Where(Filter.And(Filter.In(referenceProperty, parentIds.Cast<object?>().ToArray()), visibility)));
        var executor = services.GetRequiredService<IRelationshipQueryExecutor>();
        var edge = await executor.LoadChildren<TParent, TParentKey, TChild, TChildKey>(
            parentIds,
            referenceProperty,
            visibility,
            policy,
            rootContext.HttpContext?.TraceIdentifier,
            ct);
        if (proof is not null)
        {
            var rows = edge.ByParent.Values.SelectMany(items => items).ToArray();
            if (!proof.Bind(edge.ReadEvidence, rows))
                throw new NotSupportedException("The child query authorization evidence changed before relationship projection.");
            retainedEvidence.Add(() => proof.IsValid(relatedContext, rows));
        }
        return edge.ByParent.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<object>)pair.Value.Cast<object>().ToArray());
    }

    private static object CoerceForeignKeyValue(object parentId, Type targetType)
    {
        if (targetType.IsInstanceOfType(parentId)) return parentId;
        if (targetType == typeof(string))
            return Convert.ToString(parentId, CultureInfo.InvariantCulture) ?? string.Empty;
        if (targetType == typeof(Guid))
        {
            return parentId is string s
                ? Guid.Parse(s)
                : new Guid(parentId.ToString()!);
        }

        var text = Convert.ToString(parentId, CultureInfo.InvariantCulture);
        if (text is not null)
        {
            var converter = TypeDescriptor.GetConverter(targetType);
            if (converter.CanConvertFrom(typeof(string)))
                return converter.ConvertFromInvariantString(text)!;
        }
        return Convert.ChangeType(parentId, targetType, CultureInfo.InvariantCulture);
    }

    private static async Task<IReadOnlyDictionary<object, object>> ResolveVisibleParentsAsync<TParent, TParentKey>(
        IServiceProvider services,
        EntityRequestContext rootContext,
        IReadOnlyCollection<object> rawParentIds,
        ICollection<Func<bool>> retainedEvidence,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
    {
        if (rawParentIds.Count == 0) return new Dictionary<object, object>();
        var relatedContext = await ResolveVisibilityContext<TParent>(services, rootContext, ct);
        if (relatedContext is null)
        {
            return new Dictionary<object, object>();
        }

        var parentShape = EntityShape<TParent>.Current;
        var parentIds = rawParentIds
            .Select(id => id is TParentKey typed ? typed : (TParentKey)parentShape.CoerceKeyObject(id))
            .Distinct()
            .ToArray();

        var filter = Filter.And(Filter.In(nameof(IEntity<TParentKey>.Id), parentIds.Cast<object?>().ToArray()),
            relatedContext.Options.Filter);
        var query = QueryDefinition.All.Where(Filter.Snapshot(filter)).WithPagination(1, parentIds.Length);
        var proof = EndpointReadProof<TParent, TParentKey>.Prepare(relatedContext, query);
        var repository = services.GetRequiredService<IDataService>().GetRepository<TParent, TParentKey>()
            as IQueryRepository<TParent, TParentKey>
            ?? throw new NotSupportedException("The selected connector does not support governed parent queries.");
        var result = await repository.Query(query.WithCountStrategy(null), ct);
        if (proof is not null && !proof.Bind(result.ReadEvidence, result.Items))
            throw new NotSupportedException("The parent query authorization evidence changed before relationship projection.");
        if (proof is not null) retainedEvidence.Add(() => proof.IsValid(relatedContext, result.Items));
        return result.Items.ToDictionary(parent => (object)parent.Id, parent => (object)parent);
    }

    /// <summary>
    /// Runs the related type's <see cref="IRequestOptionsHook{TEntity}"/>s for THIS request (same
    /// principal + headers) so its WEB-0068 visibility predicates are produced. Returns <c>null</c> when
    /// the options pipeline short-circuits (a denial) — the edge is then treated as fully walled.
    /// </summary>
    private static async Task<EntityRequestContext?> ResolveVisibilityContext<TRelated>(
        IServiceProvider services,
        EntityRequestContext rootContext,
        CancellationToken ct)
        where TRelated : class
    {
        var options = new QueryOptions();
        var relatedContext = new EntityRequestContext(
            services, options, ct, rootContext.HttpContext, rootContext.User);
        // WEB-0089: every hook of one request, a related type's among them, reads the operation the request runs.
        relatedContext.Operation = rootContext.Operation;

        var pipeline = services.GetRequiredService<IEntityHookPipeline<TRelated>>();
        var hookContext = pipeline.CreateContext(relatedContext);

        var allowed = await pipeline.BuildOptions(hookContext, options);
        options.Filter = Filter.Snapshot(options.Filter);
        return allowed ? relatedContext : null;
    }

    private static object? ReadForeignKey(object entity, string propertyName)
    {
        var property = entity.GetType().GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
        return property?.GetValue(entity);
    }

    /// <summary>Resolves the visible parents of one foreign-key edge with the parent's key type as a static type argument.</summary>
    private sealed class ParentResolver(
        IServiceProvider services,
        EntityRequestContext rootContext,
        IReadOnlyCollection<object> rawParentIds,
        ICollection<Func<bool>> retainedEvidence,
        CancellationToken ct) : IEntityKeyVisitor<Task<IReadOnlyDictionary<object, object>>>
    {
        public Task<IReadOnlyDictionary<object, object>> Visit<TParent, TParentKey>()
            where TParent : class, IEntity<TParentKey>
            where TParentKey : notnull
            => ResolveVisibleParentsAsync<TParent, TParentKey>(services, rootContext, rawParentIds, retainedEvidence, ct);
    }

    /// <summary>Resolves the visible children of one edge with the child's key type as a static type argument.</summary>
    private sealed class ChildResolver<TParent, TParentKey>(
        IServiceProvider services,
        EntityRequestContext rootContext,
        string referenceProperty,
        IReadOnlyCollection<TParentKey> parentIds,
        ICollection<Func<bool>> retainedEvidence,
        CancellationToken ct) : IEntityKeyVisitor<Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>>>
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
    {
        public Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> Visit<TChild, TChildKey>()
            where TChild : class, IEntity<TChildKey>
            where TChildKey : notnull
            => ResolveVisibleChildrenAsync<TParent, TParentKey, TChild, TChildKey>(
                services, rootContext, referenceProperty, parentIds, retainedEvidence, ct);
    }
}
