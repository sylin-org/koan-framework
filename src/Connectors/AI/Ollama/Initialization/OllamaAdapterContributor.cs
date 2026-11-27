using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Connector.Ollama.Infrastructure;
using Koan.AI.Connector.Ollama.Options;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Logging;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Ollama.Initialization;

internal sealed class OllamaAdapterContributor : IAiProviderActivator
{
    public async ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<OllamaAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<OllamaOptions>>().CurrentValue;
        var aiOptions = services.GetRequiredService<IOptions<AiOptions>>().Value;
        var logger = services.GetRequiredService<ILogger<OllamaAdapterContributor>>();
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (sourceRegistry.TryGetSource(Constants.Adapter.Type, out var existing))
        {
            var existingEndpoint = FirstEndpoint(existing);
            adapter.SetDefaultEndpoint(existingEndpoint);
            RegisterDescriptor(
                catalog,
                adapter,
                existing?.Priority ?? 50,
                AiEndpointState.Functional,
                existingEndpoint is not null ? $"Endpoint: {existingEndpoint}" : "Configured via existing AI source.");
            return new AiProviderActivation { Adapter = adapter };
        }

        var configuredConnection = configuration.GetConnectionString("Ollama");
        var configuredEndpoints = options.Endpoints
            .Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .ToArray();
        if (!string.IsNullOrWhiteSpace(configuredConnection) && configuredEndpoints.Length > 0)
        {
            throw new InvalidOperationException(
                "Ollama placement is configured twice. Use ConnectionStrings:Ollama for one endpoint or " +
                "Koan:Ai:Ollama:Endpoints for a mesh, not both.");
        }

        string[] endpoints;
        string origin;
        var autoDiscovered = false;

        if (configuredEndpoints.Length > 0)
        {
            endpoints = configuredEndpoints;
            origin = "explicit-config";
        }
        else if (!string.IsNullOrWhiteSpace(configuredConnection))
        {
            endpoints = [await ResolveRequiredConnection(
                services,
                configuredConnection,
                options,
                cancellationToken).ConfigureAwait(false)];
            origin = "explicit-config";
        }
        else if (ShouldDiscover(aiOptions))
        {
            var discovered = await Discover(services, options, cancellationToken).ConfigureAwait(false);
            if (discovered is null)
            {
                RegisterDescriptor(
                    catalog,
                    adapter,
                    50,
                    AiEndpointState.Unavailable,
                    "No reachable local or container Ollama endpoint discovered.");
                KoanLog.BootInfo(logger, LogActions.Discovery, "inactive", ("reason", "no-ready-endpoint"));
                return new AiProviderActivation { Adapter = adapter };
            }

            endpoints = [discovered];
            origin = "auto-discovery";
            autoDiscovered = true;
        }
        else
        {
            RegisterDescriptor(
                catalog,
                adapter,
                50,
                AiEndpointState.Unavailable,
                "Auto-discovery is disabled and no Ollama endpoint is configured.");
            KoanLog.BootInfo(logger, LogActions.Discovery, "inactive", ("reason", "auto-discovery-disabled"));
            return new AiProviderActivation { Adapter = adapter };
        }

        var capabilities = Capabilities(options.DefaultModel);
        var source = AiProviderSources.Create(
            Constants.Adapter.Type,
            endpoints,
            capabilities,
            origin,
            autoDiscovered);
        adapter.SetDefaultEndpoint(FirstEndpoint(source));

        RegisterDescriptor(
            catalog,
            adapter,
            source.Priority,
            AiEndpointState.Functional,
            $"Endpoints: {string.Join(", ", endpoints)}");

        KoanLog.BootInfo(logger, LogActions.Discovery, "ready",
            ("members", source.Members.Count),
            ("origin", source.Origin),
            ("model", options.DefaultModel));

        return new AiProviderActivation { Adapter = adapter, Sources = [source] };
    }

    private static void RegisterDescriptor(
        IAiEndpointCatalog? catalog,
        OllamaAdapter adapter,
        int priority,
        AiEndpointState state,
        string? detail)
    {
        catalog?.Register(new AiEndpointDescriptor(
            Id: Constants.Adapter.Type,
            Name: adapter.Name,
            ProviderFamily: Constants.Adapter.Type,
            Transport: "local",
            State: state,
            Version: null,
            Capabilities: adapter.Capabilities,
            BaselinePriority: priority,
            SetupHint: "Start Ollama on localhost:11434 or configure ConnectionStrings:Ollama",
            Detail: detail));
    }

    private static async Task<string> ResolveRequiredConnection(
        IServiceProvider services,
        string connection,
        OllamaOptions options,
        CancellationToken cancellationToken)
    {
        if (!IsZenGardenIntent(connection)) return connection;

        var coordinator = services.GetRequiredService<IServiceDiscoveryCoordinator>();
        var result = await coordinator.ResolveServiceIntent(
            Constants.Adapter.Type,
            connection,
            DiscoveryContextFor(options),
            cancellationToken).ConfigureAwait(false);
        if (result.IsSuccessful && !string.IsNullOrWhiteSpace(result.ServiceUrl)) return result.ServiceUrl;

        throw new InvalidOperationException(
            "Ollama explicit Zen Garden intent could not be satisfied. Reference and enable Koan.ZenGarden with " +
            "a ready Ollama offering, choose automatic discovery, or configure a native Ollama HTTP endpoint.");
    }

    private static bool IsZenGardenIntent(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, "zen-garden", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> Discover(
        IServiceProvider services,
        OllamaOptions options,
        CancellationToken cancellationToken)
    {
        var coordinator = services.GetService<IServiceDiscoveryCoordinator>();
        if (coordinator is null) return null;
        var result = await coordinator.DiscoverService(
            Constants.Adapter.Type,
            DiscoveryContextFor(options),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccessful ? result.ServiceUrl : null;
    }

    private static DiscoveryContext DiscoveryContextFor(OllamaOptions options) => new()
    {
        OrchestrationMode = KoanEnv.OrchestrationMode,
        HealthCheckTimeout = TimeSpan.FromMilliseconds(750),
        RequiredCapabilities = options.RequiredCapabilities
            .Append(options.DefaultModel)
            .Where(static capability => !string.IsNullOrWhiteSpace(capability))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray(),
        Parameters = new Dictionary<string, object>
        {
            ["requiredModel"] = options.DefaultModel
        }
    };

    private static IReadOnlyDictionary<string, AiCapabilityConfig> Capabilities(string model) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = model },
            ["Embedding"] = new() { Model = model }
        };

    // Production is the gate, not Development. This used to read IsDevelopment, which silently refused
    // discovery in Staging, Test, and CI -- environments where probing a local endpoint is exactly as
    // reasonable as it is on a laptop, and where MESS-0026 says discovery should be on.
    private static bool ShouldDiscover(AiOptions options) =>
        options.AutoDiscoveryEnabled && KoanEnv.Gate.Allows(new KoanMagic(
            Capability: "Ollama endpoint auto-discovery",
            Risk: "Koan probes well-known local addresses and adopts whatever answers, which in production "
                + "means the model serving your users is whatever happened to be listening.",
            Remedy: "configure the endpoint explicitly, or set AllowDiscoveryInNonDev to accept discovery there",
            Consent: options.AllowDiscoveryInNonDev));

    private static Uri? FirstEndpoint(AiSourceDefinition? source)
    {
        var value = source?.Members
            .OrderBy(static member => member.Order)
            .Select(static member => member.ConnectionString)
            .FirstOrDefault(static endpoint => !string.IsNullOrWhiteSpace(endpoint));
        return Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ? endpoint : null;
    }

    private static class LogActions
    {
        public const string Discovery = "ollama.discovery";
    }
}
