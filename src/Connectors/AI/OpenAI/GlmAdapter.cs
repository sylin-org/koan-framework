using Koan.AI.Contracts;
using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Koan.Core.Http;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// Provider <c>glm</c> (Zhipu AI / Z.ai): the OpenAI chat-completions wire under the GLM dialect
/// (<see cref="OpenAiWireDialect.Glm"/>), exposing only what GLM documents for this package: chat, streaming, tools,
/// <c>json_object</c> structured output, vision through <see cref="GlmOptions.VisionModel"/>, and embeddings on the
/// mainland endpoint (<see cref="GlmEmbeddingAdapter"/>, which activation elects there; an endpoint without the route
/// gets this adapter, which does not embed). It is its own adapter type so the provider plan can hold it beside
/// <c>openai</c>.
/// </summary>
internal class GlmAdapter :
    IChatStream,
    IToolCalls,
    IAiSourceInspector,
    IDisposable
{
    private readonly OpenAiAdapter _wire;

    /// <summary>Creates the GLM adapter over <paramref name="http"/>, which <see cref="CreateHttp"/> bound to the
    /// same <paramref name="options"/>.</summary>
    public GlmAdapter(AdapterHttp http, ILogger<GlmAdapter> logger, GlmOptions? options)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(logger);
        Options = options ?? new GlmOptions();
        Dialect = OpenAiWireDialect.Glm(Options.BaseUrl, Options.VisionModel);
        _wire = new OpenAiAdapter(http, logger, ToWireOptions(Options), Dialect);
        Ai = _wire.Ai;
    }

    /// <summary>The client the GLM adapter is handed: the GLM base, the first configured GLM key, the GLM timeout, and
    /// <paramref name="retry"/> on <paramref name="time"/>.</summary>
    internal static AdapterHttp CreateHttp(GlmOptions? options, AiRetryOptions retry, TimeProvider time)
    {
        var resolved = options ?? new GlmOptions();
        return OpenAiAdapter.CreateHttp(
            ToWireOptions(resolved),
            OpenAiWireDialect.Glm(resolved.BaseUrl, resolved.VisionModel),
            retry,
            time);
    }

    /// <summary>The bound GLM options.</summary>
    internal GlmOptions Options { get; }

    /// <summary>The GLM wire dialect (capabilities depend on the configured endpoint).</summary>
    internal OpenAiWireDialect Dialect { get; }

    public string Id => _wire.Id;
    public string Name => _wire.Name;
    public string Type => _wire.Type;
    public IAiModelManager? ModelManager => null;
    public AiProfile Ai { get; }

    public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        => _wire.Chat(request, ct);

    public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default)
        => _wire.Stream(request, ct);

    public Task<AiSourceInspection> Inspect(AiSourceCandidate candidate, CancellationToken ct = default)
        => _wire.Inspect(candidate, ct);

    public void Dispose() => _wire.Dispose();

    /// <summary>The wire the GLM adapter speaks through.</summary>
    private protected OpenAiAdapter Wire => _wire;

    /// <summary>The first configured GLM key: <c>Koan:Ai:Glm:ApiKey</c>, then <c>GLM_API_KEY</c>, then <c>ZHIPU_API_KEY</c>.</summary>
    internal static string? ResolveApiKey(GlmOptions options)
        => OpenAiWireDialect.Glm(options.BaseUrl, options.VisionModel).ResolveApiKey(options.ApiKey);

    private static OpenAiOptions ToWireOptions(GlmOptions options) => new()
    {
        // The key is resolved once, when the client is bound (configured key, then GLM_API_KEY, then ZHIPU_API_KEY).
        ApiKey = options.ApiKey,
        BaseUrl = string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Glm.BaseUrl : options.BaseUrl.Trim(),
        DefaultModel = options.DefaultModel,
        EmbeddingModel = options.EmbeddingModel,
        RequestTimeoutSeconds = options.RequestTimeoutSeconds > 0
            ? options.RequestTimeoutSeconds
            : Constants.Glm.RequestTimeoutSeconds,
        Priority = options.Priority
    };
}

/// <summary>The GLM adapter on an endpoint that documents <c>/embeddings</c> (the mainland host).</summary>
internal sealed class GlmEmbeddingAdapter(AdapterHttp http, ILogger<GlmAdapter> logger, GlmOptions? options)
    : GlmAdapter(http, logger, options), IEmbed
{
    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        => Wire.Embed(request, ct);
}
