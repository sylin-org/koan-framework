using Koan.AI;
using Koan.AI.Contracts.Options;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI;
using Koan.Data.Core;
using Koan.Data.Core.Querying;
using Koan.Data.Vector;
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
        var queryEmbedding = await EmbedQuery(query, metadata, ct).ConfigureAwait(false);

        var snapshot = Filter.Snapshot(filter);
        FilterSplit split;
        int firstTake, ceiling;
        if (snapshot is null)
        {
            split = new FilterSplit(null, null);
            firstTake = ceiling = limit;
        }
        else
        {
            var filterSupport = Vector<TEntity>.FilterSupport;
            split = VectorFilterableMetadata.SplitForVector(snapshot, filterSupport, typeof(TEntity));
            if (split.Residual is null)
            {
                firstTake = ceiling = limit;
            }
            else
            {
                var maxTop = (AppHost.Current?.GetService<IOptions<VectorDefaultsOptions>>()?.Value ?? new VectorDefaultsOptions()).MaxTop;
                var targetFetch = Math.Max(limit * 4, Math.Min(100, maxTop));
                ceiling = limit <= maxTop ? Math.Min(maxTop, 1000) : limit;
                firstTake = limit <= maxTop ? Math.Min(ceiling, targetFetch) : limit;
            }
        }

        // Vector order cannot seek: a take Koan's residual or the threshold empties is widened by the one widen rule.
        return await WidenRule.Until(firstTake, ceiling, async (take, token) =>
        {
            var vectorResults = await Vector<TEntity>.Search(
                queryEmbedding,
                vectorQuery =>
                {
                    if (split.Pushable is not null)
                        vectorQuery.Where(split.Pushable);
                    vectorQuery.Top(take);
                },
                token).ConfigureAwait(false);

            // Results arrive most similar first: a result under the threshold ends the search, whatever a wider take adds.
            var candidateMatches = vectorResults.Items.Where(m => m.Similarity >= threshold).ToList();
            var thresholdReached = candidateMatches.Count < vectorResults.Items.Count;
            if (candidateMatches.Count == 0)
                return new WidenRead<List<(TEntity Entity, double Similarity)>>([], vectorResults.Items.Count, true);

            // The rows are the Entity's, read in its partition; the vector search above is not.
            using var _ = string.IsNullOrEmpty(partition) ? null : EntityContext.Partition(partition);

            var matches = new List<(TEntity Entity, double Similarity)>(Math.Min(limit, candidateMatches.Count));
            if (split.Residual is null && snapshot is null)
            {
                foreach (var match in candidateMatches)
                {
                    var entity = await Data<TEntity, string>.Get(match.Id, token).ConfigureAwait(false);
                    if (entity is not null)
                    {
                        matches.Add((entity, match.Similarity));
                        if (matches.Count >= limit) break;
                    }
                }
                return new WidenRead<List<(TEntity Entity, double Similarity)>>(matches, vectorResults.Items.Count,
                    matches.Count >= limit || thresholdReached);
            }

            var candidateIds = candidateMatches.Select(static m => m.Id).Distinct(StringComparer.Ordinal).ToArray();
            Dictionary<string, TEntity> byId;
            Func<TEntity, bool>? residualPredicate = null;

            if (split.Residual is not null && Filter.HasCounterpart(split.Residual))
            {
                var idField = EntityDescriptor.For<TEntity>().Identity.Name;
                var idFilter = Filter.In(idField, candidateIds.Cast<object?>().ToArray());
                var allowed = await Data<TEntity, string>.All(
                    QueryDefinition.All.Where(Filter.And(idFilter, split.Residual)!),
                    token).ConfigureAwait(false);
                byId = new Dictionary<string, TEntity>(allowed.Count, StringComparer.Ordinal);
                foreach (var entity in allowed)
                    byId[entity.Id] = entity;
            }
            else
            {
                var loaded = await Data<TEntity, string>.GetMany(candidateIds, token).ConfigureAwait(false);
                byId = new Dictionary<string, TEntity>(loaded.Count, StringComparer.Ordinal);
                foreach (var entity in loaded)
                {
                    if (entity is not null)
                        byId[entity.Id] = entity;
                }
                if (split.Residual is not null)
                    residualPredicate = InMemoryFilterEvaluator.Compile<TEntity>(split.Residual);
            }

            foreach (var match in candidateMatches)
            {
                if (!byId.TryGetValue(match.Id, out var entity)) continue;
                if (residualPredicate is not null && !residualPredicate(entity)) continue;
                matches.Add((entity, match.Similarity));
                if (matches.Count >= limit) break;
            }
            return new WidenRead<List<(TEntity Entity, double Similarity)>>(matches, vectorResults.Items.Count,
                matches.Count >= limit || thresholdReached);
        }, ct).ConfigureAwait(false);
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
        var queryEmbedding = await EmbedQuery(text, metadata, ct);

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

    private static async Task<float[]> EmbedQuery(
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
