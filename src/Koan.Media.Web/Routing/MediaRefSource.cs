using System.Security.Cryptography;
using System.Text;
using Koan.Media.Abstractions.Recipes;
using Koan.Storage.Abstractions;
using Koan.Storage.Extensions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Media.Web.Routing;

/// <summary>
/// <see cref="IMediaSource"/> serving <see cref="MediaRef"/> originals from <see cref="IStorageService"/>
/// and persisting recipe renders in <see cref="MediaDerivation"/> keyed by
/// <c>SourceMediaId = $"ref:{container}:{key}"</c>.
/// </summary>
public sealed class MediaRefSource : IMediaSource
{
    private readonly IServiceProvider _services;

    public MediaRefSource(IServiceProvider services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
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
    public async Task<MediaSourceHead?> HeadAsync(string id, CancellationToken ct = default)
    {
        if (!TryDecodeId(id, out var container, out var key)) return null;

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
    public async Task<MediaSourceHandle?> OpenAsync(string id, CancellationToken ct = default)
    {
        if (!TryDecodeId(id, out var container, out var key)) return null;

        var storage = _services.GetService<IStorageService>();
        if (storage is null) return null;

        var stat = await storage.Head("", container, key, ct).ConfigureAwait(false);
        if (stat is null) return null;

        Stream bytes;
        try
        {
            bytes = await storage.Read("", container, key, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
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
    public Task<MediaDerivationHead?> HeadDerivationAsync(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => MediaDerivationStore.HeadAsync(NormalizeSourceId(sourceId), recipeFingerprint, ct);

    /// <inheritdoc />
    public Task<MediaDerivationHandle?> OpenDerivationAsync(
        string sourceId, string recipeFingerprint, CancellationToken ct = default)
        => MediaDerivationStore.OpenAsync(NormalizeSourceId(sourceId), recipeFingerprint, ct);

    /// <inheritdoc />
    public Task TryStoreDerivationAsync(
        string sourceId, string recipeFingerprint, MediaOutput output,
        string? recipeName, string? recipeVersion, CancellationToken ct = default)
        => MediaDerivationStore.TryStoreAsync(NormalizeSourceId(sourceId), recipeFingerprint, output, recipeName, recipeVersion, ct);

    private static string NormalizeSourceId(string sourceId)
        => TryDecodeId(sourceId, out var container, out var key) ? EncodeId(container, key) : sourceId;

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
