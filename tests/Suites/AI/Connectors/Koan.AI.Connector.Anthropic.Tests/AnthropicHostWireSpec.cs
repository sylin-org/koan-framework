using Koan.Core.Failures;
using Koan.AI.Resilience;
using System.Text.Json;
using Koan.AI.Connector.Anthropic.Tests.Fixtures;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Facade-level cells: a real <c>AddKoan()</c> host whose Anthropic Cloud provider is pointed at the loopback wire
/// server purely by configuration, driven through <c>Ai.ChatResult</c>, <c>Ai.Chat&lt;T&gt;</c>, <c>Ai.Stream</c>,
/// and the real <c>AiAgentRunner</c> tool loop.
/// </summary>
public sealed class AnthropicHostWireSpec : IAsyncLifetime
{
    private const string ProviderId = "anthropic";

    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task Without_a_key_the_provider_stays_inactive_with_an_unavailable_descriptor_and_no_network()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        // Not pinned by the switchboard: an unkeyed source that nothing names stays unused.
        var settings = AnthropicWire.HostSettings(_server, apiKey: null);
        settings.Remove("Koan:Providers:Ai");
        await using var host = await AiWireHost.Start(settings, TestContext.Current.CancellationToken);

        host.Get<IAiSourceRegistry>().TryGetSource(ProviderId, out _).Should().BeFalse();
        var descriptor = host.Get<IAiEndpointCatalog>().Get(ProviderId);
        descriptor.Should().NotBeNull();
        descriptor!.State.Should().Be(AiEndpointState.Unauthenticated);
        descriptor.Transport.Should().Be("cloud");
        descriptor.SetupHint.Should().Contain("ANTHROPIC_API_KEY").And.Contain("Koan:Ai:Anthropic:ApiKey");
        AnthropicWire.MessagesRequests(_server).Should().BeEmpty("activation never calls the provider");
    }

    [Fact]
    public async Task A_configured_key_activates_the_source_and_descriptor_and_routes_Ai_ChatResult_by_source()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        await using var host = await AiWireHost.Start(AnthropicWire.HostSettings(_server, AnthropicWire.FakeKey), TestContext.Current.CancellationToken);
        using var scope = host.Enter();

        var source = host.Get<IAiSourceRegistry>().GetSource(ProviderId);
        source.Should().NotBeNull();
        source!.Members.Should().ContainSingle().Which.ConnectionString.Should().Be(_server.BaseUrl);
        source.Capabilities.Keys.Should().Contain("Chat").And.NotContain("Embedding");

        var descriptor = host.Get<IAiEndpointCatalog>().Get(ProviderId);
        descriptor!.State.Should().Be(AiEndpointState.Functional);
        descriptor.Transport.Should().Be("cloud");
        descriptor.Capabilities.Should().Contain(AiCapability.Chat).And.NotContain(AiCapability.Embed);

        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("Routed by source.", 11, 4)));

        var result = await Ai.ChatResult(
            "Say hello.",
            new ChatOptions { Source = ProviderId, MaxTokens = 32, SystemPrompt = "Be brief." },
            TestContext.Current.CancellationToken);

        result.Text.Should().Be("Routed by source.");
        result.AdapterId.Should().Be(ProviderId);
        result.TokensIn.Should().Be(11);
        result.TokensOut.Should().Be(4);

        var exchange = AnthropicWire.MessagesRequests(_server).Should().ContainSingle().Which;
        exchange.Header("x-api-key").Should().Be(AnthropicWire.FakeKey);
        exchange.Header("anthropic-version").Should().Be(AnthropicWire.ApiVersion);
        var body = exchange.RequireJson();
        body.GetProperty("model").GetString().Should().Be(AnthropicWire.Model);
        body.GetProperty("max_tokens").GetInt32().Should().Be(32);
        body.GetProperty("system")[0].GetProperty("text").GetString().Should().Be("Be brief.");
        var turn = body.GetProperty("messages").EnumerateArray().Should().ContainSingle().Which;
        turn.GetProperty("role").GetString().Should().Be("user");
        turn.GetProperty("content")[0].GetProperty("text").GetString().Should().Be("Say hello.");
    }

    [Fact]
    public async Task An_environment_key_activates_the_provider_and_is_sent_as_x_api_key()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, AnthropicWire.FakeEnvKey);
        await using var host = await AiWireHost.Start(AnthropicWire.HostSettings(_server, apiKey: null), TestContext.Current.CancellationToken);
        using var scope = host.Enter();

        host.Get<IAiEndpointCatalog>().Get(ProviderId)!.State.Should().Be(AiEndpointState.Functional);
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("env ok", 1, 1)));

        var text = await Ai.Chat("hi", TestContext.Current.CancellationToken);

        text.Should().Be("env ok");
        AnthropicWire.MessagesRequests(_server).Should().ContainSingle().Which
            .Header("x-api-key").Should().Be(AnthropicWire.FakeEnvKey);
    }

    [Fact]
    public async Task Ai_Chat_of_T_puts_native_output_config_format_on_the_wire_and_returns_the_typed_value()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        await using var host = await AiWireHost.Start(AnthropicWire.HostSettings(_server, AnthropicWire.FakeKey), TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json("""
            {
              "id": "msg_struct",
              "type": "message",
              "role": "assistant",
              "model": "claude-wire-test-model",
              "content": [
                { "type": "text", "text": "{\"carrier\":\"Koan Freight\",\"days\":3}" }
              ],
              "stop_reason": "end_turn",
              "usage": { "input_tokens": 30, "output_tokens": 12 }
            }
            """));

        var quote = await Ai.Chat<ShippingQuote>("Quote shipping for one parcel.", TestContext.Current.CancellationToken);

        quote.Should().Be(new ShippingQuote("Koan Freight", 3));
        var body = AnthropicWire.MessagesRequests(_server).Should().ContainSingle().Which.RequireJson();
        body.TryGetProperty("tool_choice", out _).Should().BeFalse("structured output no longer forces a tool");
        body.TryGetProperty("tools", out _).Should().BeFalse("structured output no longer synthesizes a tool");
        var format = body.GetProperty("output_config").GetProperty("format");
        format.GetProperty("type").GetString().Should().Be("json_schema");
        var schema = format.GetProperty("schema");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        var properties = schema.GetProperty("properties");
        properties.TryGetProperty("carrier", out _).Should().BeTrue();
        properties.TryGetProperty("days", out _).Should().BeTrue();
    }

    [Fact]
    public async Task Ai_Chat_of_T_surfaces_a_refusal_as_a_corrective_failure_instead_of_a_value()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        await using var host = await AiWireHost.Start(AnthropicWire.HostSettings(_server, AnthropicWire.FakeKey), TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json("""
            {
              "id": "msg_refused",
              "type": "message",
              "role": "assistant",
              "model": "claude-wire-test-model",
              "content": [ { "type": "text", "text": "{\"carrier\":\"Koan Freight\",\"days\":3}" } ],
              "stop_reason": "refusal",
              "usage": { "input_tokens": 30, "output_tokens": 4 }
            }
            """));

        var act = () => Ai.Chat<ShippingQuote>("Quote shipping for one parcel.", TestContext.Current.CancellationToken);

        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Meaning.FamilyKind.Should().Be(AiFailureKind.Refused);
        failure.NativeCode.Should().Be("refusal");
        failure.NodeId.Should().Be("ai:anthropic");
        failure.Message.Should().NotContain("Koan Freight", "the message never carries the model's text");
    }

    [Fact]
    public async Task Agent_tool_loop_round_trips_tool_use_and_coalesced_tool_results_through_the_real_runner()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        var tools = new ForecastToolProvider();
        await using var host = await AiWireHost.Start(
            AnthropicWire.HostSettings(_server, AnthropicWire.FakeKey),
            AiWireHost.DefaultEnvironment,
            services => services.AddSingleton<IAiToolProvider>(tools),
            TestContext.Current.CancellationToken);
        using var scope = host.Enter();

        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json("""
            {
              "id": "msg_t1",
              "type": "message",
              "role": "assistant",
              "model": "claude-wire-test-model",
              "content": [
                { "type": "text", "text": "Checking both cities." },
                { "type": "tool_use", "id": "toolu_a", "name": "get_forecast", "input": { "city": "Tokyo" } },
                { "type": "tool_use", "id": "toolu_b", "name": "get_forecast", "input": { "city": "Osaka" } }
              ],
              "stop_reason": "tool_use",
              "usage": { "input_tokens": 40, "output_tokens": 30 }
            }
            """));
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath,
            AiWireResponse.Json(AnthropicWire.TextMessage("Tokyo is sunny; Osaka has rain.", 80, 12)));

        var answer = await AiAgent.Run(typeof(ForecastAgent), "Weather in Tokyo and Osaka?", null, TestContext.Current.CancellationToken);

        answer.Should().Be("Tokyo is sunny; Osaka has rain.");
        tools.Calls.Select(static c => c.Name).Should().Equal(ForecastToolset.ToolName, ForecastToolset.ToolName);
        tools.Calls.Select(static c => CityOf(c.ArgumentsJson)).Should().Equal("Tokyo", "Osaka");

        var sends = AnthropicWire.MessagesRequests(_server);
        sends.Should().HaveCount(2);

        var first = sends[0].RequireJson();
        first.GetProperty("system")[0].GetProperty("text").GetString().Should().Be(ForecastAgent.SystemPrompt);
        var declared = first.GetProperty("tools").EnumerateArray().Should().ContainSingle().Which;
        declared.GetProperty("name").GetString().Should().Be(ForecastToolset.ToolName);
        declared.GetProperty("input_schema").GetProperty("required")[0].GetString().Should().Be("city");
        first.TryGetProperty("tool_choice", out _).Should().BeFalse("the adapter never forces a tool");
        first.GetProperty("messages").GetArrayLength().Should().Be(1);

        var second = sends[1].RequireJson();
        second.GetProperty("tools").GetArrayLength().Should().Be(1, "tools stay declared on every step");
        var turns = second.GetProperty("messages").EnumerateArray().ToArray();
        turns.Select(static t => t.GetProperty("role").GetString()).Should().Equal("user", "assistant", "user");

        var toolUses = turns[1].GetProperty("content").EnumerateArray()
            .Where(static b => b.GetProperty("type").GetString() == "tool_use")
            .ToArray();
        toolUses.Select(static b => b.GetProperty("id").GetString()).Should().Equal("toolu_a", "toolu_b");
        toolUses.Select(static b => b.GetProperty("name").GetString()).Should().OnlyContain(n => n == ForecastToolset.ToolName);
        toolUses.Select(static b => b.GetProperty("input").GetProperty("city").GetString()).Should().Equal("Tokyo", "Osaka");

        // Both tool messages are coalesced into ONE user turn of tool_result blocks, matched by tool_use_id.
        var results = turns[2].GetProperty("content").EnumerateArray().ToArray();
        results.Select(static b => b.GetProperty("type").GetString()).Should().Equal("tool_result", "tool_result");
        results.Select(static b => b.GetProperty("tool_use_id").GetString()).Should().Equal("toolu_a", "toolu_b");
        results.Select(static b => b.GetProperty("content").GetString()).Should().Equal("sunny 24C", "rain 18C");
    }

    [Fact]
    public async Task Ai_Stream_yields_only_the_text_deltas_of_the_Messages_stream()
    {
        using var env = new EnvironmentVariableScope(AnthropicWire.ApiKeyVariable, null);
        await using var host = await AiWireHost.Start(AnthropicWire.HostSettings(_server, AnthropicWire.FakeKey), TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Sse(AnthropicStreamingWireSpec.HelloWireStream()));

        var deltas = new List<string>();
        await foreach (var delta in Ai.Stream("Say hello.", TestContext.Current.CancellationToken))
        {
            deltas.Add(delta);
        }

        deltas.Should().Equal("Hel", "lo", " wire");
        AnthropicWire.MessagesRequests(_server).Should().ContainSingle().Which
            .RequireJson().GetProperty("stream").GetBoolean().Should().BeTrue();
    }

    private static string? CityOf(string argumentsJson)
    {
        using var document = JsonDocument.Parse(argumentsJson);
        return document.RootElement.GetProperty("city").GetString();
    }
}
