using Koan.Data.Abstractions;
using Koan.Data.Core;

namespace Koan.Data.SoftDelete;

/// <summary>
/// The one question a caller that does not own the restore decision asks of soft-delete: is this identity a row that
/// <c>Delete</c> hid? A write that reaches a hidden row's identity would clear <c>__deleted</c> (that is what
/// <c>.Restore()</c> is), so a boundary that admits wire writes (Koan.Web, MCP) asks here before it lets such a write
/// through and requires the caller to hold the remove permission. In-process <c>Restore()</c>/<c>Save()</c> are trusted and never ask.
/// </summary>
public static class SoftDeleted
{
    /// <summary>
    /// The soft-deleted row stored under <paramref name="id"/>, or <c>null</c> when the entity is not <c>[SoftDelete]</c>,
    /// holds no such row, or the row is live. The read is the caller's own (read scope, tenant, and isolation still
    /// apply), so a row the caller cannot see is not reported.
    /// </summary>
    public static async Task<TEntity?> Find<TEntity, TKey>(TKey id, CancellationToken ct = default)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        if (!SoftDeleteMetadata.IsSoftDelete(typeof(TEntity))) return null;

        TEntity? revealed;
        using (SoftDeleteAmbient.Enter(typeof(TEntity)))
            revealed = await Data<TEntity, TKey>.Get(id, ct).ConfigureAwait(false);
        if (revealed is null) return null;

        // The ordinary read hides exactly the deleted rows, so a row it still returns is live.
        return await Data<TEntity, TKey>.Get(id, ct).ConfigureAwait(false) is null ? revealed : null;
    }
}
