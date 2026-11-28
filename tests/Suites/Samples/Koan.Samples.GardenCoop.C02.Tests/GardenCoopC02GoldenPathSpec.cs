using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using GardenCoop.Models;
using Koan.Core.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Samples.GardenCoop.C02.Tests;

public sealed class GardenCoopC02GoldenPathSpec(GardenCoopC02Fixture fixture)
    : IClassFixture<GardenCoopC02Fixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public async Task Chapter_two_preserves_the_garden_story_and_adds_local_discovery()
    {
        using var client = fixture.CreateClient();

        var dashboard = await client.GetAsync("/");
        dashboard.StatusCode.Should().Be(HttpStatusCode.OK);
        var dashboardHtml = await dashboard.Content.ReadAsStringAsync();
        dashboardHtml.Should().Contain("Garden Cooperative Journal");
        dashboardHtml.Should().Contain("Find the harvest by meaning");

        var plots = await client.GetFromJsonAsync<Plot[]>("/api/garden/plots", Json);
        var sensors = await client.GetFromJsonAsync<Sensor[]>("/api/garden/sensors", Json);
        var readings = await client.GetFromJsonAsync<Reading[]>("/api/garden/readings", Json);
        var reminders = await client.GetFromJsonAsync<Reminder[]>("/api/garden/reminders", Json);

        plots.Should().HaveCount(3);
        sensors.Should().HaveCount(3);
        readings.Should().HaveCount(3);
        reminders.Should().ContainSingle(reminder => reminder.Status == ReminderStatus.Active);

        var dryPlot = plots!.Single(plot => plot.Name == "Bed 3");
        var drySensor = sensors!.Single(sensor => sensor.PlotId == dryPlot.Id);
        var recovery = new Reading
        {
            SensorSerial = drySensor.Id,
            SoilHumidity = 100,
            TemperatureC = 22,
            SampledAt = DateTimeOffset.UtcNow,
        };

        var recoveryResponse = await client.PostAsJsonAsync("/api/garden/readings", recovery);
        recoveryResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        reminders = await client.GetFromJsonAsync<Reminder[]>("/api/garden/reminders", Json);
        reminders.Should().ContainSingle(reminder =>
            reminder.PlotId == dryPlot.Id && reminder.Status == ReminderStatus.Acknowledged);

        var produce = await client.GetFromJsonAsync<Produce[]>("/api/garden/produce", Json);
        produce.Should().HaveCount(5);

        var hits = await client.GetFromJsonAsync<SemanticSearchHit[]>(
            "/api/garden/produce/search?q=ripe%20red%20tomato&topK=3",
            Json);
        hits.Should().HaveCount(3);
        hits![0].Item.Id.Should().Be("heirloom-tomatoes");
        hits[0].Item.Name.Should().Be("Heirloom Tomatoes");
        hits[0].Score.Should().BeGreaterThan(0.7);

        // Side-by-side [Searchable] FTS5 vs [Embed] semantic proof:
        // Exact words "beefsteak tomatoes" match lexically; indirect concept "pasta sauce" matches semantically only.
        var lexicalDirect = await client.GetFromJsonAsync<LexicalSearchHit[]>(
            "/api/garden/produce/lexical?q=beefsteak%20tomatoes&topK=3",
            Json);
        lexicalDirect.Should().ContainSingle(h => h.Item.Id == "heirloom-tomatoes");

        var lexicalMiss = await client.GetFromJsonAsync<LexicalSearchHit[]>(
            "/api/garden/produce/lexical?q=pasta%20sauce&topK=3",
            Json);
        lexicalMiss.Should().BeEmpty();

        var semanticConcept = await client.GetFromJsonAsync<SemanticSearchHit[]>(
            "/api/garden/produce/search?q=pasta%20sauce&topK=3",
            Json);
        semanticConcept.Should().NotBeNullOrEmpty();
        semanticConcept![0].Item.Id.Should().Be("heirloom-tomatoes");

        using var mcpRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""",
                Encoding.UTF8,
                "application/json")
        };
        mcpRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        mcpRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));

        var mcpResponse = await client.SendAsync(mcpRequest);
        mcpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var mcpJson = await JsonDocument.ParseAsync(await mcpResponse.Content.ReadAsStreamAsync());
        var toolNames = mcpJson.RootElement
            .GetProperty("result")
            .GetProperty("tools")
            .EnumerateArray()
            .Select(tool => tool.GetProperty("name").GetString()!)
            .ToArray();
        toolNames.Should().Contain("produce_semantic_search");

        using var mcpCallRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new
                {
                    jsonrpc = "2.0",
                    id = 2,
                    method = "tools/call",
                    @params = new
                    {
                        name = "produce_semantic_search",
                        arguments = new { query = "ripe red tomato", topK = 2 }
                    }
                }),
                Encoding.UTF8,
                "application/json")
        };
        mcpCallRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("application/json"));
        mcpCallRequest.Headers.Accept.Add(MediaTypeWithQualityHeaderValue.Parse("text/event-stream"));

        var mcpCallResponse = await client.SendAsync(mcpCallRequest);
        mcpCallResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var mcpCallText = await mcpCallResponse.Content.ReadAsStringAsync();
        mcpCallText.Should().Contain("Heirloom Tomatoes");
        mcpCallText.Should().Contain("heirloom-tomatoes");

        using (var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        using (var sseResponse = await client.GetAsync(
            "/api/garden/reminders/stream",
            HttpCompletionOption.ResponseHeadersRead,
            sseCts.Token))
        {
            sseResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            sseResponse.Content.Headers.ContentType?.MediaType.Should().Be("text/event-stream");
        }

        (await client.GetAsync("/health/ready")).StatusCode.Should().Be(HttpStatusCode.OK);

        var factsResponse = await client.GetAsync("/.well-known/Koan/facts");
        factsResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var factsJson = await factsResponse.Content.ReadAsStringAsync();
        factsJson.Should().Contain("Sylin.Koan.AI.Connector.Onnx");
        factsJson.Should().Contain("Sylin.Koan.Data.Vector.Connector.SqliteVec");
        factsJson.Should().NotContain("CollectionFailed");

        var facts = fixture.Services.GetRequiredService<IKoanRuntimeFacts>().Current;
        facts.Complete.Should().BeTrue();
        facts.Facts.Should().Contain(fact =>
            fact.Code == "koan.data.adapter.selected"
            && fact.Subject == "data:default"
            && fact.Summary.Contains("sqlite", StringComparison.OrdinalIgnoreCase));
        facts.Facts.Should().NotContain(fact => fact.State == KoanFactState.CollectionFailed);
    }

    public sealed record SemanticSearchHit(Produce Item, double Score);
    public sealed record LexicalSearchHit(Produce Item, double Score, string? Snippet);
}
