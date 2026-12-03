namespace Koan.Storage.Abstractions;

/// <summary>
/// A store that can state the SHA-256 of an object's bytes without reading them (ARCH-0151, storage section 13): the
/// Entity catalogue of instances asks it once per object it finds by listing. A store that cannot does not declare it,
/// and an object found by listing such a store has no hash until it is written again through the layer. An entity tag
/// is never read as a hash.
/// </summary>
public interface IContentHashes
{
    /// <summary>The object's SHA-256 in lower-case hex, or null when the store holds no such object.</summary>
    ValueTask<string?> ContentHash(ContainerName container, ObjectKey key, CancellationToken ct = default);
}
