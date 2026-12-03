using Koan.Core.Failures;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Connectors.Testing;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging.Abstractions;

namespace Koan.AI.Connector.OpenAI.Tests;

/// <summary>
/// Opt-in live cells (D6): each runs only when <c>KOAN_AI_LIVE=1</c> AND the provider key is present, so the ratchet
/// skips them even on a machine whose environment holds real keys. Each uses a one-line prompt and at most 16 output
/// tokens, and writes one <c>KOAN_AI_LIVE_RECEIPT {json}</c> line for <c>scripts/verify-ai-live.ps1</c>. With
/// <c>KOAN_AI_RECORD_DIR</c> set, the adapter talks to the loopback wire server's recording proxy, which forwards to
/// the real API and writes sanitized fixtures; the cell then proves no fixture carries the key.
/// </summary>
public sealed class LiveProviderSpec(ITestOutputHelper output)
{
    private const string LiveCategory = "LiveAi";
    private const string ReceiptPrefix = "KOAN_AI_LIVE_RECEIPT ";
    private const string GlmUnknownModelCode = "1211";
    private const int MaxOutputTokens = 16;
    private const string ChatPrompt = "Reply with the single word: pong.";
    private const string EmbeddingInput = "Koan wire conformance";

    private const string OpenAiKeyVariable = "OPENAI_API_KEY";
    private const string GlmKeyVariable = "GLM_API_KEY";
    private const string GlmKeyAliasVariable = "ZHIPU_API_KEY";
    private const string OpenAiUpstream = "https://api.openai.com";

    // The standard .NET environment spelling of Koan:Ai:Glm:BaseUrl, so a Z.ai international key can be exercised.
    private const string GlmBaseUrlVariable = "Koan__Ai__Glm__BaseUrl";
    private const string GlmDefaultBase = "https://open.bigmodel.cn/api/paas/v4";
    private const string GlmInternationalHost = "api.z.ai";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task OpenAi_live_chat()
    {
        Assert.SkipUnless(AiLive.Ready(OpenAiKeyVariable), "Live OpenAI chat runs only with KOAN_AI_LIVE=1 and OPENAI_API_KEY set.");
        var key = AiLive.Key(OpenAiKeyVariable)!;
        await using var target = await LiveTarget.Start("openai", OpenAiUpstream, Ct);
        using var adapter = new OpenAiAdapter(
            target.CreateClient(),
            NullLogger<OpenAiAdapter>.Instance,
            new OpenAiOptions { ApiKey = key, BaseUrl = target.BaseUrl },
            new AiRetryOptions(),
            TimeProvider.System);

        await RunChat(adapter, "openai", vendorOptions: null);
        target.AssertFixturesExclude(key);
    }

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task OpenAi_live_embedding()
    {
        Assert.SkipUnless(AiLive.Ready(OpenAiKeyVariable), "Live OpenAI embedding runs only with KOAN_AI_LIVE=1 and OPENAI_API_KEY set.");
        var key = AiLive.Key(OpenAiKeyVariable)!;
        await using var target = await LiveTarget.Start("openai", OpenAiUpstream, Ct);
        using var adapter = new OpenAiAdapter(
            target.CreateClient(),
            NullLogger<OpenAiAdapter>.Instance,
            new OpenAiOptions { ApiKey = key, BaseUrl = target.BaseUrl },
            new AiRetryOptions(),
            TimeProvider.System);

        await RunEmbedding(adapter, "openai");
        target.AssertFixturesExclude(key);
    }

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task Glm_live_chat()
    {
        Assert.SkipUnless(
            AiLive.Ready(GlmKeyVariable, GlmKeyAliasVariable),
            "Live GLM chat runs only with KOAN_AI_LIVE=1 and GLM_API_KEY (or ZHIPU_API_KEY) set.");
        var key = AiLive.Key(GlmKeyVariable, GlmKeyAliasVariable)!;
        await using var target = await LiveTarget.Start("glm", GlmBase, Ct);
        using var adapter = new GlmAdapter(
            target.CreateClient(),
            NullLogger<GlmAdapter>.Instance,
            new GlmOptions { ApiKey = key, BaseUrl = target.BaseUrl },
            new AiRetryOptions(),
            TimeProvider.System);

        // GLM-4.6+ think by default; with a 16-token budget the answer would be spent on reasoning.
        using var thinking = JsonDocument.Parse("""{"type":"disabled"}""");
        await RunChat(adapter, "glm", new Dictionary<string, JsonElement> { ["thinking"] = thinking.RootElement.Clone() });
        target.AssertFixturesExclude(key);
    }

    [Fact]
    [Trait("Category", LiveCategory)]
    public async Task Glm_live_embedding()
    {
        Assert.SkipUnless(
            AiLive.Ready(GlmKeyVariable, GlmKeyAliasVariable),
            "Live GLM embedding runs only with KOAN_AI_LIVE=1 and GLM_API_KEY (or ZHIPU_API_KEY) set.");
        Assert.SkipWhen(
            new Uri(GlmBase).Host.Equals(GlmInternationalHost, StringComparison.OrdinalIgnoreCase),
            "The api.z.ai endpoint documents no /embeddings route; GLM embeddings are verified on open.bigmodel.cn.");
        var key = AiLive.Key(GlmKeyVariable, GlmKeyAliasVariable)!;
        await using var target = await LiveTarget.Start("glm", GlmBase, Ct);
        using var adapter = new GlmAdapter(
            target.CreateClient(),
            NullLogger<GlmAdapter>.Instance,
            new GlmOptions { ApiKey = key, BaseUrl = target.BaseUrl },
            new AiRetryOptions(),
            TimeProvider.System);

        await RunEmbedding(adapter, "glm");
        target.AssertFixturesExclude(key);
    }

    private static string GlmBase
        => Environment.GetEnvironmentVariable(GlmBaseUrlVariable) is { } configured && !string.IsNullOrWhiteSpace(configured)
            ? configured.Trim().TrimEnd('/')
            : GlmDefaultBase;

    private async Task RunChat(IChatAdapter adapter, string provider, IDictionary<string, JsonElement>? vendorOptions)
    {
        var stopwatch = Stopwatch.StartNew();
        AiChatResponse response;
        try
        {
            response = await adapter.Chat(new AiChatRequest
            {
                Messages = [new AiMessage("user", ChatPrompt)],
                Options = new AiPromptOptions { MaxOutputTokens = MaxOutputTokens, VendorOptions = vendorOptions }
            }, Ct);
        }
        catch (AiProviderException failure) when (BlockedReason(failure) is { } reason)
        {
            WriteBlocked(provider, "chat", reason);
            Assert.Skip(reason);
            return;
        }

        stopwatch.Stop();

        WriteReceipt(provider, "chat", response.Model, stopwatch.Elapsed, response.TokensIn, response.TokensOut);
        response.AdapterId.Should().Be(provider);
        response.Text.Should().NotBeNullOrWhiteSpace();
        response.TokensIn.Should().BeGreaterThan(0);
    }

    private async Task RunEmbedding(IEmbedAdapter adapter, string provider)
    {
        var stopwatch = Stopwatch.StartNew();
        AiEmbeddingsResponse response;
        try
        {
            response = await adapter.Embed(new AiEmbeddingsRequest { Input = [EmbeddingInput] }, Ct);
        }
        catch (AiProviderException failure) when (BlockedReason(failure) is { } reason)
        {
            WriteBlocked(provider, "embedding", reason);
            Assert.Skip(reason);
            return;
        }

        stopwatch.Stop();

        WriteReceipt(provider, "embedding", response.Model, stopwatch.Elapsed, tokensIn: null, tokensOut: null);
        response.Vectors.Should().ContainSingle().Which.Should().NotBeEmpty();
        response.Dimension.Should().BeGreaterThan(0);
    }

    private void WriteReceipt(string provider, string operation, string? model, TimeSpan latency, int? tokensIn, int? tokensOut)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("provider", provider);
            writer.WriteString("operation", operation);
            writer.WriteString("model", model);
            writer.WriteNumber("latencyMs", (long)Math.Round(latency.TotalMilliseconds));
            WriteOptional(writer, "tokensIn", tokensIn);
            WriteOptional(writer, "tokensOut", tokensOut);
            writer.WriteEndObject();
        }

        output.WriteLine(ReceiptPrefix + Encoding.UTF8.GetString(buffer.ToArray()));
    }

    /// <summary>
    /// A refusal that is about the account behind the key, not about Koan's wire: it cannot be fixed here and it
    /// is not a pass, so the cell reports it as blocked and skips. Everything else stays a failure.
    /// </summary>
    private static string? BlockedReason(AiProviderException failure)
    {
        var code = failure.ProviderErrorCode ?? "no vendor code";
        if (failure.Kind == AdapterFailureKind.Forbidden)
        {
            return $"blocked: the account behind this key was refused ({code}); add credit or access and run again";
        }

        // GLM 1211: the model id does not exist in this account's catalog (the Z.ai catalog lists no embedding model).
        return failure.Kind == AdapterFailureKind.InvalidRequest && failure.ProviderErrorCode == GlmUnknownModelCode
            ? $"blocked: this account's catalog does not offer the requested model ({code})"
            : null;
    }

    private void WriteBlocked(string provider, string operation, string reason)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("provider", provider);
            writer.WriteString("operation", operation);
            writer.WriteString("blocked", reason);
            writer.WriteEndObject();
        }

        output.WriteLine(ReceiptPrefix + Encoding.UTF8.GetString(buffer.ToArray()));
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, int? value)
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

    /// <summary>The adapter's base: the real API, or — when <c>KOAN_AI_RECORD_DIR</c> is set — a loopback wire server
    /// whose recording proxy forwards to it and writes sanitized fixtures.</summary>
    private sealed class LiveTarget : IAsyncDisposable
    {
        private static readonly TimeSpan ClientTimeout = TimeSpan.FromSeconds(60);

        private readonly AiWireServer? _server;
        private readonly AiWireRecordingProxy? _proxy;

        private LiveTarget(string baseUrl, AiWireServer? server, AiWireRecordingProxy? proxy)
        {
            BaseUrl = baseUrl;
            _server = server;
            _proxy = proxy;
        }

        public string BaseUrl { get; }

        public static async Task<LiveTarget> Start(string provider, string upstreamBase, CancellationToken ct)
        {
            var directory = AiLive.RecordDirectory;
            if (directory is null)
            {
                return new LiveTarget(upstreamBase, null, null);
            }

            // The proxy forwards path + query to the upstream authority, so the adapter keeps the upstream path.
            var upstream = new Uri(upstreamBase, UriKind.Absolute);
            var server = await AiWireServer.Start(ct);
            var proxy = new AiWireRecordingProxy(new Uri(upstream.GetLeftPart(UriPartial.Authority)), directory, provider).AttachTo(server);
            return new LiveTarget(server.BaseUrl + upstream.AbsolutePath.TrimEnd('/'), server, proxy);
        }

        public HttpClient CreateClient()
            => AiHttpClientFactory.Create(new AiRetryOptions(), TimeProvider.System, ClientTimeout, new Uri(BaseUrl, UriKind.Absolute));

        public void AssertFixturesExclude(string key)
        {
            if (_proxy is null)
            {
                return;
            }

            _proxy.WrittenFiles.Should().NotBeEmpty();
            foreach (var file in _proxy.WrittenFiles)
            {
                File.ReadAllText(file).Should().NotContain(key, "fixtures are sanitized before they are written");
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
