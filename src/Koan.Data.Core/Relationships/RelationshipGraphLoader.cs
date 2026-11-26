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

    public async IAsyncEnumerable<RelationshipGraph<TEntity>> Load<TEntity, TKey>(
        IAsyncEnumerable<TEntity> entities,
        RelationshipQueryPolicy? policy = null,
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

            foreach (var graph in await LoadBatch<TEntity, TKey>(batch, policy, ct).ConfigureAwait(false))
            {
                yield return graph;
            }

            batch.Clear();
        }

        if (batch.Count == 0)
        {
            yield break;
        }

        foreach (var graph in await LoadBatch<TEntity, TKey>(batch, policy, ct).ConfigureAwait(false))
        {
            yield return graph;
        }
    }

    private async Task<IReadOnlyList<RelationshipGraph<TEntity>>> LoadBatch<TEntity, TKey>(
        IReadOnlyList<TEntity> entities,
        RelationshipQueryPolicy policy,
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

        var shape = EntityShape<TEntity>.Current;
        foreach (var edge in shape.ParentEdges)
        {
            EnsureKeyType(edge.ParentType, typeof(TKey));
            var keys = new List<object>(entities.Count);
            var rowKeys = new object?[entities.Count];
            for (var index = 0; index < entities.Count; index++)
            {
                var value = edge.GetKeyBoxed(entities[index]);
                if (value is null) continue;
                if (value is not TKey typedKey)
                {
                    throw new InvalidOperationException(
                        $"Relationship property '{typeof(TEntity).Name}.{edge.PropertyName}' has key type " +
                        $"'{value.GetType().Name}', but {typeof(TEntity).Name} uses '{typeof(TKey).Name}'. " +
                        "Use the same key type for both sides of a Koan relationship.");
                }
                rowKeys[index] = typedKey;
                keys.Add(typedKey);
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
            var children = await InvokeChildEdge<TEntity, TKey>(
                childType,
                entityIds,
                referenceProperty,
                policy,
                ct).ConfigureAwait(false);
            var childTypeName = childType.Name;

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
        EnsureKeyType(childType, typeof(TKey));
        var task = (Task<IReadOnlyDictionary<TKey, IReadOnlyList<object>>>)LoadChildEdgeMethod
            .MakeGenericMethod(typeof(TEntity), childType, typeof(TKey))
            .Invoke(this, [parentIds, referenceProperty, policy, ct])!;
        return await task.ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<TKey, IReadOnlyList<object>>> LoadChildEdge<TParent, TChild, TKey>(
        IReadOnlyCollection<TKey> parentIds,
        string referenceProperty,
        RelationshipQueryPolicy policy,
        CancellationToken ct)
        where TParent : class, IEntity<TKey>
        where TChild : class, IEntity<TKey>
        where TKey : notnull
    {
        var result = await executor.LoadChildren<TParent, TChild, TKey>(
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

    private static void EnsureKeyType(Type relatedType, Type keyType)
    {
        var matches = relatedType.GetInterfaces().Any(contract =>
            contract.IsGenericType
            && contract.GetGenericTypeDefinition() == typeof(IEntity<>)
            && contract.GetGenericArguments()[0] == keyType);
        if (!matches)
        {
            throw new InvalidOperationException(
                $"Relationship entity '{relatedType.Name}' does not use the source key type '{keyType.Name}'. " +
                "Koan direct relationships currently require the same key type on both sides.");
        }
    }
}
