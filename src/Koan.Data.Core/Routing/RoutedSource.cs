using System;
using System.Collections.Concurrent;
using System.Reflection;
using Koan.Core.Hosting.App;
using Koan.Core.Scope;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Scope;

namespace Koan.Data.Core.Routing;

/// <summary>How a <see cref="RoutedSource"/> was determined — distinguishes the caller's explicit override from an
/// automatic Database-mode route, so a consumer can fail closed with the right message (ARCH-0103 §4.1).</summary>
public enum RouteKind
{
    /// <summary>No source is in scope — the resolver falls through to its normal chain (the common, off-axis case).</summary>
    None,

    /// <summary>An explicit <c>EntityContext.Source</c> — the caller's deliberate override, which always wins.</summary>
    Explicit,

    /// <summary>A <see cref="Koan.Data.Core.Axes.AxisMode.Database"/> <c>[DataAxis]</c> or Physical <see cref="ScopePlan"/> dimension derived the source from the ambient.</summary>
    DatabaseAxis,

    /// <summary>The entity's <see cref="DataSourceAttribute"/> names its home source (DATA-0127).</summary>
    Declared,
}

/// <summary>
/// The <b>one routing decision</b> both data planes share (ARCH-0103 §4.1 — the Moniker contract): given the ambient
/// context, which named data source does this entity's operation route to, and was that choice explicit or
/// axis-derived. An explicit <c>EntityContext.Source</c> wins; else a Physical <see cref="DataScopePlan"/> dimension or
/// Database-mode <c>[DataAxis]</c> route (<see cref="DatabaseRouteRegistry"/>); else <c>[DataSource]</c>; else none.
/// <c>AdapterResolver</c> (record) and <c>VectorService</c> (vector) both resolve through this, so a Physical/Database
/// axis routes <em>both</em> planes to the same source — the vector/record split-brain is closed by construction.
/// </summary>
public readonly record struct RoutedSource(string? Source, RouteKind Kind)
{
    private static readonly ConcurrentDictionary<Type, string?> DeclaredSources = new();

    /// <summary>Resolve the routed source for <typeparamref name="TEntity"/> from the current ambient context.</summary>
    public static RoutedSource Resolve<TEntity>(IServiceProvider? services = null) where TEntity : class
        => Resolve(typeof(TEntity), EntityContext.Current, services);

    /// <summary>
    /// Resolve the routed source for <paramref name="entityType"/> against a pre-snapshotted ambient
    /// <paramref name="ctx"/> — the overload <c>AdapterResolver</c> uses so the ambient is read exactly once on the
    /// hot path (hot-path discipline, [[koan-design-principles]]).
    /// </summary>
    public static RoutedSource Resolve(
        Type entityType,
        EntityContext.ContextState? ctx,
        IServiceProvider? services = null)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        // Priority 1 — an explicit EntityContext.Source is the caller's deliberate override and always wins.
        if (!string.IsNullOrWhiteSpace(ctx?.Source))
            return new RoutedSource(ctx.Source, RouteKind.Explicit);

        // Priority 2 — a Physical scope dimension (DataScopePlan) or Database-mode [DataAxis] (DatabaseRouteRegistry).
        var provider = services ?? AppHost.Current;
        if (provider?.GetService(typeof(DataScopePlan)) is DataScopePlan dataScopePlan)
        {
            var subjectScope = dataScopePlan.For(entityType);
            if (!subjectScope.PhysicalDimensions.IsEmpty &&
                subjectScope.BindPhysicalSource("entity route") is { } physicalSource)
            {
                return new RoutedSource(physicalSource, RouteKind.DatabaseAxis);
            }
        }
        else if (provider?.GetService(typeof(ScopePlan)) is ScopePlan scopePlan && !scopePlan.IsEmpty)
        {
            var subjectScope = new DataSubjectScope(scopePlan.For(entityType), allowHost: false);
            if (!subjectScope.PhysicalDimensions.IsEmpty &&
                subjectScope.BindPhysicalSource("entity route") is { } physicalSource)
            {
                return new RoutedSource(physicalSource, RouteKind.DatabaseAxis);
            }
        }

        if (!DatabaseRouteRegistry.IsEmpty)
        {
            var key = DatabaseRouteRegistry.ResolveSourceKey(entityType);
            if (key is not null) return new RoutedSource(key, RouteKind.DatabaseAxis);
        }

        // Priority 3 (DATA-0127) — the entity's [DataSource] declaration names its home source.
        var declared = DeclaredSources.GetOrAdd(entityType, static type =>
            type.GetCustomAttribute<DataSourceAttribute>(inherit: false)?.Name is { } name && !string.IsNullOrWhiteSpace(name)
                ? name.Trim()
                : null);
        if (declared is not null) return new RoutedSource(declared, RouteKind.Declared);

        return new RoutedSource(null, RouteKind.None);
    }
}
