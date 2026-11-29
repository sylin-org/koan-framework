using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

/// <summary>
/// <c>GET /ai/sources</c> and <c>POST /ai/sources/select</c>: every documented snapshot field, no configured credential
/// anywhere in the payload, per-capability selection that really re-routes the next call, reset, and the 400/404/409
/// refusals.
/// </summary>
public sealed class AiSourcesProjectionSpec
{
    [Fact]
    public async Task Sources_snapshot_projects_every_documented_field_and_never_a_configured_key()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        var settings = new Dictionary<string, string?>
        {
            // An explicitly configured source whose configuration carries a key in three places.
            ["Koan:Ai:Sources:vault:Provider"] = "alpha-ai",
            ["Koan:Ai:Sources:vault:Priority"] = "55",
            ["Koan:Ai:Sources:vault:Capabilities:Chat:Model"] = "vault-chat",
            ["Koan:Ai:Sources:vault:Capabilities:Chat:ApiKey"] = AiWebWire.FakeKey,
            ["Koan:Ai:Sources:vault:alpha-ai:ApiKey"] = AiWebWire.FakeKey,
            ["Koan:Ai:Sources:vault:alpha-ai:Urls:0"] = $"https://koan:{AiWebWire.FakeKey}@vault.koan.test/v1?api_key={AiWebWire.FakeKey}"
        };
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, [alpha], configureServices: null, settings);
        using var scope = host.Enter();
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat, AiWebTestSources.Embedding, AiWebTestSources.Imagine));
        host.AddEndpoint(new AiEndpointDescriptor(
            Id: "alpha",
            Name: "Alpha Cloud",
            ProviderFamily: "alpha",
            Transport: "cloud",
            State: AiEndpointState.Functional,
            Version: "2026.11",
            Capabilities: [AiCapability.Chat, AiCapability.Embed, AiCapability.Imagine],
            BaselinePriority: 60,
            SetupHint: "Set Koan:Ai:Alpha:ApiKey or ALPHA_API_KEY to enable Alpha.",
            Detail: "Endpoint: https://alpha.koan.test"));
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
            "activeChatSource",
            "activeEmbedSource",
            "activeImageSource",
            "activeImagineSource",
            "activeGlobalSource",
            "capabilitySelections",
            "endpoints");
        root.GetProperty("activeChatSource").GetString().Should().Be("alpha");
        root.GetProperty("activeEmbedSource").GetString().Should().Be("alpha");
        root.GetProperty("activeImageSource").GetString().Should().Be("alpha");
        root.GetProperty("activeImagineSource").GetString().Should().Be("alpha");
        root.GetProperty("activeGlobalSource").GetString().Should().Be("alpha");
        root.GetProperty("capabilitySelections").EnumerateObject().ToArray().Should().BeEmpty();

        var endpoints = root.GetProperty("endpoints").EnumerateArray()
            .ToDictionary(endpoint => endpoint.GetProperty("id").GetString()!, endpoint => endpoint);
        endpoints.Keys.Should().BeEquivalentTo("alpha", "vault");

        var described = endpoints["alpha"];
        described.EnumerateObject().Select(property => property.Name).Should().BeEquivalentTo(
            "id", "name", "providerFamily", "transport", "state", "version", "capabilities", "baselinePriority",
            "priority", "isSelected", "activeFor", "setupHint", "detail");
        described.GetProperty("name").GetString().Should().Be("Alpha Cloud");
        described.GetProperty("providerFamily").GetString().Should().Be("alpha");
        described.GetProperty("transport").GetString().Should().Be("cloud");
        described.GetProperty("state").GetString().Should().Be("Functional");
        described.GetProperty("version").GetString().Should().Be("2026.11");
        Strings(described.GetProperty("capabilities")).Should().Equal(AiCapability.Chat, AiCapability.Embed, AiCapability.Imagine);
        described.GetProperty("baselinePriority").GetInt32().Should().Be(60);
        described.GetProperty("priority").GetInt32().Should().Be(95, "a globally selected source is raised to 95");
        described.GetProperty("isSelected").GetBoolean().Should().BeTrue();
        Strings(described.GetProperty("activeFor")).Should().Equal(AiCapability.Chat, AiCapability.Embed, AiCapability.Imagine);
        described.GetProperty("setupHint").GetString().Should().Be("Set Koan:Ai:Alpha:ApiKey or ALPHA_API_KEY to enable Alpha.");
        described.GetProperty("detail").GetString().Should().Be("Endpoint: https://alpha.koan.test");

        // The configured source has no descriptor; the projection derives one from the registry and the adapter.
        var configured = endpoints["vault"];
        configured.GetProperty("name").GetString().Should().Be("vault");
        configured.GetProperty("providerFamily").GetString().Should().Be("alpha-ai");
        configured.GetProperty("transport").GetString().Should().Be("http");
        configured.GetProperty("state").GetString().Should().Be("Functional");
        Strings(configured.GetProperty("capabilities")).Should().Contain(AiCapability.Chat);
        configured.GetProperty("baselinePriority").GetInt32().Should().Be(55);
        configured.GetProperty("priority").GetInt32().Should().Be(55);
        configured.GetProperty("isSelected").GetBoolean().Should().BeFalse();
        Strings(configured.GetProperty("activeFor")).Should().BeEmpty();
        configured.TryGetProperty("version", out _).Should().BeFalse("the wire omits null members");
    }

    [Fact]
    public async Task Per_capability_select_reroutes_only_that_capability_until_reset()
    {
        var alpha = new StubAiAdapter("alpha-ai");
        var beta = new StubAiAdapter("beta-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha, beta);
        using var scope = host.Enter();
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat, AiWebTestSources.Embedding));
        host.AddSource(AiWebTestSources.Create("beta", "beta-ai", 40, AiWebTestSources.Chat, AiWebTestSources.Embedding));
        using var client = host.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using (var select = await client.SendAsync(
                   AiWebWire.Post("/ai/sources/select", """{ "source": "beta", "capability": "embed" }"""), ct))
        {
            select.StatusCode.Should().Be(HttpStatusCode.OK);
            var snapshot = await AiWebWire.ReadJson(select, ct);
            snapshot.GetProperty("capabilitySelections").GetProperty("Embedding").GetString().Should().Be("beta");
            snapshot.GetProperty("activeEmbedSource").GetString().Should().Be("beta");
            snapshot.GetProperty("activeChatSource").GetString().Should().Be("alpha");
            snapshot.TryGetProperty("activeGlobalSource", out _).Should().BeFalse("no global selection was made");
            var betaEndpoint = snapshot.GetProperty("endpoints").EnumerateArray().Single(e => e.GetProperty("id").GetString() == "beta");
            betaEndpoint.GetProperty("isSelected").GetBoolean().Should().BeTrue();
            betaEndpoint.GetProperty("priority").GetInt32().Should().Be(40, "a per-capability selection does not raise priority");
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
        var alpha = new StubAiAdapter("alpha-ai");
        await using var host = await AiWebTestHost.Start(AiWebTestHost.Test, alpha);
        using var scope = host.Enter();
        host.AddSource(AiWebTestSources.Create("alpha", "alpha-ai", 60, AiWebTestSources.Chat));
        host.AddSource(AiWebTestSources.Create("delta", "alpha-ai", 45, AiWebTestSources.Chat) with { IsEnabled = false });
        host.AddEndpoint(new AiEndpointDescriptor(
            Id: "gamma",
            Name: "Gamma Cloud",
            ProviderFamily: "gamma",
            Transport: "cloud",
            State: AiEndpointState.Unauthenticated,
            Version: null,
            Capabilities: [AiCapability.Chat],
            BaselinePriority: 52,
            SetupHint: "Set GAMMA_API_KEY to enable Gamma."));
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

        using (var unready = await client.SendAsync(AiWebWire.Post("/ai/sources/select", """{ "source": "gamma" }"""), ct))
        {
            unready.StatusCode.Should().Be(HttpStatusCode.Conflict);
            unready.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(unready, ct);
            problem.GetProperty("status").GetInt32().Should().Be(409);
            problem.GetProperty("word").GetString().Should().Be("unready");
            problem.GetProperty("detail").GetString().Should().Be("AI source 'gamma' is Unauthenticated. Set GAMMA_API_KEY to enable Gamma.");
            Strings(problem.GetProperty("errors").GetProperty("setupHint")).Should().Equal("Set GAMMA_API_KEY to enable Gamma.");
        }

        // Registered in the source registry but switched off, with no catalog descriptor: known, so still 409 unready.
        using (var disabled = await client.SendAsync(AiWebWire.Post("/ai/sources/select", """{ "source": "delta" }"""), ct))
        {
            disabled.StatusCode.Should().Be(HttpStatusCode.Conflict, "a registered source that cannot serve is unready, not absent");
            disabled.Content.Headers.ContentType?.MediaType.Should().Be(AiWebWire.ProblemMediaType);
            var problem = await AiWebWire.ReadJson(disabled, ct);
            problem.GetProperty("status").GetInt32().Should().Be(409);
            problem.GetProperty("word").GetString().Should().Be("unready");
            problem.GetProperty("detail").GetString().Should().Be("AI source 'delta' is disabled and cannot be selected.");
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
    }

    private static async Task Send(HttpClient client, string path, string json, CancellationToken ct)
    {
        using var response = await client.SendAsync(AiWebWire.Post(path, json), ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, "{0} should succeed", path);
    }

    private static string[] Strings(JsonElement array)
        => array.EnumerateArray().Select(item => item.GetString()!).ToArray();
}
