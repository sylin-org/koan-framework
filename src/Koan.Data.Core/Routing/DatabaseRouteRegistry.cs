using System.ComponentModel;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Routing;

/// <summary>Host-owned Database-axis routes behind Koan's terse composition facade.</summary>
public static class DatabaseRouteRegistry
{
    private static readonly DatabaseRouteCatalog FallbackCatalog = new();

    public static bool IsEmpty => Current()?.IsEmpty ?? true;

    public static void Register(DatabaseRouteDescriptor route)
    {
        ArgumentNullException.ThrowIfNull(route);
        Composition().Register(route);
    }

    public static string? ResolveSourceKey(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Current()?.ResolveSourceKey(entityType);
    }

    /// <summary>Whether any composed Database-axis route structurally applies to an Entity type.</summary>
    public static bool AppliesTo(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Current()?.AppliesTo(entityType) ?? false;
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        Attach(services);
    }

    public static void Reset() => ResetForTesting();

    public static void ResetForTesting()
    {
        if (AppHost.Current?.GetService(typeof(DatabaseRouteCatalog)) is DatabaseRouteCatalog hostCatalog)
        {
            hostCatalog.Reset();
            return;
        }
        if (KoanCompositionScope.TryGetServices(out var services))
        {
            FindAttached(services)?.Reset();
            return;
        }
        FallbackCatalog.Reset();
    }

    private static DatabaseRouteCatalog Composition()
        => KoanCompositionScope.TryGetServices(out var services)
            ? Attach(services)
            : FallbackCatalog;

    private static DatabaseRouteCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = new DatabaseRouteCatalog();
        services.AddSingleton(catalog);
        return catalog;
    }

    private static DatabaseRouteCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(DatabaseRouteCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance).OfType<DatabaseRouteCatalog>().LastOrDefault();

    private static DatabaseRouteCatalog? Current()
    {
        if (AppHost.Current?.GetService(typeof(DatabaseRouteCatalog)) is DatabaseRouteCatalog hostCatalog)
            return hostCatalog;
        if (KoanCompositionScope.TryGetServices(out var services))
            return FindAttached(services);
        return FallbackCatalog;
    }

    internal sealed class DatabaseRouteCatalog
    {
        private readonly object _gate = new();
        private volatile DatabaseRouteDescriptor[] _snapshot = [];
        public bool IsEmpty => _snapshot.Length == 0;

        public void Register(DatabaseRouteDescriptor route)
        {
            lock (_gate)
            {
                if (_snapshot.Any(item => string.Equals(item.AxisId, route.AxisId, StringComparison.Ordinal))) return;
                _snapshot = [.. _snapshot, route];
            }
        }

        public string? ResolveSourceKey(Type type)
        {
            foreach (var route in _snapshot)
            {
                if (!route.AppliesTo(type)) continue;
                var raw = route.SourceKeyProvider();
                var key = raw as string ?? raw?.ToString();
                if (!string.IsNullOrWhiteSpace(key)) return key;
            }
            return null;
        }

        public bool AppliesTo(Type type)
        {
            foreach (var route in _snapshot)
                if (route.AppliesTo(type)) return true;
            return false;
        }

        public void Reset()
        {
            lock (_gate) _snapshot = [];
        }
    }
}
