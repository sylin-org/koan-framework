using Koan.Data.Abstractions;

namespace Koan.Data.Core;

/// <summary>
/// The storage policy (DATA-0183) of the Entity on the route the ambient context selects: its layout and whether it is
/// read-only, with the reason for each.
/// </summary>
public static partial class Data<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    /// <summary>This Entity's storage policy on the route the ambient context selects.</summary>
    /// <remarks>Pure: resolved from the route decision, so reading it constructs no repository and never activates
    /// the route. A family variant answers with its root's policy.</remarks>
    public static EffectiveStoragePolicy StoragePolicy => EntityStoragePolicies.For(typeof(TEntity));
}
