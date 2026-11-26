namespace Koan.Classification;

/// <summary>
/// Supplies field-encryption keys for one opaque compiled segmentation scope. A production implementation owns
/// durable custody, rotation retention, and material disposal; the runtime owns scope derivation and AES mechanics.
/// </summary>
public interface IClassificationKeyProvider
{
    /// <summary>Return the active encryption key for <paramref name="scope"/>.</summary>
    ClassificationDataKey GetActiveKey(string scope);

    /// <summary>
    /// Resolve the key embedded in a stored envelope, verifying that <paramref name="keyId"/> belongs to
    /// <paramref name="scope"/>. Implementations MUST verify scope ownership and throw
    /// <see cref="ClassificationKeyUnavailableException"/> both when <paramref name="keyId"/> is absent and when
    /// it is owned by a different scope (zero cross-tenant key-existence oracle).
    /// </summary>
    ClassificationDataKey GetForDecrypt(string keyId, string scope);
}
