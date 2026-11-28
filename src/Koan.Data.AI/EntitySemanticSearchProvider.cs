using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI.Attributes;
using Koan.Data.Core.Model;

namespace Koan.Data.AI;

internal sealed class EntitySemanticSearchProvider : IEntitySemanticSearchProvider
{
    private static readonly ConcurrentDictionary<Type, Func<string, int, double?, Filter?, CancellationToken, Task<IReadOnlyList<EntitySemanticHit>>>> Searchers = new();
    private static readonly MethodInfo SearchCoreMethod = typeof(EntitySemanticSearchProvider)
        .GetMethod(nameof(SearchCore), BindingFlags.Static | BindingFlags.NonPublic)!;

    public bool CanSearch(Type entityType)
    {
        if (entityType is null || !entityType.IsClass || entityType.IsAbstract) return false;
        if (!typeof(IEntity<string>).IsAssignableFrom(entityType)) return false;
        if (entityType.GetConstructor(Type.EmptyTypes) is null) return false;
        return entityType.IsDefined(typeof(EmbeddingAttribute), inherit: true);
    }

    public Task<IReadOnlyList<EntitySemanticHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore,
        CancellationToken ct = default)
        => Search(entityType, query, topK, minScore, filter: null, ct);

    public Task<IReadOnlyList<EntitySemanticHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore,
        Filter? filter,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        if (!CanSearch(entityType))
            throw new NotSupportedException($"Entity '{entityType.Name}' does not support semantic search.");

        var searcher = Searchers.GetOrAdd(entityType, static type =>
        {
            var closed = SearchCoreMethod.MakeGenericMethod(type);
            return closed.CreateDelegate<Func<string, int, double?, Filter?, CancellationToken, Task<IReadOnlyList<EntitySemanticHit>>>>();
        });

        return searcher(query, topK, minScore, filter, ct);
    }

    private static async Task<IReadOnlyList<EntitySemanticHit>> SearchCore<TEntity>(
        string query,
        int topK,
        double? minScore,
        Filter? filter,
        CancellationToken ct)
        where TEntity : class, IEntity<string>, new()
    {
        var threshold = minScore ?? 0.0;
        var matches = await EntityEmbeddingExtensions.SemanticSearchScored<TEntity>(
            query,
            limit: topK,
            threshold: threshold,
            filter: filter,
            partition: null,
            ct: ct).ConfigureAwait(false);

        if (matches.Count == 0) return [];

        var hits = new EntitySemanticHit[matches.Count];
        for (var i = 0; i < matches.Count; i++)
        {
            hits[i] = new EntitySemanticHit(matches[i].Entity, matches[i].Similarity);
        }
        return hits;
    }
}
