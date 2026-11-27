using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.OpenAI.Initialization;

internal sealed class OpenAiAdapterContributor : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<OpenAiAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<OpenAiOptions>>().CurrentValue;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<OpenAiAdapterContributor>()
            ?? NullLogger<OpenAiAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (string.Equals(options.Transport, "cli", StringComparison.OrdinalIgnoreCase))
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                detail: "Disabled because Koan:Ai:OpenAI:Transport is set to 'cli'.");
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

        var apiKey = ResolveApiKey(options);
        var configuredConnection = configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);
        var trimmedBaseUrl = options.BaseUrl?.Trim().TrimEnd('/');
        var hasCustomBaseUrl = !string.IsNullOrWhiteSpace(trimmedBaseUrl)
            && !string.Equals(trimmedBaseUrl, Constants.Defaults.BaseUrl, StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrWhiteSpace(apiKey) &&
            string.IsNullOrWhiteSpace(configuredConnection) &&
            !hasCustomBaseUrl)
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                detail: "No API key, connection string, or custom BaseUrl configured.");
            KoanLog.BootInfo(logger, Constants.LogActions.Activation, "inactive",
                ("reason", "api-key-not-configured"));
            return ValueTask.FromResult<AiProviderActivation?>(null);
        }

        var endpoint = !string.IsNullOrWhiteSpace(configuredConnection)
            ? configuredConnection.Trim()
            : (!string.IsNullOrWhiteSpace(options.BaseUrl) ? options.BaseUrl.Trim() : Constants.Defaults.BaseUrl);

        var capabilities = BuildCapabilities(options);
        var source = AiProviderSources.Create(
            Constants.Adapter.Type,
            [endpoint],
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
            detail: $"Endpoint: {endpoint}");

        KoanLog.BootInfo(logger, Constants.LogActions.Activation, "ready",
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
        OpenAiAdapter adapter,
        OpenAiOptions options,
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

    private static string? ResolveApiKey(OpenAiOptions options) =>
        !string.IsNullOrWhiteSpace(options.ApiKey)
            ? options.ApiKey.Trim()
            : Environment.GetEnvironmentVariable(Constants.EnvironmentVariables.ApiKey)?.Trim();

    private static IReadOnlyDictionary<string, AiCapabilityConfig> BuildCapabilities(OpenAiOptions options) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Chat] = new() { Model = options.DefaultModel, AutoDownload = false },
            ["Embedding"] = new()
            {
                Model = options.EmbeddingModel,
                Dimensions = ResolveEmbeddingDimensions(options.EmbeddingModel),
                AutoDownload = false
            },
            [AiCapability.Vision] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.PdfIn] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.Streaming] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.JsonSchema] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.Tools] = new() { Model = options.DefaultModel, AutoDownload = false },
            [AiCapability.Imagine] = new() { Model = options.ImageModel, AutoDownload = false },
            [AiCapability.Edit] = new() { Model = options.ImageModel, AutoDownload = false },
            [AiCapability.Transcribe] = new() { Model = options.TranscribeModel, AutoDownload = false },
            [AiCapability.Speak] = new() { Model = options.SpeakModel, AutoDownload = false }
        };

    private static int ResolveEmbeddingDimensions(string? model) => model?.Trim().ToLowerInvariant() switch
    {
        "text-embedding-3-large" => 3072,
        "text-embedding-3-small" or "text-embedding-ada-002" => 1536,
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
