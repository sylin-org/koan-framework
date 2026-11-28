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
    public static async Task<MediaDerivationHead?> HeadAsync(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        var row = await MediaDerivation
            .Get(MediaDerivation.KeyFor(sourceId, recipeFingerprint), ct)
            .ConfigureAwait(false);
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

    public static async Task<MediaDerivationHandle?> OpenAsync(
        string sourceId,
        string recipeFingerprint,
        CancellationToken ct = default)
    {
        var row = await MediaDerivation
            .Get(MediaDerivation.KeyFor(sourceId, recipeFingerprint), ct)
            .ConfigureAwait(false);
        if (row is null) return null;

        var bytes = await row.OpenRead(ct).ConfigureAwait(false);
        return new MediaDerivationHandle(
            bytes,
            string.IsNullOrEmpty(row.ContentType) ? "application/octet-stream" : row.ContentType!);
    }

    public static async Task TryStoreAsync(
        string sourceId,
        string recipeFingerprint,
        MediaOutput output,
        string? recipeName,
        string? recipeVersion,
        CancellationToken ct = default)
    {
        var rowId = MediaDerivation.KeyFor(sourceId, recipeFingerprint);
        if (await MediaDerivation.Get(rowId, ct).ConfigureAwait(false) is not null) return;

        using var buffer = new MemoryStream();
        await output.WriteToAsync(buffer, ct).ConfigureAwait(false);
        var bytes = buffer.ToArray();

        var blobKey = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var row = await MediaDerivation.Onboard(blobKey, new MemoryStream(bytes), output.ContentType, ct)
            .ConfigureAwait(false);
        row.Id = rowId;
        row.SourceMediaId = sourceId;
        row.DerivationKey = recipeFingerprint;
        row.RecipeName = recipeName;
        row.RecipeVersion = recipeVersion;
        await row.Save(ct).ConfigureAwait(false);
    }
}
