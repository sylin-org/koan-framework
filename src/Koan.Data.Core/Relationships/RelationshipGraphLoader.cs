using System.Reflection;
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
    private static readonly MethodInfo LoadChildEdgeMethod = GetGenericMethod(nameof(LoadChildEdge));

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
        var shape = EntityShape<TEntity>.Current;
        foreach (var edge in shape.ParentEdges)
        {
            if (filterEdges &&
                !includedEdges!.Contains(edge.PropertyName) &&
                !includedEdges.Contains(edge.ParentType.Name))
            {
                continue;
            }

            var parentShape = EntityShape.For(edge.ParentType);
            var keys = new List<object>(entities.Count);
            var rowKeys = new object?[entities.Count];
            for (var index = 0; index < entities.Count; index++)
            {
                var value = edge.GetKeyBoxed(entities[index]);
                if (value is null) continue;
                var coerced = parentShape.CoerceKeyObject(value);
                rowKeys[index] = coerced;
                keys.Add(coerced);
            }

            var parents = keys.Count == 0
                ? new Dictionary<object, object>()
                : await edge.LoadByKeysAsync(keys, ct).ConfigureAwait(false);

            for (var index = 0; index < entities.Count; index++)
            {
                var key = rowKeys[index];
                graphs[index].Parents[edge.PropertyName] = key is not null && parents.TryGetValue(key, out var parent)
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
        var childKeyType = EntityShape.For(childType).KeyType;
        var task = (Task<IReadOnlyDictionary<TKey, IReadOnlyList<object>>>)LoadChildEdgeMethod
            .MakeGenericMethod(typeof(TEntity), typeof(TKey), childType, childKeyType)
            .Invoke(this, [parentIds, referenceProperty, policy, ct])!;
        return await task.ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<TParentKey, IReadOnlyList<object>>> LoadChildEdge<TParent, TParentKey, TChild, TChildKey>(
        IReadOnlyCollection<TParentKey> parentIds,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
        where TChild : class, IEntity<TChildKey>
        where TChildKey : notnull
    {
        var result = await executor.LoadChildren<TParent, TParentKey, TChild, TChildKey>(
            parentIds,
            referenceProperty,
            policy: policy,
            ct: ct).ConfigureAwait(false);
        return result.ByParent.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<object>)pair.Value.Cast<object>().ToArray());
    }

    private static MethodInfo GetGenericMethod(string name)
        => typeof(RelationshipGraphLoader).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
           ?? throw new MissingMethodException(typeof(RelationshipGraphLoader).FullName, name);
}
