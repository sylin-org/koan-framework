using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Search;

internal sealed class DefaultEntitySearchProvider : IEntitySearchProvider
{
    public bool CanSearch(Type entityType)
    {
        if (entityType is null || !entityType.IsClass || entityType.IsAbstract || entityType.ContainsGenericParameters)
            return false;
        return typeof(IEntity).IsAssignableFrom(entityType) && EntityOperations.TryFor(entityType, out _);
    }

    public Task<IReadOnlyList<EntitySearchHit>> Search(
        Type entityType,
        string query,
        int topK,
        double? minScore = null,
        Filter? filter = null,
        string? partition = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return EntityOperations.For(entityType).SearchBoxed(query, topK, filter, partition, minScore, ct);
    }
}
