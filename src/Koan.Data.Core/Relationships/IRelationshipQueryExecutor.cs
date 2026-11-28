using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Core.Relationships;

/// <summary>Negotiates and executes one child relationship edge for one or many parents.</summary>
public interface IRelationshipQueryExecutor
{
    Task<RelationshipQueryResult<TChild, TKey>> LoadChildren<TParent, TChild, TKey>(
        IReadOnlyCollection<TKey> parentIds,
        string referenceProperty,
        Filter? additionalFilter = null,
        RelationshipQueryPolicy? policy = null,
        string? correlationId = null,
        CancellationToken ct = default)
        where TParent : class, IEntity<TKey>
        where TChild : class, IEntity<TKey>
        where TKey : notnull;

    Task<RelationshipQueryResult<TParentKey, TChild, TChildKey>> LoadChildren<TParent, TParentKey, TChild, TChildKey>(
        IReadOnlyCollection<TParentKey> parentIds,
        string referenceProperty,
        Filter? additionalFilter = null,
        RelationshipQueryPolicy? policy = null,
        string? correlationId = null,
        CancellationToken ct = default)
        where TParent : class, IEntity<TParentKey>
        where TParentKey : notnull
        where TChild : class, IEntity<TChildKey>
        where TChildKey : notnull;
}
