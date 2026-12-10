using Microsoft.Extensions.DependencyInjection.Extensions;
using Koan.Data.Abstractions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Koan.Core;
using Koan.Core.Extensions;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Hosting.Registry;
using Koan.Core.Provenance;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Sources;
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
        services.AddKoanWorker<KoanOutboxSweeper>();
    }

    public override async System.Threading.Tasks.Task Start(IServiceProvider services, System.Threading.CancellationToken ct)
    {
        WarnRefusedEntities(services);

        // SEC-0045 §1: an encrypt-at-rest declaration with no field-transform realization refuses the host.
        Pipeline.ClassifiedRealization.Demand(services.GetService<Model.EntityCatalog>(), services);

        // SEC-0004: a malformed transition access declaration stops this host's start, whatever the module order.
        Lifecycle.TransitionAccessDeclarations.Validate(services.GetServices<Lifecycle.IEntityStateMachineCatalog>(), services);

        // DATA-0183 (F0e): an Entity-family variant shares its root's table and pipeline, so a variant that declares
        // its own Layout or ReadOnly refuses startup instead of splitting the policy between surfaces.
        RefuseVariantDeclarations(KoanRegistry.GetDiscoveredImplementors(typeof(IEntity)));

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
            var elected = services.GetRequiredService<Routing.DefaultDataRouteAuthority>().Current;
            // The stable default dependency follows the elected physical source. An inert host declares neither.
            var sourceNodes = services.GetRequiredService<Readiness.DataSourceNodes>();
            sourceNodes.DeclareDefault(elected.Plan);
            // Also declare named Data sources explicitly elected under Koan:Providers:Data.<Source>.
            if (providers is not null && sources is not null &&
                services.GetService<Koan.Core.Providers.ProviderElections>() is { } elections)
            {
                foreach (var (subKey, _) in elections.GetSubKeys("Data"))
                {
                    if (string.Equals(subKey, "Default", StringComparison.OrdinalIgnoreCase)) continue;
                    var source = sources.GetSource(subKey);
                    if (source is null || providers.Find(source.Adapter) is not { } factory) continue;
                    _ = sourceNodes.Source(sources.GetPlan(source.Name, providers.Describe(factory).Id));
                }
            }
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
            // DATA-0183 (F0c): outside the provisioning catch below, which swallows every failure.
            DemandWritableOutbox(services);
            if (await TablesAtBoot.Make(services, dataLogger, ct).ConfigureAwait(false))
                await EnsureOutboxBootReady(services, dataLogger, ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One warning per declared Entity whose declaration the descriptor refuses: the host runs and the other Entities
    /// serve; the Entity itself throws the same correction at its first use. One warning per declaration a composed
    /// Entity serves without (<see cref="Model.EntityDescriptor.Warnings"/>).
    /// </summary>
    private static void WarnRefusedEntities(IServiceProvider services)
    {
        if (services.GetService<Model.EntityCatalog>() is not { } catalog) return;
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("Koan.Data");
        foreach (var (entityType, error) in catalog.Refused.OrderBy(static pair => pair.Key.FullName, StringComparer.Ordinal))
            logger?.LogWarning("Entity {Entity} is declared wrongly and will refuse its first use: {Correction}", entityType.FullName, error.Message);
        foreach (var descriptor in catalog.Descriptors)
        foreach (var warning in descriptor.Warnings)
            logger?.LogWarning("Entity {Entity} serves without part of its declaration: {Correction}", descriptor.EntityType.FullName, warning);
    }

    /// <summary>
    /// Refuses every discovered Entity-family variant that declares its own <c>[Storage(Layout = ...)]</c> or
    /// <c>[Storage(ReadOnly = true)]</c> (DATA-0183, F0e), read from each descriptor's policy.
    /// </summary>
    internal static void RefuseVariantDeclarations(IEnumerable<Type> discovered)
    {
        ArgumentNullException.ThrowIfNull(discovered);
        foreach (var type in discovered)
        {
            if (!type.IsClass || type.IsAbstract || type.ContainsGenericParameters) continue;
            EntityStoragePolicies.RefuseVariantDeclaration(type);
        }
    }

    /// <summary>
    /// Refuses startup when the transactional outbox is active on a held-transaction adapter and its source refuses
    /// writes (DATA-0183, F0c): every transactional side effect would then fail at Commit. The policy read is pure and
    /// activates no route. <see cref="KoanOutboxEntry"/> is a framework entity, so only <c>Access=ReadOnly</c> refuses.
    /// </summary>
    private static void DemandWritableOutbox(IServiceProvider services)
    {
        var outboxOptions = services.GetService<IOptions<OutboxOptions>>()?.Value;
        if (outboxOptions is null || outboxOptions.Mode == OutboxMode.Disabled) return;

        Routing.DataRouteBinding? binding;
        try
        {
            binding = AdapterResolver.ResolveDefault(services).Binding;
        }
        catch (Exception failure) when (failure is not System.OperationCanceledException)
        {
            // No resolvable default route: the outbox cannot be elected, so there is nothing to refuse.
            return;
        }

        if (binding is null ||
            services.GetRequiredService<Routing.DataProviderCatalog>().Find(binding.Plan.Adapter) is not IHeldTransactionProvider)
            return;

        EffectiveStoragePolicy policy;
        try
        {
            policy = Data<KoanOutboxEntry, string>.StoragePolicy;
        }
        catch (InvalidOperationException)
        {
            // The outbox's route cannot be resolved now; that failure surfaces where the outbox is first used.
            return;
        }

        if (!policy.ReadOnly) return;

        var source = policy.Source;
        throw new InvalidOperationException(
            $"{StoragePolicyCodes.OutboxReadOnly}: the transactional outbox is active " +
            $"({OutboxOptions.SectionPath}:{nameof(OutboxOptions.Mode)}={outboxOptions.Mode}) and writes " +
            $"{nameof(KoanOutboxEntry)} to source '{source}', which is Access={DataSourceAccess.ReadOnly}. " +
            $"Set {OutboxOptions.SectionPath}:{nameof(OutboxOptions.Mode)}={OutboxMode.Disabled}, or give source '{source}' " +
            $"Access={DataSourceAccess.ReadWrite}.");
    }

    private static async System.Threading.Tasks.Task EnsureOutboxBootReady(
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
