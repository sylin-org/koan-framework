using Koan.AI.Connector.Gemini.Infrastructure;
using Koan.AI.Connector.Gemini.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Gemini.Initialization;

internal sealed class GeminiAdapterContributor : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<GeminiAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<GeminiOptions>>().CurrentValue;
        var logger = services.GetService<ILogger<GeminiAdapterContributor>>()
                     ?? NullLogger<GeminiAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (string.Equals(options.Transport, "cli", StringComparison.OrdinalIgnoreCase))
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                detail: "Disabled because Koan:Ai:Gemini:Transport is set to 'cli'.");
            return ValueTask.FromResult<AiProviderActivation?>(null);
        }

        if (sourceRegistry.TryGetSource(Constants.Adapter.Type, out var existing))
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

        var apiKey = options.ResolveApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                detail: "No API key configured.");
            KoanLog.BootInfo(logger, Constants.LogActions.Activation, "inactive",
                ("reason", "api-key-not-configured"));
            return ValueTask.FromResult<AiProviderActivation?>(null);
        }

        var baseUrl = string.IsNullOrWhiteSpace(options.BaseUrl)
            ? Constants.Defaults.BaseUrl
            : options.BaseUrl.Trim();
        var capabilities = Capabilities(options);

        var source = AiProviderSources.Create(
            Constants.Adapter.Type,
            [baseUrl],
            capabilities,
            origin: "explicit-config",
            isAutoDiscovered: false,
            priority: options.Priority);
        adapter.SetDefaultEndpoint(FirstEndpoint(source));
        RegisterDescriptor(
            catalog,
            adapter,
            options,
            AiEndpointState.Functional,
            detail: $"Endpoint: {baseUrl}");

        KoanLog.BootInfo(logger, Constants.LogActions.Activation, "ready",
            ("model", options.DefaultModel),
            ("embeddingModel", options.EmbeddingModel),
            ("imageModel", options.ImageModel),
            ("priority", options.Priority));

        return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        });
    }

    private static void RegisterDescriptor(
        IAiEndpointCatalog? catalog,
        GeminiAdapter adapter,
        GeminiOptions options,
        AiEndpointState state,
        string? detail)
    {
        catalog?.Register(new AiEndpointDescriptor(
            Id: Constants.Adapter.Type,
            Name: Constants.Adapter.DisplayName,
            ProviderFamily: Constants.Adapter.Type,
            Transport: "cloud",
            State: state,
            Version: null,
            Capabilities: adapter.Capabilities,
            BaselinePriority: options.Priority,
            SetupHint: Constants.Adapter.SetupHint,
            Detail: detail));
    }

    private static IReadOnlyDictionary<string, AiCapabilityConfig> Capabilities(GeminiOptions options) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = options.DefaultModel },
            ["Embedding"] = new()
            {
                Model = options.EmbeddingModel,
                Dimensions = ResolveEmbeddingDimensions(options.EmbeddingModel)
            },
            [AiCapability.Vision] = new() { Model = options.DefaultModel },
            [AiCapability.AudioIn] = new() { Model = options.DefaultModel },
            [AiCapability.PdfIn] = new() { Model = options.DefaultModel },
            [AiCapability.JsonSchema] = new() { Model = options.DefaultModel },
            [AiCapability.Tools] = new() { Model = options.DefaultModel },
            [AiCapability.Streaming] = new() { Model = options.DefaultModel },
            [AiCapability.Imagine] = new() { Model = options.ImageModel },
            [AiCapability.Edit] = new() { Model = options.ImageModel }
        };

    private static int ResolveEmbeddingDimensions(string? model) => model?.Trim().ToLowerInvariant() switch
    {
        "gemini-embedding-001" => 3072,
        "text-embedding-004" or "embedding-001" => 768,
        var value when value is not null && value.StartsWith("gemini-embedding", StringComparison.Ordinal) => 768,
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
