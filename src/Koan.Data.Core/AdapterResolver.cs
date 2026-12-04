using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Core.Infrastructure;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core;

/// <summary>
/// Owns Data's typed source/provider precedence. Exact user intent is resolved through the host catalog
/// and never weakens to an unrelated provider.
/// </summary>
internal static class AdapterResolver
{
    public static (string Adapter, string Source) ResolveForEntity<TEntity>(
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
        where TEntity : class =>
        ResolveDecisionForEntity<TEntity>(services, sourceRegistry).ToTuple();

    internal static AdapterResolutionDecision ResolveDecisionForEntity<TEntity>(
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
        where TEntity : class
        => ResolveDecisionForEntity(typeof(TEntity), services, sourceRegistry);

    internal static AdapterResolutionDecision ResolveDecisionForEntity(
        Type entityType,
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
        => ResolveStamp(entityType, services, sourceRegistry).Decide();

    /// <summary>
    /// The route decision for <paramref name="entityType"/> under the ambient context, as a stamp: the one resolution a
    /// <see cref="SourceBindings"/> lookup makes to find its binding.
    /// </summary>
    internal static RouteStamp ResolveStamp(
        Type entityType,
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(sourceRegistry);

        var providers = services.GetRequiredService<DataProviderCatalog>();
        var context = EntityContext.Current;
        var routed = RoutedSource.Resolve(entityType, context, services);

        if (routed.Kind == RouteKind.Explicit)
        {
            var source = sourceRegistry.GetSource(routed.Source!);
            if (source is null)
            {
                throw new InvalidOperationException(
                    $"Source '{routed.Source}' is not configured. Check Koan:Data:Sources:{routed.Source} configuration.");
            }

            if (string.IsNullOrWhiteSpace(source.Adapter))
            {
                throw new InvalidOperationException(
                    $"Source '{routed.Source}' does not specify an adapter. " +
                    $"Add 'Adapter' to Koan:Data:Sources:{routed.Source}.");
            }

            return Required(
                services,
                sourceRegistry,
                providers,
                source.Adapter,
                routed.Source!,
                DataRouteOrigin.ExplicitSource,
                Constants.Diagnostics.Reasons.ContextSource,
                $"Correct Koan:Data:Sources:{routed.Source}:Adapter or reference the requested connector.");
        }

        if (routed.Kind == RouteKind.Declared)
        {
            var declared = routed.Source!;
            var source = sourceRegistry.GetSource(declared);
            if (source is null)
            {
                throw new InvalidOperationException(
                    $"Entity '{entityType.Name}' declares [DataSource(\"{declared}\")], which is not configured. " +
                    $"Add Koan:Data:Sources:{declared}:{{Adapter,ConnectionString}}, or remove the declaration to use the default source.");
            }

            if (string.IsNullOrWhiteSpace(source.Adapter))
            {
                throw new InvalidOperationException(
                    $"Entity '{entityType.Name}' declares [DataSource(\"{declared}\")], which does not specify an adapter. " +
                    $"Add 'Adapter' to Koan:Data:Sources:{declared}.");
            }

            return Required(
                services,
                sourceRegistry,
                providers,
                source.Adapter,
                declared,
                DataRouteOrigin.EntityAttribute,
                Constants.Diagnostics.Reasons.EntityAttribute,
                $"Correct Koan:Data:Sources:{declared}:Adapter or the [DataSource] declaration on '{entityType.Name}'.");
        }

        if (routed.Kind == RouteKind.DatabaseAxis)
        {
            var routedKey = routed.Source!;
            var source = sourceRegistry.GetSource(routedKey);
            if (source is null)
            {
                throw new InvalidOperationException(
                    $"Database-mode axis routed entity '{entityType.Name}' to data source '{routedKey}', which is " +
                    $"not configured (provisioning posture: {nameof(ProvisioningPosture.ExternalOnly)}). " +
                    $"Add Koan:Data:Sources:{routedKey}:{{Adapter,ConnectionString}}, or pre-provision the source. (ARCH-0102 §3)");
            }

            if (string.IsNullOrWhiteSpace(source.Adapter))
            {
                throw new InvalidOperationException(
                    $"Database-mode axis routed entity '{entityType.Name}' to data source '{routedKey}', which does " +
                    $"not specify an adapter. Add 'Adapter' to Koan:Data:Sources:{routedKey}.");
            }

            return Required(
                services,
                sourceRegistry,
                providers,
                source.Adapter,
                routedKey,
                DataRouteOrigin.DatabaseAxis,
                Constants.Diagnostics.Reasons.DatabaseAxis,
                $"Correct Koan:Data:Sources:{routedKey}:Adapter or reference the requested connector.");
        }

        if (!string.IsNullOrWhiteSpace(context?.Adapter))
        {
            return Required(
                services,
                sourceRegistry,
                providers,
                context.Adapter,
                "Default",
                DataRouteOrigin.AmbientAdapter,
                Constants.Diagnostics.Reasons.ContextAdapter,
                "Correct EntityContext.Adapter or reference the requested connector.");
        }

        var entityAdapter = Model.EntityDescriptor.For(entityType).Adapter;
        if (entityAdapter is not null)
        {
            return Required(
                services,
                sourceRegistry,
                providers,
                entityAdapter,
                "Default",
                DataRouteOrigin.EntityAttribute,
                Constants.Diagnostics.Reasons.EntityAttribute,
                $"Correct the provider decoration on '{entityType.Name}' or reference the requested connector.");
        }

        return services.GetRequiredService<DefaultDataRouteAuthority>().ResolveDefaultStamp();
    }

    /// <summary>
    /// The route the ambient context names with no entity in hand: its source, its adapter, or the default route. A scope
    /// that begins before any entity is touched (DATA-0166) has only this to go on.
    /// </summary>
    internal static AdapterResolutionDecision ResolveDecisionForContext(
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
        => ResolveContextStamp(services, sourceRegistry).Decide();

    private static RouteStamp ResolveContextStamp(
        IServiceProvider services,
        DataSourceRegistry sourceRegistry)
    {
        var context = EntityContext.Current;
        var providers = services.GetRequiredService<DataProviderCatalog>();
        if (!string.IsNullOrWhiteSpace(context?.Source))
        {
            var source = sourceRegistry.GetSource(context.Source);
            if (source is null || string.IsNullOrWhiteSpace(source.Adapter))
                throw new InvalidOperationException(
                    $"Source '{context.Source}' is not configured with an adapter. " +
                    $"Add 'Adapter' to Koan:Data:Sources:{context.Source}.");
            return Required(
                services,
                sourceRegistry,
                providers,
                source.Adapter,
                context.Source,
                DataRouteOrigin.ExplicitSource,
                Constants.Diagnostics.Reasons.ContextSource,
                $"Correct Koan:Data:Sources:{context.Source}:Adapter or reference the requested connector.");
        }

        if (!string.IsNullOrWhiteSpace(context?.Adapter))
            return Required(
                services,
                sourceRegistry,
                providers,
                context.Adapter,
                "Default",
                DataRouteOrigin.AmbientAdapter,
                Constants.Diagnostics.Reasons.ContextAdapter,
                "Correct EntityContext.Adapter or reference the requested connector.");

        return services.GetRequiredService<DefaultDataRouteAuthority>().ResolveDefaultStamp();
    }

    internal static AdapterResolutionDecision ResolveDefault(IServiceProvider services)
        => services.GetRequiredService<DefaultDataRouteAuthority>().ResolveDefault();

    internal static RouteStamp ResolveExplicitStamp(
        IServiceProvider services, DataSourceRegistry sources, IRecordStoreFactory factory, string source)
        => Required(
            services, sources, services.GetRequiredService<DataProviderCatalog>(),
            factory.Provider, source, DataRouteOrigin.ExplicitSource, Constants.Diagnostics.Reasons.ContextSource,
            $"Reference the connector for data source '{source}'.");

    private static RouteStamp Required(
        IServiceProvider services,
        DataSourceRegistry sources,
        DataProviderCatalog providers,
        string requested,
        string source,
        DataRouteOrigin origin,
        string via,
        string correction)
    {
        var selected = providers.Require(
            requested,
            string.Equals(source, "Default", StringComparison.OrdinalIgnoreCase)
                ? "data:default"
                : "data:source",
            via,
            correction);
        var plan = sources.GetPlan(source, selected.Receipt.ProviderId);
        var (revision, generation) = services.GetRequiredService<DefaultDataRouteAuthority>().Read(plan);
        return new RouteStamp(selected.Factory, source, selected.Receipt, plan, origin, revision, generation);
    }
}
