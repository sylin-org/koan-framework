using System.Net;
using Koan.Media.Core.Tests.Support;
using Koan.Media.Web.Routing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Koan.Media.Core.Recipes;
using Koan.Media.Web.Options;

namespace Koan.Media.Core.Tests.Specs.Routing;

public sealed class MultiSourceControllerRoutingSpec
{
    [Fact]
    public async Task Controller_routes_to_named_sources_query_source_and_composite_fallback()
    {
        var alpha = new InMemoryMediaSource();
        var beta = new InMemoryMediaSource();
        await alpha.AddAsync("id-a", Fixtures.WideJpeg(width: 200, height: 150), "image/jpeg");
        await beta.AddAsync("id-b", Fixtures.WideJpeg(width: 300, height: 200), "image/jpeg");

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();

        builder.Services.AddControllers()
            .AddApplicationPart(typeof(Koan.Media.Web.Controllers.MediaController).Assembly);

        builder.Services.AddSingleton(new MediaSourceRegistration("alpha", typeof(AlphaStub), _ => alpha, isExplicit: true));
        builder.Services.AddSingleton(new MediaSourceRegistration("beta", typeof(BetaStub), _ => beta, isExplicit: true));
        builder.Services.AddSingleton<IMediaSourceResolver, MediaSourceResolver>();
        builder.Services.AddSingleton<IMediaSource, CompositeMediaSource>();
        builder.Services.AddOptions<MediaWebOptions>();
        builder.Services.AddOptions<RecipesOptions>();
        builder.Services.AddSingleton<Koan.Media.Abstractions.Recipes.IMediaRecipeRegistry>(sp =>
            new MediaRecipeRegistry(
                [],
                sp.GetService<IOptionsMonitor<RecipesOptions>>(),
                NullLogger<MediaRecipeRegistry>.Instance));

        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        using var client = app.GetTestClient();

        (await client.GetAsync("/media/id-a")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/media/id-b")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/media/id-a?source=alpha")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/media/id-a?source=beta")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync("/media/source/beta/id-b")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/media/source/beta/id-b/png?w=80")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.GetAsync("/media/source/unknown/id-b")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private sealed class AlphaStub;
    private sealed class BetaStub;
}
