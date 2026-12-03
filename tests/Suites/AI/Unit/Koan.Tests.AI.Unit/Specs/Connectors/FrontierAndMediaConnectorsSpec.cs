using System.ComponentModel.DataAnnotations;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using FastBertTokenizer;
using Koan.AI;
using Koan.AI.Connector.Anthropic;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connector.ComfyUi;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Connector.Gemini;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connector.Onnx;
using Koan.AI.Connector.Onnx.Initialization;
using Koan.AI.Connector.OpenAI;
using Koan.AI.Connector.OpenAI.Options;
using Koan.Tests.AI.Unit.Support;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Routing;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resolution;
using Koan.AI.Sources;
using Koan.AI.Testing;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Connectors;

[Trait("Category", "Unit")]
public sealed class FrontierAndMediaConnectorsSpec : IDisposable
{
    private readonly IServiceProvider? _initialHost = AppHost.Current;

    public void Dispose() => AppHost.Current = _initialHost;

    public sealed record InvoiceSummary(
        [property: Required] string Vendor,
        [property: Range(0.0, 1_000_000.0)] double Total);

    // ========================================================================
    // 1. OpenAiAdapter wire-level specs
    // ========================================================================

    [Fact]
    public async Task OpenAiAdapter_Chat_sends_strict_json_schema_and_vision_image_url()
    {
        var imageBytes = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        var expectedB64 = Convert.ToBase64String(imageBytes);

        var handler = new RecordingHandler(async (req, ct) =>
        {
            req.Method.Should().Be(HttpMethod.Post);
            req.RequestUri!.AbsolutePath.Should().Be("/v1/chat/completions");
            req.Headers.Authorization.Should().NotBeNull();
            req.Headers.Authorization!.Scheme.Should().Be("Bearer");
            req.Headers.Authorization.Parameter.Should().Be("sk-openai-test");
            req.Headers.GetValues("OpenAI-Organization").Should().ContainSingle().Which.Should().Be("org-koan");
            req.Headers.GetValues("OpenAI-Project").Should().ContainSingle().Which.Should().Be("proj-v2");

            var body = await req.Content!.ReadAsStringAsync(ct);
            var payload = JsonNode.Parse(body)!.AsObject();
            payload["model"]!.GetValue<string>().Should().Be("gpt-4.1-mini");

            var responseFormat = payload["response_format"]!.AsObject();
            responseFormat["type"]!.GetValue<string>().Should().Be("json_schema");
            var jsonSchema = responseFormat["json_schema"]!.AsObject();
            jsonSchema["name"]!.GetValue<string>().Should().Be(AiShape<InvoiceSummary>.SchemaName);
            jsonSchema["strict"]!.GetValue<bool>().Should().BeTrue();
            jsonSchema["schema"]!["properties"]!["vendor"]!.Should().NotBeNull();

            var parts = payload["messages"]![0]!["content"]!.AsArray();
            parts.Should().HaveCount(2);
            parts[0]!["type"]!.GetValue<string>().Should().Be("text");
            parts[1]!["type"]!.GetValue<string>().Should().Be("image_url");
            parts[1]!["image_url"]!["url"]!.GetValue<string>().Should().Be($"data:image/png;base64,{expectedB64}");

            return JsonResponse("""
                {
                  "id": "chatcmpl_1",
                  "model": "gpt-4.1-mini",
                  "choices": [
                    {
                      "index": 0,
                      "message": { "role": "assistant", "content": "{\"vendor\":\"Acme Corp\",\"total\":149.5}" },
                      "finish_reason": "stop"
                    }
                  ],
                  "usage": { "prompt_tokens": 42, "completion_tokens": 12 }
                }
                """);
        });

        using var adapter = CreateOpenAiAdapter(handler);

        var response = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Extract invoice fields")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Extract invoice fields" },
                        new AiMessagePart { Type = "image", Data = imageBytes, MimeType = "image/png" }
                    ]
                }
            ],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<InvoiceSummary>.Schema,
                ResponseSchemaName = AiShape<InvoiceSummary>.SchemaName
            }
        });

        AiShape<InvoiceSummary>.TryParse(response.Text, out var parsed, out var errors)
            .Should().BeTrue(string.Join("; ", errors));
        parsed!.Vendor.Should().Be("Acme Corp");
        parsed.Total.Should().Be(149.5);
        response.TokensIn.Should().Be(42);
        response.TokensOut.Should().Be(12);
    }

    [Fact]
    public async Task OpenAiAdapter_Embed_Imagine_Edit_Transcribe_and_Speak_wire_contracts()
    {
        var generatedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        var editedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 5, 6, 7, 8 };
        var spokenMp3 = new byte[] { (byte)'I', (byte)'D', (byte)'3', 0x03, 0x00, 0x11 };
        var inputWav = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x00, 0x00, 0x00, 0x00 };

        var handler = new RecordingHandler(async (req, ct) =>
        {
            switch (req.RequestUri!.AbsolutePath)
            {
                case "/v1/embeddings":
                {
                    var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
                    body["model"]!.GetValue<string>().Should().Be("text-embedding-3-small");
                    body["input"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("alpha", "beta");
                    return JsonResponse("""
                        {
                          "model": "text-embedding-3-small",
                          "data": [
                            { "index": 0, "embedding": [0.1, 0.2, 0.3] },
                            { "index": 1, "embedding": [0.4, 0.5, 0.6] }
                          ]
                        }
                        """);
                }
                case "/v1/images/generations":
                {
                    var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
                    body["model"]!.GetValue<string>().Should().Be("gpt-image-1");
                    body["prompt"]!.GetValue<string>().Should().Be("A neon lighthouse");
                    body["size"]!.GetValue<string>().Should().Be("1024x1024");
                    body["output_format"]!.GetValue<string>().Should().Be("png");
                    return JsonResponse(JsonSerializer.Serialize(new
                    {
                        data = new[]
                        {
                            new
                            {
                                b64_json = Convert.ToBase64String(generatedPng),
                                revised_prompt = "A vibrant neon lighthouse"
                            }
                        }
                    }));
                }
                case "/v1/images/edits":
                {
                    req.Content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
                    var multipartBody = await req.Content.ReadAsStringAsync(ct);
                    multipartBody.Should().Contain("name=model").And.Contain("gpt-image-1");
                    multipartBody.Should().Contain("name=prompt").And.Contain("Add aurora borealis");
                    multipartBody.Should().Contain("name=image; filename=image.png");
                    multipartBody.Should().Contain("name=mask; filename=mask.png");
                    return JsonResponse(JsonSerializer.Serialize(new
                    {
                        data = new[] { new { b64_json = Convert.ToBase64String(editedPng) } }
                    }));
                }
                case "/v1/audio/transcriptions":
                {
                    req.Content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
                    var multipartBody = await req.Content.ReadAsStringAsync(ct);
                    multipartBody.Should().Contain("name=file; filename=audio.wav");
                    multipartBody.Should().Contain("name=model").And.Contain("gpt-4o-mini-transcribe");
                    multipartBody.Should().Contain("name=language").And.Contain("en");
                    return JsonResponse("""{"text":"Hello from Koan","language":"en","duration":1.75}""");
                }
                case "/v1/audio/speech":
                {
                    var body = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
                    body["model"]!.GetValue<string>().Should().Be("gpt-4o-mini-tts");
                    body["input"]!.GetValue<string>().Should().Be("Systems nominal.");
                    body["voice"]!.GetValue<string>().Should().Be("nova");
                    body["response_format"]!.GetValue<string>().Should().Be("mp3");
                    body["speed"]!.GetValue<double>().Should().Be(1.1);
                    body["instructions"]!.GetValue<string>().Should().Be("calm");
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(spokenMp3)
                    };
                }
                default:
                    throw new InvalidOperationException($"Unexpected path: {req.RequestUri.AbsolutePath}");
            }
        });

        using var adapter = CreateOpenAiAdapter(handler);

        var embed = await adapter.Embed(new AiEmbeddingsRequest { Input = ["alpha", "beta"] });
        embed.Dimension.Should().Be(3);
        embed.Vectors.Should().HaveCount(2);
        embed.Vectors[1].Should().Equal(0.4f, 0.5f, 0.6f);

        var imagine = await adapter.Imagine(new ImagineRequest
        {
            Prompt = "A neon lighthouse",
            Width = 1024,
            Height = 1024,
            Format = ImageFormat.Png
        });
        imagine.Image.Should().Equal(generatedPng);
        imagine.Model.Should().Be("gpt-image-1");
        imagine.RevisedPrompt.Should().Be("A vibrant neon lighthouse");

        var edit = await adapter.Edit(new EditRequest
        {
            Image = generatedPng,
            Mask = [1, 2, 3],
            Instruction = "Add aurora borealis",
            Format = ImageFormat.Png
        });
        edit.Image.Should().Equal(editedPng);

        var transcribe = await adapter.Transcribe(new TranscribeRequest
        {
            Audio = inputWav,
            Language = "en"
        });
        transcribe.Text.Should().Be("Hello from Koan");
        transcribe.Language.Should().Be("en");
        transcribe.Duration.Should().Be(TimeSpan.FromSeconds(1.75));

        var speak = await adapter.Speak(new SpeakRequest
        {
            Text = "Systems nominal.",
            Voice = "nova",
            Speed = 1.1,
            Style = "calm",
            Format = AudioFormat.Mp3
        });
        speak.Audio.Should().Equal(spokenMp3);
        speak.Voice.Should().Be("nova");
    }

    // ========================================================================
    // 2. AnthropicAdapter wire-level specs
    // ========================================================================

    [Fact]
    public async Task AnthropicAdapter_Chat_sends_headers_prompt_cache_vision_pdf_and_coalesced_tool_results()
    {
        var longSystemPrompt = new string('S', 1100);
        var imageBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.4 mock");

        var handler = new RecordingHandler(async (req, ct) =>
        {
            req.RequestUri!.AbsolutePath.Should().Be("/v1/messages");
            req.Headers.GetValues("x-api-key").Should().ContainSingle().Which.Should().Be("sk-ant-test");
            req.Headers.GetValues("anthropic-version").Should().ContainSingle().Which.Should().Be("2023-06-01");

            var payload = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
            // AI-0047: the default moved off claude-sonnet-4-5, which Anthropic retires on 2026-11-30.
            payload["model"]!.GetValue<string>().Should().Be("claude-sonnet-4-6");

            var systemBlocks = payload["system"]!.AsArray();
            systemBlocks.Should().HaveCount(1);
            systemBlocks[0]!["type"]!.GetValue<string>().Should().Be("text");
            systemBlocks[0]!["cache_control"]!["type"]!.GetValue<string>().Should().Be("ephemeral");

            var messages = payload["messages"]!.AsArray();
            // Turn 0: user with text + image + pdf document
            messages[0]!["role"]!.GetValue<string>().Should().Be("user");
            var turn0Blocks = messages[0]!["content"]!.AsArray();
            turn0Blocks.Should().HaveCount(3);
            turn0Blocks[1]!["type"]!.GetValue<string>().Should().Be("image");
            turn0Blocks[1]!["source"]!["type"]!.GetValue<string>().Should().Be("base64");
            turn0Blocks[1]!["source"]!["media_type"]!.GetValue<string>().Should().Be("image/jpeg");
            turn0Blocks[1]!["source"]!["data"]!.GetValue<string>().Should().Be(Convert.ToBase64String(imageBytes));

            turn0Blocks[2]!["type"]!.GetValue<string>().Should().Be("document");
            turn0Blocks[2]!["source"]!["type"]!.GetValue<string>().Should().Be("base64");
            turn0Blocks[2]!["source"]!["media_type"]!.GetValue<string>().Should().Be("application/pdf");
            turn0Blocks[2]!["source"]!["data"]!.GetValue<string>().Should().Be(Convert.ToBase64String(pdfBytes));

            // Turn 1: assistant tool_use
            messages[1]!["role"]!.GetValue<string>().Should().Be("assistant");
            var assistantBlocks = messages[1]!["content"]!.AsArray();
            assistantBlocks.Should().HaveCount(2);
            assistantBlocks[0]!["type"]!.GetValue<string>().Should().Be("tool_use");
            assistantBlocks[0]!["id"]!.GetValue<string>().Should().Be("toolu_1");
            assistantBlocks[1]!["type"]!.GetValue<string>().Should().Be("tool_use");
            assistantBlocks[1]!["id"]!.GetValue<string>().Should().Be("toolu_2");

            // Turn 2: two consecutive tool messages coalesced into a single user turn with two tool_result blocks
            messages.Should().HaveCount(3);
            messages[2]!["role"]!.GetValue<string>().Should().Be("user");
            var coalescedResults = messages[2]!["content"]!.AsArray();
            coalescedResults.Should().HaveCount(2);
            coalescedResults[0]!["type"]!.GetValue<string>().Should().Be("tool_result");
            coalescedResults[0]!["tool_use_id"]!.GetValue<string>().Should().Be("toolu_1");
            coalescedResults[1]!["type"]!.GetValue<string>().Should().Be("tool_result");
            coalescedResults[1]!["tool_use_id"]!.GetValue<string>().Should().Be("toolu_2");

            return JsonResponse("""
                {
                  "id": "msg_1",
                  "model": "claude-sonnet-4-5",
                  "stop_reason": "tool_use",
                  "content": [
                    { "type": "text", "text": "Checking weather." },
                    { "type": "tool_use", "id": "toolu_3", "name": "get_forecast", "input": { "city": "Tokyo" } }
                  ],
                  "usage": { "input_tokens": 120, "output_tokens": 25 }
                }
                """);
        });

        var anthropic = new AnthropicOptions { ApiKey = "sk-ant-test", EnablePromptCaching = true };
        using var adapter = new AnthropicAdapter(
            ScriptedAdapterHttp.Over(AnthropicAdapter.CreateHttp(anthropic, ScriptedAdapterHttp.Retry, TimeProvider.System), handler, anthropic.ApiKey),
            NullLogger<AnthropicAdapter>.Instance,
            anthropic);

        var response = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("system", longSystemPrompt),
                new AiMessage("user", "Inspect attachment")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Inspect attachment" },
                        new AiMessagePart { Type = "image", Data = imageBytes, MimeType = "image/jpeg" },
                        new AiMessagePart { Type = "pdf", Data = pdfBytes, MimeType = "application/pdf" }
                    ]
                },
                new AiMessage("assistant", "")
                {
                    Parts =
                    [
                        new AiMessagePart
                        {
                            Type = "tool-call",
                            Data = new AiToolCall { Id = "toolu_1", Name = "lookup_a", ArgumentsJson = """{"k":1}""" }
                        },
                        new AiMessagePart
                        {
                            Type = "tool-call",
                            Data = new AiToolCall { Id = "toolu_2", Name = "lookup_b", ArgumentsJson = """{"k":2}""" }
                        }
                    ]
                },
                new AiMessage("tool", "result-a") { ToolCallId = "toolu_1", Name = "lookup_a" },
                new AiMessage("tool", "result-b") { ToolCallId = "toolu_2", Name = "lookup_b" }
            ],
            Tools =
            [
                new AiToolDefinition(
                    "get_forecast",
                    "Get weather forecast",
                    """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")
            ]
        });

        response.Text.Should().Be("Checking weather.");
        response.FinishReason.Should().Be("tool_use");
        response.ToolCalls.Should().ContainSingle();
        response.ToolCalls![0].Id.Should().Be("toolu_3");
        response.ToolCalls[0].Name.Should().Be("get_forecast");
        response.ToolCalls[0].ArgumentsJson.Should().Contain("Tokyo");
    }

    [Fact]
    public async Task AnthropicAdapter_Chat_maps_strict_ResponseSchema_to_native_output_config_format()
    {
        var handler = new RecordingHandler(async (req, ct) =>
        {
            var payload = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
            payload.ContainsKey("tool_choice").Should().BeFalse("structured output must not force a tool");
            payload.ContainsKey("tools").Should().BeFalse("structured output must not synthesize a tool");

            var format = payload["output_config"]!["format"]!.AsObject();
            format["type"]!.GetValue<string>().Should().Be("json_schema");
            format["schema"]!["properties"]!["vendor"].Should().NotBeNull();
            format["schema"]!["additionalProperties"]!.GetValue<bool>().Should().BeFalse();

            return JsonResponse("""
                {
                  "id": "msg_2",
                  "model": "claude-sonnet-4-6",
                  "stop_reason": "end_turn",
                  "content": [
                    { "type": "text", "text": "{\"vendor\":\"Anthropic Labs\",\"total\":42.0}" }
                  ],
                  "usage": { "input_tokens": 30, "output_tokens": 15 }
                }
                """);
        });

        var anthropic = new AnthropicOptions { ApiKey = "sk-ant-test" };
        using var adapter = new AnthropicAdapter(
            ScriptedAdapterHttp.Over(AnthropicAdapter.CreateHttp(anthropic, ScriptedAdapterHttp.Retry, TimeProvider.System), handler, anthropic.ApiKey),
            NullLogger<AnthropicAdapter>.Instance,
            anthropic);

        var response = await adapter.Chat(new AiChatRequest
        {
            Messages = [new AiMessage("user", "Extract invoice")],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<InvoiceSummary>.Schema,
                ResponseSchemaName = AiShape<InvoiceSummary>.SchemaName
            }
        });

        AiShape<InvoiceSummary>.TryParse(response.Text, out var parsed, out var errors)
            .Should().BeTrue(string.Join("; ", errors));
        parsed!.Vendor.Should().Be("Anthropic Labs");
        parsed.Total.Should().Be(42.0);
        response.ToolCalls.Should().BeNull();
    }

    // ========================================================================
    // 3. GeminiAdapter wire-level specs (including Nano Banana)
    // ========================================================================

    [Fact]
    public async Task GeminiAdapter_Chat_Embed_and_NanoBanana_Imagine_and_Edit_wire_contracts()
    {
        var inputImg = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        var maskImg = new byte[] { 0x89, 0x50, 0x4E, 0x47, 4, 5, 6 };
        var nanoBananaOut = new byte[] { 0x89, 0x50, 0x4E, 0x47, 9, 8, 7 };
        var editedOut = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2 };

        var handler = new RecordingHandler(async (req, ct) =>
        {
            req.Headers.GetValues("x-goog-api-key").Should().ContainSingle().Which.Should().Be("gem-test-key");
            var path = req.RequestUri!.AbsolutePath;
            var bodyText = await req.Content!.ReadAsStringAsync(ct);
            var payload = JsonNode.Parse(bodyText)!.AsObject();

            if (path == "/v1beta/models/gemini-2.5-flash:generateContent")
            {
                var genConfig = payload["generationConfig"]!.AsObject();
                genConfig["responseMimeType"]!.GetValue<string>().Should().Be("application/json");
                genConfig["responseJsonSchema"]!["properties"]!["vendor"].Should().NotBeNull();

                var parts = payload["contents"]![0]!["parts"]!.AsArray();
                parts[1]!["inlineData"]!["mimeType"]!.GetValue<string>().Should().Be("image/png");
                parts[1]!["inlineData"]!["data"]!.GetValue<string>().Should().Be(Convert.ToBase64String(inputImg));

                return JsonResponse("""
                    {
                      "modelVersion": "gemini-2.5-flash",
                      "candidates": [
                        {
                          "finishReason": "STOP",
                          "content": {
                            "parts": [ { "text": "{\"vendor\":\"Google Cloud\",\"total\":88.25}" } ]
                          }
                        }
                      ],
                      "usageMetadata": { "promptTokenCount": 20, "candidatesTokenCount": 9 }
                    }
                    """);
            }

            if (path == "/v1beta/models/gemini-embedding-001:batchEmbedContents")
            {
                var reqs = payload["requests"]!.AsArray();
                reqs.Should().HaveCount(2);
                reqs[0]!["model"]!.GetValue<string>().Should().Be("models/gemini-embedding-001");
                reqs[0]!["content"]!["parts"]![0]!["text"]!.GetValue<string>().Should().Be("hello");
                return JsonResponse("""
                    {
                      "embeddings": [
                        { "values": [0.25, 0.75] },
                        { "values": [0.5, 0.5] }
                      ]
                    }
                    """);
            }

            if (path == "/v1beta/models/gemini-2.5-flash-image:generateContent")
            {
                var genConfig = payload["generationConfig"]!.AsObject();
                genConfig["responseModalities"]!.AsArray().Select(n => n!.GetValue<string>())
                    .Should().Equal("TEXT", "IMAGE");

                var parts = payload["contents"]![0]!["parts"]!.AsArray();
                // Distinguish Imagine (1 or 2 parts: optional reference + prompt) vs Edit (image + mask + instruction)
                var hasMask = parts.Count == 3;
                var returnedBytes = hasMask ? editedOut : nanoBananaOut;
                var returnedMime = hasMask ? "image/jpeg" : "image/png";

                return JsonResponse(JsonSerializer.Serialize(new
                {
                    modelVersion = "gemini-2.5-flash-image",
                    candidates = new[]
                    {
                        new
                        {
                            content = new
                            {
                                parts = new object[]
                                {
                                    new { text = hasMask ? "Edited." : "Generated." },
                                    new { inlineData = new { mimeType = returnedMime, data = Convert.ToBase64String(returnedBytes) } }
                                }
                            }
                        }
                    }
                }));
            }

            throw new InvalidOperationException($"Unexpected Gemini path: {path}");
        });

        using var adapter = CreateGeminiAdapter(handler);

        var chat = await adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Extract")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Extract" },
                        new AiMessagePart { Type = "image", Data = inputImg, MimeType = "image/png" }
                    ]
                }
            ],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<InvoiceSummary>.Schema,
                ResponseSchemaName = AiShape<InvoiceSummary>.SchemaName
            }
        });
        AiShape<InvoiceSummary>.TryParse(chat.Text, out var invoice, out _).Should().BeTrue();
        invoice!.Vendor.Should().Be("Google Cloud");

        var embed = await adapter.Embed(new AiEmbeddingsRequest { Input = ["hello", "world"] });
        embed.Dimension.Should().Be(2);
        embed.Vectors[0].Should().Equal(0.25f, 0.75f);

        var imagine = await adapter.Imagine(new ImagineRequest
        {
            Prompt = "Nano banana cyberpunk skyline",
            Reference = inputImg
        });
        imagine.Model.Should().Be("gemini-2.5-flash-image");
        imagine.Image.Should().Equal(nanoBananaOut);
        imagine.Format.Should().Be(ImageFormat.Png);

        var edit = await adapter.Edit(new EditRequest
        {
            Image = inputImg,
            Mask = maskImg,
            Instruction = "Turn sky sunset orange"
        });
        edit.Model.Should().Be("gemini-2.5-flash-image");
        edit.Image.Should().Equal(editedOut);
        edit.Format.Should().Be(ImageFormat.Jpeg);
    }

    // ========================================================================
    // 4. ComfyUiAdapter wire-level specs
    // ========================================================================

    [Fact]
    public async Task ComfyUiAdapter_Imagine_and_Edit_follow_upload_prompt_history_view_sequence()
    {
        var inputImage = new byte[] { 0x89, 0x50, 0x4E, 0x47, 10, 20, 30 };
        var imaginedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 40, 50, 60 };
        var editedWebp = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' };

        var trace = new List<string>();
        var promptSeq = 0;

        var handler = new RecordingHandler(async (req, ct) =>
        {
            var path = req.RequestUri!.AbsolutePath;
            trace.Add($"{req.Method.Method} {path}");

            if (path == "/upload/image")
            {
                req.Content!.Headers.ContentType!.MediaType.Should().Be("multipart/form-data");
                var formText = await req.Content.ReadAsStringAsync(ct);
                formText.Should().Contain("name=image; filename=koan_input.png");
                return JsonResponse("""{"name":"uploaded_koan_01.png","subfolder":"","type":"input"}""");
            }

            if (path == "/prompt")
            {
                promptSeq++;
                var payload = JsonNode.Parse(await req.Content!.ReadAsStringAsync(ct))!.AsObject();
                var workflow = payload["prompt"]!.AsObject();
                if (promptSeq == 1)
                {
                    workflow["6"]!["inputs"]!["text"]!.GetValue<string>().Should().Be("Isometric castle");
                    workflow["5"]!["inputs"]!["width"]!.GetValue<int>().Should().Be(512);
                    workflow["5"]!["inputs"]!["height"]!.GetValue<int>().Should().Be(512);
                    return JsonResponse("""{"prompt_id":"job_imagine_1"}""");
                }

                workflow["1"]!["inputs"]!["image"]!.GetValue<string>().Should().Be("uploaded_koan_01.png");
                workflow["6"]!["inputs"]!["text"]!.GetValue<string>().Should().Be("Add snow");
                return JsonResponse("""{"prompt_id":"job_edit_2"}""");
            }

            if (path == "/history/job_imagine_1")
            {
                return JsonResponse("""
                    {
                      "job_imagine_1": {
                        "outputs": {
                          "9": {
                            "images": [ { "filename": "koan_0001.png", "subfolder": "sub", "type": "output" } ]
                          }
                        }
                      }
                    }
                    """);
            }

            if (path == "/history/job_edit_2")
            {
                return JsonResponse("""
                    {
                      "job_edit_2": {
                        "outputs": {
                          "9": {
                            "images": [ { "filename": "koan_edit_0002.webp", "subfolder": "", "type": "output" } ]
                          }
                        }
                      }
                    }
                    """);
            }

            if (path == "/view")
            {
                var query = req.RequestUri.Query;
                if (query.Contains("koan_0001.png", StringComparison.Ordinal))
                {
                    query.Should().Contain("subfolder=sub").And.Contain("type=output");
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(imaginedPng) };
                }

                query.Should().Contain("filename=koan_edit_0002.webp");
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(editedWebp) };
            }

            throw new InvalidOperationException($"Unexpected ComfyUI request: {req.RequestUri}");
        });

        using var adapter = new ComfyUiAdapter(
            new HttpClient(handler) { BaseAddress = new Uri("http://localhost:8188/") },
            NullLogger<ComfyUiAdapter>.Instance,
            new ComfyUiOptions { Endpoint = "http://localhost:8188", PollIntervalMs = 10 });

        var imagine = await adapter.Imagine(new ImagineRequest
        {
            Prompt = "Isometric castle",
            Width = 512,
            Height = 512,
            Steps = 12,
            Seed = 42
        });
        imagine.Image.Should().Equal(imaginedPng);
        imagine.Format.Should().Be(ImageFormat.Png);
        trace.Should().Equal("POST /prompt", "GET /history/job_imagine_1", "GET /view");

        trace.Clear();
        var edit = await adapter.Edit(new EditRequest
        {
            Image = inputImage,
            Instruction = "Add snow",
            Strength = 0.6
        });
        edit.Image.Should().Equal(editedWebp);
        edit.Format.Should().Be(ImageFormat.WebP);
        trace.Should().Equal("POST /upload/image", "POST /prompt", "GET /history/job_edit_2", "GET /view");
    }

    // ========================================================================
    // 5. Polyglot Local (ONNX Priority 60) + Cloud (Priority 50) Co-Election
    // ========================================================================

    [Fact]
    public async Task Polyglot_Onnx_60_and_OpenAi_50_co_elect_without_ties_across_all_verbs()
    {
        var generatedPng = new byte[] { 0x89, 0x50, 0x4E, 0x47, 7, 7, 7 };
        var openAiCalls = new List<string>();

        var openAiHandler = new RecordingHandler(async (req, ct) =>
        {
            openAiCalls.Add(req.RequestUri!.AbsolutePath);
            var body = await req.Content!.ReadAsStringAsync(ct);

            if (req.RequestUri.AbsolutePath == "/v1/chat/completions")
            {
                var payload = JsonNode.Parse(body)!.AsObject();
                var hasSchema = payload.ContainsKey("response_format");
                var text = hasSchema
                    ? """{"vendor":"Polyglot Cloud","total":99.0}"""
                    : "Cloud chat answer.";

                return JsonResponse(JsonSerializer.Serialize(new
                {
                    id = "cmpl_poly",
                    model = "gpt-4.1-mini",
                    choices = new[]
                    {
                        new { index = 0, message = new { role = "assistant", content = text }, finish_reason = "stop" }
                    }
                }));
            }

            if (req.RequestUri.AbsolutePath == "/v1/images/generations")
            {
                return JsonResponse(JsonSerializer.Serialize(new
                {
                    data = new[] { new { b64_json = Convert.ToBase64String(generatedPng) } }
                }));
            }

            throw new InvalidOperationException($"OpenAI should not receive {req.RequestUri.AbsolutePath} when ONNX wins Embed.");
        });

        using var openAiAdapter = CreateOpenAiAdapter(openAiHandler);
        var onnxAdapter = new PolyglotOnnxStubAdapter();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddAi();
        await using var sp = services.BuildServiceProvider();

        var adapters = sp.GetRequiredService<InMemoryAdapterRegistry>();
        var sources = sp.GetRequiredService<IAiSourceRegistry>();

        adapters.Add(onnxAdapter);
        adapters.Add(openAiAdapter);

        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "onnx",
            Provider = onnxAdapter.Id,
            Priority = Koan.AI.Connector.Onnx.Infrastructure.Constants.Source.Priority, // 60
            Origin = Koan.AI.Connector.Onnx.Infrastructure.Constants.Source.Origin,
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["Embedding"] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
                [AiCapability.Evaluate] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
                [AiCapability.Rerank] = new() { Model = "all-MiniLM-L6-v2", AutoDownload = false },
            },
            Members = [new AiMemberDefinition { Name = "onnx::inproc", ConnectionString = "inproc://onnx", Order = 0 }]
        });

        sources.RegisterSource(new AiSourceDefinition
        {
            Name = "openai",
            Provider = openAiAdapter.Id,
            Priority = 50,
            Origin = "explicit-config",
            Capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
            {
                ["Chat"] = new() { Model = "gpt-4.1-mini" },
                ["Embedding"] = new() { Model = "text-embedding-3-small" },
                [AiCapability.Vision] = new() { Model = "gpt-4.1-mini" },
                [AiCapability.JsonSchema] = new() { Model = "gpt-4.1-mini" },
                [AiCapability.Imagine] = new() { Model = "gpt-image-1" },
            },
            Members = [new AiMemberDefinition { Name = "openai::primary", ConnectionString = "https://api.openai.com", Order = 0 }]
        });

        AppHost.Current = sp;

        // 1. Embed -> elects ONNX (Priority 60 > OpenAI 50)
        var vector = await Koan.AI.Ai.Embed("local vector please");
        vector.Should().Equal(0.9f, 0.1f);
        onnxAdapter.EmbedCalls.Should().Be(1);

        // 2. Judge -> elects ONNX IEvaluatorAdapter (Priority 60)
        var verdict = await Koan.AI.Ai.Judge("Koan packages compose via AddKoan", reference: "Koan uses PackageReference intent");
        verdict.Disposition.Should().Be(JudgeDisposition.Passed);
        verdict.Confidence.Should().BeGreaterThan(0.8);
        onnxAdapter.EvaluateCalls.Should().Be(1);

        // 3. Rerank -> elects ONNX IRerankAdapter (Priority 60)
        var ranked = await Koan.AI.Ai.Rerank("koan intent", ["unrelated baking", "koan package intent"]);
        ranked[0].Index.Should().Be(1);
        onnxAdapter.RerankCalls.Should().Be(1);

        // 4. Chat -> elects OpenAI (only Chat provider)
        var chatReply = await Koan.AI.Ai.Chat("Hello cloud");
        chatReply.Should().Be("Cloud chat answer.");

        // 5. Understand<T> -> elects OpenAI with strict ResponseSchema
        var summary = await Koan.AI.Ai.Understand<InvoiceSummary>("Vendor: Polyglot Cloud, Total: 99");
        summary.Vendor.Should().Be("Polyglot Cloud");
        summary.Total.Should().Be(99.0);

        // 6. Imagine -> elects OpenAI (only Imagine provider, zero tie errors)
        var image = await Koan.AI.Ai.Imagine("A tiny lighthouse");
        image.Should().Equal(generatedPng);

        openAiCalls.Should().Equal("/v1/chat/completions", "/v1/chat/completions", "/v1/images/generations");
    }

    // ========================================================================
    // 6. Real in-process ONNX JEV Ai.Judge + Ai.Rerank over all-MiniLM-L6-v2
    // ========================================================================

    [Fact]
    public async Task Real_Onnx_allMiniLM_serves_Ai_Judge_and_Ai_Rerank_end_to_end()
    {
        var modelPath = FindRealOnnxModelPath();
        Assert.SkipWhen(modelPath is null, "ONNX model asset not present (assets/models/all-MiniLM-L6-v2).");

        var vocabPath = Path.Combine(Path.GetDirectoryName(modelPath!)!, "vocab.txt");
        Assert.SkipWhen(!File.Exists(vocabPath), "ONNX vocab.txt asset not present.");

        var tokenizer = new BertTokenizer();
        using (var reader = File.OpenText(vocabPath))
        {
            await tokenizer.LoadVocabularyAsync(reader, convertInputToLowercase: true);
        }

        using var session = new InferenceSession(modelPath!);
        var options = new OnnxOptions { ModelPath = modelPath, VocabPath = vocabPath };
        using var onnx = new OnnxEmbeddingAdapter(options, session, tokenizer);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddAi();
        await using var sp = services.BuildServiceProvider();

        var adapters = sp.GetRequiredService<InMemoryAdapterRegistry>();
        var sources = sp.GetRequiredService<IAiSourceRegistry>();
        adapters.Add(onnx);
        sources.RegisterSource(OnnxAdapterContributor.BuildSource(onnx));

        AppHost.Current = sp;

        var matched = await Koan.AI.Ai.Judge(
            candidate: "I adore felines and kittens.",
            reference: "I love cats and pets.");
        var mismatched = await Koan.AI.Ai.Judge(
            candidate: "Quarterly tax depreciation schedules are due Friday.",
            reference: "I love cats and pets.");

        matched.Confidence.Should().BeGreaterThan(mismatched.Confidence);

        var reranked = await Koan.AI.Ai.Rerank(
            query: "domestic feline pets",
            documents:
            [
                "Sourdough bread fermentation schedule",
                "Cats and kittens as indoor pets",
                "Kubernetes ingress TLS termination"
            ],
            new RerankOptions { TopN = 2 });

        reranked.Should().HaveCount(2);
        reranked[0].Index.Should().Be(1);
        reranked[0].Score.Should().BeGreaterThan(reranked[1].Score);
    }

    // ========================================================================
    // Helpers
    // ========================================================================

    private static OpenAiAdapter CreateOpenAiAdapter(HttpMessageHandler handler)
    {
        var options = new OpenAiOptions
        {
            ApiKey = "sk-openai-test",
            Organization = "org-koan",
            Project = "proj-v2"
        };
        var http = OpenAiAdapter.CreateHttp(options, Koan.AI.Connector.OpenAI.Infrastructure.OpenAiWireDialect.OpenAi, ScriptedAdapterHttp.Retry, TimeProvider.System);
        return new OpenAiAdapter(ScriptedAdapterHttp.Over(http, handler, options.ApiKey), NullLogger<OpenAiAdapter>.Instance, options);
    }

    private static GeminiAdapter CreateGeminiAdapter(HttpMessageHandler handler)
    {
        var options = new GeminiOptions { ApiKey = "gem-test-key" };
        var http = GeminiAdapter.CreateHttp(options, ScriptedAdapterHttp.Retry, TimeProvider.System);
        return new GeminiAdapter(ScriptedAdapterHttp.Over(http, handler, options.ApiKey), NullLogger<GeminiAdapter>.Instance, options);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static string? FindRealOnnxModelPath([CallerFilePath] string thisFile = "")
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(thisFile) ?? AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Koan.sln")))
        {
            dir = dir.Parent;
        }

        if (dir is null) return null;
        var model = Path.Combine(dir.FullName, "assets", "models", "all-MiniLM-L6-v2", "model_quantized.onnx");
        return File.Exists(model) ? model : null;
    }

    private sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => respond(request, cancellationToken);
    }

    private sealed class PolyglotOnnxStubAdapter : IEmbedAdapter, IEvaluatorAdapter, IRerankAdapter
    {
        public int EmbedCalls { get; private set; }
        public int EvaluateCalls { get; private set; }
        public int RerankCalls { get; private set; }

        public string Id => "onnx";
        public string Name => "ONNX In-Process";
        public string Type => "onnx";

        public IReadOnlySet<string> Capabilities { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Embed, AiCapability.Evaluate, AiCapability.Rerank
        };

        public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<AiModelDescriptor>>([]);

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        {
            EmbedCalls++;
            var vectors = request.Input.Select(_ => new[] { 0.9f, 0.1f }).ToList();
            return Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = vectors,
                Model = "all-MiniLM-L6-v2",
                Dimension = 2
            });
        }

        public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
        {
            EvaluateCalls++;
            return Task.FromResult(new EvaluateResponse
            {
                Score = 0.92,
                Reason = "ONNX JEV pass",
                Model = "all-MiniLM-L6-v2"
            });
        }

        public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
        {
            RerankCalls++;
            var docs = request.Documents
                .Select((doc, idx) => new RankedDocument
                {
                    Index = idx,
                    Document = doc,
                    Score = doc.Contains("koan", StringComparison.OrdinalIgnoreCase) ? 0.95 : 0.15
                })
                .OrderByDescending(d => d.Score)
                .ToArray();
            return Task.FromResult(new RerankResponse
            {
                Documents = docs,
                Model = "all-MiniLM-L6-v2"
            });
        }
    }
}
