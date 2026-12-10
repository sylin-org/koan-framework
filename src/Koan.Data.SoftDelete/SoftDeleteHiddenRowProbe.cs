using Koan.Data.Abstractions;

namespace Koan.Data.SoftDelete;

/// <summary>Soft-delete's answer to <see cref="IHiddenRowProbe"/>: the row <c>Delete</c> hid, via <see cref="SoftDeleted"/>.</summary>
internal sealed class SoftDeleteHiddenRowProbe : IHiddenRowProbe
{
    public Task<TEntity?> Find<TEntity, TKey>(TKey id, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => SoftDeleted.Find<TEntity, TKey>(id, ct);
}
