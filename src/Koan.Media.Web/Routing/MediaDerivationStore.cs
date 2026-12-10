using System.Security.Cryptography;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media.Abstractions.Recipes;

namespace Koan.Media.Web.Routing;

/// <summary>
/// Shared MEDIA-0007 derivation-cache persistence helper used by both
/// <see cref="MediaEntitySource{TEntity}"/> and <see cref="MediaRefSource"/>.
/// </summary>
internal static class MediaDerivationStore
{
    // The render of (source, fingerprint) made for this exact source content, or null when none exists or the source
    // has since been overwritten (a stale render is a miss).
    private static async Task<MediaDerivation?> Current(
        string sourceId,
        string sourceHash,
        string recipeFingerprint,
        CancellationToken ct)
    {
        var row = await MediaDerivation
            .Get(MediaDerivation.KeyFor(sourceId, recipeFingerprint), ct)
            .ConfigureAwait(false);
        return row is not null && string.Equals(row.SourceHash, sourceHash, StringComparison.Ordinal) ? row : null;
    }

    public static async Task<MediaDerivationHead?> Head(
        string sourceId,
        string sourceHash,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        var row = await Current(sourceId, sourceHash, recipeFingerprint, ct).ConfigureAwait(false);
        if (row is null) return null;

        long? contentLength = row.Size > 0 ? row.Size : null;
        if (!contentLength.HasValue)
        {
            var stat = await row.Head(ct).ConfigureAwait(false);
            contentLength = stat?.Length;
        }

        return new MediaDerivationHead(
            ContentLength: contentLength,
            ContentType: string.IsNullOrEmpty(row.ContentType) ? "application/octet-stream" : row.ContentType!);
    }

    public static async Task<MediaDerivationHandle?> Open(
        string sourceId,
        string sourceHash,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        var row = await Current(sourceId, sourceHash, recipeFingerprint, ct).ConfigureAwait(false);
        if (row is null) return null;

        var bytes = await row.OpenRead(ct).ConfigureAwait(false);
        return new MediaDerivationHandle(
            bytes,
            string.IsNullOrEmpty(row.ContentType) ? "application/octet-stream" : row.ContentType!);
    }

    public static async Task TryStore(
        string sourceId,
        string sourceHash,
        string recipeFingerprint,
        MediaOutput output,
        string? recipeName,
        string? recipeVersion,
        int maxPerSource,
        CancellationToken ct = default)
    {
        var rowId = MediaDerivation.KeyFor(sourceId, recipeFingerprint);
        var existing = await MediaDerivation.Get(rowId, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            if (string.Equals(existing.SourceHash, sourceHash, StringComparison.Ordinal)) return;
            // The source was overwritten: drop the render of its previous content before storing the new one.
            await existing.Remove(ct).ConfigureAwait(false);
        }
        else if (maxPerSource > 0
            && await Data<MediaDerivation, string>.Count(d => d.SourceMediaId == sourceId, ct: ct).ConfigureAwait(false) >= maxPerSource)
        {
            // A source keeps a bounded set of variants (MediaWebOptions.MaxDerivationsPerSource): a further one is served
            // from its render and not stored, so distinct query strings cannot grow storage without bound.
            return;
        }

        using var buffer = new MemoryStream();
        await output.WriteTo(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();

        var blobKey = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var row = await MediaDerivation.Onboard(blobKey, new MemoryStream(bytes), output.ContentType, ct)
            .ConfigureAwait(false);
        row.Id = rowId;
        row.SourceMediaId = sourceId;
        row.SourceHash = sourceHash;
        row.DerivationKey = recipeFingerprint;
        row.RecipeName = recipeName;
        row.RecipeVersion = recipeVersion;
        await row.Save(ct).ConfigureAwait(false);
    }
}
