using System.Text.Json;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Options;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// The <c>Ai</c> facade through a real <c>AddKoan()</c> host whose only AI source is <c>gemini</c>, pointed at the
/// loopback wire server by <c>Koan:Ai:Gemini:BaseUrl</c>. Each cell asserts the request exactly as it crossed the socket
/// and the value the facade returned.
/// </summary>
public sealed class GeminiGenerateContentWireSpec
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02];
    private static readonly byte[] Pdf = "%PDF-1.4 koan"u8.ToArray();

    [Fact]
    public async Task Chat_posts_generateContent_with_the_key_header_systemInstruction_and_generationConfig()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("Hello from Gemini.", 11, 4)));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var result = await Ai.ChatResult("Say hello", new ChatOptions
        {
            SystemPrompt = "Be brief.",
            Temperature = 0.5,
            TopP = 0.75,
            MaxTokens = 32,
            Stop = ["END"]
        }, ct);

        result.Text.Should().Be("Hello from Gemini.");
        result.AdapterId.Should().Be("gemini");
        result.TokensIn.Should().Be(11);
        result.TokensOut.Should().Be(4);

        var exchange = GeminiWire.Posts(server).Should().ContainSingle().Which;
        exchange.Method.Should().Be("POST");
        exchange.Path.Should().Be(GeminiWire.GenerateContentPath);
        exchange.Query.Should().BeEmpty("the key travels in x-goog-api-key, never in the query string");
        exchange.Header(GeminiWire.ApiKeyHeader).Should().Be(GeminiWire.FakeKey);
        exchange.Header("Authorization").Should().BeNull();
        exchange.Header("Content-Type").Should().StartWith("application/json");

        var body = exchange.RequireJson();
        var contents = body.GetProperty("contents");
        contents.GetArrayLength().Should().Be(1, "the system prompt leaves contents for systemInstruction");
        contents[0].GetProperty("role").GetString().Should().Be("user");
        contents[0].GetProperty("parts")[0].GetProperty("text").GetString().Should().Be("Say hello");
        body.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString().Should().Be("Be brief.");

        var config = body.GetProperty("generationConfig");
        config.GetProperty("temperature").GetDouble().Should().Be(0.5);
        config.GetProperty("topP").GetDouble().Should().Be(0.75);
        config.GetProperty("maxOutputTokens").GetInt32().Should().Be(32);
        config.GetProperty("stopSequences").EnumerateArray().Select(static e => e.GetString()).Should().Equal("END");
        body.TryGetProperty("tools", out _).Should().BeFalse();
        server.UnmatchedExchanges.Should().BeEmpty();
    }

    [Fact]
    public async Task Image_and_pdf_attachments_become_inlineData_parts_with_mimeType_and_base64()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("A tiny PNG and a PDF.", 300, 6)));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var text = await Ai.Chat(
            "What did I attach?",
            [new AiAttachment(Png, "image/png", "pixel.png"), new AiAttachment(Pdf, "application/pdf", "doc.pdf")],
            options: null,
            ct);

        text.Should().Be("A tiny PNG and a PDF.");
        var parts = GeminiWire.Posts(server).Should().ContainSingle().Which.RequireJson()
            .GetProperty("contents")[0].GetProperty("parts");
        parts.GetArrayLength().Should().Be(3);
        parts[0].GetProperty("text").GetString().Should().Be("What did I attach?");
        parts[1].GetProperty("inlineData").GetProperty("mimeType").GetString().Should().Be("image/png");
        parts[1].GetProperty("inlineData").GetProperty("data").GetString().Should().Be(Convert.ToBase64String(Png));
        parts[2].GetProperty("inlineData").GetProperty("mimeType").GetString().Should().Be("application/pdf");
        parts[2].GetProperty("inlineData").GetProperty("data").GetString().Should().Be(Convert.ToBase64String(Pdf));
    }

    [Fact]
    public async Task Typed_chat_sends_responseMimeType_and_responseJsonSchema_and_returns_the_typed_value()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            GeminiWire.TextResponse("""{"city":"Lisbon","highC":24}""", 40, 9)));
        await using var host = await AiWireHost.Start(GeminiWire.HostSettings(server), ct);
        using var scope = host.Enter();

        var forecast = await Ai.Chat<GeminiForecast>("Forecast for Lisbon as JSON", ct);

        forecast.Should().Be(new GeminiForecast("Lisbon", 24));
        var config = GeminiWire.Posts(server).Should().ContainSingle().Which.RequireJson().GetProperty("generationConfig");
        config.GetProperty("responseMimeType").GetString().Should().Be("application/json");
        config.TryGetProperty("responseSchema", out _).Should().BeFalse(
            "the adapter sends the JSON Schema as responseJsonSchema, not the OpenAPI-subset responseSchema");

        var schema = config.GetProperty("responseJsonSchema");
        schema.ValueKind.Should().Be(JsonValueKind.Object);
        schema.GetProperty("properties").EnumerateObject().Select(static p => p.Name.ToLowerInvariant())
            .Should().Contain(["city", "highc"]);
    }

    [Fact]
    public async Task Agent_tool_loop_sends_functionDeclarations_then_replays_functionCall_and_functionResponse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json("""
            {
              "candidates": [
                {
                  "content": { "role": "model", "parts": [ { "functionCall": { "name": "get_weather", "args": { "city": "Lisbon" } } } ] },
                  "finishReason": "STOP"
                }
              ],
              "usageMetadata": { "promptTokenCount": 30, "candidatesTokenCount": 5 },
              "modelVersion": "gemini-2.5-flash-001"
            }
            """));
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(
            GeminiWire.TextResponse("It is 21 C in Lisbon.", 45, 8)));

        var tools = new WeatherToolProvider();
        await using var host = await AiWireHost.Start(
            GeminiWire.HostSettings(server),
            AiWireHost.DefaultEnvironment,
            services => services.AddSingleton<IAiToolProvider>(tools),
            ct);
        using var scope = host.Enter();

        var answer = await GeminiWeatherAgent.Ask("What is the weather in Lisbon?", ct: ct);

        answer.Should().Be("It is 21 C in Lisbon.");
        tools.Calls.Should().ContainSingle();
        tools.Calls[0].Name.Should().Be(WeatherToolProvider.ToolName);
        JsonDocument.Parse(tools.Calls[0].ArgumentsJson).RootElement.GetProperty("city").GetString().Should().Be("Lisbon");

        var exchanges = GeminiWire.Posts(server);
        exchanges.Should().HaveCount(2);
        exchanges.Should().OnlyContain(static e => e.Path == GeminiWire.GenerateContentPath && !e.Unmatched);

        var first = exchanges[0].RequireJson();
        first.GetProperty("systemInstruction").GetProperty("parts")[0].GetProperty("text").GetString()
            .Should().Be(GeminiWeatherAgent.Instruction);
        var declaration = first.GetProperty("tools")[0].GetProperty("functionDeclarations")[0];
        declaration.GetProperty("name").GetString().Should().Be(WeatherToolProvider.ToolName);
        declaration.GetProperty("parameters").GetProperty("properties").GetProperty("city").GetProperty("type").GetString()
            .Should().Be("string");
        first.GetProperty("contents").GetArrayLength().Should().Be(1);

        var second = exchanges[1].RequireJson();
        var contents = second.GetProperty("contents");
        contents.GetArrayLength().Should().Be(3);
        contents[0].GetProperty("role").GetString().Should().Be("user");
        contents[0].GetProperty("parts")[0].GetProperty("text").GetString().Should().Be("What is the weather in Lisbon?");

        contents[1].GetProperty("role").GetString().Should().Be("model");
        var call = contents[1].GetProperty("parts")[0].GetProperty("functionCall");
        call.GetProperty("name").GetString().Should().Be(WeatherToolProvider.ToolName);
        call.GetProperty("args").GetProperty("city").GetString().Should().Be("Lisbon");

        contents[2].GetProperty("role").GetString().Should().Be("user");
        var functionResponse = contents[2].GetProperty("parts")[0].GetProperty("functionResponse");
        functionResponse.GetProperty("name").GetString().Should().Be(call.GetProperty("name").GetString());
        functionResponse.GetProperty("response").GetProperty("tempC").GetInt32().Should().Be(21);
    }
}
