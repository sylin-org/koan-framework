using Microsoft.Extensions.DependencyInjection.Extensions;
using Koan.Data.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Extensions;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Provenance;
using Koan.Data.Core.Pillars;
using Koan.Data.Core.Composition;
using Koan.Core.Composition;
using Koan.Core.Modules;
using Koan.Core.Semantics;
using Koan.Data.Abstractions.Transactions;
using Koan.Data.Core.Outbox;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Initialization;

/// <summary>
/// Koan.Data.Core boot module (ARCH-0086). Folds the former split between <c>KoanDataCoreInitializer</c>
/// service registration, pillar manifest, and provenance into one
/// <see cref="KoanModule"/>: <see cref="Register"/> wires the data-core services and ensures the data
/// pillar manifest; <see cref="Report"/> publishes the active data-axis planes. Id preserves the
/// prior ModuleName so boot reports are unchanged.
/// </summary>
public sealed class KoanDataCoreModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.TryAddSingleton<IMaintenanceScopes, AmbientMaintenanceScope>();
        DataPillarManifest.EnsureRegistered();
        ServiceCollectionExtensions.RegisterKoanDataCoreServices(services);
        services.AddKoanOptions<OutboxOptions>(OutboxOptions.SectionPath);
        services.TryAddSingleton<KoanOutboxProcessor>();
        services.TryAddSingleton<IKoanOutboxProcessor>(sp => sp.GetRequiredService<KoanOutboxProcessor>());
        services.TryAddSingleton<KoanOutboxWriter>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, KoanOutboxSweeper>());
    }

    public override async System.Threading.Tasks.Task Start(IServiceProvider services, System.Threading.CancellationToken ct)
    {
        // Hydrate durable default-route truth before any hosted workload can resolve an Entity repository. A corrupt,
        // unknown, or drifted route record refuses startup rather than silently returning to the configured default.
        // StartKoan() can host service collections with Data semantics but no resident adapter. Preserve that inert
        // shape, while eagerly hydrating whenever provider intent or a durable route record makes Data operational.
        var providers = services.GetService<Routing.DataProviderCatalog>();
        var sources = services.GetService<DataSourceRegistry>();
        var configuredDefault = sources?.GetSource("Default")?.Adapter;
        var routeOptions = services.GetService<Microsoft.Extensions.Options.IOptions<Options.DataRouteOptions>>();
        var environment = services.GetService<IHostEnvironment>();
        var hasState = routeOptions is not null &&
                       Routing.DefaultDataRouteAuthority.HasDurableState(routeOptions, environment);
        var operational = providers is { Candidates.Count: > 0 } || !string.IsNullOrWhiteSpace(configuredDefault) || hasState;
        if (operational)
        {
            // NK-060: mint every declared source once, from the store its provider resolves, before any route binds it.
            if (providers is not null && sources is not null)
                foreach (var name in sources.GetSourceNames())
                    if (providers.Find(sources.GetSource(name)?.Adapter) is { } factory)
                        _ = sources.GetPlan(name, providers.Describe(factory).Id);
            _ = services.GetRequiredService<Routing.DefaultDataRouteAuthority>().Current;
        }
        // ARCH-0101 §8: the boot-refuses-leaky-axis pre-flight. Loud warning in Development (boot continues), boot
        // refusal in Production. No-op when no always-on predicate axis is registered (off = byte-identical).
        var env = services.GetRequiredService<IHostEnvironment>();
        var logger = services.GetService<Microsoft.Extensions.Logging.ILoggerFactory>()?.CreateLogger("Koan.Data.Axes");
        Axes.DataAxisPreflight.Run(services, env, logger);
        if (operational)
        {
            using var hostScope = Koan.Core.Hosting.App.AppHost.PushScope(services);
            var dataLogger = services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Data");
            await TablesAtBoot.Make(services, dataLogger, ct).ConfigureAwait(false);
            await EnsureOutboxBootReadyAsync(services, dataLogger, ct).ConfigureAwait(false);
        }
    }

    private static async System.Threading.Tasks.Task EnsureOutboxBootReadyAsync(
        IServiceProvider services,
        ILogger? logger,
        System.Threading.CancellationToken ct)
    {
        var outboxOptions = services.GetService<IOptions<OutboxOptions>>()?.Value;
        if (outboxOptions?.Mode == OutboxMode.Disabled) return;

        try
        {
            var binding = AdapterResolver.ResolveDefault(services).Binding;
            if (binding is null || services.GetRequiredService<Routing.DataProviderCatalog>().Find(binding.Plan.Adapter) is not IHeldTransactionProvider)
                return;

            await services.GetRequiredService<IDataService>()
                .GetRepository<KoanOutboxEntry, string>()
                .EnsureReady(ct)
                .ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is not System.OperationCanceledException)
        {
            logger?.LogDebug(failure, "KoanOutboxEntry table was not provisioned at boot; it will initialize on first use.");
        }
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);

        // ARCH-0101 §9: list the active data-axis planes (managed isolation fields, operation overrides, container
        // particles) in the boot report. Omitted entirely when no axis is registered (off = structurally absent).
        if (Axes.DataAxisReport.Summarize() is { } axes)
            module.SetSetting("DataAxes", b => b.Value(axes));
    }

    public override void ReportComposition(KoanCompositionBuilder composition, IServiceProvider services)
        => DataCompositionFacts.Project(composition, services, GetType().FullName ?? Id);
}
