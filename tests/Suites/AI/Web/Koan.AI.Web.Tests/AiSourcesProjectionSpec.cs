using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// <c>GET /ai/sources</c> and <c>POST /ai/sources/select</c>: every documented snapshot field (each source is a composed
/// slot with its node's status; which verbs it serves is the election record), no configured credential anywhere in
/// the payload, per-capability selection that really re-routes the next call, reset, and the 400/404/409 refusals.
/// </summary>
public sealed class AiSourcesProjectionSpec
{
    [Fact]
    public async Task Sources_snapshot_projects_every_documented_field_and_never_a_configured_key()
    {
        var alpha = new StubAiAdapter("alpha", priority: 60);
        var settings = new Dictionary<string, string?>
        {
            // The source's configuration carries a key twice: as a key and inside a connection string.
            ["Koan:Ai:alpha:ApiKey"] = AiWebWire.FakeKey,
            ["ConnectionStrings:alpha"] = $"https://koan:{AiWebWire.FakeKey}@vault.koan.test/v1?api_key={AiWebWire.FakeKey}"
        };
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha],
            configureServices: null,
            settings);
        using var scope = host.Enter();
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using (var select = await client.SendAsync(AiWebWire.Post("/ai/sources/select", """{ "source": "alpha" }"""), ct))
        {
            select.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        using var response = await client.GetAsync("/ai/sources", ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json");
        var text = await response.Content.ReadAsStringAsync(ct);
        text.Should().NotContain(AiWebWire.FakeKey);
        text.Should().NotContain("sk-test", "no key-shaped value reaches the snapshot");
        AiWebWire.HeaderLines(response).Should().NotContain(line => line.Contains(AiWebWire.FakeKey));

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        root.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
            ["activeChatSource", "activeEmbedSource", "activeGlobalSource", "capabilitySelections", "endpoints"],
            "no source imagines, so the image members are null and the wire omits them");
        root.GetProperty("activeChatSource").GetString().Should().Be("alpha");
        root.GetProperty("activeEmbedSource").GetString().Should().Be("alpha");
        root.GetProperty("activeGlobalSource").GetString().Should().Be("alpha");
        var selections = root.GetProperty("capabilitySelections").EnumerateObject()
            .ToDictionary(property => property.Name, property => property.Value.GetString());
        selections.Should().BeEquivalentTo(new Dictionary<string, string?> { ["Chat"] = "alpha", ["Embed"] = "alpha" },
            "a global selection selects every verb the source carries");

        // The sources are the composed slots.
        var endpoints = root.GetProperty("endpoints").EnumerateArray()
            .ToDictionary(endpoint => endpoint.GetProperty("id").GetString()!, endpoint => endpoint);
        endpoints.Keys.Should().BeEquivalentTo(["alpha"]);

        var described = endpoints["alpha"];
        described.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
            ["id", "name", "providerFamily", "transport", "state", "message", "routes", "capabilities", "baselinePriority", "isSelected", "activeFor"],
            "a ready node has no reason or correction, and the wire omits null members");
        described.GetProperty("name").GetString().Should().Be("alpha");
        described.GetProperty("providerFamily").GetString().Should().Be("alpha");
        described.GetProperty("transport").GetString().Should().Be("local");
        described.GetProperty("state").GetString().Should().Be("Ready");
        var route = described.GetProperty("routes").EnumerateArray().Should().ContainSingle().Subject;
        route.EnumerateObject().Select(property => property.Name).Should().Equal(["route"],
            "a source with one route is its node: the route carries no state of its own");
        route.GetProperty("route").GetString().Should().Be(AiWebTestSources.MemberUrl("alpha"));
        Strings(described.GetProperty("capabilities")).Should().Contain([AiCapability.Chat, AiCapability.Embed]);
        described.GetProperty("baselinePriority").GetInt32().Should().Be(60);
        described.GetProperty("isSelected").GetBoolean().Should().BeTrue();
        Strings(described.GetProperty("activeFor")).Should().Equal("Chat", "Embed");
    }

    [Fact]
    public async Task Per_capability_select_reroutes_only_that_capability_until_reset()
    {
        var alpha = new StubAiAdapter("alpha", priority: 60);
        var beta = new StubAiAdapter("beta", priority: 40);
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha, beta],
            configureServices: null,
            settings: null);
        using var scope = host.Enter();
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using (var select = await client.SendAsync(
                   AiWebWire.Post("/ai/sources/select", """{ "source": "beta", "capability": "embed" }"""), ct))
        {
            select.StatusCode.Should().Be(HttpStatusCode.OK);
            var snapshot = await AiWebWire.ReadJson(select, ct);
            snapshot.GetProperty("capabilitySelections").GetProperty("Embed").GetString().Should().Be("beta");
            snapshot.GetProperty("activeEmbedSource").GetString().Should().Be("beta");
            snapshot.GetProperty("activeChatSource").GetString().Should().Be("alpha");
            snapshot.TryGetProperty("activeGlobalSource", out _).Should().BeFalse("no source serves every verb it carries by name");
            var betaEndpoint = snapshot.GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("id").GetString() == "beta");
            betaEndpoint.GetProperty("isSelected").GetBoolean().Should().BeTrue();
            Strings(betaEndpoint.GetProperty("activeFor")).Should().Equal("Embed");
        }

        await Send(client, "/ai/embeddings", """{ "input": ["after select"] }""", ct);
        await Send(client, "/ai/chat", """{ "messages": [ { "role": "user", "content": "after select" } ] }""", ct);

        beta.EmbedRequests.Should().ContainSingle().Which.Model.Should().Be(AiWebTestSources.ModelFor("beta", AiWebTestSources.Embedding));
        alpha.EmbedRequests.Should().BeEmpty();
        alpha.ChatRequests.Should().ContainSingle("chat was not re-pinned");
        beta.ChatRequests.Should().BeEmpty();

        using (var reset = await client.SendAsync(AiWebWire.Post("/ai/sources/select", """{ "reset": true }"""), ct))
        {
            reset.StatusCode.Should().Be(HttpStatusCode.OK);
            var snapshot = await AiWebWire.ReadJson(reset, ct);
            snapshot.GetProperty("capabilitySelections").EnumerateObject().ToArray().Should().BeEmpty();
            snapshot.GetProperty("activeEmbedSource").GetString().Should().Be("alpha");
        }

        await Send(client, "/ai/embeddings", """{ "input": ["after reset"] }""", ct);
        alpha.EmbedRequests.Should().ContainSingle().Which.Input.Should().Equal("after reset");
        beta.EmbedRequests.Should().ContainSingle("reset routed the next embedding back to alpha");
    }

    [Fact]
    public async Task Select_refuses_a_missing_body_or_source_with_400_an_unready_source_with_409_and_an_unregistered_source_with_404()
    {
        var alpha = new StubAiAdapter("alpha", priority: 60);
        var gamma = new StubAiAdapter("gamma", priority: 52, keyed: false);
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            [alpha, gamma],
            configureServices: null,
            settings: null);
        using var scope = host.Enter();
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        foreach (var body in new[] { "null", "" })
        {
            using var refused = await client.SendAsync(AiWebWire.Post("/ai/sources/select", body), ct);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, "body '{0}' carries no request", body);
            refused.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
        }

        foreach (var body in new[] { "{}", """{ "source": "   " }""", """{ "source": null, "reset": false }""" })
        {
            using var refused = await client.SendAsync(AiWebWire.Post("/ai/sources/select", body), ct);
            refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, "body {0} names no source", body);
            refused.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(refused, ct);
            problem.GetProperty("status").GetInt32().Should().Be(400);
            problem.GetProperty("kind").GetString().Should().Be("invalid");
            problem.GetProperty("detail").GetString().Should().Be("Source is required when Reset is false.");
        }

        // Composed, but its node does not serve: known, so 409 unready, with the node's reason and correction.
        using (var unready = await client.SendAsync(AiWebWire.Post("/ai/sources/select", """{ "source": "gamma" }"""), ct))
        {
            unready.StatusCode.Should().Be(HttpStatusCode.Conflict);
            unready.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(unready, ct);
            problem.GetProperty("status").GetInt32().Should().Be(409);
            problem.GetProperty("word").GetString().Should().Be("unready");
            problem.GetProperty("detail").GetString().Should().Be(
                "AI source 'gamma' is Inactive (NotConfigured) and cannot be selected: No credential was found for 'gamma'. " +
                "Provide it through one of: Koan:Ai:gamma:ApiKey.");
            Strings(problem.GetProperty("errors").GetProperty("correction")).Should().Equal("Provide it through one of: Koan:Ai:gamma:ApiKey.");
        }

        foreach (var body in new[] { """{ "source": "ghost" }""", """{ "source": " ghost ", "capability": "chat" }""" })
        {
            using var unknown = await client.SendAsync(AiWebWire.Post("/ai/sources/select", body), ct);
            unknown.StatusCode.Should().Be(HttpStatusCode.NotFound, "body {0} names a source no owner registered", body);
            unknown.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(unknown, ct);
            problem.GetProperty("status").GetInt32().Should().Be(404);
            problem.GetProperty("kind").GetString().Should().Be("absent");
            problem.GetProperty("word").GetString().Should().Be("absent");
            problem.GetProperty("detail").GetString().Should().Be("AI source 'ghost' is not registered.");
            problem.TryGetProperty("errors", out _).Should().BeFalse();
        }

        using (var unsupported = await client.SendAsync(
                   AiWebWire.Post("/ai/sources/select", """{ "source": "alpha", "capability": "imagine" }"""), ct))
        {
            unsupported.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var problem = await AiWebWire.ReadJson(unsupported, ct);
            problem.GetProperty("detail").GetString().Should().StartWith("AI source 'alpha' does not support capability 'Imagine'.");
        }

        // No refusal changed the live selection.
        using var sources = await client.GetAsync("/ai/sources", ct);
        var snapshot = await AiWebWire.ReadJson(sources, ct);
        snapshot.GetProperty("capabilitySelections").EnumerateObject().ToArray().Should().BeEmpty();
        snapshot.TryGetProperty("activeGlobalSource", out _).Should().BeFalse();
        snapshot.GetProperty("activeChatSource").GetString().Should().Be("alpha");
        var gammaEndpoint = snapshot.GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("id").GetString() == "gamma");
        gammaEndpoint.GetProperty("state").GetString().Should().Be("Inactive");
        gammaEndpoint.GetProperty("reason").GetString().Should().Be("NotConfigured");
        gammaEndpoint.GetProperty("correction").GetString().Should().Be("Provide it through one of: Koan:Ai:gamma:ApiKey.");
    }

    private static async Task Send(HttpClient client, string path, string json, CancellationToken ct)
    {
        using var response = await client.SendAsync(AiWebWire.Post(path, json), ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} should succeed", path);
    }

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(item => item.GetString()!).ToArray();
}
