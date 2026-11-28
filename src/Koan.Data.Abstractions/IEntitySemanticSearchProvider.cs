namespace Koan.Data.Abstractions;

/// <summary>
/// A single entity match returned by an <see cref="IEntitySemanticSearchProvider"/>.
/// </summary>
public readonly record struct EntitySemanticHit(object Entity, double Score);

/// <summary>
/// Transport-neutral semantic search bridge implemented by <c>Koan.Data.AI</c> for entities
/// decorated with <c>[Embedding]</c> and consumed optionally by Web and MCP surfaces.
/// </summary>
public interface IEntitySemanticSearchProvider
{
    /// <summary>
    /// Returns <c>true</c> when <paramref name="entityType"/> supports semantic search (for example, carries <c>[Embedding]</c>).
    /// </summary>
    bool CanSearch(Type entityType);

    /// <summary>
    /// Executes semantic search against <paramref name="entityType"/> and returns matching entities with similarity scores.
    /// </summary>
    Task<IReadOnlyList<EntitySemanticHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore,
        CancellationToken ct = default);

    /// <summary>
    /// Executes semantic search against <paramref name="entityType"/> with an optional pre-topK row
    /// <paramref name="filter"/> and returns matching entities with similarity scores.
    /// </summary>
    Task<IReadOnlyList<EntitySemanticHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore,
        Filtering.Filter? filter,
        CancellationToken ct = default)
        => Search(entityType, query, topK, minScore, ct);
}
