using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Abstractions;

public readonly record struct EntitySearchHit(object Entity, double Score, string? Snippet = null);

public interface IEntitySearchProvider
{
    bool CanSearch(Type entityType);
    Task<IReadOnlyList<EntitySearchHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore = null,
        Filter? filter = null,
        string? partition = null,
        CancellationToken ct = default);
}

public interface IEntityHybridSearchProvider
{
    bool IsActiveFor(Type entityType);
    Task<IReadOnlyList<EntitySearchHit>> SearchHybrid(
        Type entityType,
        string query,
        int limit,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default);
}
