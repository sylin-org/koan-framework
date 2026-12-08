using System.Text.Json;
using Koan.AI.Connector.Anthropic.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

namespace Koan.AI.Connector.Anthropic.Tests;

public sealed class AnthropicReasoningAndSamplingWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;
    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);
    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Fact]
    public async Task ThinkingBudgetTokens_and_Effort_map_and_omit_sampling_parameters()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "Reason deeply.")],
            Options = new AiPromptOptions
            {
                Think = true,
                ThinkingBudgetTokens = 2048,
                Effort = AiReasoningEffort.Minimal,
                Temperature = 0.7,
                TopP = 0.9
            }
        }, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        var thinking = body.GetProperty("thinking");
        thinking.GetProperty("type").GetString().Should().Be("enabled");
        thinking.GetProperty("budget_tokens").GetInt32().Should().Be(2048);
        body.GetProperty("output_config").GetProperty("effort").GetString().Should().Be("low");
        body.TryGetProperty("temperature", out _).Should().BeFalse();
        body.TryGetProperty("top_p", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("claude-sonnet-4-6")]
    [InlineData("claude-opus-4-6")]
    [InlineData("claude-haiku-4-6")]
    public async Task Claude_4_6_models_omit_temperature_and_top_p_even_without_thinking(string model)
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest
        {
            Model = model,
            Messages = [new AiMessage("user", "Hello.")],
            Options = new AiPromptOptions
            {
                Effort = AiReasoningEffort.Max,
                Temperature = 0.4,
                TopP = 0.8
            }
        }, TestContext.Current.CancellationToken);

        var body = AnthropicWire.SingleMessages(_server).RequireJson();
        body.GetProperty("output_config").GetProperty("effort").GetString().Should().Be("max");
        body.TryGetProperty("thinking", out _).Should().BeFalse();
        body.TryGetProperty("temperature", out _).Should().BeFalse();
        body.TryGetProperty("top_p", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Think_true_uses_default_budget_and_VendorOptions_wins_on_conflicts()
    {
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        _server.Enqueue(AnthropicWire.Post, AnthropicWire.MessagesPath, AiWireResponse.Json(AnthropicWire.TextMessage("ok", 1, 1)));
        await using var host = await AnthropicHost.Start(_server);
        var adapter = host.Adapter;

        await adapter.Chat(new AiChatRequest
        {
            Model = AnthropicWire.Model,
            Messages = [new AiMessage("user", "First")],
            Options = new AiPromptOptions { Think = true, Temperature = 0.3 }
        }, TestContext.Current.CancellationToken);

        await adapter.Chat(new AiChatRequest
        {
            Model = "claude-sonnet-4-6",
            Messages = [new AiMessage("user", "Second")],
            Options = new AiPromptOptions
            {
                Think = true,
                Effort = AiReasoningEffort.Low,
                VendorOptions = new Dictionary<string, JsonElement>
                {
                    ["thinking"] = ParseJson("""{"type":"enabled","budget_tokens":4096}"""),
                    ["output_config"] = ParseJson("""{"effort":"high"}"""),
                    ["temperature"] = ParseJson("0.5")
                }
            }
        }, TestContext.Current.CancellationToken);

        var first = AnthropicWire.MessagesRequests(_server)[0].RequireJson();
        first.GetProperty("thinking").GetProperty("budget_tokens").GetInt32().Should().Be(1024);
        first.TryGetProperty("temperature", out _).Should().BeFalse();

        var second = AnthropicWire.MessagesRequests(_server)[1].RequireJson();
        second.GetProperty("thinking").GetProperty("budget_tokens").GetInt32().Should().Be(4096);
        second.GetProperty("output_config").GetProperty("effort").GetString().Should().Be("high");
        second.GetProperty("temperature").GetDouble().Should().Be(0.5);
    }

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
