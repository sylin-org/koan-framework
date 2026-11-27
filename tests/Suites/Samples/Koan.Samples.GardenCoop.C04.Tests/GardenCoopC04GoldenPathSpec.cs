using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using GardenCoop.Infrastructure;
using GardenCoop.Models;
using Koan.AI;
using Koan.Core.Diagnostics;
using Koan.Data.Core;
using Koan.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Samples.GardenCoop.C04.Tests;

public sealed class GardenCoopC04GoldenPathSpec(GardenCoopC04Fixture fixture)
    : IClassFixture<GardenCoopC04Fixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task Chapter_four_executes_market_day_playbook_steward_agent_media_and_analytics()
    {
        using var client = await fixture.CreateAuthenticatedClientAsync("riley", GardenSeeder.RiversideTenantId);

        // 1. POST /api/garden/market/prepare/heirloom-tomatoes runs HarvestListingStudio, verifies grounding,
        //    saves PosterAsset into Koan.Media, and returns a populated AiReceipt with step trace.
        var prepareResponse = await client.PostAsync("/api/garden/market/prepare/heirloom-tomatoes", content: null);
        prepareResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var tracedPackage = await prepareResponse.Content.ReadFromJsonAsync<AiTraced<HarvestPackage>>(Json);
        tracedPackage.Should().NotBeNull();
        tracedPackage!.Value.Listing.Headline.Should().Be("Sun-Warmed Heirloom Tomatoes");
        tracedPackage.Value.Grounding.Passed.Should().BeTrue();
        tracedPackage.Value.PosterId.Should().NotBeNullOrWhiteSpace();
        tracedPackage.Receipt.Steps.Should().HaveCountGreaterThanOrEqualTo(3);
        tracedPackage.Receipt.Steps.Select(s => s.Kind).Should().Contain("Evaluate");

        using (Tenant.Use(GardenSeeder.RiversideTenantId))
        {
            var savedPoster = await PosterAsset.Get(tracedPackage.Value.PosterId, CancellationToken.None);
            savedPoster.Should().NotBeNull();
            savedPoster!.ContentType.Should().Be("image/png");
        }

        var mediaResponse = await client.GetAsync($"/media/{tracedPackage.Value.PosterId}");
        mediaResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // 2. POST /api/garden/market/steward invokes GardenSteward with governed MCP tool access.
        var stewardResponse = await client.PostAsJsonAsync(
            "/api/garden/market/steward",
            new { prompt = "What produce is ready for Market Day?" });
        stewardResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var stewardBody = await stewardResponse.Content.ReadFromJsonAsync<StewardResponseDto>(Json);
        stewardBody.Should().NotBeNull();
        stewardBody!.Answer.Should().Contain("Heirloom Tomatoes");
        stewardBody.Receipt.Steps.Should().Contain(step => step.Kind == "Tool" && step.Name == "produce_collection");

        // 3. Declared Reading analytics question runs via AnalyticsController<Reading>.
        var analyticsResponse = await client.GetAsync($"/api/garden/analytics/readings/{Reading.MoistureByPlotQuestion}");
        analyticsResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // 4. /.well-known/Koan/facts includes HarvestListingStudio compiled playbook topology with zero CollectionFailed.
        var factsResponse = await client.GetAsync("/.well-known/Koan/facts");
        factsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var factsJson = await factsResponse.Content.ReadAsStringAsync();
        factsJson.Should().Contain("HarvestListingStudio");
        factsJson.Should().Contain("ProducePoster");
        factsJson.Should().Contain("MarketListing");
        factsJson.Should().NotContain("CollectionFailed");

        var facts = fixture.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        facts.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);
    }

    private sealed record StewardResponseDto(string Answer, AiReceipt Receipt);
}
