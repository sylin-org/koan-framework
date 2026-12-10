using System.Text;
using AwesomeAssertions;
using Koan.Media.Web.Controllers;
using Koan.Storage.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Media.Web.Tests;

[Collection("media-web")]
public sealed class MediaRefContainerReachSpec(MediaWebHostFixture fixture)
{
    // The ref route serves only objects in the container the host declares for media, never another container of the same profile.
    [Fact(DisplayName = "Ref route does not serve an object stored in a container the host did not declare for media")]
    public async Task Ref_route_refuses_objects_in_a_container_outside_the_media_container()
    {
        var storage = fixture.Host.Services.GetRequiredService<IStorageService>();
        var key = $"secret-{Guid.NewGuid():n}.txt";
        var payload = Encoding.UTF8.GetBytes("private document");

        await storage.Put("", "private-docs", key, new MemoryStream(payload), "text/plain", TestContext.Current.CancellationToken);
        (await storage.Exists("", "private-docs", key, TestContext.Current.CancellationToken)).Should().BeTrue();

        var controller = ActivatorUtilities.CreateInstance<MediaController>(fixture.Host.Services);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };

        var result = await controller.GetRefOriginal(Uri.EscapeDataString(key), "private-docs", TestContext.Current.CancellationToken);

        var servedBytes = result is FileResult;
        servedBytes.Should().BeFalse("the ref route must not serve objects outside the declared media container");
        var status = (result as IStatusCodeActionResult)?.StatusCode ?? (result is NotFoundResult ? 404 : 0);
        status.Should().BeGreaterThanOrEqualTo(400, "an object in another container must be refused");
    }
}
