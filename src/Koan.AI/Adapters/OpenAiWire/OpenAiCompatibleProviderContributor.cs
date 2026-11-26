using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

namespace Koan.AI.Adapters.OpenAiWire;

/// <summary>
/// Shared provider activation contributor for OpenAI-compatible AI connectors.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class OpenAiCompatibleProviderContributor<TAdapter, TOptions> : IAiProviderActivator
    where TAdapter : OpenAiCompatibleAdapterBase
    where TOptions : OpenAiCompatibleOptions
{
    private readonly OpenAiCompatibleAdapterProfile _profile;
    private readonly string _discoveryLogAction;

    protected OpenAiCompatibleProviderContributor(OpenAiCompatibleAdapterProfile profile)
    {
        _profile = profile ?? throw new ArgumentNullException(nameof(profile));
        _discoveryLogAction = $"{_profile.Type}.discovery";
    }

    public async ValueTask<AiProviderActivation?> Activate(
        IServiceProvider services,
        CancellationToken cancellationToken)
    {
        var configuration = services.GetRequiredService<IConfiguration>();
        var sourceRegistry = services.GetRequiredService<IAiSourceRegistry>();
        var adapter = services.GetRequiredService<TAdapter>();
        var options = services.GetRequiredService<IOptionsMonitor<TOptions>>().CurrentValue;
        var aiOptions = services.GetRequiredService<IOptions<AiOptions>>().Value;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger(GetType()) ?? NullLogger.Instance;

        if (sourceRegistry.TryGetSource(_profile.Type, out var existing))
        {
            adapter.SetDefaultEndpoint(FirstEndpoint(existing));
            return new AiProviderActivation { Adapter = adapter };
        }

        var connectionStringName = string.IsNullOrWhiteSpace(_profile.ConnectionStringName)
            ? _profile.Type
            : _profile.ConnectionStringName;
        var configSection = string.IsNullOrWhiteSpace(_profile.ConfigurationSection)
            ? $"Koan:Ai:{connectionStringName}"
            : _profile.ConfigurationSection;

        var configuredConnection = configuration.GetConnectionString(connectionStringName);
        var configuredEndpoints = options.Endpoints
            .Where(static endpoint => !string.IsNullOrWhiteSpace(endpoint))
            .ToArray();
        if (!string.IsNullOrWhiteSpace(configuredConnection) && configuredEndpoints.Length > 0)
        {
            throw new InvalidOperationException(
                $"{_profile.ProductLabel} placement is configured twice. Use ConnectionStrings:{connectionStringName} for one endpoint or " +
                $"{configSection}:Endpoints for a mesh, not both.");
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
                KoanLog.BootInfo(logger, _discoveryLogAction, "inactive", ("reason", "no-ready-endpoint"));
                return new AiProviderActivation { Adapter = adapter };
            }

            endpoints = [discovered];
            origin = "auto-discovery";
            autoDiscovered = true;
        }
        else
        {
            KoanLog.BootInfo(logger, _discoveryLogAction, "inactive", ("reason", "auto-discovery-disabled"));
            return new AiProviderActivation { Adapter = adapter };
        }

        var capabilities = Capabilities(options.DefaultModel);
        var source = AiProviderSources.Create(
            _profile.Type,
            endpoints,
            capabilities,
            origin,
            autoDiscovered);
        adapter.SetDefaultEndpoint(FirstEndpoint(source));

        KoanLog.BootInfo(logger, _discoveryLogAction, "ready",
            ("members", source.Members.Count),
            ("origin", source.Origin),
            ("model", options.DefaultModel ?? "request-required"));

        return new AiProviderActivation { Adapter = adapter, Sources = [source] };
    }

    private async Task<string> ResolveRequiredConnection(
        IServiceProvider services,
        string connection,
        TOptions options,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(connection, UriKind.Absolute, out var intent)
            || !string.Equals(intent.Scheme, "zen-garden", StringComparison.OrdinalIgnoreCase))
        {
            return connection;
        }

        var coordinator = services.GetRequiredService<IServiceDiscoveryCoordinator>();
        var result = await coordinator.ResolveServiceIntent(
            _profile.Type,
            connection,
            DiscoveryContextFor(options),
            cancellationToken).ConfigureAwait(false);
        if (result.IsSuccessful && !string.IsNullOrWhiteSpace(result.ServiceUrl)) return result.ServiceUrl;

        throw new InvalidOperationException(
            $"{_profile.ProductLabel} explicit Zen Garden intent could not be satisfied. Reference and enable Koan.ZenGarden " +
            $"with a ready {_profile.ProductLabel} offering, choose automatic discovery, or configure a native {_profile.ProductLabel} HTTP endpoint.");
    }

    private async Task<string?> Discover(
        IServiceProvider services,
        TOptions options,
        CancellationToken cancellationToken)
    {
        var coordinator = services.GetService<IServiceDiscoveryCoordinator>();
        if (coordinator is null) return null;
        var result = await coordinator.DiscoverService(
            _profile.Type,
            DiscoveryContextFor(options),
            cancellationToken).ConfigureAwait(false);
        return result.IsSuccessful ? result.ServiceUrl : null;
    }

    private static DiscoveryContext DiscoveryContextFor(TOptions options) => new()
    {
        OrchestrationMode = KoanEnv.OrchestrationMode,
        HealthCheckTimeout = TimeSpan.FromMilliseconds(750),
        RequiredCapabilities = string.IsNullOrWhiteSpace(options.DefaultModel)
            ? []
            : [options.DefaultModel],
        Parameters = new Dictionary<string, object>
        {
            ["requiredModel"] = options.DefaultModel ?? string.Empty,
            ["apiKey"] = options.ApiKey ?? string.Empty
        }
    };

    private static IReadOnlyDictionary<string, AiCapabilityConfig> Capabilities(string? model) =>
        new Dictionary<string, AiCapabilityConfig>(StringComparer.OrdinalIgnoreCase)
        {
            ["Chat"] = new() { Model = model ?? string.Empty },
            ["Embedding"] = new() { Model = model ?? string.Empty }
        };

    // Production is the gate, not Development (MESS-0026).
    private bool ShouldDiscover(AiOptions options) =>
        options.AutoDiscoveryEnabled && KoanEnv.Gate.Allows(new KoanMagic(
            Capability: $"{_profile.ProductLabel} endpoint auto-discovery",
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
}
