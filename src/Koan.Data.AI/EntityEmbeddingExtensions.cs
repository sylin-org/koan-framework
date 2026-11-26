using Koan.AI;
using Koan.AI.Contracts.Options;
using Koan.Data.Abstractions;
using Koan.Data.AI;
using Koan.Data.Core;
using Koan.Data.Vector;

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
    public static async Task<List<TEntity>> SemanticSearch<TEntity>(
        string query,
        int limit = 10,
        double threshold = 0.0,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
    {
        var metadata = EmbeddingMetadata.Resolve<TEntity>();

        // Generate embedding for query text with source + model routing
        var queryEmbedding = await EmbedQueryAsync(query, metadata, ct);

        // Search for similar vectors
        var vectorResults = await Vector<TEntity>.Search(
            queryEmbedding,
            vectorQuery => vectorQuery.Top(limit),
            ct);

        // Load full entities from search results
        var entities = new List<TEntity>();
        foreach (var match in vectorResults.Items)
        {
            if (match.Similarity < threshold)
                continue;

            var entity = await LoadEntity<TEntity>(match.Id, partition, ct);
            if (entity != null)
            {
                entities.Add(entity);
            }
        }

        return entities;
    }

    /// <summary>
    /// Performs semantic search across entities and returns them with similarity scores attached —
    /// the dashboard-shaped variant of <see cref="SemanticSearch{TEntity}"/>.
    /// </summary>
    public static async Task<List<(TEntity Entity, double Similarity)>> SemanticSearchScored<TEntity>(
        string query,
        int limit = 10,
        double threshold = 0.0,
        string? partition = null,
        CancellationToken ct = default)
        where TEntity : class, IEntity<string>, new()
    {
        var metadata = EmbeddingMetadata.Resolve<TEntity>();

        var queryEmbedding = await EmbedQueryAsync(query, metadata, ct);

        var vectorResults = await Vector<TEntity>.Search(
            queryEmbedding,
            vectorQuery => vectorQuery.Top(limit),
            ct);

        var matches = new List<(TEntity Entity, double Similarity)>();
        foreach (var match in vectorResults.Items)
        {
            if (match.Similarity < threshold)
                continue;

            var entity = await LoadEntity<TEntity>(match.Id, partition, ct);
            if (entity != null)
            {
                matches.Add((entity, match.Similarity));
            }
        }

        return matches;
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
        using (metadata.Source is not null ? Client.Scope(embed: metadata.Source) : null)
        {
            return metadata.Model is not null
                ? await Client.Embed(text, new EmbedOptions { Model = metadata.Model }, ct)
                : await Client.Embed(text, ct);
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
