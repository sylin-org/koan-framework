namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// A record's identity as a store addresses it: the typed identity and the text the framework issued for it, within the
/// store's largest key (<see cref="StoreProfile.MaxKeyBytes"/>). Only the framework issues one, so a store never encodes
/// or hashes an identity itself.
/// </summary>
public sealed record RecordKey<TKey> where TKey : notnull
{
    internal RecordKey(TKey identity, string text)
    {
        Identity = identity;
        Text = text;
    }

    /// <summary>The Entity's identity.</summary>
    public TKey Identity { get; }

    /// <summary>The key text the store stores the record under.</summary>
    public string Text { get; }

    public override string ToString() => Text;
}
