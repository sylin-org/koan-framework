using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Koan.AI.Web.Tests.Support;
using Xunit;

namespace Koan.AI.Web.Tests;

public sealed class AiSourcesWebSpec
{
    [Fact]
    public async Task Sources_and_select_expose_serving_vs_inactive_sources_switch_live_and_return_409_for_a_source_that_cannot_serve()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await AiWebTestHost.Start(
            AiWebTestHost.Test,
            new StubAiAdapter("ollama-local", priority: 60),
            new StubAiAdapter("codex-cli", priority: 31),
            new StubAiAdapter("claude-cli", priority: 32, keyed: false));
        using var appScope = host.Enter();
        using var client = host.CreateClient();

        // 1. GET /ai/sources shows serving and inactive sources, each with its node's state and correction
        using var initialResponse = await client.GetAsync("/ai/sources", ct);
        initialResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await initialResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            root.GetProperty("activeChatSource").GetString().Should().Be("ollama-local");

            var endpoints = root.GetProperty("endpoints").EnumerateArray().ToDictionary(
                e => e.GetProperty("id").GetString()!,
                e => e);

            endpoints.Should().ContainKeys("ollama-local", "codex-cli", "claude-cli");
            endpoints["ollama-local"].GetProperty("state").GetString().Should().Be("Ready");
            endpoints["codex-cli"].GetProperty("state").GetString().Should().Be("Ready");

            var inactive = endpoints["claude-cli"];
            inactive.GetProperty("state").GetString().Should().Be("Inactive");
            inactive.GetProperty("reason").GetString().Should().Be("NotConfigured");
            inactive.GetProperty("correction").GetString().Should().Contain("Koan:Ai:claude-cli:ApiKey");
        }

        // 2. POST /ai/sources/select for a source whose node does not serve returns 409 Conflict with its correction
        using var conflictResponse = await client.PostAsJsonAsync("/ai/sources/select", new { source = "claude-cli" }, ct);
        conflictResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        conflictResponse.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using (var doc = JsonDocument.Parse(await conflictResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            root.GetProperty("status").GetInt32().Should().Be(409);
            root.GetProperty("word").GetString().Should().Be("unready");
            root.GetProperty("detail").GetString().Should().Contain("Koan:Ai:claude-cli:ApiKey");
            root.GetProperty("errors").GetProperty("correction")[0].GetString().Should().Contain("Koan:Ai:claude-cli:ApiKey");
        }

        // 3. POST /ai/sources/select switches live runtime selection to codex-cli
        using var selectResponse = await client.PostAsJsonAsync("/ai/sources/select", new { source = "codex-cli" }, ct);
        selectResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await selectResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            root.GetProperty("activeChatSource").GetString().Should().Be("codex-cli");
            var codex = root.GetProperty("endpoints").EnumerateArray()
                .Single(e => e.GetProperty("id").GetString() == "codex-cli");
            codex.GetProperty("isSelected").GetBoolean().Should().BeTrue();
            codex.GetProperty("baselinePriority").GetInt32().Should().Be(31);
        }

        // 4. POST /ai/sources/select { reset = true } restores the composed election
        using var resetResponse = await client.PostAsJsonAsync("/ai/sources/select", new { reset = true }, ct);
        resetResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await resetResponse.Content.ReadAsStringAsync(ct)))
        {
            var root = doc.RootElement;
            root.GetProperty("activeChatSource").GetString().Should().Be("ollama-local");
            var codex = root.GetProperty("endpoints").EnumerateArray()
                .Single(e => e.GetProperty("id").GetString() == "codex-cli");
            codex.GetProperty("isSelected").GetBoolean().Should().BeFalse();
        }
    }
}
