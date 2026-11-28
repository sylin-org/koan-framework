using Koan.AI;
using Koan.AI.Contracts.Options;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI;
using Koan.Data.Core;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions.Capabilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Model;

/// <summary>
/// Extension methods for semantic search on entities.
/// Convention-first: works without [Embedding] attribute for on-demand operations.
/// [Embedding] attribute gates auto-embed-on-save, not on-demand search.
/// </summary>
public static class EntityEmbeddingExtensions
{
    /// <summary>
    /// Performs semantic search across entities.
    /// Generates embedding for query text and finds most similar entities.
    /// Works by convention — no [Embedding] attribute required for on-demand use.
    /// </summary>
    public static Task<List<TEntity>> SemanticSearch<TEntity>(
        string query,
        int limit = 10,
        double threshold = 0.0,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
        => SemanticSearch<TEntity>(query, limit, threshold, filter: null, partition, ct);

    /// <summary>
    /// Performs semantic search across entities with an optional pre-topK row <paramref name="filter"/>.
    /// </summary>
    public static async Task<List<TEntity>> SemanticSearch<TEntity>(
        string query,
        int limit,
        double threshold,
        Filter? filter,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
    {
        var matches = await SemanticSearchScored<TEntity>(query, limit, threshold, filter, partition, ct).ConfigureAwait(false);
        var entities = new List<TEntity>(matches.Count);
        for (var i = 0; i < matches.Count; i++)
            entities.Add(matches[i].Entity);
        return entities;
    }

    /// <summary>
    /// Performs semantic search across entities and returns them with similarity scores attached —
    /// the dashboard-shaped variant of <see cref="SemanticSearch{TEntity}(string, int, double, string?, CancellationToken)"/>.
    /// </summary>
    public static Task<List<(TEntity Entity, double Similarity)>> SemanticSearchScored<TEntity>(
        string query,
        int limit = 10,
        double threshold = 0.0,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
        => SemanticSearchScored<TEntity>(query, limit, threshold, filter: null, partition, ct);

    /// <summary>
    /// Performs semantic search across entities with an optional pre-topK row <paramref name="filter"/> and
    /// returns matching entities with similarity scores attached.
    /// </summary>
    public static async Task<List<(TEntity Entity, double Similarity)>> SemanticSearchScored<TEntity>(
        string query,
        int limit,
        double threshold,
        Filter? filter,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
    {
        var metadata = EmbeddingMetadata.Resolve<TEntity>();
        var queryEmbedding = await EmbedQueryAsync(query, metadata, ct).ConfigureAwait(false);

        var snapshot = Filter.Snapshot(filter);
        FilterSplit split;
        int fetchLimit;
        if (snapshot is null)
        {
            split = new FilterSplit(null, null);
            fetchLimit = limit;
        }
        else
        {
            var filterSupport = Vector<TEntity>.GetCapabilities().Detail<FilterSupport>(VectorCaps.Filters) ?? FilterSupport.None;
            split = VectorFilterableMetadata.SplitForVector(snapshot, filterSupport, typeof(TEntity));
            if (split.Residual is null)
            {
                fetchLimit = limit;
            }
            else
            {
                var maxTop = (AppHost.Current?.GetService<IOptions<VectorDefaultsOptions>>()?.Value ?? new VectorDefaultsOptions()).MaxTop;
                var targetFetch = Math.Max(limit * 4, Math.Min(100, maxTop));
                fetchLimit = limit <= maxTop ? Math.Min(maxTop, Math.Min(1000, targetFetch)) : limit;
            }
        }

        var vectorResults = await Vector<TEntity>.Search(
            queryEmbedding,
            vectorQuery =>
            {
                if (split.Pushable is not null)
                    vectorQuery.Where(split.Pushable);
                vectorQuery.Top(fetchLimit);
            },
            ct).ConfigureAwait(false);

        var candidateMatches = vectorResults.Items.Where(m => m.Similarity >= threshold).ToList();
        if (candidateMatches.Count == 0)
            return [];

        using var _ = string.IsNullOrEmpty(partition) ? null : EntityContext.Partition(partition);

        if (split.Residual is null && snapshot is null)
        {
            var matches = new List<(TEntity Entity, double Similarity)>(Math.Min(limit, candidateMatches.Count));
            foreach (var match in candidateMatches)
            {
                var entity = await Data<TEntity, string>.Get(match.Id, ct).ConfigureAwait(false);
                if (entity is not null)
                {
                    matches.Add((entity, match.Similarity));
                    if (matches.Count >= limit) break;
                }
            }
            return matches;
        }

        var candidateIds = candidateMatches.Select(static m => m.Id).Distinct(StringComparer.Ordinal).ToArray();
        Dictionary<string, TEntity> byId;
        Func<TEntity, bool>? residualPredicate = null;

        if (split.Residual is not null && Filter.HasCounterpart(split.Residual))
        {
            var idField = EntityShape<TEntity>.Current.IdPropertyName;
            var idFilter = Filter.In(idField, candidateIds.Cast<object?>().ToArray());
            var allowed = await Data<TEntity, string>.All(
                QueryDefinition.All.Where(Filter.And(idFilter, split.Residual)!),
                ct).ConfigureAwait(false);
            byId = new Dictionary<string, TEntity>(allowed.Count, StringComparer.Ordinal);
            foreach (var entity in allowed)
                byId[entity.Id] = entity;
        }
        else
        {
            var loaded = await Data<TEntity, string>.GetMany(candidateIds, ct).ConfigureAwait(false);
            byId = new Dictionary<string, TEntity>(loaded.Count, StringComparer.Ordinal);
            foreach (var entity in loaded)
            {
                if (entity is not null)
                    byId[entity.Id] = entity;
            }
            if (split.Residual is not null)
                residualPredicate = InMemoryFilterEvaluator.Compile<TEntity>(split.Residual);
        }

        var filtered = new List<(TEntity Entity, double Similarity)>(Math.Min(limit, candidateMatches.Count));
        foreach (var match in candidateMatches)
        {
            if (!byId.TryGetValue(match.Id, out var entity)) continue;
            if (residualPredicate is not null && !residualPredicate(entity)) continue;
            filtered.Add((entity, match.Similarity));
            if (filtered.Count >= limit) break;
        }
        return filtered;
    }

    /// <summary>
    /// The entities most similar to this one, by embedding similarity — the instance twin of the
    /// type-scoped <c>Todo.Ai.Search</c>. Excludes the source entity by default.
    /// Works by convention - no [Embedding] attribute required for on-demand use.
    /// </summary>
    public static async Task<List<TEntity>> Similar<TEntity>(
        this TEntity entity,
        int limit = 10,
        double threshold = 0.7,
        bool includeSource = false,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
    {
        var metadata = EmbeddingMetadata.Resolve<TEntity>();

        // Generate embedding from entity content with source + model routing
        var text = metadata.BuildEmbeddingText(entity);
        var queryEmbedding = await EmbedQueryAsync(text, metadata, ct);

        // Search for similar vectors (fetch +1 to account for filtering source)
        var searchLimit = includeSource ? limit : limit + 1;
        var vectorResults = await Vector<TEntity>.Search(
            queryEmbedding,
            vectorQuery => vectorQuery.Top(searchLimit),
            ct);

        // Load full entities and optionally filter out source
        var entities = new List<TEntity>();
        foreach (var match in vectorResults.Items)
        {
            if (match.Similarity < threshold)
                continue;

            if (!includeSource && match.Id == entity.Id)
            {
                continue;
            }

            var similarEntity = await LoadEntity<TEntity>(match.Id, partition, ct);
            if (similarEntity != null)
            {
                entities.Add(similarEntity);

                if (entities.Count >= limit)
                {
                    break;
                }
            }
        }

        return entities;
    }

    private static async Task<float[]> EmbedQueryAsync(
        string text,
        EmbeddingMetadata metadata,
        CancellationToken ct)
    {
        using (metadata.Source is not null ? Ai.Scope(embed: metadata.Source) : null)
        {
            return metadata.Model is not null
                ? await Ai.Embed(text, new EmbedOptions { Model = metadata.Model }, ct)
                : await Ai.Embed(text, ct);
        }
    }

    private static async Task<TEntity?> LoadEntity<TEntity>(
        string entityId,
        string? partition,
        CancellationToken ct)
        where TEntity : class, IEntity<string>, new()
    {
        if (string.IsNullOrEmpty(partition))
        {
            return await Data<TEntity, string>.Get(entityId, ct);
        }
        else
        {
            using (EntityContext.Partition(partition))
            {
                return await Data<TEntity, string>.Get(entityId, ct);
            }
        }
    }
}
