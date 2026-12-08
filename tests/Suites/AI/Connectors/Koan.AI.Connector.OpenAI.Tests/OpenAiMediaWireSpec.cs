using System.ComponentModel.DataAnnotations;
using System.Text;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connector.OpenAI.Tests.Support;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;
using Koan.AI.Resilience;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// What is OpenAI's own beside the shared wire, over a real loopback server: a vision part and a strict schema on one
/// chat, the image, edit, transcription and speech routes, and the verbs it serves beside a local source that outranks
/// it for the ones both carry.
/// </summary>
public sealed class OpenAiMediaWireSpec : IAsyncLifetime
{
    private const string Key = "sk-test-not-a-real-key-0002";

    private EnvironmentScope? _environment;
    private AiWireServer _server = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public sealed record InvoiceSummary(
        [property: Required] string Vendor,
        [property: Range(0.0, 1_000_000.0)] double Total);

    // T4: open the test's host flow in the constructor, so the host InitializeAsync builds joins it.
    private readonly IDisposable _hostFlow = Koan.Core.Hosting.App.AppHost.OpenFlow();

    public async ValueTask InitializeAsync()
    {
        _environment = EnvironmentScope.WithoutProviderKeys();
        _server = await AiWireServer.Start(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        _environment?.Dispose();
    }

    [Fact]
    public async Task Chat_sends_a_strict_json_schema_a_vision_image_url_and_the_account_headers()
    {
        var image = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(ChatCompletionsWire.Completion(
            "gpt-4.1-mini", """{"vendor":"Acme Corp","total":149.5}""", promptTokens: 42, completionTokens: 12)));
        using var node = await Adapter();

        var response = await node.Adapter.Chat(new AiChatRequest
        {
            Messages =
            [
                new AiMessage("user", "Extract invoice fields")
                {
                    Parts =
                    [
                        new AiMessagePart { Type = "text", Text = "Extract invoice fields" },
                        new AiMessagePart { Type = "image", Data = image, MimeType = "image/png" }
                    ]
                }
            ],
            Options = new AiPromptOptions
            {
                ResponseFormat = "json_schema",
                ResponseSchema = AiShape<InvoiceSummary>.Schema,
                ResponseSchemaName = AiShape<InvoiceSummary>.SchemaName
            }
        }, Ct);

        AiShape<InvoiceSummary>.TryParse(response.Text, out var parsed, out var errors).Should().BeTrue(string.Join("; ", errors));
        parsed.Should().Be(new InvoiceSummary("Acme Corp", 149.5));
        response.TokensIn.Should().Be(42);
        response.TokensOut.Should().Be(12);

        var exchange = _server.Exchanges.Should().ContainSingle().Which;
        exchange.Header("Authorization").Should().Be($"Bearer {Key}");
        exchange.Header("OpenAI-Organization").Should().Be("org-koan");
        exchange.Header("OpenAI-Project").Should().Be("proj-v2");
        var payload = exchange.RequireJson();
        payload.GetProperty("model").GetString().Should().Be("gpt-4.1-mini", "a request that names none is sent the default");
        var format = payload.GetProperty("response_format");
        format.GetProperty("type").GetString().Should().Be("json_schema");
        format.GetProperty("json_schema").GetProperty("name").GetString().Should().Be(AiShape<InvoiceSummary>.SchemaName);
        format.GetProperty("json_schema").GetProperty("strict").GetBoolean().Should().BeTrue();
        format.GetProperty("json_schema").GetProperty("schema").GetProperty("properties").TryGetProperty("vendor", out _).Should().BeTrue();
        var parts = payload.GetProperty("messages")[0].GetProperty("content").EnumerateArray().ToArray();
        parts.Select(static part => part.GetProperty("type").GetString()).Should().Equal("text", "image_url");
        parts[1].GetProperty("image_url").GetProperty("url").GetString()
            .Should().Be($"data:image/png;base64,{Convert.ToBase64String(image)}");
    }

    [Fact]
    public async Task Imagine_Edit_Transcribe_and_Speak_cross_the_wire_on_their_own_routes()
    {
        var generated = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 };
        var edited = new byte[] { 0x89, 0x50, 0x4E, 0x47, 5, 6, 7, 8 };
        const string spoken = "ID3-not-real-audio";
        var wav = new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0x00, 0x00, 0x00, 0x00 };
        _server.Enqueue("POST", "/v1/images/generations", AiWireResponse.Json(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(generated)}}","revised_prompt":"A vibrant neon lighthouse"}]}"""));
        _server.Enqueue("POST", "/v1/images/edits", AiWireResponse.Json(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(edited)}}"}]}"""));
        _server.Enqueue("POST", "/v1/audio/transcriptions", AiWireResponse.Json(
            """{"text":"Hello from Koan","language":"en","duration":1.75}"""));
        _server.Enqueue("POST", "/v1/audio/speech", AiWireResponse.Text(200, spoken, "audio/mpeg"));
        using var node = await Adapter();
        var adapter = node.Adapter;

        var imagine = await adapter.Imagine(
            new ImagineRequest { Prompt = "A neon lighthouse", Width = 1024, Height = 1024, Format = ImageFormat.Png }, Ct);
        var edit = await adapter.Edit(
            new EditRequest { Image = generated, Mask = [1, 2, 3], Instruction = "Add aurora borealis", Format = ImageFormat.Png }, Ct);
        var transcribe = await adapter.Transcribe(new TranscribeRequest { Audio = wav, Language = "en" }, Ct);
        var speak = await adapter.Speak(
            new SpeakRequest { Text = "Systems nominal.", Voice = "nova", Speed = 1.1, Style = "calm", Format = AudioFormat.Mp3 }, Ct);

        imagine.Image.Should().Equal(generated);
        imagine.Model.Should().Be("gpt-image-1");
        imagine.RevisedPrompt.Should().Be("A vibrant neon lighthouse");
        edit.Image.Should().Equal(edited);
        transcribe.Text.Should().Be("Hello from Koan");
        transcribe.Language.Should().Be("en");
        transcribe.Duration.Should().Be(TimeSpan.FromSeconds(1.75));
        speak.Audio.Should().Equal(Encoding.UTF8.GetBytes(spoken));
        speak.Voice.Should().Be("nova");

        var sent = _server.Exchanges;
        sent.Select(static e => e.Path).Should().Equal(
            "/v1/images/generations", "/v1/images/edits", "/v1/audio/transcriptions", "/v1/audio/speech");
        sent.Should().OnlyContain(e => e.Header("Authorization") == $"Bearer {Key}");

        var image = sent[0].RequireJson();
        image.GetProperty("model").GetString().Should().Be("gpt-image-1");
        image.GetProperty("prompt").GetString().Should().Be("A neon lighthouse");
        image.GetProperty("size").GetString().Should().Be("1024x1024");
        image.GetProperty("output_format").GetString().Should().Be("png");

        sent[1].Header("Content-Type").Should().StartWith("multipart/form-data");
        sent[1].Body.Should().Contain("name=model").And.Contain("gpt-image-1")
            .And.Contain("name=prompt").And.Contain("Add aurora borealis")
            .And.Contain("name=image; filename=image.png").And.Contain("name=mask; filename=mask.png");

        sent[2].Header("Content-Type").Should().StartWith("multipart/form-data");
        sent[2].Body.Should().Contain("name=file; filename=audio.wav")
            .And.Contain("name=model").And.Contain("gpt-4o-mini-transcribe")
            .And.Contain("name=language");

        var speech = sent[3].RequireJson();
        speech.GetProperty("model").GetString().Should().Be("gpt-4o-mini-tts");
        speech.GetProperty("input").GetString().Should().Be("Systems nominal.");
        speech.GetProperty("voice").GetString().Should().Be("nova");
        speech.GetProperty("response_format").GetString().Should().Be("mp3");
        speech.GetProperty("speed").GetDouble().Should().Be(1.1);
        speech.GetProperty("instructions").GetString().Should().Be("calm");
    }

    [Fact]
    public async Task A_local_source_that_outranks_openai_embeds_while_openai_chats_and_imagines()
    {
        var generated = new byte[] { 0x89, 0x50, 0x4E, 0x47, 7, 7, 7 };
        _server.Handle(static e => e.Method == "GET" && e.Path == "/v1/models", _ => AiWireResponse.Json(
            """{"object":"list","data":[{"id":"gpt-4.1-mini"},{"id":"text-embedding-3-small"},{"id":"gpt-image-1"},{"id":"gpt-4o-mini-transcribe"},{"id":"gpt-4o-mini-tts"}]}"""));
        _server.Enqueue("POST", "/v1/chat/completions", AiWireResponse.Json(
            ChatCompletionsWire.Completion("gpt-4.1-mini", "Cloud chat answer.", promptTokens: 3, completionTokens: 3)));
        _server.Enqueue("POST", "/v1/images/generations", AiWireResponse.Json(
            $$"""{"data":[{"b64_json":"{{Convert.ToBase64String(generated)}}"}]}"""));
        var local = new LocalEmbedder();
        await using var host = await AiWireHost.Start(
            new Dictionary<string, string?>
            {
                ["Koan:Ai:OpenAI:ApiKey"] = Key,
                ["Koan:Ai:OpenAI:BaseUrl"] = _server.BaseUrl,
                // The machine's real codex CLI must not join the topology.
                ["Koan:Ai:OpenAiCli:Executable"] = "koan-test-no-such-codex"
            },
            AiWireHost.DefaultEnvironment,
            services => services.AddAiProvider(_ => local),
            Ct);
        using var ambient = host.Enter();

        // Priority 60 outranks OpenAI's 52 for the verb both carry; OpenAI alone chats and imagines.
        (await Ai.Embed("local vector please", Ct)).Should().Equal(0.9f, 0.1f);
        (await Ai.Chat("Hello cloud", Ct)).Should().Be("Cloud chat answer.");
        (await Ai.Imagine("A tiny lighthouse", ct: Ct)).Should().Equal(generated);

        local.Calls.Should().Be(1);
        _server.Exchanges.Where(static e => e.Method == "POST").Select(static e => e.Path)
            .Should().Equal("/v1/chat/completions", "/v1/images/generations");
    }

    private Task<WireNode<OpenAiAdapter>> Adapter()
    {
        var options = new OpenAiOptions { ApiKey = Key, BaseUrl = _server.BaseUrl, Organization = "org-koan", Project = "proj-v2" };
        return WireNode.Ready(graph => new OpenAiAdapter(options, new AiRetryOptions { Enabled = false }, graph));
    }

    private sealed class LocalEmbedder : IEmbed
    {
        public int Calls { get; private set; }

        public string Id => "local-embedder";
        public string Name => "Local embedder";
        public string Type => "local-embedder";
        public AiProfile Ai { get; } = new()
        {
            Transport = AiTransport.Local,
            Priority = 60,
            DefaultModels = new Dictionary<AiVerb, string> { [AiVerb.Embed] = "local-vectors" }
        };

        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new AiEmbeddingsResponse
            {
                Vectors = request.Input.Select(static _ => new[] { 0.9f, 0.1f }).ToList(),
                Model = "local-vectors",
                Dimension = 2
            });
        }
    }
}
