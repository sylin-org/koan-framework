using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.OpenAI.Initialization;

/// <summary>
/// Activates provider <c>glm</c> with zero network calls: inactive (an <c>Unavailable</c> descriptor) without a key in
/// <c>Koan:Ai:Glm:ApiKey</c>, <c>GLM_API_KEY</c>, or <c>ZHIPU_API_KEY</c>; otherwise one source named <c>glm</c> on
/// <see cref="GlmOptions.BaseUrl"/> advertising only the capabilities GLM documents for that endpoint.
/// </summary>
internal sealed class GlmAdapterContributor : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<GlmAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<GlmOptions>>().CurrentValue;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<GlmAdapterContributor>()
            ?? NullLogger<GlmAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (sourceRegistry.TryGetSource(Constants.Glm.Type, out var existing))
        {
            var existingEndpoint = FirstEndpoint(existing);
            adapter.SetDefaultEndpoint(existingEndpoint);
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Functional,
                detail: existingEndpoint is not null ? $"Endpoint: {existingEndpoint}" : "Configured via existing AI source.");
            return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation { Adapter = adapter });
        }

        if (string.IsNullOrWhiteSpace(GlmAdapter.ResolveApiKey(options)))
        {
            RegisterDescriptor(catalog, adapter, options, AiEndpointState.Unavailable, Constants.Glm.InactiveDetail);
            KoanLog.BootInfo(logger, Constants.LogActions.GlmActivation, "inactive",
                ("reason", "api-key-not-configured"));
            return ValueTask.FromResult<AiProviderActivation?>(null);
        }

        var endpoint = string.IsNullOrWhiteSpace(options.BaseUrl) ? Constants.Glm.BaseUrl : options.BaseUrl.Trim();
        var source = AiProviderSources.Create(
            Constants.Glm.Type,
            [endpoint],
            BuildCapabilities(options, adapter.Dialect.EmbeddingsPath is not null),
            origin: Constants.Glm.Origin,
            isAutoDiscovered: false,
            priority: options.Priority);

        adapter.SetDefaultEndpoint(FirstEndpoint(source));
        var detail = adapter.Dialect.EmbeddingsPath is null
            ? $"Endpoint: {endpoint}. {Constants.Glm.EmbeddingsUndocumentedDetail}"
            : $"Endpoint: {endpoint}";
        RegisterDescriptor(catalog, adapter, options, AiEndpointState.Functional, detail);

        KoanLog.BootInfo(logger, Constants.LogActions.GlmActivation, "ready",
            ("endpoint", endpoint),
            ("model", options.DefaultModel));

        return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        });
    }

    private static void RegisterDescriptor(
        IAiEndpointCatalog? catalog,
        GlmAdapter adapter,
        GlmOptions options,
        AiEndpointState state,
        string? detail)
    {
        catalog?.Register(new AiEndpointDescriptor(
            Id: Constants.Glm.Type,
            Name: Constants.Glm.DisplayName,
            ProviderFamily: Constants.Glm.Type,
            Transport: Constants.Glm.Transport,
            State: state,
            Version: null,
            Capabilities: adapter.Capabilities,
            BaselinePriority: options.Priority,
            SetupHint: Constants.Glm.SetupHint,
            Detail: detail));
    }

    private static IReadOnlyDictionary<string, AiCapabilityConfig> BuildCapabilities(GlmOptions options, bool embeddings)
    {
        var capabilities = new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.Vision] = new() { Model = options.VisionModel, AutoDownload = false },
            [AiCapability.Streaming] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.Tools] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.JsonMode] = new() { Model = options.DefaultModel, AutoDownload = false }
        };

        if (embeddings)
        {
            capabilities[EmbeddingCapabilityKey] = new()
            {
                Model = options.EmbeddingModel,
                Dimensions = ResolveEmbeddingDimensions(options.EmbeddingModel),
                AutoDownload = false
            };
        }

        return capabilities;
    }

    // The source-level key the cloud contributors use for embeddings (see OpenAiAdapterContributor).
    private const string EmbeddingCapabilityKey = "Embedding";

    private static int ResolveEmbeddingDimensions(string? model) => model?.Trim().ToLowerInvariant() switch
    {
        Constants.Glm.EmbeddingModel => Constants.Glm.EmbeddingDimensions,
        Constants.Glm.EmbeddingModelV2 => Constants.Glm.EmbeddingDimensionsV2,
        _ => 0
    };

    private static Uri? FirstEndpoint(AiSourceDefinition? source)
    {
        var value = source?.Members
            .OrderBy(static member => member.Order)
            .Select(static member => member.ConnectionString)
            .FirstOrDefault(static endpoint => !string.IsNullOrWhiteSpace(endpoint));
        return Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ? endpoint : null;
    }
}
