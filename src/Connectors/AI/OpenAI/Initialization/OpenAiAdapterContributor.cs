using Koan.AI.Connector.OpenAI.Infrastructure;
using Koan.AI.Connector.OpenAI.Options;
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

        if (sourceRegistry.TryGetSource(Constants.Adapter.Type, out var existing))
        {
            adapter.SetDefaultEndpoint(FirstEndpoint(existing));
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

        KoanLog.BootInfo(logger, Constants.LogActions.Activation, "ready",
            ("endpoint", endpoint),
            ("model", options.DefaultModel));

        return ValueTask.FromResult<AiProviderActivation?>(new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        });
    }

    private static string? ResolveApiKey(OpenAiOptions options) =>
        !string.IsNullOrWhiteSpace(options.ApiKey)
            ? options.ApiKey.Trim()
            : Environment.GetEnvironmentVariable(Constants.EnvironmentVariables.ApiKey)?.Trim();

    private static IReadOnlyDictionary<string, AiCapabilityConfig> BuildCapabilities(OpenAiOptions options) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = options.DefaultModel, AutoDownload = false },
            ["Embedding"] = new() { Model = options.EmbeddingModel, AutoDownload = false },
            ["Vision"] = new() { Model = options.DefaultModel, AutoDownload = false },
            ["JsonSchema"] = new() { Model = options.DefaultModel, AutoDownload = false },
            ["Tools"] = new() { Model = options.DefaultModel, AutoDownload = false },
            ["Imagine"] = new() { Model = options.ImageModel, AutoDownload = false },
            ["Edit"] = new() { Model = options.ImageModel, AutoDownload = false },
            ["Transcribe"] = new() { Model = options.TranscribeModel, AutoDownload = false },
            ["Speak"] = new() { Model = options.SpeakModel, AutoDownload = false }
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
