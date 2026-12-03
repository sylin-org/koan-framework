using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Relationships;

/// <summary>
/// Loads direct relationship graphs for a lazy Entity source while preserving source order and
/// delegating every child edge to the bounded relationship executor.
/// </summary>
internal sealed class RelationshipGraphLoader(
    IRelationshipMetadata metadata,
    IRelationshipQueryExecutor executor)
{
    public IAsyncEnumerable<RelationshipGraph<TEntity>> Load<TEntity, TKey>(
        IAsyncEnumerable<TEntity> entities,
        RelationshipQueryPolicy? policy = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => Load<TEntity, TKey>(entities, policy, includedEdges: null, ct);

    public async IAsyncEnumerable<RelationshipGraph<TEntity>> Load<TEntity, TKey>(
        IAsyncEnumerable<TEntity> entities,
        RelationshipQueryPolicy? policy,
        IReadOnlySet<string>? includedEdges,
        [EnumeratorCancellation] CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(entities);
        policy ??= RelationshipQueryPolicy.Strict;
        policy.Validate();

        var batch = new List<TEntity>(Infrastructure.Constants.Defaults.RelationshipBatchSize);
        await foreach (var entity in entities.WithCancellation(ct).ConfigureAwait(false))
        {
            batch.Add(entity);
            if (batch.Count < Infrastructure.Constants.Defaults.RelationshipBatchSize)
            {
                continue;
            }

            foreach (var graph in await LoadBatch<TEntity, TKey>(batch, policy, includedEdges, ct).ConfigureAwait(false))
            {
                yield return graph;
            }

            batch.Clear();
        }

        if (batch.Count == 0)
        {
            yield break;
        }

        foreach (var graph in await LoadBatch<TEntity, TKey>(batch, policy, includedEdges, ct).ConfigureAwait(false))
        {
            yield return graph;
        }
    }

    private async Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadBatch<TEntity, TKey>(
        IReadOnlyList<TEntity> entities,
        RelationshipQueryPolicy policy,
        IReadOnlySet<string>? includedEdges,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var graphs = entities.Select(static entity => new RelationshipGraph<TEntity>
        {
            Entity = entity,
            Parents = new Dictionary<string, object?>(),
            Children = new Dictionary<string, Dictionary<string, IReadOnlyList<object>>>()
        }).ToArray();

        var filterEdges = includedEdges is { Count: > 0 };
        foreach (var edge in EntityDescriptor.For<TEntity>().Parents)
        {
            var parentType = edge.Parent!;
            if (filterEdges &&
                !includedEdges!.Contains(edge.Name) &&
                !includedEdges.Contains(parentType.Name))
            {
                continue;
            }

            var parentDescriptor = EntityDescriptor.For(parentType);
            var keys = new List<object>(entities.Count);
            var rowKeys = new object?[entities.Count];
            for (var index = 0; index < entities.Count; index++)
            {
                var value = edge.Get(entities[index]);
                if (value is null) continue;
                var coerced = parentDescriptor.CoerceKey(value);
                rowKeys[index] = coerced;
                keys.Add(coerced);
            }

            var parents = keys.Count == 0
                ? new Dictionary<object, object>()
                : await EntityOperations.For(parentType).LoadByKeysUntyped(keys, ct).ConfigureAwait(false);

            for (var index = 0; index < entities.Count; index++)
            {
                var key = rowKeys[index];
                graphs[index].Parents[edge.Name] = key is not null && parents.TryGetValue(key, out var parent)
                    ? parent
                    : null;
            }
        }

        var entityIds = entities.Select(static entity => entity.Id).Distinct().ToArray();
        foreach (var (referenceProperty, childType) in metadata.GetChildRelationships(typeof(TEntity)))
        {
            var childTypeName = childType.Name;
            if (filterEdges &&
                !includedEdges!.Contains(childTypeName) &&
                !includedEdges.Contains(referenceProperty) &&
                !includedEdges.Contains($"{childTypeName}.{referenceProperty}"))
            {
                continue;
            }

            var children = await InvokeChildEdge<TEntity, TKey>(
                childType,
                entityIds,
                referenceProperty,
                policy,
                ct).ConfigureAwait(false);

            for (var index = 0; index < entities.Count; index++)
            {
                var graph = graphs[index];
                if (!graph.Children.TryGetValue(childTypeName, out var edges))
                {
                    edges = new Dictionary<string, IReadOnlyList<object>>();
                    graph.Children[childTypeName] = edges;
                }

                edges[referenceProperty] = children.TryGetValue(entities[index].Id, out var rows)
                    ? rows
                    : Array.Empty<object>();
            }
        }

        return graphs;
    }

    private async Task<IReadOnlyDictionary<TKey, IReadOnlyList<object>>> InvokeChildEdge<TEntity, TKey>(
        Type childType,
        IReadOnlyCollection<TKey> parentIds,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        // The child's generated operations close the edge: this parent's (TEntity, TKey) are static type arguments here
        // and the child's own come from its operations, so no generic method is built at run time (ARCH-0150).
        return await EntityOperations.For(childType).KeyErased.LoadByParentIds<TEntity, TKey>(
            executor,
            parentIds,
            referenceProperty,
            policy,
            ct).ConfigureAwait(false);
    }
}
