using System.Text;
using Koan.Core.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Stores;

/// <summary>
/// Issues a record's key (data 4): the identity's text, or, when that is longer than the store's largest key, a stable
/// hashed form within it. The hashed form keeps the text's head for reading and appends the whole SHA-256 of the text, so
/// two identities never share a key.
/// </summary>
internal static class RecordKeys
{
    private const char Separator = '~';
    private const int HashChars = 64;

    public static RecordKey<TKey> Issue<TKey>(TKey identity, StoreProfile profile) where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(profile);
        var text = EntityDescriptor.FormatKey(identity) ?? throw new ArgumentException("An identity has no key text.", nameof(identity));
        if (profile.MaxKeyBytes is not { } max || Encoding.UTF8.GetByteCount(text) <= max)
            return new RecordKey<TKey>(identity, text);

        var head = IdentifierComposer.TrimToBytes(text, max - HashChars - 1);
        return new RecordKey<TKey>(identity, head + Separator + IdentifierComposer.Hash(text, HashChars));
    }
}
