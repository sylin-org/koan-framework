using System.Security.Cryptography;
using System.Text;
using Koan.Core.Failures;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Web.Options;
using Koan.Storage.Abstractions;
using Koan.Storage.Extensions;
using Koan.Storage.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Koan.Media.Web.Routing;

/// <summary>
/// <see cref="IMediaSource"/> serving <see cref="MediaRef"/> originals from <see cref="IStorageService"/>
/// and persisting recipe renders in <see cref="MediaDerivation"/> keyed by
/// <c>SourceMediaId = $"ref:{container}:{key}"</c>.
/// </summary>
/// <remarks>
/// SEC-0043 §7: a ref has no owning Entity to admit it, so this source addresses only the container the module declares
/// for media refs (<see cref="MediaWebOptions.RefContainer"/>, else the default storage profile's container, where
/// <c>MediaRef.Upload</c> stores). An id that names any other container is not found; the caller never chooses one.
/// </remarks>
public sealed class MediaRefSource : IMediaSource
{
    private readonly IServiceProvider _services;
    private string? _declared;
    private bool _resolved;

    public MediaRefSource(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    /// <summary>The container refs are served from, or <c>null</c> when neither the module nor storage declares one.</summary>
    private string? DeclaredContainer()
    {
        if (_resolved) return _declared;
        var configured = _services.GetService<IOptions<MediaWebOptions>>()?.Value.RefContainer;
        string? declared = string.IsNullOrWhiteSpace(configured) ? null : configured;
        if (declared is null && _services.GetService<StorageRoutingPlan>() is { } routing)
        {
            try
            {
                declared = routing.Resolve(profile: null, container: null).Container;
            }
            catch (InvalidOperationException)
            {
                // Several profiles and no default: storage names no container, so only an unnamed ref is served.
                declared = null;
            }
        }
        _declared = string.IsNullOrWhiteSpace(declared) ? null : declared;
        _resolved = true;
        return _declared;
    }

    /// <summary>Where <paramref name="id"/> is served from: its key in the declared container, or nothing when the id
    /// names another container.</summary>
    private bool TryAddress(string id, out string container, out string key)
    {
        container = "";
        if (!TryDecodeId(id, out var named, out key)) return false;
        var declared = DeclaredContainer();
        if (!string.IsNullOrEmpty(named) && !string.Equals(named, declared, StringComparison.Ordinal)) return false;
        container = declared ?? "";
        return true;
    }

    public static string EncodeId(string? container, string key)
        => $"ref:{container ?? ""}:{key}";

    public static bool TryDecodeId(string id, out string container, out string key)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            container = "";
            key = "";
            return false;
        }

        if (id.StartsWith("ref:", StringComparison.Ordinal))
        {
            var secondColon = id.IndexOf(':', 4);
            if (secondColon >= 4)
            {
                container = id[4..secondColon];
                key = id[(secondColon + 1)..];
                return !string.IsNullOrWhiteSpace(key);
            }
        }

        container = "";
        key = id;
        return !string.IsNullOrWhiteSpace(key);
    }

    /// <inheritdoc />
    public async Task<MediaSourceHead?> Head(string id, CancellationToken ct = default)
    {
        if (!TryAddress(id, out var container, out var key)) return null;

        var storage = _services.GetService<IStorageService>();
        if (storage is null) return null;

        var stat = await storage.Head("", container, key, ct).ConfigureAwait(false);
        if (stat is null) return null;

        var canonicalId = EncodeId(container, key);
        var contentType = ResolveContentType(stat.ContentType, key);
        var hash = ComputeSourceHash(stat.ETag, key);

        return new MediaSourceHead(
            Id: canonicalId,
            ContentHashHex: hash,
            LastModified: stat.LastModified,
            ContentType: contentType,
            ContentLength: stat.Length);
    }

    /// <inheritdoc />
    public async Task<MediaSourceHandle?> Open(string id, CancellationToken ct = default)
    {
        if (!TryAddress(id, out var container, out var key)) return null;

        var storage = _services.GetService<IStorageService>();
        if (storage is null) return null;

        var stat = await storage.Head("", container, key, ct).ConfigureAwait(false);
        if (stat is null) return null;

        Stream bytes;
        try
        {
            bytes = await storage.Read("", container, key, ct).ConfigureAwait(false);
        }
        catch (AdapterFailureException ex) when (ex.Kind == AdapterFailureKind.NotFound)
        {
            return null;
        }

        var canonicalId = EncodeId(container, key);
        var contentType = ResolveContentType(stat.ContentType, key);
        var hash = ComputeSourceHash(stat.ETag, key);

        return new MediaSourceHandle(
            Id: canonicalId,
            Bytes: bytes,
            ContentHashHex: hash,
            LastModified: stat.LastModified,
            ContentType: contentType);
    }

    /// <inheritdoc />
    public async Task<MediaDerivationHead?> HeadDerivation(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => await SourceHash(sourceId, ct).ConfigureAwait(false) is { } hash
            ? await MediaDerivationStore.Head(NormalizeSourceId(sourceId), hash, recipeFingerprint, ct).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task<MediaDerivationHandle?> OpenDerivation(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => await SourceHash(sourceId, ct).ConfigureAwait(false) is { } hash
            ? await MediaDerivationStore.Open(NormalizeSourceId(sourceId), hash, recipeFingerprint, ct).ConfigureAwait(false)
            : null;

    /// <inheritdoc />
    public async Task TryStoreDerivation(
        string sourceId, string recipeFingerprint, MediaOutput output,
        string? recipeName, string? recipeVersion, CancellationToken ct = default)
    {
        if (await SourceHash(sourceId, ct).ConfigureAwait(false) is { } hash)
            await MediaDerivationStore.TryStore(NormalizeSourceId(sourceId), hash, recipeFingerprint, output, recipeName, recipeVersion,
                _services.GetService<IOptions<MediaWebOptions>>()?.Value.MaxDerivationsPerSource
                    ?? MediaWebOptions.DefaultMaxDerivationsPerSource, ct).ConfigureAwait(false);
    }

    // The content identity of the ref's current bytes, or null when the ref is not served. A render is bound to it, so a
    // ref overwritten under the same container and key never serves a render of its previous content.
    private async Task<string?> SourceHash(string sourceId, CancellationToken ct)
    {
        if (!TryAddress(sourceId, out var container, out var key)) return null;
        var storage = _services.GetService<IStorageService>();
        if (storage is null) return null;
        var stat = await storage.Head("", container, key, ct).ConfigureAwait(false);
        return stat is null ? null : ComputeSourceHash(stat.ETag, key);
    }

    // A derivation is keyed by the container its source is served from, so a ref asked for with or without
    // ?container= shares one cache entry.
    private string NormalizeSourceId(string sourceId)
        => TryAddress(sourceId, out var container, out var key) ? EncodeId(container, key) : sourceId;

    private static string ResolveContentType(string? statContentType, string key)
        => !string.IsNullOrWhiteSpace(statContentType)
            ? statContentType
            : StorageServiceHelpers.GuessContentType(key) ?? "application/octet-stream";

    private static string ComputeSourceHash(string? etag, string key)
    {
        var raw = etag?.Trim('"');
        var input = string.IsNullOrWhiteSpace(raw) ? key : raw;
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }
}
