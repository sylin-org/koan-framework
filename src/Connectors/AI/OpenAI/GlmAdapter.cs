using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Koan.AI.Resilience;
using Microsoft.Extensions.Logging;

namespace Koan.AI.Connector.OpenAI;

/// <summary>
/// Provider <c>glm</c> (Zhipu AI / Z.ai): the OpenAI chat-completions wire under the GLM dialect
/// (<see cref="OpenAiWireDialect.Glm"/>), exposing only what GLM documents for this package: chat, streaming, tools,
/// <c>json_object</c> structured output, vision through <see cref="GlmOptions.VisionModel"/>, and embeddings on the
/// mainland endpoint. It is its own adapter type so the provider plan can hold it beside <c>openai</c>.
/// </summary>
internal sealed class GlmAdapter :
    IChatAdapter,
    IEmbedAdapter,
    IAiSourceInspector,
    IDisposable
{
    private readonly OpenAiAdapter _wire;

    public GlmAdapter(HttpClient http, ILogger<GlmAdapter> logger, GlmOptions? options)
        : this(http, logger, options, new AiRetryOptions(), TimeProvider.System)
    {
    }

    internal GlmAdapter(
        HttpClient http,
        ILogger<GlmAdapter> logger,
        GlmOptions? options,
        AiRetryOptions retry,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(logger);
        Options = options ?? new GlmOptions();
        Dialect = OpenAiWireDialect.Glm(Options.BaseUrl, Options.VisionModel);
        _wire = new OpenAiAdapter(http, logger, ToWireOptions(Options), Dialect, retry, timeProvider);
    }

    /// <summary>The bound GLM options.</summary>
    internal GlmOptions Options { get; }

    /// <summary>The GLM wire dialect (capabilities depend on the configured endpoint).</summary>
    internal OpenAiWireDialect Dialect { get; }

    public string Id => _wire.Id;
    public string Name => _wire.Name;
    public string Type => _wire.Type;
    public IAiModelManager? ModelManager => null;
    public IReadOnlySet<string> Capabilities => _wire.Capabilities;

    public bool CanServe(AiChatRequest request) => true;

    internal void SetDefaultEndpoint(Uri? endpoint) => _wire.SetDefaultEndpoint(endpoint);

    public Task<AiChatResponse> Chat(AiChatRequest request, CancellationToken ct = default)
        => _wire.Chat(request, ct);

    public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default)
        => _wire.Stream(request, ct);

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
        => _wire.Embed(request, ct);

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => _wire.ListModels(ct);

    public Task<AiSourceInspection> InspectAsync(AiSourceCandidate candidate, CancellationToken ct = default)
        => _wire.InspectAsync(candidate, ct);

    public void Dispose() => _wire.Dispose();

    /// <summary>The first configured GLM key: <c>Koan:Ai:Glm:ApiKey</c>, then <c>GLM_API_KEY</c>, then <c>ZHIPU_API_KEY</c>.</summary>
    internal static string? ResolveApiKey(GlmOptions options)
        => OpenAiWireDialect.Glm(options.BaseUrl, options.VisionModel).ResolveApiKey(options.ApiKey);

    private static OpenAiOptions ToWireOptions(GlmOptions options) => new()
    {
        // The key is re-resolved per request (configured key, then GLM_API_KEY, then ZHIPU_API_KEY).
        ApiKey = options.ApiKey,
        BaseUrl = string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Glm.BaseUrl : options.BaseUrl.Trim(),
        DefaultModel = options.DefaultModel,
        EmbeddingModel = options.EmbeddingModel,
        RequestTimeoutSeconds = options.RequestTimeoutSeconds > 0
            ? options.RequestTimeoutSeconds
            : Constants.Glm.RequestTimeoutSeconds,
        Transport = Constants.Glm.Transport
    };
}
