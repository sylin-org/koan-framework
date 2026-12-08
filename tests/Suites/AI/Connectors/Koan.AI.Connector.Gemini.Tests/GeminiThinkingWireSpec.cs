using System.Text.Json;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.Core.Failures;

namespace Koan.AI.Connector.Gemini.Tests;

/// <summary>
/// <c>generationConfig.thinkingConfig</c> with the <c>gemini-3</c> switch, and how vendor options lay over the request:
/// a request member beside <c>generationConfig</c>, every other option inside it, a null removes, and the layer's own
/// keys are refused before anything is sent.
/// </summary>
public sealed class GeminiThinkingWireSpec : IAsyncLifetime
{
    private AiWireServer _server = null!;

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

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
        _server.Enqueue("POST", Generate("gemini-3-flash-preview"), AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1, "gemini-3-flash-preview")));
        await using var host = await GeminiHost.Start(_server, GeminiWire.NoRetry);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-3-flash-preview",
            Messages = [new AiMessage("user", "Think")],
            Options = new AiPromptOptions { Effort = effort, Temperature = 0.4 }
        }, TestContext.Current.CancellationToken);

        var config = GeminiWire.Posts(_server).Should().ContainSingle().Which.RequireJson().GetProperty("generationConfig");
        config.GetProperty("temperature").GetDouble().Should().Be(0.4);
        var thinking = config.GetProperty("thinkingConfig");
        thinking.GetProperty("thinkingLevel").GetString().Should().Be(expectedLevel);
        thinking.TryGetProperty("thinkingBudget", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Gemini_2_5_maps_ThinkingBudgetTokens_and_Effort_to_thinkingBudget()
    {
        _server.Enqueue("POST", Generate("gemini-2.5-flash"), AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1)));
        _server.Enqueue("POST", Generate("gemini-2.5-pro"), AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1)));
        await using var host = await GeminiHost.Start(_server, GeminiWire.NoRetry);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-flash",
            Messages = [new AiMessage("user", "Explicit budget")],
            Options = new AiPromptOptions { ThinkingBudgetTokens = 2048, Effort = AiReasoningEffort.High }
        }, TestContext.Current.CancellationToken);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-pro",
            Messages = [new AiMessage("user", "Effort fallback")],
            Options = new AiPromptOptions { Effort = AiReasoningEffort.Medium }
        }, TestContext.Current.CancellationToken);

        var posts = GeminiWire.Posts(_server);
        var firstThinking = posts[0].RequireJson().GetProperty("generationConfig").GetProperty("thinkingConfig");
        firstThinking.GetProperty("thinkingBudget").GetInt32().Should().Be(2048);
        firstThinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();

        var secondThinking = posts[1].RequireJson().GetProperty("generationConfig").GetProperty("thinkingConfig");
        secondThinking.GetProperty("thinkingBudget").GetInt32().Should().Be(8192);
        secondThinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();
    }

    [Fact]
    public async Task VendorOptions_thinkingConfig_takes_precedence_over_Effort_and_ThinkingBudgetTokens()
    {
        _server.Enqueue("POST", Generate("gemini-3-flash-preview"), AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1, "gemini-3-flash-preview")));
        await using var host = await GeminiHost.Start(_server, GeminiWire.NoRetry);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-3-flash-preview",
            Messages = [new AiMessage("user", "Override")],
            Options = new AiPromptOptions
            {
                Effort = AiReasoningEffort.High,
                ThinkingBudgetTokens = 4096,
                VendorOptions = Vendor("""{"thinkingConfig":{"thinkingBudget":512,"includeThoughts":true}}""")
            }
        }, TestContext.Current.CancellationToken);

        var thinking = GeminiWire.Posts(_server).Should().ContainSingle().Which.RequireJson()
            .GetProperty("generationConfig").GetProperty("thinkingConfig");
        thinking.GetProperty("thinkingBudget").GetInt32().Should().Be(512);
        thinking.GetProperty("includeThoughts").GetBoolean().Should().BeTrue();
        thinking.TryGetProperty("thinkingLevel", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Request_members_lay_beside_generationConfig_others_inside_it_and_null_removes()
    {
        _server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("ok", 1, 1)));
        await using var host = await GeminiHost.Start(_server, GeminiWire.NoRetry);

        await host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-flash",
            Messages = [new AiMessage("user", "Overlay")],
            Options = new AiPromptOptions
            {
                Temperature = 0.3,
                TopP = 0.9,
                VendorOptions = Vendor("""
                    {"safetySettings":[{"category":"HARM_CATEGORY_HARASSMENT","threshold":"BLOCK_NONE"}],
                     "topK":40,"topP":null}
                    """)
            }
        }, TestContext.Current.CancellationToken);

        var body = GeminiWire.Posts(_server).Should().ContainSingle().Which.RequireJson();
        body.GetProperty("safetySettings")[0].GetProperty("threshold").GetString().Should().Be("BLOCK_NONE");
        var config = body.GetProperty("generationConfig");
        config.GetProperty("topK").GetInt32().Should().Be(40);
        config.GetProperty("temperature").GetDouble().Should().Be(0.3);
        config.TryGetProperty("topP", out _).Should().BeFalse("a null vendor option removes the mapped value");
        config.TryGetProperty("safetySettings", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("model")]
    [InlineData("stream")]
    public async Task A_vendor_option_naming_a_key_koan_sets_is_refused_before_anything_is_sent(string key)
    {
        await using var host = await GeminiHost.Start(_server, GeminiWire.NoRetry);

        var act = () => host.Adapter.Chat(new AiChatRequest
        {
            Model = "gemini-2.5-flash",
            Messages = [new AiMessage("user", "Override")],
            Options = new AiPromptOptions { VendorOptions = Vendor($$"""{"{{key}}":"other"}""") }
        }, TestContext.Current.CancellationToken);

        (await act.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        GeminiWire.Posts(_server).Should().BeEmpty();
    }

    private static string Generate(string model) => $"/v1beta/models/{model}:generateContent";

    private static Dictionary<string, JsonElement> Vendor(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateObject().ToDictionary(static p => p.Name, static p => p.Value.Clone());
    }
}
