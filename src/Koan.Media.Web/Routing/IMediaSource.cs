using Koan.Media.Abstractions.Recipes;

namespace Koan.Media.Web.Routing;

/// <summary>
/// Resolves a media id to the source bytes. The MediaController
/// depends on this abstraction (not on <see cref="Koan.Media.MediaEntity"/>
/// or <see cref="Koan.Storage.Abstractions.IStorageService"/> directly)
/// so the controller is testable against in-memory fixtures and any
/// app can plug in alternative storage backends.
///
/// <para>The source may also persist derived renders. Implementations opt in by overriding
/// <see cref="OpenDerivation"/> and <see cref="TryStoreDerivation"/>
/// to expose recipe-pipeline outputs through their own storage policy.</para>
/// </summary>
public interface IMediaSource
{
    /// <summary>
    /// Resolve stream-free source metadata for <paramref name="id"/>. Returns null when
    /// the id is unknown. Implementations should avoid opening the underlying byte stream.
    /// </summary>
    async Task<MediaSourceHead?> Head(string id, CancellationToken ct = default)
    {
        await using var handle = await Open(id, ct).ConfigureAwait(false);
        if (handle is null) return null;

        long? contentLength = null;
        try
        {
            if (handle.Bytes.CanSeek) contentLength = handle.Bytes.Length;
        }
        catch (NotSupportedException)
        {
        }

        return new MediaSourceHead(
            handle.Id,
            handle.ContentHashHex,
            handle.LastModified,
            handle.ContentType,
            contentLength);
    }

    /// <summary>
    /// Open a read-only stream for the source media. Returns null when
    /// the id is unknown. The caller takes ownership of the stream and
    /// disposes it.
    /// </summary>
    Task<MediaSourceHandle?> Open(string id, CancellationToken ct = default);

    /// <summary>
    /// Resolve stream-free metadata for a previously stored derivation. Returns null
    /// when no derivation has been persisted for (<paramref name="sourceId"/>, <paramref name="recipeFingerprint"/>).
    /// </summary>
    async Task<MediaDerivationHead?> HeadDerivation(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        await using var handle = await OpenDerivation(sourceId, recipeFingerprint, ct).ConfigureAwait(false);
        if (handle is null) return null;

        long? contentLength = null;
        try
        {
            if (handle.Bytes.CanSeek) contentLength = handle.Bytes.Length;
        }
        catch (NotSupportedException)
        {
        }

        return new MediaDerivationHead(contentLength, handle.ContentType);
    }

    /// <summary>
    /// Open a read-only stream for a previously stored derivation. Returns
    /// null when no derivation has been persisted for the
    /// (<paramref name="sourceId"/>, <paramref name="recipeFingerprint"/>)
    /// tuple, or when this source kind does not persist derivations.
    ///
    /// <para>Default implementation returns null, preserving the legacy
    /// behavior where derivations were served by the legacy output cache
    /// rather than the storage layer.</para>
    /// </summary>
    Task<MediaDerivationHandle?> OpenDerivation(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
        => Task.FromResult<MediaDerivationHandle?>(null);

    /// <summary>
    /// Persist <paramref name="output"/> as a derivation of
    /// <paramref name="sourceId"/> keyed by <paramref name="recipeFingerprint"/>.
    /// Best-effort: failures are logged and swallowed by the caller so the
    /// pipeline still serves the rendered bytes.
    ///
    /// <para><paramref name="recipeName"/> carries the configured recipe
    /// name (e.g. <c>"package-card"</c>) when invoked by name, or
    /// <c>null</c> for ad-hoc renders. <paramref name="recipeVersion"/>
    /// carries the recipe's <c>Version</c> field so a fingerprint-stable
    /// but semantics-changed recipe can be swept selectively.</para>
    ///
    /// <para>Default implementation is a no-op for sources that do not
    /// persist derivations.</para>
    /// </summary>
    Task TryStoreDerivation(
        string sourceId,
        string recipeFingerprint,
        MediaOutput output,
        string? recipeName,
        string? recipeVersion,
        CancellationToken ct = default)
        => Task.CompletedTask;

}

/// <summary>
/// Stream-free metadata returned by <see cref="IMediaSource.Head"/>.
/// Carries validators, content type, and optional byte length without opening the source stream.
/// <paramref name="Private"/> is true when the source judged the caller against a declared read restriction (SEC-0043),
/// so the response must not be stored by a shared cache.
/// </summary>
public sealed record MediaSourceHead(
    string Id,
    string ContentHashHex,
    DateTimeOffset? LastModified,
    string ContentType = "application/octet-stream",
    long? ContentLength = null,
    bool Private = false);

/// <summary>
/// Source handle returned by <see cref="IMediaSource.Open"/>.
/// Carries enough metadata to populate the response's diagnostic
/// headers and cache key without re-decoding.
/// </summary>
public sealed record MediaSourceHandle(
    string Id,
    Stream Bytes,
    string ContentHashHex,
    DateTimeOffset? LastModified,
    string ContentType = "application/octet-stream") : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Bytes.DisposeAsync();
}

/// <summary>
/// Stream-free metadata returned by <see cref="IMediaSource.HeadDerivation"/>.
/// </summary>
public sealed record MediaDerivationHead(long? ContentLength, string ContentType);

/// <summary>
/// Derivation handle returned by <see cref="IMediaSource.OpenDerivation"/>.
/// Wraps the stored bytes for a previously persisted recipe render.
/// </summary>
/// <param name="Bytes">Readable stream over the stored derivation bytes.</param>
/// <param name="ContentType">MIME type of the stored derivation.</param>
public sealed record MediaDerivationHandle(Stream Bytes, string ContentType) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Bytes.DisposeAsync();
}
