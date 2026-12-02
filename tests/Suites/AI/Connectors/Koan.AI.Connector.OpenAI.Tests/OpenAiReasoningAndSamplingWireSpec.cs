using System.Text.Json;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.OpenAI.Tests;

public sealed class OpenAiReasoningAndSamplingWireSpec : IAsyncLifetime
{
    private const string ChatOk =
        """{"id":"chatcmpl_1","model":"gpt-4.1-mini","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""";

    private AiWireServer _server = null!;

    public async ValueTask InitializeAsync() => _server = await AiWireServer.Start(TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    [Theory]
    [InlineData(AiReasoningEffort.Minimal, "minimal")]
    [InlineData(AiReasoningEffort.Low, "low")]
    [InlineData(AiReasoningEffort.Medium, "medium")]
    [InlineData(AiReasoningEffort.High, "high")]
    [InlineData(AiReasoningEffort.Max, "high")]
    public async Task Effort_maps_to_reasoning_effort_and_omits_sampling_parameters(AiReasoningEffort effort, string expected)
    {
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(ChatOk));
        using var adapter = Adapter();

        await adapter.Chat(new AiChatRequest
        {
            Model = "gpt-5",
            Messages = [new AiMessage("user", "Solve carefully.")],
            Options = new AiPromptOptions { Effort = effort, Temperature = 0.6, TopP = 0.9 }
        }, TestContext.Current.CancellationToken);

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        body.GetProperty("reasoning_effort").GetString().Should().Be(expected);
        body.TryGetProperty("temperature", out _).Should().BeFalse();
        body.TryGetProperty("top_p", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("o1", true)]
    [InlineData("o3-mini", true)]
    [InlineData("o4-mini", true)]
    [InlineData("gpt-4.1-mini", false)]
    public async Task Reasoning_model_families_omit_temperature_and_top_p_without_Effort(string model, bool expectOmitted)
    {
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(ChatOk));
        using var adapter = Adapter();

        await adapter.Chat(new AiChatRequest
        {
            Model = model,
            Messages = [new AiMessage("user", "Hi")],
            Options = new AiPromptOptions { Temperature = 0.25, TopP = 0.95 }
        }, TestContext.Current.CancellationToken);

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        if (expectOmitted)
        {
            body.TryGetProperty("temperature", out _).Should().BeFalse();
            body.TryGetProperty("top_p", out _).Should().BeFalse();
        }
        else
        {
            body.GetProperty("temperature").GetDouble().Should().Be(0.25);
            body.GetProperty("top_p").GetDouble().Should().Be(0.95);
        }
    }

    [Fact]
    public async Task VendorOptions_precedence_is_preserved_for_reasoning_effort_and_temperature()
    {
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(ChatOk));
        using var adapter = Adapter();

        await adapter.Chat(new AiChatRequest
        {
            Model = "o3-mini",
            Messages = [new AiMessage("user", "Hi")],
            Options = new AiPromptOptions
            {
                Effort = AiReasoningEffort.Low,
                VendorOptions = new Dictionary<string, JsonElement>
                {
                    ["reasoning_effort"] = ParseJson("\"high\""),
                    ["temperature"] = ParseJson("0.5")
                }
            }
        }, TestContext.Current.CancellationToken);

        var body = _server.Exchanges.Should().ContainSingle().Which.RequireJson();
        body.GetProperty("reasoning_effort").GetString().Should().Be("high");
        body.GetProperty("temperature").GetDouble().Should().Be(0.5);
    }

    private OpenAiAdapter Adapter()
    {
        var retry = new AiRetryOptions { Enabled = false };
        var http = AiHttpClientFactory.Create(retry, TimeProvider.System, TimeSpan.FromSeconds(30), _server.BaseUri);
        return new OpenAiAdapter(
            http,
            NullLogger<OpenAiAdapter>.Instance,
            new OpenAiOptions { ApiKey = "sk-test-not-a-real-key-0001", BaseUrl = _server.BaseUrl, DefaultModel = "gpt-4.1-mini" },
            retry,
            TimeProvider.System);
    }

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
