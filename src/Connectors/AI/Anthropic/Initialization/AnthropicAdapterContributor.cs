using Koan.AI.Connector.Anthropic.Infrastructure;
using Koan.AI.Connector.Anthropic.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core.Logging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Anthropic.Initialization;

internal sealed class AnthropicAdapterContributor : IAiProviderActivator
{
    public ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<AnthropicAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<AnthropicOptions>>().CurrentValue;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger<AnthropicAdapterContributor>()
            ?? NullLogger<AnthropicAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (string.Equals(options.Transport, "cli", StringComparison.OrdinalIgnoreCase))
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                detail: "Disabled because Koan:Ai:Anthropic:Transport is set to 'cli'.");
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

        var configuredConnection = configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);
        var endpoint = !string.IsNullOrWhiteSpace(configuredConnection)
            ? configuredConnection.Trim()
            : (!string.IsNullOrWhiteSpace(options.BaseUrl) ? options.BaseUrl.Trim() : Constants.Defaults.BaseUrl);

        var capabilities = BuildCapabilities(options.DefaultModel);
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
        AnthropicAdapter adapter,
        AnthropicOptions options,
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

    private static string? ResolveApiKey(AnthropicOptions options) =>
        !string.IsNullOrWhiteSpace(options.ApiKey)
            ? options.ApiKey.Trim()
            : Environment.GetEnvironmentVariable(Constants.EnvironmentVariables.ApiKey)?.Trim();

    private static IReadOnlyDictionary<string, AiCapabilityConfig> BuildCapabilities(string model) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = model, AutoDownload = false },
            ["Vision"] = new() { Model = model, AutoDownload = false },
            ["PdfIn"] = new() { Model = model, AutoDownload = false },
            ["JsonSchema"] = new() { Model = model, AutoDownload = false },
            ["Tools"] = new() { Model = model, AutoDownload = false },
            ["Streaming"] = new() { Model = model, AutoDownload = false }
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
