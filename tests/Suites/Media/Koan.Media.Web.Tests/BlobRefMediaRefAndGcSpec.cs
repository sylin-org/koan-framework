using System.Text;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Core.Recipes;
using Koan.Media.Web.Controllers;
using Koan.Media.Web.Options;
using Koan.Media.Web.Routing;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Koan.Media.Web.Tests;

[Collection("media-web")]
public sealed class BlobRefMediaRefAndGcSpec(MediaWebHostFixture fixture)
{
    private static byte[] CreatePngBytes(int width, int height)
    {
        using var bmp = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.SteelBlue);
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private static string Stamp() => Guid.NewGuid().ToString("n")[..8];

    private IStorageService Storage => fixture.Host.Services.GetRequiredService<IStorageService>();

    private MediaController CreateController(DefaultHttpContext http)
    {
        var controller = ActivatorUtilities.CreateInstance<MediaController>(fixture.Host.Services);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static async Task<byte[]> ReadActionResultBytes(IActionResult result)
    {
        switch (result)
        {
            case FileStreamResult fsr:
                await using (fsr.FileStream)
                {
                    using var ms = new MemoryStream();
                    await fsr.FileStream.CopyToAsync(ms);
                    return ms.ToArray();
                }
            case FileContentResult fcr:
                return fcr.FileContents;
            default:
                throw new InvalidOperationException($"Unexpected action result type: {result.GetType().Name}");
        }
    }

    [Fact(DisplayName = "BlobRef & MediaRef lifecycle: dimension probe, replacement GC, rollback preservation, and Remove GC")]
    public async Task BlobRef_and_MediaRef_gc_on_replace_rollback_and_remove()
    {
        var avatar1Bytes = CreatePngBytes(64, 48);
        var avatar2Bytes = CreatePngBytes(32, 24);
        var resume1Bytes = Encoding.UTF8.GetBytes("resume-v1");
        var resume2Bytes = Encoding.UTF8.GetBytes("resume-v2");
        var attachBytes = Encoding.UTF8.GetBytes("attachment-1");

        var avatar1 = await MediaRef.Upload(avatar1Bytes, "avatar1.png");
        avatar1.Width.Should().Be(64);
        avatar1.Height.Should().Be(48);
        avatar1.Key.Should().MatchRegex("^[0-9a-f]{32}/avatar1\\.png$");
        avatar1.Container.Should().Be("media");

        var resume1 = await BlobRef.Store(resume1Bytes, "resume1.pdf");
        var attach1 = await BlobRef.Store(attachBytes, "extra.txt");

        var user = new UserProfile
        {
            DisplayName = "Ada-" + Stamp(),
            Avatar = avatar1,
            ResumePdf = resume1,
            Attachments = [attach1]
        };
        await user.Save();

        // Seed a MediaDerivation for avatar1 via MediaRefSource.
        var refSource = fixture.Host.Services.GetRequiredService<MediaRefSource>();
        var avatar1SourceId = MediaRefSource.EncodeId(avatar1.Container, avatar1.Key);
        var fp1 = "fp-" + Stamp();
        var derived1Bytes = new byte[] { 11, 22, 33, 44 };
        await refSource.TryStoreDerivationAsync(
            avatar1SourceId,
            fp1,
            new MediaOutput(derived1Bytes, "image/png", "png", "png", 1, 1, 1, "der-1"),
            "startup-card",
            "1");
        var deriv1Row = await MediaDerivation.Get(MediaDerivation.KeyFor(avatar1SourceId, fp1));
        deriv1Row.Should().NotBeNull();
        (await Storage.Exists("", deriv1Row!.Container!, deriv1Row.Key)).Should().BeTrue();

        // 1. Replace Avatar on Save() -> old Avatar blob + its MediaDerivation row & blob are GC'd.
        var avatar2 = await MediaRef.Upload(avatar2Bytes, "avatar2.png");
        user.Avatar = avatar2;
        await user.Save();

        (await Storage.Exists("", avatar1.Container!, avatar1.Key)).Should().BeFalse("replaced Avatar blob must be GC'd");
        (await MediaDerivation.Get(deriv1Row.Id)).Should().BeNull("replaced Avatar derivation row must be GC'd");
        (await Storage.Exists("", deriv1Row.Container!, deriv1Row.Key)).Should().BeFalse("replaced Avatar derivation blob must be GC'd");
        (await Storage.Exists("", avatar2.Container!, avatar2.Key)).Should().BeTrue();
        (await Storage.Exists("", resume1.Container!, resume1.Key)).Should().BeTrue();

        // 2. Replace ResumePdf inside a ROLLED-BACK transaction -> old blob MUST NOT be deleted.
        var resume2 = await BlobRef.Store(resume2Bytes, "resume2.pdf");
        using (EntityContext.Transaction("rollback-blob-gc"))
        {
            user.ResumePdf = resume2;
            await user.Save();
            await EntityContext.Rollback();
        }
        (await Storage.Exists("", resume1.Container!, resume1.Key)).Should().BeTrue("rolled-back transaction must NOT delete prior blob");

        // Reload persisted entity (still points at resume1) and commit replacement in a committed transaction.
        var reloaded = await UserProfile.Get(user.Id);
        reloaded!.ResumePdf!.Key.Should().Be(resume1.Key);

        using (EntityContext.Transaction("commit-blob-gc"))
        {
            reloaded.ResumePdf = resume2;
            await reloaded.Save();
            await EntityContext.Commit();
        }
        (await Storage.Exists("", resume1.Container!, resume1.Key)).Should().BeFalse("committed replacement must delete prior blob");
        (await Storage.Exists("", resume2.Container!, resume2.Key)).Should().BeTrue();

        // Seed a MediaDerivation for avatar2, then Remove() the user -> all blobs + derivations GC'd.
        var avatar2SourceId = MediaRefSource.EncodeId(avatar2.Container, avatar2.Key);
        var fp2 = "fp2-" + Stamp();
        await refSource.TryStoreDerivationAsync(
            avatar2SourceId,
            fp2,
            new MediaOutput(new byte[] { 55, 66, 77 }, "image/png", "png", "png", 1, 1, 1, "der-2"),
            "startup-card",
            "1");
        var deriv2Row = await MediaDerivation.Get(MediaDerivation.KeyFor(avatar2SourceId, fp2));
        deriv2Row.Should().NotBeNull();

        await reloaded.Remove();

        (await Storage.Exists("", avatar2.Container!, avatar2.Key)).Should().BeFalse();
        (await Storage.Exists("", resume2.Container!, resume2.Key)).Should().BeFalse();
        (await Storage.Exists("", attach1.Container!, attach1.Key)).Should().BeFalse();
        (await MediaDerivation.Get(deriv2Row!.Id)).Should().BeNull();
        (await Storage.Exists("", deriv2Row.Container!, deriv2Row.Key)).Should().BeFalse();
    }

    [Fact(DisplayName = "MediaEntity.Remove() automatically GCs source blob and cached MediaDerivation rows/blobs")]
    public async Task MediaEntity_Remove_gcs_source_blob_and_derivations()
    {
        var pngBytes = CreatePngBytes(80, 60);
        var media = await ScopedMedia.Upload(new MemoryStream(pngBytes), $"gc-{Stamp()}.png", "image/png");
        media.OwnerId = "owner-" + Stamp();
        await media.Save();

        var source = fixture.Host.Services.GetRequiredService<MediaEntitySource<ScopedMedia>>();
        var fp = "fp-media-" + Stamp();
        await source.TryStoreDerivationAsync(
            media.Id,
            fp,
            new MediaOutput(new byte[] { 9, 8, 7, 6 }, "image/jpeg", "jpeg", "jpeg", 1, 1, 1, "der-m"),
            "startup-card",
            "1");

        var deriv = await MediaDerivation.Get(MediaDerivation.KeyFor(media.Id, fp));
        deriv.Should().NotBeNull();
        (await Storage.Exists("", "media", media.Key)).Should().BeTrue();
        (await Storage.Exists("", deriv!.Container!, deriv.Key)).Should().BeTrue();

        await media.Remove();

        (await Storage.Exists("", "media", media.Key)).Should().BeFalse("source MediaEntity blob must be deleted on Remove");
        (await MediaDerivation.Get(deriv.Id)).Should().BeNull("MediaDerivation row must be deleted on Remove");
        (await Storage.Exists("", deriv.Container!, deriv.Key)).Should().BeFalse("MediaDerivation blob must be deleted on Remove");
    }

    [Fact(DisplayName = "StorageEntity Remove keeps blob while sibling row shares Key, deletes when last sibling is removed")]
    public async Task StorageEntity_Remove_preserves_shared_key_until_last_sibling()
    {
        var key = $"shared-{Stamp()}.txt";
        var payload = Encoding.UTF8.GetBytes("shared payload");

        var first = await SiblingBlob.Create(key, payload, "text/plain");
        await first.Save();

        var second = new SiblingBlob
        {
            Key = first.Key,
            Name = first.Name,
            ContentType = first.ContentType,
            Size = first.Size,
            ContentHash = first.ContentHash,
            Provider = first.Provider,
            Container = first.Container
        };
        await second.Save();

        await first.Remove();
        (await Storage.Exists("", "media", key)).Should().BeTrue("sibling row still references the physical blob");

        await second.Remove();
        (await Storage.Exists("", "media", key)).Should().BeFalse("last referencing row removed, blob must be deleted");
    }

    [Fact(DisplayName = "Url() falls back to /media/source/... and /media/ref/... on LocalStorageProvider and multi-source /media serves all sources")]
    public async Task Url_fallback_and_multisource_serving_work_on_local_storage()
    {
        var png1 = CreatePngBytes(120, 80);
        var png2 = CreatePngBytes(90, 90);
        var refPng = CreatePngBytes(160, 100);

        var scoped = await ScopedMedia.Upload(new MemoryStream(png1), $"s1-{Stamp()}.png", "image/png");
        var secondary = await SecondaryMedia.Upload(new MemoryStream(png2), $"s2-{Stamp()}.png", "image/png");
        var mediaRef = await MediaRef.Upload(refPng, $"ref-{Stamp()}.png", "image/png");

        // LocalStorageProvider lacks PresignedRead -> returns relative routed URLs instead of throwing NotSupportedException.
        var scopedUrl = await scoped.Url();
        scopedUrl.IsAbsoluteUri.Should().BeFalse();
        scopedUrl.ToString().Should().Be($"/media/source/{nameof(ScopedMedia)}/{Uri.EscapeDataString(scoped.Id)}");

        var scopedRecipeUrl = await scoped.Url("startup-card");
        scopedRecipeUrl.ToString().Should().Be($"/media/source/{nameof(ScopedMedia)}/{Uri.EscapeDataString(scoped.Id)}/startup-card");

        var secondaryUrl = await secondary.Url();
        secondaryUrl.ToString().Should().Be($"/media/source/{nameof(SecondaryMedia)}/{Uri.EscapeDataString(secondary.Id)}");

        var refUrl = await mediaRef.Url();
        refUrl.IsAbsoluteUri.Should().BeFalse();
        refUrl.ToString().Should().Be($"/media/ref/{Uri.EscapeDataString(mediaRef.Key)}?container=media");

        var refRecipeUrl = await mediaRef.Url("startup-card");
        refRecipeUrl.ToString().Should().Be($"/media/ref/{Uri.EscapeDataString(mediaRef.Key)}/startup-card?container=media");

        // Multi-source serving through CompositeMediaSource (/media/{id}) and named routes (/media/source/{source}/{id}).
        var r1 = await CreateController(new DefaultHttpContext()).GetOriginal(scoped.Id, CancellationToken.None);
        (await ReadActionResultBytes(r1)).Should().Equal(png1);

        var r2 = await CreateController(new DefaultHttpContext()).GetOriginal(secondary.Id, CancellationToken.None);
        (await ReadActionResultBytes(r2)).Should().Equal(png2);

        var rNamed = await CreateController(new DefaultHttpContext())
            .GetFromNamedSource(nameof(SecondaryMedia), secondary.Id, CancellationToken.None);
        (await ReadActionResultBytes(rNamed)).Should().Equal(png2);

        // /media/ref/{key} original + recipe render & derivation caching.
        var rRefOrig = await CreateController(new DefaultHttpContext())
            .GetRefOriginal(Uri.EscapeDataString(mediaRef.Key), mediaRef.Container, CancellationToken.None);
        (await ReadActionResultBytes(rRefOrig)).Should().Equal(refPng);

        var rRefRecipe = await CreateController(new DefaultHttpContext())
            .GetRefWithSeed(Uri.EscapeDataString(mediaRef.Key), "startup-card", mediaRef.Container, CancellationToken.None);
        var renderedBytes = await ReadActionResultBytes(rRefRecipe);
        renderedBytes.Should().NotBeEmpty();

        // Clean up entities & verify GC runs cleanly.
        await scoped.Remove();
        await secondary.Remove();
        await mediaRef.Delete();
    }
}

public sealed class UserProfile : Entity
{
    public string DisplayName { get; set; } = "";
    public MediaRef? Avatar { get; set; }
    public BlobRef? ResumePdf { get; set; }
    public List<BlobRef> Attachments { get; set; } = [];
}

[StorageBinding(Profile = "test", Container = "media")]
public sealed class SiblingBlob : StorageEntity;

[StorageBinding(Profile = "test", Container = "media")]
public sealed class SecondaryMedia : MediaEntity
{
    public string Caption { get; set; } = "";
}
