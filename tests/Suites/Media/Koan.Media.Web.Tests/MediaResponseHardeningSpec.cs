using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Web.Controllers;
using Koan.Media.Web.Routing;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Media.Web.Tests;

/// <summary>
/// Stored bytes never leave the media surface as an active document, a range never exceeds the
/// object, raw-by-key bytes are private unless declared public, and a derived render is bound to the source content it
/// was made from.
/// </summary>
[Collection("media-web")]
public sealed class MediaResponseHardeningSpec(MediaWebHostFixture fixture)
{
    private static string Stamp() => Guid.NewGuid().ToString("n")[..8];

    private IStorageService Storage => fixture.Host.Services.GetRequiredService<IStorageService>();

    // Serves the type the uploader chose, as a stored declared type does: the extension names the hostile type.
    private sealed class DeclaredTypeStorageController : StorageMediaController<ScopedMedia>
    {
        protected override string ResolveContentType(ObjectStat stat, string key) => Path.GetExtension(key).ToLowerInvariant() switch
        {
            ".svg" => "image/svg+xml",
            ".html" => "text/html; charset=utf-8",
            _ => "image/png",
        };
    }

    private static async Task<(FileStreamResult Result, DefaultHttpContext Http)> Get(string key, string? range = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        if (range is not null) http.Request.Headers["Range"] = range;
        var controller = new DeclaredTypeStorageController { ControllerContext = new ControllerContext { HttpContext = http } };
        var result = await controller.Get(key, TestContext.Current.CancellationToken);
        return (result.Should().BeOfType<FileStreamResult>().Subject, http);
    }

    [Fact(DisplayName = "Raw-by-key bytes: html is an octet-stream attachment, svg is sandboxed, a raster stays inline, all nosniff")]
    public async Task Storage_controller_serves_no_active_document()
    {
        var html = await ScopedMedia.Upload(new MemoryStream("<script>1</script>"u8.ToArray()), $"page-{Stamp()}.html", "text/html");
        var svg = await ScopedMedia.Upload(new MemoryStream("<svg onload='1'/>"u8.ToArray()), $"pic-{Stamp()}.svg", "image/svg+xml");
        var png = await ScopedMedia.Upload(new MemoryStream(new byte[] { 1, 2, 3 }), $"pic-{Stamp()}.png", "image/png");

        var (htmlResult, htmlHttp) = await Get(html.Key);
        await htmlResult.FileStream.DisposeAsync();
        htmlResult.ContentType.Should().Be("application/octet-stream");
        htmlHttp.Response.Headers["Content-Disposition"].ToString().Should().StartWith("attachment");
        htmlHttp.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");

        var (svgResult, svgHttp) = await Get(svg.Key);
        await svgResult.FileStream.DisposeAsync();
        svgResult.ContentType.Should().Be("image/svg+xml");
        svgHttp.Response.Headers["Content-Security-Policy"].ToString().Should().Contain("sandbox").And.Contain("default-src 'none'");
        svgHttp.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");

        var (pngResult, pngHttp) = await Get(png.Key);
        await pngResult.FileStream.DisposeAsync();
        pngResult.ContentType.Should().Be("image/png");
        pngHttp.Response.Headers.ContainsKey("Content-Disposition").Should().BeFalse();
        pngHttp.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
    }

    [Fact(DisplayName = "The no-transform ref path serves stored html as an octet-stream attachment")]
    public async Task Media_controller_raw_path_serves_no_active_document()
    {
        var html = await MediaRef.Upload("<script>1</script>"u8.ToArray(), $"page-{Stamp()}.html", "text/html");

        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        var controller = ActivatorUtilities.CreateInstance<MediaController>(fixture.Host.Services);
        controller.ControllerContext = new ControllerContext { HttpContext = http };

        var result = await controller.GetRefOriginal(Uri.EscapeDataString(html.Key), html.Container, TestContext.Current.CancellationToken);

        var file = result.Should().BeOfType<FileStreamResult>().Subject;
        await file.FileStream.DisposeAsync();
        file.ContentType.Should().Be("application/octet-stream");
        http.Response.Headers["Content-Disposition"].ToString().Should().StartWith("attachment");
        http.Response.Headers["X-Content-Type-Options"].ToString().Should().Be("nosniff");
    }

    [Fact(DisplayName = "A range past the end of the object is clamped to the object, so Content-Range and Content-Length describe what is sent")]
    public async Task Range_end_is_clamped_to_the_object()
    {
        var payload = new byte[100];
        var media = await ScopedMedia.Upload(new MemoryStream(payload), $"range-{Stamp()}.png", "image/png");

        var (result, http) = await Get(media.Key, "bytes=0-999999999");
        await result.FileStream.DisposeAsync();

        http.Response.StatusCode.Should().Be(StatusCodes.Status206PartialContent);
        http.Response.Headers["Content-Range"].ToString().Should().Be("bytes 0-99/100");
        http.Response.ContentLength.Should().Be(100);
    }

    [Fact(DisplayName = "A derived render is served only while the ref still holds the content it was made from")]
    public async Task Overwritten_ref_does_not_serve_the_previous_render()
    {
        var refSource = fixture.Host.Services.GetRequiredService<MediaRefSource>();
        var key = $"overwrite-{Stamp()}.png";
        var sourceId = MediaRefSource.EncodeId("media", key);
        var fingerprint = "fp-" + Stamp();

        await Storage.Put("", "media", key, new MemoryStream(new byte[] { 1, 2, 3 }), "image/png", TestContext.Current.CancellationToken);
        await refSource.TryStoreDerivation(sourceId, fingerprint,
            new MediaOutput(new byte[] { 9, 9 }, "image/png", "png", "png", 1, 1, 1, "old"), "card", "1", TestContext.Current.CancellationToken);
        (await refSource.OpenDerivation(sourceId, fingerprint, TestContext.Current.CancellationToken)).Should().NotBeNull();

        await Storage.Put("", "media", key, new MemoryStream(new byte[] { 4, 5, 6, 7, 8 }), "image/png", TestContext.Current.CancellationToken);

        (await refSource.OpenDerivation(sourceId, fingerprint, TestContext.Current.CancellationToken))
            .Should().BeNull("the render was made from the previous content of this key");
        (await refSource.HeadDerivation(sourceId, fingerprint, TestContext.Current.CancellationToken)).Should().BeNull();

        await refSource.TryStoreDerivation(sourceId, fingerprint,
            new MediaOutput(new byte[] { 7, 7, 7 }, "image/png", "png", "png", 1, 1, 1, "new"), "card", "1", TestContext.Current.CancellationToken);
        var fresh = await refSource.OpenDerivation(sourceId, fingerprint, TestContext.Current.CancellationToken);
        fresh.Should().NotBeNull();
        await using (fresh!)
        {
            using var copy = new MemoryStream();
            await fresh.Bytes.CopyToAsync(copy, TestContext.Current.CancellationToken);
            copy.ToArray().Should().Equal(new byte[] { 7, 7, 7 });
        }
    }
}
