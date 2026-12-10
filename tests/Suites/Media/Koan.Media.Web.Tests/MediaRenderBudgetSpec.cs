using System.Security.Cryptography;
using AwesomeAssertions;
using Koan.Media.Abstractions.Recipes;
using Koan.Media.Core.Recipes;
using Koan.Media.Web.Controllers;
using Koan.Media.Web.Infrastructure;
using Koan.Media.Web.Options;
using Koan.Media.Web.Routing;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SkiaSharp;
using Xunit;

namespace Koan.Media.Web.Tests;

/// <summary>
/// A burst of distinct variants cannot run more renders at once than the host allows,
/// one source keeps a bounded set of stored variants, and a URL cannot ask for an unbounded overlay stack or font.
/// </summary>
[Collection("media-web")]
public sealed class MediaRenderBudgetSpec(MediaWebHostFixture fixture)
{
    private static string Stamp() => Guid.NewGuid().ToString("n")[..8];

    private static byte[] CreatePngBytes()
    {
        using var bitmap = new SKBitmap(64, 64);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private sealed class FixedMediaSource(byte[] bytes) : IMediaSource
    {
        private readonly string _hash = Convert.ToHexStringLower(SHA256.HashData(bytes));

        public Task<MediaSourceHandle?> Open(string id, CancellationToken ct = default)
            => Task.FromResult<MediaSourceHandle?>(new MediaSourceHandle(
                id, new MemoryStream(bytes, writable: false), _hash, null, "image/png"));
    }

    private static MediaController CreateController(MediaRenderGate gate, DefaultHttpContext http)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new MediaWebOptions { MaxConcurrentRenders = 1 });
        var controller = new MediaController(
            new MediaRecipeRegistry([], options: null, NullLogger<MediaRecipeRegistry>.Instance),
            new FixedMediaSource(CreatePngBytes()),
            options,
            NullLogger<MediaController>.Instance,
            new ServiceCollection().BuildServiceProvider(),
            renderGate: gate);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return controller;
    }

    private static DefaultHttpContext Get(string query)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = HttpMethods.Get;
        http.Request.QueryString = new QueryString(query);
        return http;
    }

    [Fact(DisplayName = "A render that finds every slot busy is refused with 429 and Retry-After, and a free slot renders and is given back")]
    public async Task Renders_are_bounded_by_the_gate()
    {
        var gate = new MediaRenderGate(Microsoft.Extensions.Options.Options.Create(new MediaWebOptions { MaxConcurrentRenders = 1 }));
        gate.TryEnter(out var held).Should().BeTrue();

        var busyHttp = Get("?w=" + 32);
        var busy = await CreateController(gate, busyHttp).GetWithSeed("photo", "png", TestContext.Current.CancellationToken);
        busy.Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        busyHttp.Response.Headers["Retry-After"].ToString().Should().Be("1");

        held.Dispose();

        var freeHttp = Get("?w=" + 33);
        var rendered = await CreateController(gate, freeHttp).GetWithSeed("photo", "png", TestContext.Current.CancellationToken);
        rendered.Should().BeOfType<FileContentResult>();
        freeHttp.Response.Headers["X-Koan-Media-FromCache"].ToString().Should().Be("miss");

        gate.TryEnter(out var again).Should().BeTrue("the render gave its slot back");
        again.Dispose();
    }

    [Fact(DisplayName = "A source keeps at most MaxDerivationsPerSource stored variants; a stored one keeps serving")]
    public async Task Stored_variants_per_source_are_capped()
    {
        var source = new MediaEntitySource<ScopedMedia>(
            options: Microsoft.Extensions.Options.Options.Create(new MediaWebOptions { MaxDerivationsPerSource = 2 }));
        var sourceId = "capped-" + Stamp();
        MediaOutput Output(byte b) => new(new byte[] { b, b }, "image/png", "png", "png", 1, 1, 1, "out-" + b);
        var ct = TestContext.Current.CancellationToken;

        await source.TryStoreDerivation(sourceId, "fp-a", Output(1), null, "1", ct);
        await source.TryStoreDerivation(sourceId, "fp-b", Output(2), null, "1", ct);
        await source.TryStoreDerivation(sourceId, "fp-c", Output(3), null, "1", ct);

        (await source.OpenDerivation(sourceId, "fp-a", ct)).Should().NotBeNull();
        (await source.OpenDerivation(sourceId, "fp-b", ct)).Should().NotBeNull();
        (await source.OpenDerivation(sourceId, "fp-c", ct)).Should().BeNull("the source already holds its cap of variants");

        var otherId = "capped-other-" + Stamp();
        await source.TryStoreDerivation(otherId, "fp-a", Output(4), null, "1", ct);
        (await source.OpenDerivation(otherId, "fp-a", ct)).Should().NotBeNull("the cap is per source");
    }

    [Fact(DisplayName = "A URL carries at most MaxOverlayLayers overlay layers and a bounded font size")]
    public void Overlay_layers_and_font_size_are_bounded()
    {
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < MediaUrlParser.MaxOverlayLayers + 3; i++) query[$"overlay.{i}.id"] = "logo-" + i;

        var parsed = MediaUrlParser.Parse(null, query, adHocAllowed: true, strict: false);
        parsed.Recipe.Steps.OfType<OverlayStep>().SelectMany(step => step.Layers).Should().HaveCount(MediaUrlParser.MaxOverlayLayers);
        parsed.IgnoredParams.Should().HaveCount(3);

        var strict = MediaUrlParser.Parse(null, new Dictionary<string, string>(query, StringComparer.OrdinalIgnoreCase), adHocAllowed: true, strict: true);
        strict.HasRejections.Should().BeTrue();

        var text = MediaUrlParser.Parse(null, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["overlay.0.text"] = "hi",
            ["overlay.0.fontsize"] = (MediaUrlParser.MaxOverlayFontSize + 1).ToString(),
        }, adHocAllowed: true, strict: false);
        var layer = text.Recipe.Steps.OfType<OverlayStep>().SelectMany(step => step.Layers).Single();
        layer.Source.Should().BeOfType<TextOverlaySource>().Which.FontSize.Should().Be(32);
        text.IgnoredParams.Should().ContainSingle();
    }

    [Fact(DisplayName = "The host registers one render gate shared by every request")]
    public void The_gate_is_a_host_singleton()
    {
        var services = fixture.Host.Services;
        var first = services.GetRequiredService<MediaRenderGate>();
        var second = services.GetRequiredService<MediaRenderGate>();
        first.Should().BeSameAs(second);
    }
}
