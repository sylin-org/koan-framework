using System.Security.Claims;
using AwesomeAssertions;
using Koan.Data.Core.Model;
using Koan.Media.Web.Controllers;
using Koan.Storage.Model;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using SkiaSharp;
using Xunit;

namespace Koan.Media.Web.Tests;

/// <summary>
/// SEC-0043 (2026-12-09 note): the raw-bytes storage controller is a capability surface bounded by tenant, except for a media
/// Entity that declares a read restriction. That Entity's bytes are served only when the entity gate admits the caller to read
/// the row stored under the key; a refusal answers as an unknown key, and the response is private.
/// </summary>
[Collection("media-web")]
public sealed class StorageMediaDeclaredReadAccessSpec(MediaWebHostFixture fixture)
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

    private static string Stamp() => Guid.NewGuid().ToString("n")[..8];

    private sealed class Request(IServiceScope scope, IHttpContextAccessor accessor, DefaultHttpContext http, ControllerBase controller) : IDisposable
    {
        public DefaultHttpContext Http => http;
        public T Controller<T>() where T : ControllerBase => (T)controller;
        public string CacheControl => http.Response.Headers.CacheControl.ToString();

        public void Dispose()
        {
            accessor.HttpContext = null;
            scope.Dispose();
        }
    }

    // One HTTP request as the given caller: the controller, its service scope and the ambient request all belong to it.
    private Request As<TController>(ClaimsPrincipal caller) where TController : ControllerBase
    {
        var scope = fixture.Host.Services.CreateScope();
        var http = new DefaultHttpContext { RequestServices = scope.ServiceProvider, User = caller };
        http.Request.Method = HttpMethods.Get;
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = http;
        var controller = ActivatorUtilities.CreateInstance<TController>(scope.ServiceProvider);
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

    [Fact(DisplayName = "An unrestricted media Entity's bytes are served by key to an anonymous caller, privately unless the application declares its keys public")]
    public async Task Unrestricted_bytes_are_served_as_before()
    {
        var media = await ScopedMedia.Upload(new MemoryStream(Png(24, 16)), $"open-{Stamp()}.png", "image/png");

        using var request = As<ScopedStorageController>(Anonymous());
        var result = await request.Controller<ScopedStorageController>().Get(media.Key, TestContext.Current.CancellationToken);

        (await Status(result)).Should().Be(StatusCodes.Status200OK);
        request.CacheControl.Should().StartWith("private").And.NotContain("public");
    }

    [Fact(DisplayName = "A media Entity with a declared read restriction answers a forbidden caller 404 for GET and HEAD, as for an unknown key, privately")]
    public async Task Restricted_bytes_are_refused_to_a_forbidden_caller_as_an_unknown_key()
    {
        var media = await StaffMedia.Upload(new MemoryStream(Png(24, 16)), $"staff-{Stamp()}.png", "image/png");

        foreach (var caller in new[] { Anonymous(), Outsider() })
        {
            using (var request = As<StaffStorageController>(caller))
            {
                (await Status(await request.Controller<StaffStorageController>().Get(media.Key, TestContext.Current.CancellationToken)))
                    .Should().Be(StatusCodes.Status404NotFound);
                request.CacheControl.Should().StartWith("private").And.NotContain("public");
                request.Http.Response.ContentType.Should().BeNullOrEmpty("no bytes headers are served to a refused caller");
            }

            using (var request = As<StaffStorageController>(caller))
            {
                request.Http.Request.Method = HttpMethods.Head;
                (await Status(await request.Controller<StaffStorageController>().Head(media.Key, TestContext.Current.CancellationToken)))
                    .Should().Be(StatusCodes.Status404NotFound);
                request.Http.Response.Headers.ETag.ToString().Should().BeEmpty();
            }

            using (var request = As<StaffStorageController>(caller))
            {
                (await Status(await request.Controller<StaffStorageController>().Get("no-such-key-" + Stamp(), TestContext.Current.CancellationToken)))
                    .Should().Be(StatusCodes.Status404NotFound);
                request.CacheControl.Should().StartWith("private");
            }
        }
    }

    [Fact(DisplayName = "The same restricted Entity's bytes are served to an allowed caller with a private Cache-Control")]
    public async Task Restricted_bytes_are_served_to_an_allowed_caller_privately()
    {
        var media = await StaffMedia.Upload(new MemoryStream(Png(24, 16)), $"staff-{Stamp()}.png", "image/png");

        using var request = As<StaffStorageController>(Staff());
        (await Status(await request.Controller<StaffStorageController>().Get(media.Key, TestContext.Current.CancellationToken)))
            .Should().Be(StatusCodes.Status200OK);
        request.CacheControl.Should().StartWith("private").And.NotContain("public").And.Contain("max-age=3600");
    }
}

public sealed class StaffStorageController : StorageMediaController<StaffMedia>;

public sealed class ScopedStorageController : StorageMediaController<ScopedMedia>;
