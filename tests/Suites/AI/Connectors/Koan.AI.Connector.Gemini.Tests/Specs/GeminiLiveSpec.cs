using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.Gemini.Tests.Specs;

/// <summary>
/// Opt-in twice (D6): <c>[Trait("Category","LiveAi")]</c> and a first-statement skip unless <c>KOAN_AI_LIVE=1</c> and a
/// Gemini key is present, so these cells self-skip in the ratchet even where real keys exist. Each cell spends one
/// one-line prompt with at most 64 output tokens and prints one <c>KOAN_AI_LIVE_RECEIPT</c> line. With
/// <c>KOAN_AI_RECORD_DIR</c> set the adapter is routed through the recording proxy, which writes sanitized fixtures.
/// </summary>
public sealed class GeminiLiveSpec(ITestOutputHelper output)
{
    private const string LiveCategory = "LiveAi";
    private const string ReceiptPrefix = "KOAN_AI_LIVE_RECEIPT ";
    private const string SkipReason = "Live Gemini cells need KOAN_AI_LIVE=1 and GEMINI_API_KEY or GOOGLE_API_KEY.";
    private const int MaxOutputTokens = 64;
    private static readonly string[] KeyVariables = ["GEMINI_API_KEY", "GOOGLE_API_KEY"];

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task Live_chat_answers_one_line_with_usage()
    {
        Assert.SkipUnless(AiLive.Ready(KeyVariables), SkipReason);
        var ct = TestContext.Current.CancellationToken;
        var key = AiLive.Key(KeyVariables)!;
        await using var relay = await LiveRelay.Start(ct);
        using var adapter = CreateAdapter(key, relay.BaseUrl);

        var stopwatch = Stopwatch.StartNew();
        var response = await adapter.Chat(new AiChatRequest
        {
            Messages = [new AiMessage("user", "Reply with exactly one word: pong")],
            Options = new AiPromptOptions
            {
                MaxOutputTokens = MaxOutputTokens,
                VendorOptions = new Dictionary<string, JsonElement>
                {
                    // gemini-2.5-flash thinks by default; a zero budget keeps the 64 output tokens for the answer.
                    ["thinkingConfig"] = JsonDocument.Parse("""{"thinkingBudget":0}""").RootElement.Clone()
                }
            }
        }, ct);
        stopwatch.Stop();

        response.Text.Should().NotBeNullOrWhiteSpace();
        response.AdapterId.Should().Be("gemini");
        response.TokensIn.Should().BePositive();
        output.WriteLine(Receipt("chat", response.Model ?? adapter.Name, stopwatch.Elapsed, response.TokensIn, response.TokensOut));
        relay.AssertFixturesHoldNo(key);
    }

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task Live_embedding_returns_one_vector()
    {
        Assert.SkipUnless(AiLive.Ready(KeyVariables), SkipReason);
        var ct = TestContext.Current.CancellationToken;
        var key = AiLive.Key(KeyVariables)!;
        await using var relay = await LiveRelay.Start(ct);
        using var adapter = CreateAdapter(key, relay.BaseUrl);

        var stopwatch = Stopwatch.StartNew();
        var response = await adapter.Embed(new AiEmbeddingsRequest { Input = ["Koan live embedding probe"] }, ct);
        stopwatch.Stop();

        response.Vectors.Should().ContainSingle().Which.Should().NotBeEmpty();
        response.Dimension.Should().BePositive();
        output.WriteLine(Receipt("embedding", response.Model ?? Constants.Defaults.EmbeddingModel, stopwatch.Elapsed, null, null));
        relay.AssertFixturesHoldNo(key);
    }

    private static GeminiAdapter CreateAdapter(string key, string baseUrl)
    {
        var retry = new AiRetryOptions();
        return new GeminiAdapter(
            AiHttpClientFactory.Create(retry, TimeProvider.System, TimeSpan.FromSeconds(60), baseAddress: null),
            NullLogger<GeminiAdapter>.Instance,
            new GeminiOptions { ApiKey = key, BaseUrl = baseUrl },
            retry,
            TimeProvider.System);
    }

    private static string Receipt(string operation, string model, TimeSpan latency, int? tokensIn, int? tokensOut)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("provider", "gemini");
            writer.WriteString("operation", operation);
            writer.WriteString("model", model);
            writer.WriteNumber("latencyMs", (long)latency.TotalMilliseconds);
            WriteNullable(writer, "tokensIn", tokensIn);
            WriteNullable(writer, "tokensOut", tokensOut);
            writer.WriteEndObject();
        }

        return ReceiptPrefix + Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void WriteNullable(Utf8JsonWriter writer, string name, int? value)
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

    /// <summary>The real Gemini endpoint, or, with <c>KOAN_AI_RECORD_DIR</c> set, a loopback wire server that forwards to it
    /// through <see cref="AiWireRecordingProxy"/>.</summary>
    private sealed class LiveRelay : IAsyncDisposable
    {
        private readonly AiWireServer? _server;
        private readonly AiWireRecordingProxy? _proxy;

        private LiveRelay(AiWireServer? server, AiWireRecordingProxy? proxy, string baseUrl)
        {
            _server = server;
            _proxy = proxy;
            BaseUrl = baseUrl;
        }

        public string BaseUrl { get; }

        public static async Task<LiveRelay> Start(CancellationToken ct)
        {
            if (AiLive.RecordDirectory is not { } directory)
            {
                return new LiveRelay(null, null, Constants.Defaults.BaseUrl);
            }

            var server = await AiWireServer.Start(ct);
            var proxy = new AiWireRecordingProxy(new Uri(Constants.Defaults.BaseUrl), directory, Constants.Adapter.Type).AttachTo(server);
            return new LiveRelay(server, proxy, server.BaseUrl);
        }

        public void AssertFixturesHoldNo(string key)
        {
            if (_proxy is null)
            {
                return;
            }

            _proxy.WrittenFiles.Should().NotBeEmpty();
            foreach (var file in _proxy.WrittenFiles)
            {
                // Assert on a boolean so a sanitizer miss never writes the key or the fixture body into the failure message.
                File.ReadAllText(file).Contains(key, StringComparison.Ordinal)
                    .Should().BeFalse("recorded fixture {0} must be sanitized of the key", Path.GetFileName(file));
            }
        }

        public async ValueTask DisposeAsync()
        {
            _proxy?.Dispose();
            if (_server is not null)
            {
                await _server.DisposeAsync();
            }
        }
    }
}
