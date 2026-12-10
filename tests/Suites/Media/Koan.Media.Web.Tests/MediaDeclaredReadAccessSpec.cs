using System.Security.Claims;
using AwesomeAssertions;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Media.Web.Controllers;
using Koan.Media.Web.Options;
using Koan.Storage;
using Koan.Storage.Abstractions;
using Koan.Storage.Model;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Xunit;

namespace Koan.Media.Web.Tests;

/// <summary>
/// SEC-0043 (2026-12-09 note): media delivery is a capability surface bounded by tenant, except for a media Entity that
/// declares a read restriction. That Entity is served, in its original and in its derivations, only to a caller the entity
/// gate admits to read the row, a refusal answers as an unknown id, and the response is private.
/// </summary>
[Collection("media-web")]
public sealed class MediaDeclaredReadAccessSpec(MediaWebHostFixture fixture)
{
    private static ClaimsPrincipal Anonymous() => new(new ClaimsIdentity());

    private static ClaimsPrincipal Staff()
        => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "sam"), new Claim(ClaimTypes.Role, "staff")], "test"));

    private static ClaimsPrincipal Outsider()
        => new(new ClaimsIdentity([new Claim(ClaimTypes.Name, "olive")], "test"));

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.SteelBlue);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private sealed class Request(IServiceScope scope, IHttpContextAccessor accessor, DefaultHttpContext http, MediaController controller) : IDisposable
    {
        public DefaultHttpContext Http => http;
        public MediaController Controller => controller;
        public string CacheControl => http.Response.Headers.CacheControl.ToString();

        public void Dispose()
        {
            accessor.HttpContext = null;
            scope.Dispose();
        }
    }

    // One HTTP request as the given caller: the controller, its service scope and the ambient request all belong to it.
    private Request As(ClaimsPrincipal caller, string query = "")
    {
        var scope = fixture.Host.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = caller };
        http.Request.Method = HttpMethods.Get;
        http.Request.QueryString = new QueryString(query);
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = http;
        var controller = ActivatorUtilities.CreateInstance<MediaController>(scope.ServiceProvider);
        controller.ControllerContext = new ControllerContext { HttpContext = http };
        return new Request(scope, accessor, http, controller);
    }

    private static async Task<int> Status(IActionResult result)
    {
        if (result is FileStreamResult stream) await stream.FileStream.DisposeAsync();
        return result switch
        {
            FileResult => StatusCodes.Status200OK,
            IStatusCodeActionResult { StatusCode: { } code } => code,
            _ => 0,
        };
    }

    private static string Stamp() => Guid.NewGuid().ToString("n")[..8];

    [Fact(DisplayName = "An unrestricted media Entity is served to an anonymous caller with the configured Cache-Control")]
    public async Task Unrestricted_media_is_served_as_before()
    {
        var media = await ScopedMedia.Upload(new MemoryStream(Png(24, 16)), $"open-{Stamp()}.png", "image/png");
        var expected = fixture.Host.Services.GetRequiredService<IOptions<MediaWebOptions>>().Value.DefaultCacheControl;

        using var request = As(Anonymous());
        var result = await request.Controller.GetOriginal(media.Id, TestContext.Current.CancellationToken, nameof(ScopedMedia));

        (await Status(result)).Should().Be(StatusCodes.Status200OK);
        request.CacheControl.Should().Be(expected);
    }

    [Fact(DisplayName = "A media Entity with a declared read restriction is refused to a forbidden caller as an unknown id, original and derivation")]
    public async Task Restricted_media_is_refused_to_a_forbidden_caller_as_an_unknown_id()
    {
        var media = await StaffMedia.Upload(new MemoryStream(Png(24, 16)), $"staff-{Stamp()}.png", "image/png");

        int unknown;
        using (var request = As(Anonymous()))
            unknown = await Status(await request.Controller.GetOriginal("no-such-id-" + Stamp(), TestContext.Current.CancellationToken, nameof(StaffMedia)));
        unknown.Should().Be(StatusCodes.Status404NotFound);

        foreach (var caller in new[] { Anonymous(), Outsider() })
        {
            using (var request = As(caller))
                (await Status(await request.Controller.GetOriginal(media.Id, TestContext.Current.CancellationToken, nameof(StaffMedia))))
                    .Should().Be(unknown, "a refused original answers as an unknown id");

            using (var request = As(caller, "?w=12"))
                (await Status(await request.Controller.GetWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                    .Should().Be(unknown, "a refused derivation answers as an unknown id");

            using (var request = As(caller))
                (await Status(await request.Controller.GetFromNamedSource(nameof(StaffMedia), media.Id, TestContext.Current.CancellationToken)))
                    .Should().Be(unknown, "the named source route answers as an unknown id");
        }
    }

    [Fact(DisplayName = "The same restricted Entity is served to an allowed caller with a private Cache-Control")]
    public async Task Restricted_media_is_served_to_an_allowed_caller_privately()
    {
        var media = await StaffMedia.Upload(new MemoryStream(Png(24, 16)), $"staff-{Stamp()}.png", "image/png");

        using (var request = As(Staff()))
        {
            (await Status(await request.Controller.GetOriginal(media.Id, TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status200OK);
            request.CacheControl.Should().StartWith("private").And.NotContain("public").And.Contain("max-age=3600");
        }

        using (var request = As(Staff(), "?w=12"))
        {
            (await Status(await request.Controller.GetWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status200OK);
            request.CacheControl.Should().StartWith("private").And.NotContain("public");
        }
    }

    [Fact(DisplayName = "A forbidden caller cannot get a derivation an allowed caller already caused to be cached")]
    public async Task A_cached_derivation_does_not_bypass_the_read_restriction()
    {
        var media = await StaffMedia.Upload(new MemoryStream(Png(24, 16)), $"staff-{Stamp()}.png", "image/png");

        using (var request = As(Staff(), "?w=10"))
        {
            (await Status(await request.Controller.GetWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status200OK);
            request.Http.Response.Headers["X-Koan-Media-FromCache"].ToString().Should().Be("miss");
        }

        using (var request = As(Staff(), "?w=10"))
        {
            (await Status(await request.Controller.GetWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status200OK);
            request.Http.Response.Headers["X-Koan-Media-FromCache"].ToString().Should().Be("hit", "the allowed caller's derivation is cached");
        }

        foreach (var caller in new[] { Anonymous(), Outsider() })
        {
            using var request = As(caller, "?w=10");
            (await Status(await request.Controller.GetWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status404NotFound);
            request.Http.Response.Headers.ContainsKey("X-Koan-Media-FromCache").Should().BeFalse();

            using var head = As(caller, "?w=10");
            head.Http.Request.Method = HttpMethods.Head;
            (await Status(await head.Controller.HeadWithSeed(media.Id, "png", TestContext.Current.CancellationToken, nameof(StaffMedia))))
                .Should().Be(StatusCodes.Status404NotFound);
        }
    }
}

/// <summary>A media Entity whose read is restricted to staff. It declares no classified or secret member.</summary>
[Access(read: "is:staff")]
[StorageBinding(Profile = "test", Container = "media")]
public sealed class StaffMedia : MediaEntity;
