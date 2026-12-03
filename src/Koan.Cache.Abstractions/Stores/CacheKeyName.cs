namespace Koan.Cache.Abstractions.Stores;

/// <summary>
/// A physical name in a cache store (cache layer 2, T4): a record's key or a tag-index key, issued by the cache layer
/// with the host's namespace particle, so two applications on one store never share a record or a tag. A store keeps
/// it as given and compares it ordinally; it makes one only from a name it was given and stored.
/// </summary>
/// <param name="Value">The name, opaque to the store.</param>
public readonly record struct CacheKeyName(string Value)
{
    public override string ToString() => Value;
}
