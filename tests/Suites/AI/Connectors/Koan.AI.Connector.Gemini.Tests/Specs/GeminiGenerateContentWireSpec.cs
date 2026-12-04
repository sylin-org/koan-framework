using System.Text.Json;
using Koan.AI.Connector.Gemini.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// The <c>Ai</c> facade through a real <c>AddKoan()</c> host whose only AI source is <c>gemini</c>, pointed at the
/// loopback wire server by <c>Koan:Ai:Gemini:BaseUrl</c>. Each cell asserts the request exactly as it crossed the socket
/// and the value the facade returned. The image verbs and the cells the facade cannot show (a URL part, a blocked
/// prompt) run on the host's adapter.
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

    [Fact]
    public async Task An_image_link_becomes_a_fileData_part_with_its_mimeType()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", GeminiWire.GenerateContentPath, AiWireResponse.Json(GeminiWire.TextResponse("A chart.", 5, 2)));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        await host.Adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Describe")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Describe" },
                        new AiMessagePart { Type = "image", Data = "https://example.test/chart.png", MimeType = "image/png" }
                    ]
                }
            ]
        }, ct);

        var parts = GeminiWire.Posts(server).Should().ContainSingle().Which.RequireJson().GetProperty("contents")[0].GetProperty("parts");
        var file = parts[1].GetProperty("fileData");
        file.GetProperty("mimeType").GetString().Should().Be("image/png");
        file.GetProperty("fileUri").GetString().Should().Be("https://example.test/chart.png");
    }

    [Fact]
    public async Task A_blocked_prompt_finishes_Blocked_and_a_typed_call_on_it_fails_Blocked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Handle(
            static e => e.Method == "POST" && e.Path == GeminiWire.GenerateContentPath,
            static _ => AiWireResponse.Json("""{"promptFeedback":{"blockReason":"SAFETY"},"usageMetadata":{"promptTokenCount":4}}"""));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);
        using var scope = host.Enter();

        var answer = await host.Adapter.Chat(new AiChatRequest { Messages = [new AiMessage("user", "blocked?")] }, ct);
        answer.Finish.Should().Be(AiFinishReason.Blocked);
        answer.NativeFinish.Should().Be("SAFETY");
        answer.Text.Should().BeEmpty();
        answer.TokensIn.Should().Be(4);

        var act = () => Ai.Chat<GeminiForecast>("Forecast for Lisbon as JSON", ct);
        var failure = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Meaning.FamilyKind.Should().Be(AiFailureKind.Blocked);
        failure.Kind.Should().Be(AdapterFailureKind.InvalidRequest);
        failure.NativeCode.Should().Be("SAFETY");
        failure.RetrySafe.Should().BeFalse();
    }

    [Fact]
    public async Task Imagine_and_Edit_post_generateContent_with_image_modalities_and_return_the_image_part()
    {
        var ct = TestContext.Current.CancellationToken;
        var reference = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var mask = new byte[] { 0x89, 0x50, 0x4E, 0x47, 4, 5, 6 };
        var generated = new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 8, 7 };
        var edited = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2 };
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", ImagePath, AiWireResponse.Json(ImageAnswer("Generated.", "image/png", generated)));
        server.Enqueue("POST", ImagePath, AiWireResponse.Json(ImageAnswer("Edited.", "image/jpeg", edited)));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var imagined = await host.Adapter.Imagine(new ImagineRequest
        {
            Prompt = "A greenhouse",
            Negative = "people",
            Seed = 7,
            Reference = reference,
            VendorOptions = new Dictionary<string, object> { ["temperature"] = 0.2 }
        }, ct);
        var changed = await host.Adapter.Edit(new EditRequest { Image = reference, Mask = mask, Instruction = "Add a door" }, ct);

        imagined.Image.Should().Equal(generated);
        imagined.Format.Should().Be(ImageFormat.Png);
        imagined.RevisedPrompt.Should().Be("Generated.");
        imagined.Model.Should().Be("gemini-2.5-flash-image");
        changed.Image.Should().Equal(edited);
        changed.Format.Should().Be(ImageFormat.Jpeg);

        var posts = GeminiWire.Posts(server);
        posts.Should().HaveCount(2).And.OnlyContain(static e => e.Path == ImagePath);
        var first = posts[0].RequireJson();
        var config = first.GetProperty("generationConfig");
        config.GetProperty("responseModalities").EnumerateArray().Select(static m => m.GetString()).Should().Equal("TEXT", "IMAGE");
        config.GetProperty("seed").GetInt64().Should().Be(7);
        config.GetProperty("temperature").GetDouble().Should().Be(0.2);
        var parts = first.GetProperty("contents")[0].GetProperty("parts");
        parts[0].GetProperty("inlineData").GetProperty("mimeType").GetString().Should().Be("image/png");
        parts[0].GetProperty("inlineData").GetProperty("data").GetString().Should().Be(Convert.ToBase64String(reference));
        parts[1].GetProperty("text").GetString().Should().Be("A greenhouse\nAvoid: people");
        posts[1].RequireJson().GetProperty("contents")[0].GetProperty("parts").GetArrayLength().Should().Be(3);
    }

    [Fact]
    public async Task An_image_request_gemini_blocks_fails_Blocked_and_one_with_no_image_is_empty()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await AiWireServer.Start(ct);
        server.Enqueue("POST", ImagePath, AiWireResponse.Json("""{"candidates":[{"finishReason":"IMAGE_SAFETY"}]}"""));
        server.Enqueue("POST", ImagePath, AiWireResponse.Json("""{"candidates":[{"content":{"parts":[{"text":"No picture."}]},"finishReason":"STOP"}]}"""));
        await using var host = await GeminiHost.Start(server, GeminiWire.NoRetry);

        var blocked = () => host.Adapter.Imagine(new ImagineRequest { Prompt = "Anything" }, ct);
        var failure = (await blocked.Should().ThrowAsync<AdapterFailureException>()).Which;
        failure.Meaning.FamilyKind.Should().Be(AiFailureKind.Blocked);
        failure.NativeCode.Should().Be("IMAGE_SAFETY");

        var empty = () => host.Adapter.Imagine(new ImagineRequest { Prompt = "Anything" }, ct);
        (await empty.Should().ThrowAsync<AdapterFailureException>()).Which.Kind.Should().Be(AdapterFailureKind.InvalidResponse);
    }

    private const string ImagePath = "/v1beta/models/gemini-2.5-flash-image:generateContent";

    private static string ImageAnswer(string text, string mime, byte[] image) => $$"""
        {
          "modelVersion": "gemini-2.5-flash-image",
          "candidates": [ { "content": { "parts": [ { "text": "{{text}}" }, { "inlineData": { "mimeType": "{{mime}}", "data": "{{Convert.ToBase64String(image)}}" } } ] }, "finishReason": "STOP" } ]
        }
        """;
}
