using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;

namespace Koan.Data.Core;

/// <summary>Adds pointwise direct-relationship enrichment to finite and asynchronous Entity sources.</summary>
public static class RelationshipExtensions
{
    /// <summary>
    /// Loads one direct relationship graph for every Entity in the supplied finite source, preserving
    /// source order and multiplicity. Child edges use strict bounded-query negotiation.
    /// </summary>
    public static Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives<TEntity>(
        this IEnumerable<TEntity> entities,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        => entities.Relatives(RelationshipQueryPolicy.Strict, ct);

    /// <summary>
    /// Loads one direct relationship graph for every Entity in the supplied finite source using the
    /// explicit child-edge execution policy, preserving source order and multiplicity.
    /// </summary>
    public static Task<IReadOnlyList<RelationshipGraph<TEntity>>> Relatives<TEntity>(
        this IEnumerable<TEntity> entities,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.LoadRelativesMany(entities, policy, ct);

    /// <summary>
    /// Lazily loads one direct relationship graph for every Entity yielded by the source. The input is
    /// consumed once, output is source-ordered, and child edges use strict bounded-query negotiation.
    /// </summary>
    public static IAsyncEnumerable<RelationshipGraph<TEntity>> Relatives<TEntity>(
        this IAsyncEnumerable<TEntity> entities,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        => entities.Relatives(RelationshipQueryPolicy.Strict, ct);

    /// <summary>
    /// Lazily loads one direct relationship graph for every Entity yielded by the source using the
    /// explicit child-edge execution policy. Work is bounded to one internal source batch at a time.
    /// </summary>
    public static IAsyncEnumerable<RelationshipGraph<TEntity>> Relatives<TEntity>(
        this IAsyncEnumerable<TEntity> entities,
        RelationshipQueryPolicy policy,
        CancellationToken ct = default)
        where TEntity : class, IEntity
        => EntityOperations<TEntity>.Current.LoadRelativesStream(entities, policy, ct);
}
