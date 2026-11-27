using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.AI.Connector.ComfyUi.Options;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Options;
using Koan.AI.Contracts.Sources;
using Koan.AI.Providers;
using Koan.Core;
using Koan.Core.Logging;
using Koan.Core.Orchestration;
using Koan.Core.Orchestration.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.ComfyUi.Initialization;

internal sealed class ComfyUiAdapterContributor : IAiProviderActivator
{
    public async ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<ComfyUiAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<ComfyUiOptions>>().CurrentValue;
        var aiOptions = services.GetRequiredService<IOptions<AiOptions>>().Value;
        var logger = services.GetService<ILogger<ComfyUiAdapterContributor>>()
                     ?? NullLogger<ComfyUiAdapterContributor>.Instance;
        var catalog = services.GetService<IAiEndpointCatalog>();

        if (sourceRegistry.TryGetSource(Constants.Adapter.Type, out var existing))
        {
            var existingEndpoint = FirstEndpoint(existing);
            adapter.SetDefaultEndpoint(existingEndpoint);
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Functional,
                existingEndpoint is not null ? $"Endpoint: {existingEndpoint}" : "Configured via existing AI source.");
            return new AiProviderActivation { Adapter = adapter };
        }

        var configuredConnection = configuration.GetConnectionString(Constants.Configuration.ConnectionStringName);
        var configuredEndpoint = string.IsNullOrWhiteSpace(options.Endpoint) ? null : options.Endpoint.Trim();

        if (!string.IsNullOrWhiteSpace(configuredConnection) && !string.IsNullOrWhiteSpace(configuredEndpoint))
        {
            throw new InvalidOperationException(
                "ComfyUI placement is configured twice. Use ConnectionStrings:ComfyUi or " +
                "Koan:Ai:ComfyUi:Endpoint, not both.");
        }

        string endpoint;
        string origin;
        var autoDiscovered = false;

        if (!string.IsNullOrWhiteSpace(configuredEndpoint))
        {
            endpoint = configuredEndpoint;
            origin = "explicit-config";
        }
        else if (!string.IsNullOrWhiteSpace(configuredConnection))
        {
            endpoint = await ResolveRequiredConnection(
                services,
                configuredConnection,
                cancellationToken).ConfigureAwait(false);
            origin = "explicit-config";
        }
        else if (ShouldDiscover(aiOptions))
        {
            var discovered = await Discover(services, cancellationToken).ConfigureAwait(false);
            if (discovered is null)
            {
                RegisterDescriptor(
                    catalog,
                    adapter,
                    options,
                    AiEndpointState.Unavailable,
                    "No reachable local or container ComfyUI endpoint discovered.");
                KoanLog.BootInfo(logger, Constants.LogActions.Discovery, "inactive",
                    ("reason", "no-ready-endpoint"));
                return null;
            }

            endpoint = discovered;
            origin = "auto-discovery";
            autoDiscovered = true;
        }
        else
        {
            RegisterDescriptor(
                catalog,
                adapter,
                options,
                AiEndpointState.Unavailable,
                "Auto-discovery is disabled and no ComfyUI endpoint is configured.");
            KoanLog.BootInfo(logger, Constants.LogActions.Discovery, "inactive",
                ("reason", "auto-discovery-disabled"));
            return null;
        }

        var capabilities = Capabilities(options.DefaultCheckpoint);
        var source = AiProviderSources.Create(
            Constants.Adapter.Type,
            [endpoint],
            capabilities,
            origin,
            autoDiscovered,
            priority: options.Priority);
        adapter.SetDefaultEndpoint(FirstEndpoint(source));

        RegisterDescriptor(
            catalog,
            adapter,
            options,
            AiEndpointState.Functional,
            $"Endpoint: {endpoint}");

        KoanLog.BootInfo(logger, Constants.LogActions.Discovery, "ready",
            ("origin", source.Origin),
            ("checkpoint", options.DefaultCheckpoint),
            ("priority", options.Priority));

        return new AiProviderActivation
        {
            Adapter = adapter,
            Sources = [source]
        };
    }

    private static void RegisterDescriptor(
        IAiEndpointCatalog? catalog,
        ComfyUiAdapter adapter,
        ComfyUiOptions options,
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
            BaselinePriority: options.Priority,
            SetupHint: "Start ComfyUI on localhost:8188 or configure ConnectionStrings:ComfyUi",
            Detail: detail));
    }

    private static async Task<string> ResolveRequiredConnection(
        IServiceProvider services,
        string connection,
        CancellationToken cancellationToken)
    {
        if (!IsZenGardenIntent(connection))
        {
            return connection.Trim();
        }

        var coordinator = services.GetRequiredService<IServiceDiscoveryCoordinator>();
        var result = await coordinator.ResolveServiceIntent(
            Constants.Adapter.Type,
            connection,
            DiscoveryContextFor(),
            cancellationToken).ConfigureAwait(false);
        if (result.IsSuccessful && !string.IsNullOrWhiteSpace(result.ServiceUrl))
        {
            return result.ServiceUrl;
        }

        throw new InvalidOperationException(
            "ComfyUI explicit Zen Garden intent could not be satisfied. Reference and enable Koan.ZenGarden with " +
            "a ready ComfyUI offering, choose automatic discovery, or configure a native ComfyUI HTTP endpoint.");
    }

    private static bool IsZenGardenIntent(string? raw) =>
        !string.IsNullOrWhiteSpace(raw) &&
        Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, "zen-garden", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> Discover(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var coordinator = services.GetService<IServiceDiscoveryCoordinator>();
        if (coordinator is null)
        {
            return null;
        }

        var result = await coordinator.DiscoverService(
            Constants.Adapter.Type,
            DiscoveryContextFor(),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccessful ? result.ServiceUrl : null;
    }

    private static DiscoveryContext DiscoveryContextFor() => new()
    {
        OrchestrationMode = KoanEnv.OrchestrationMode,
        HealthCheckTimeout = TimeSpan.FromMilliseconds(750)
    };

    private static IReadOnlyDictionary<string, AiCapabilityConfig> Capabilities(string checkpoint) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            [AiCapability.Imagine] = new() { Model = checkpoint },
            [AiCapability.Edit] = new() { Model = checkpoint }
        };

    private static bool ShouldDiscover(AiOptions options) =>
        options.AutoDiscoveryEnabled && KoanEnv.Gate.Allows(new KoanMagic(
            Capability: "ComfyUI endpoint auto-discovery",
            Risk: "Koan probes well-known local addresses and adopts whatever answers, which in production "
                + "means image generation targets whatever ComfyUI instance happened to be listening.",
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
}
