using System.Text.Json;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Catalog;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.AI.Connector.OpenAI.Tests.Support;

namespace Koan.AI.Connector.OpenAI.Tests;

public sealed class OpenAiReasoningAndSamplingWireSpec : IAsyncLifetime
{
    private const string ChatOk =
        """{"id":"chatcmpl_1","model":"gpt-4.1-mini","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""";

    private AiWireServer _server = null!;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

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
        using var node = await Adapter();

        await node.Adapter.Chat(new AiChatRequest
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
        using var node = await Adapter();

        await node.Adapter.Chat(new AiChatRequest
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
        using var node = await Adapter();

        await node.Adapter.Chat(new AiChatRequest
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

    [Fact]
    public async Task Layer_drops_disallowed_sampling_on_public_chat_and_records_it_on_the_step()
    {
        _server.Handle(static e => e.Method == "GET" && e.Path == "/v1/models", _ => AiWireResponse.Json(
            """{"data":[{"id":"o3-mini","owned_by":"openai"}]}"""));
        var settings = OpenAiWireProfile.Instance.HostSettings(_server);
        settings["Koan:Ai:OpenAI:DefaultModel"] = "o3-mini";
        await using var host = await AiWireHost.Start(settings, TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(
            """{"id":"chatcmpl_1","model":"o3-mini","choices":[{"index":0,"message":{"role":"assistant","content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1}}"""));

        var options = new ChatOptions { Source = "openai", Temperature = 0.6, TopP = 0.9 };
        var result = await Ai.Traced(() => Ai.ChatResult("reason carefully", options, TestContext.Current.CancellationToken));

        result.Value.Text.Should().Be("ok");
        result.Receipt.Steps.Should().ContainSingle().Which.Note.Should().Be("Dropped sampling fields: temperature, top_p");
        options.Temperature.Should().Be(0.6);
        var body = _server.Exchanges.Single(e => e.Method == "POST").RequireJson();
        body.TryGetProperty("temperature", out _).Should().BeFalse();
        body.TryGetProperty("top_p", out _).Should().BeFalse();
    }

    private Task<WireNode<OpenAiAdapter>> Adapter()
    {
        var options = new OpenAiOptions { ApiKey = "sk-test-not-a-real-key-0001", BaseUrl = _server.BaseUrl, DefaultModel = "gpt-4.1-mini" };
        return WireNode.Ready(graph => new OpenAiAdapter(options, new AiRetryOptions { Enabled = false }, graph));
    }

    private static JsonElement ParseJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
