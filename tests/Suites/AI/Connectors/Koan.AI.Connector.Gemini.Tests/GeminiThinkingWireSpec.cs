using System.Text.Json;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

namespace Koan.AI.Connector.Gemini.Tests;

public sealed class GeminiThinkingWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Theory]
    [InlineData(AiReasoningEffort.Minimal, "MINIMAL")]
    [InlineData(AiReasoningEffort.Low, "LOW")]
    [InlineData(AiReasoningEffort.Medium, "MEDIUM")]
    [InlineData(AiReasoningEffort.High, "HIGH")]
    [InlineData(AiReasoningEffort.Max, "HIGH")]
    public async Task Gemini_3_maps_Effort_to_thinkingConfig_thinkingLevel(AiReasoningEffort effort, string expectedLevel)
    {
        _server.Enqueue(AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1, "gemini-3-flash-preview")));
        using var adapter = GeminiWire.Adapter(_server, GeminiWire.NoRetry(), TimeProvider.System);

        await adapter.Chat(new AiChatRequest
        {
            Model = "gemini-3-flash-preview",
            Messages = [new AiMessage("user", "Think")],
            Options = new AiPromptOptions { Effort = effort, Temperature = 0.4 }
        }, TestContext.Current.CancellationToken);

        var config = _server.Exchanges.Should().ContainSingle().Which.RequireJson().GetProperty("generationConfig");
        config.GetProperty("temperature").GetDouble().Should().Be(0.4);
        var thinking = config.GetProperty("thinkingConfig");
        thinking.GetProperty("thinkingLevel").GetString().Should().Be(expectedLevel);
        thinking.TryGetProperty("thinkingBudget", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Gemini_2_5_maps_ThinkingBudgetTokens_and_Effort_to_thinkingBudget()
    {
        _server.Enqueue(AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1)));
        _server.Enqueue(AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1)));
        using var adapter = GeminiWire.Adapter(_server, GeminiWire.NoRetry(), TimeProvider.System);

        await adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-flash",
            Messages = [new AiMessage("user", "Explicit budget")],
            Options = new AiPromptOptions { ThinkingBudgetTokens = 2048, Effort = AiReasoningEffort.High }
        }, TestContext.Current.CancellationToken);

        await adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-pro",
            Messages = [new AiMessage("user", "Effort fallback")],
            Options = new AiPromptOptions { Effort = AiReasoningEffort.Medium }
        }, TestContext.Current.CancellationToken);

        var firstThinking = _server.Exchanges[0].RequireJson()
            .GetProperty("generationConfig").GetProperty("thinkingConfig");
        firstThinking.GetProperty("thinkingBudget").GetInt32().Should().Be(2048);
        firstThinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();

        var secondThinking = _server.Exchanges[1].RequireJson()
            .GetProperty("generationConfig").GetProperty("thinkingConfig");
        secondThinking.GetProperty("thinkingBudget").GetInt32().Should().Be(8192);
        secondThinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();
    }

    [Fact]
    public async Task VendorOptions_thinkingConfig_takes_precedence_over_Effort_and_ThinkingBudgetTokens()
    {
        _server.Enqueue(AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1, "gemini-3-flash-preview")));
        using var adapter = GeminiWire.Adapter(_server, GeminiWire.NoRetry(), TimeProvider.System);

        using var vendorDoc = JsonDocument.Parse("""{"thinkingBudget":512,"includeThoughts":true}""");
        await adapter.Chat(new AiChatRequest
        {
            Model = "gemini-3-flash-preview",
            Messages = [new AiMessage("user", "Override")],
            Options = new AiPromptOptions
            {
                Effort = AiReasoningEffort.High,
                ThinkingBudgetTokens = 4096,
                VendorOptions = new Dictionary<string, JsonElement>
                {
                    ["thinkingConfig"] = vendorDoc.RootElement.Clone()
                }
            }
        }, TestContext.Current.CancellationToken);

        var thinking = _server.Exchanges.Should().ContainSingle().Which.RequireJson()
            .GetProperty("generationConfig").GetProperty("thinkingConfig");
        thinking.GetProperty("thinkingBudget").GetInt32().Should().Be(512);
        thinking.GetProperty("includeThoughts").GetBoolean().Should().BeTrue();
        thinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();
    }
}
