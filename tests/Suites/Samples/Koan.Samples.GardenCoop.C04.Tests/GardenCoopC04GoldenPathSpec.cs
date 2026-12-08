using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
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
        using var client = await fixture.CreateAuthenticatedClient("riley", GardenSeeder.RiversideTenantId);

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

        // 3. Declared Reading analytics question runs via AnalyticsController<Reading> and returns Bed 1 (~28.5) & Bed 3 (~17.6).
        var plots = await client.GetFromJsonAsync<Plot[]>("/api/garden/plots", Json, TestContext.Current.CancellationToken);
        var bed1Id = plots!.Single(p => p.Name == "Bed 1").Id;
        var bed3Id = plots!.Single(p => p.Name == "Bed 3").Id;

        var analyticsResponse = await client.GetAsync($"/api/garden/analytics/readings/{Reading.MoistureByPlotQuestion}", TestContext.Current.CancellationToken);
        analyticsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var analyticsDoc = JsonDocument.Parse(await analyticsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            var rows = analyticsDoc.RootElement.GetProperty("rows").EnumerateArray().ToArray();
            rows.Should().HaveCount(2);
            ExtractPlotAverage(rows, bed1Id).Should().BeApproximately(28.5, 0.05);
            ExtractPlotAverage(rows, bed3Id).Should().BeApproximately(17.6, 0.05);
        }

        // 4. GET /ai/sources returns discovered endpoints and POST /ai/sources/select + reset round-trips cleanly.
        var sourcesResponse = await client.GetAsync("/ai/sources", TestContext.Current.CancellationToken);
        sourcesResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        string? selectableSourceId = null;
        string? electedGlobalSource = null;
        using (var sourcesDoc = JsonDocument.Parse(await sourcesResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            sourcesDoc.RootElement.TryGetProperty("activeImagineSource", out _).Should().BeTrue();
            electedGlobalSource = sourcesDoc.RootElement.TryGetProperty("activeGlobalSource", out var elected) &&
                                  elected.ValueKind == JsonValueKind.String ? elected.GetString() : null;
            sourcesDoc.RootElement.TryGetProperty("capabilitySelections", out var capSel).Should().BeTrue();
            capSel.ValueKind.Should().Be(JsonValueKind.Object);
            var endpoints = sourcesDoc.RootElement.GetProperty("endpoints");
            endpoints.ValueKind.Should().Be(JsonValueKind.Array);
            endpoints.GetArrayLength().Should().BeGreaterThan(0);

            // The fixture's own in-memory source, so the round-trip never depends on the CLIs this machine has.
            foreach (var ep in endpoints.EnumerateArray())
            {
                if (ep.GetProperty("id").GetString() == "inmemory-ai" &&
                    ep.GetProperty("state").GetString() == "Ready" &&
                    ep.GetProperty("capabilities").EnumerateArray().Any(c => c.GetString() == "Chat"))
                {
                    selectableSourceId = ep.GetProperty("id").GetString();
                    break;
                }
            }
        }

        selectableSourceId.Should().NotBeNullOrWhiteSpace();
        var selectResponse = await client.PostAsJsonAsync(
            "/ai/sources/select",
            new { source = selectableSourceId },
            TestContext.Current.CancellationToken);
        selectResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var selectedDoc = JsonDocument.Parse(await selectResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            selectedDoc.RootElement.GetProperty("activeGlobalSource").GetString().Should().Be(selectableSourceId);
        }

        var resetResponse = await client.PostAsJsonAsync(
            "/ai/sources/select",
            new { reset = true },
            TestContext.Current.CancellationToken);
        resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var resetDoc = JsonDocument.Parse(await resetResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)))
        {
            // A reset drops the runtime selection: the active source is the elected one again.
            var activeGlobal = resetDoc.RootElement.TryGetProperty("activeGlobalSource", out var active) &&
                               active.ValueKind == JsonValueKind.String ? active.GetString() : null;
            activeGlobal.Should().Be(electedGlobalSource);
            resetDoc.RootElement.GetProperty("capabilitySelections").EnumerateObject().Should().BeEmpty();
        }

        // 4b. POST /api/garden/market/commune-poster renders & saves tenant-isolated commune posters across Riverside and Hilltop.
        var riversidePosterResponse = await client.PostAsJsonAsync(
            "/api/garden/market/commune-poster",
            new
            {
                communeName = "Riverside Co-op",
                tagline = "Saturday Creekside Harvest",
                visualTheme = "Sunlit riverbend community garden market banner, woodblock illustration"
            },
            TestContext.Current.CancellationToken);
        riversidePosterResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var riversidePosterBody = await riversidePosterResponse.Content.ReadFromJsonAsync<CommunePosterResponseDto>(Json, TestContext.Current.CancellationToken);
        riversidePosterBody.Should().NotBeNull();
        riversidePosterBody!.PosterId.Should().NotBeNullOrWhiteSpace();
        riversidePosterBody.Title.Should().Contain("Riverside Co-op");
        riversidePosterBody.Receipt.Steps.Select(s => s.Kind).Should().Contain("Imagine");

        using var hilltopClient = await fixture.CreateAuthenticatedClient("devon", GardenSeeder.HilltopTenantId);
        var hilltopPosterResponse = await hilltopClient.PostAsJsonAsync(
            "/api/garden/market/commune-poster",
            new
            {
                communeName = "Hilltop Co-op",
                tagline = "Terrace Orchard Sunrise Fair",
                visualTheme = "Breezy terraced hilltop orchard harvest fair poster, vintage screenprint"
            },
            TestContext.Current.CancellationToken);
        hilltopPosterResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var hilltopPosterBody = await hilltopPosterResponse.Content.ReadFromJsonAsync<CommunePosterResponseDto>(Json, TestContext.Current.CancellationToken);
        hilltopPosterBody.Should().NotBeNull();
        hilltopPosterBody!.PosterId.Should().NotBeNullOrWhiteSpace();
        hilltopPosterBody.Title.Should().Contain("Hilltop Co-op");
        hilltopPosterBody.Receipt.Steps.Select(s => s.Kind).Should().Contain("Imagine");

        var riversidePostersList = await client.GetFromJsonAsync<List<PosterAssetDto>>("/api/garden/market/posters", Json, TestContext.Current.CancellationToken);
        riversidePostersList.Should().NotBeNull();
        riversidePostersList!.Select(p => p.Id).Should().Contain(riversidePosterBody.PosterId);
        riversidePostersList.Select(p => p.Id).Should().NotContain(hilltopPosterBody.PosterId);

        var hilltopPostersList = await hilltopClient.GetFromJsonAsync<List<PosterAssetDto>>("/api/garden/market/posters", Json, TestContext.Current.CancellationToken);
        hilltopPostersList.Should().NotBeNull();
        hilltopPostersList!.Select(p => p.Id).Should().Contain(hilltopPosterBody.PosterId);
        hilltopPostersList.Select(p => p.Id).Should().NotContain(riversidePosterBody.PosterId);

        // 5. GET /api/garden/market/prepare/heirloom-tomatoes/stream emits live SSE trace events.
        var streamResponse = await client.GetAsync("/api/garden/market/prepare/heirloom-tomatoes/stream", TestContext.Current.CancellationToken);
        streamResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        streamResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");
        var sseText = await streamResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        sseText.Should().Contain("event: step.started");
        sseText.Should().Contain("event: step.completed");
        sseText.Should().Contain("event: completed");

        // 6. MCP tools/list exposes domain-verb & playbook tools, and tools/call reminder_mark_watered acknowledges Bed 3.
        var mcpListRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/list" }),
                Encoding.UTF8,
                "application/json")
        };
        mcpListRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        mcpListRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));
        var mcpListResponse = await client.SendAsync(mcpListRequest, TestContext.Current.CancellationToken);
        mcpListResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var mcpListJson = await mcpListResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        mcpListJson.Should().Contain("reminder_mark_watered");
        mcpListJson.Should().Contain("harvest_listing_studio");

        var activeReminder = (await client.GetFromJsonAsync<Reminder[]>("/api/garden/reminders", Json, TestContext.Current.CancellationToken))!
            .Single(r => r.PlotId == bed3Id && r.Status == ReminderStatus.Active);

        var mcpMarkRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/call",
                    @params = new
                    {
                        name = "reminder_mark_watered",
                        arguments = new { id = activeReminder.Id, notes = "Watered via MCP test" }
                    }
                }),
                Encoding.UTF8,
                "application/json")
        };
        mcpMarkRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        mcpMarkRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));
        var mcpMarkResponse = await client.SendAsync(mcpMarkRequest, TestContext.Current.CancellationToken);
        mcpMarkResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        var updatedReminders = await client.GetFromJsonAsync<Reminder[]>("/api/garden/reminders", Json, TestContext.Current.CancellationToken);
        updatedReminders.Should().ContainSingle(r =>
            r.Id == activeReminder.Id
            && r.Status == ReminderStatus.Acknowledged
            && r.Notes == "Watered via MCP test");

        // 7. GardenSteward multi-turn SessionId persists AiSession inside the active tenant.
        const string stewardSessionId = "steward-golden-session";
        var turn1 = await client.PostAsJsonAsync(
            "/api/garden/market/steward",
            new { prompt = "What produce is ready for Market Day?", sessionId = stewardSessionId },
            TestContext.Current.CancellationToken);
        turn1.StatusCode.Should().Be(HttpStatusCode.OK);

        var turn2 = await client.PostAsJsonAsync(
            "/api/garden/market/steward",
            new { prompt = "Which bed needed watering?", sessionId = stewardSessionId },
            TestContext.Current.CancellationToken);
        turn2.StatusCode.Should().Be(HttpStatusCode.OK);

        using (Tenant.Use(GardenSeeder.RiversideTenantId))
        {
            var session = await AiSession.Get(stewardSessionId, TestContext.Current.CancellationToken);
            session.Should().NotBeNull();
            session!.AgentName.Should().Be(nameof(GardenSteward));
            session.Turns.Should().HaveCount(4);
        }

        using (Tenant.Use(GardenSeeder.HilltopTenantId))
        {
            var hilltopSession = await AiSession.Get(stewardSessionId, TestContext.Current.CancellationToken);
            hilltopSession.Should().BeNull();
        }

        // 8. /.well-known/Koan/facts includes HarvestListingStudio compiled playbook topology with zero CollectionFailed.
        var factsResponse = await client.GetAsync("/.well-known/Koan/facts", TestContext.Current.CancellationToken);
        factsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var factsJson = await factsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        factsJson.Should().Contain("HarvestListingStudio");
        factsJson.Should().Contain("ProducePoster");
        factsJson.Should().Contain("MarketListing");
        factsJson.Should().NotContain("CollectionFailed");

        var facts = fixture.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        facts.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);
    }

    private static double ExtractPlotAverage(JsonElement[] rows, string plotId)
    {
        foreach (var row in rows)
        {
            var values = row.TryGetProperty("values", out var v) ? v : row;
            if (!values.EnumerateObject().Any(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() == plotId))
                continue;

            var metric = values.EnumerateObject().First(p => p.Value.ValueKind == JsonValueKind.Number);
            return metric.Value.GetDouble();
        }

        throw new InvalidOperationException($"Analytics row for plot '{plotId}' not found.");
    }

    private sealed record StewardResponseDto(string Answer, AiReceipt Receipt, string? SessionId = null);
    private sealed record CommunePosterResponseDto(string PosterId, string Title, AiReceipt Receipt);
    private sealed record PosterAssetDto(string Id, string? Title, string? Kind);
}
