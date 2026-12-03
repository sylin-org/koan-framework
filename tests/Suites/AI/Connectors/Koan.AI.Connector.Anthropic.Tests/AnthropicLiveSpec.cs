using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.AI.Connector.Anthropic.Tests;

/// <summary>
/// Opt-in live grant cells (D6). Each self-skips unless <c>KOAN_AI_LIVE=1</c> and <c>ANTHROPIC_API_KEY</c> are both
/// set, sends a one-line prompt with at most 64 output tokens, and prints one <c>KOAN_AI_LIVE_RECEIPT</c> line. With
/// <c>KOAN_AI_RECORD_DIR</c> set the adapter talks to the loopback wire server, whose recording proxy forwards to
/// Anthropic and writes sanitized fixtures.
/// </summary>
[Trait("Category", "LiveAi")]
public sealed class AnthropicLiveSpec(ITestOutputHelper output)
{
    private const string Provider = "anthropic";
    private const string KeyVariable = "ANTHROPIC_API_KEY";
    private const string Upstream = "https://api.anthropic.com";
    private const string ReceiptPrefix = "KOAN_AI_LIVE_RECEIPT ";
    private const string SkipReason = "Live Anthropic cells run only when KOAN_AI_LIVE=1 and ANTHROPIC_API_KEY is set.";
    private const int MaxOutputTokens = 32;
    private const string LivePrompt = "Reply with the single word: pong";
    private const int StructuredMaxOutputTokens = 64;
    private const string StructuredPrompt = "Return the word pong and the number 7.";
    private const string StructuredSchema = """
        {
          "type": "object",
          "properties": { "word": { "type": "string" }, "number": { "type": "integer" } },
          "required": ["word", "number"],
          "additionalProperties": false
        }
        """;

    /// <summary>Optional model override for the live cells; unset means the adapter's DefaultModel.</summary>
    private const string ModelVariable = "KOAN_AI_ANTHROPIC_MODEL";

    [Fact]
    public async Task Live_chat_answers_and_reports_usage()
    {
        Assert.SkipUnless(AiLive.Ready(KeyVariable), SkipReason);

        await using var session = await LiveSession.Open(TestContext.Current.CancellationToken);
        var stopwatch = Stopwatch.StartNew();
        var response = await session.Adapter.Chat(Request(session.Model), TestContext.Current.CancellationToken);
        stopwatch.Stop();

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.AdapterId.Should().Be(Provider);
        response.TokensOut.Should().BeInRange(1, MaxOutputTokens);
        WriteReceipt("chat", response.Model, stopwatch.Elapsed, response.TokensIn, response.TokensOut);
        session.AssertRecorded();
    }

    [Fact]
    public async Task Live_stream_yields_text_and_output_usage()
    {
        Assert.SkipUnless(AiLive.Ready(KeyVariable), SkipReason);

        await using var session = await LiveSession.Open(TestContext.Current.CancellationToken);
        var stopwatch = Stopwatch.StartNew();
        var text = new StringBuilder();
        string? model = null;
        var tokensOut = 0;
        await foreach (var chunk in session.Adapter.Stream(Request(session.Model), TestContext.Current.CancellationToken))
        {
            text.Append(chunk.DeltaText);
            model ??= chunk.Model;
            tokensOut += chunk.TokensOutInc ?? 0;
        }

        stopwatch.Stop();

        text.ToString().Should().NotBeNullOrWhiteSpace();
        tokensOut.Should().BeInRange(1, MaxOutputTokens);
        WriteReceipt("stream", model, stopwatch.Elapsed, tokensIn: null, tokensOut);
        session.AssertRecorded();
    }

    [Fact]
    public async Task Live_structured_output_returns_a_two_field_object_that_parses()
    {
        Assert.SkipUnless(AiLive.Ready(KeyVariable), SkipReason);

        await using var session = await LiveSession.Open(TestContext.Current.CancellationToken);
        using var schema = JsonDocument.Parse(StructuredSchema);
        var request = new AiChatRequest
        {
            Model = session.Model,
            Messages = [new AiMessage("user", StructuredPrompt)],
            Options = new AiPromptOptions
            {
                MaxOutputTokens = StructuredMaxOutputTokens,
                ResponseSchema = schema.RootElement.Clone(),
                ResponseSchemaName = "LivePair"
            }
        };

        var stopwatch = Stopwatch.StartNew();
        var response = await session.Adapter.Chat(request, TestContext.Current.CancellationToken);
        stopwatch.Stop();

        using var parsed = JsonDocument.Parse(response.Text);
        parsed.RootElement.GetProperty("word").GetString().Should().NotBeNullOrWhiteSpace();
        parsed.RootElement.GetProperty("number").ValueKind.Should().Be(JsonValueKind.Number);
        response.TokensOut.Should().BeInRange(1, StructuredMaxOutputTokens);
        WriteReceipt("structured", response.Model, stopwatch.Elapsed, response.TokensIn, response.TokensOut);
        session.AssertRecorded();
    }

    private static AiChatRequest Request(string model) => new()
    {
        Model = model,
        Messages = [new AiMessage("user", LivePrompt)],
        Options = new AiPromptOptions { MaxOutputTokens = MaxOutputTokens }
    };

    private void WriteReceipt(string operation, string? model, TimeSpan latency, int? tokensIn, int? tokensOut)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("provider", Provider);
            writer.WriteString("operation", operation);
            writer.WriteString("model", model);
            writer.WriteNumber("latencyMs", (long)latency.TotalMilliseconds);
            WriteNullableNumber(writer, "tokensIn", tokensIn);
            WriteNullableNumber(writer, "tokensOut", tokensOut);
            writer.WriteEndObject();
        }

        output.WriteLine(ReceiptPrefix + Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static void WriteNullableNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }

    /// <summary>The live adapter inside a real host, routed through the recording proxy when <c>KOAN_AI_RECORD_DIR</c> is set.</summary>
    private sealed class LiveSession : IAsyncDisposable
    {
        private readonly AiWireServer? _server;
        private readonly AiWireRecordingProxy? _proxy;
        private readonly AiWireHost _host;

        private LiveSession(AiWireHost host, string model, AiWireServer? server, AiWireRecordingProxy? proxy)
        {
            _host = host;
            Model = model;
            _server = server;
            _proxy = proxy;
        }

        public AnthropicAdapter Adapter => _host.Get<AnthropicAdapter>();

        /// <summary>The model every live request names: the adapter called directly never defaults one.</summary>
        public string Model { get; }

        public static async Task<LiveSession> Open(CancellationToken cancellationToken)
        {
            AiWireServer? server = null;
            AiWireRecordingProxy? proxy = null;
            var baseUrl = Upstream;
            if (AiLive.RecordDirectory is { } directory)
            {
                server = await AiWireServer.Start(cancellationToken);
                proxy = new AiWireRecordingProxy(new Uri(Upstream), directory, Provider).AttachTo(server);
                baseUrl = server.BaseUrl;
            }

            var model = AiLive.Key(ModelVariable) ?? new AnthropicOptions().DefaultModel;
            var host = await AiWireHost.Start(
                new Dictionary<string, string?>
                {
                    // The key reaches the host's options only; it is never printed or asserted on.
                    ["Koan:Ai:Anthropic:ApiKey"] = AiLive.Key(KeyVariable),
                    ["Koan:Ai:Anthropic:BaseUrl"] = baseUrl,
                    ["Koan:Ai:Anthropic:DefaultModel"] = model,
                    ["Koan:Providers:Ai"] = Provider
                },
                cancellationToken);
            return new LiveSession(host, model, server, proxy);
        }

        public void AssertRecorded()
        {
            if (_proxy is null)
            {
                return;
            }

            _proxy.WrittenFiles.Should().NotBeEmpty();
            var key = AiLive.Key(KeyVariable)!;
            foreach (var file in _proxy.WrittenFiles)
            {
                var fixture = File.ReadAllText(file);
                fixture.Should().NotContain(key, "a recorded fixture must never carry the credential");
                fixture.Should().NotContainEquivalentOf("\"x-api-key\"");
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _host.DisposeAsync();
            _proxy?.Dispose();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }
    }
}
