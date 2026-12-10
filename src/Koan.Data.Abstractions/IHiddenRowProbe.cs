namespace Koan.Data.Abstractions;

/// <summary>
/// A capability that hides rows from ordinary reads (soft-delete) and can say whether an identity names such a hidden
/// row. A boundary that admits wire writes (Koan.Web) asks this before a write that would make the hidden row live
/// again, so it can require the removal-grade permission. The capability's own module registers the implementation;
/// when none is registered nothing is hidden and the boundary asks nothing.
/// </summary>
public interface IHiddenRowProbe
{
    /// <summary>
    /// The hidden row stored under <paramref name="id"/>, or <c>null</c> when the entity hides nothing, holds no such
    /// row, or the row is live. The read is the caller's own (read scope, tenant, and isolation still apply).
    /// </summary>
    Task<TEntity?> Find<TEntity, TKey>(TKey id, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull;
}
