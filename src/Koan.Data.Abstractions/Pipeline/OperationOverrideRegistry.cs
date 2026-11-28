using System.ComponentModel;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>Host-owned operation overrides behind Koan's terse composition facade.</summary>
public static class OperationOverrideRegistry
{
    private static readonly OperationOverrideCatalog FallbackCatalog = new();

    public static bool IsEmpty => Current()?.IsEmpty ?? true;

    public static void Register(OperationOverrideDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        Composition().Register(descriptor);
    }

    public static OperationOverrideDescriptor? ForDelete(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Current()?.ForDelete(entityType);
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
        if (TryGetHostCatalog(out var hostCatalog))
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

    private static OperationOverrideCatalog Composition()
        => KoanCompositionScope.TryGetServices(out var services)
            ? Attach(services)
            : FallbackCatalog;

    private static OperationOverrideCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = new OperationOverrideCatalog();
        services.AddSingleton(catalog);
        return catalog;
    }

    private static OperationOverrideCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(OperationOverrideCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance).OfType<OperationOverrideCatalog>().LastOrDefault();

    private static OperationOverrideCatalog? Current()
    {
        if (TryGetHostCatalog(out var hostCatalog))
            return hostCatalog;
        if (KoanCompositionScope.TryGetServices(out var services))
            return FindAttached(services);
        return FallbackCatalog;
    }

    private static bool TryGetHostCatalog(out OperationOverrideCatalog hostCatalog)
    {
        try
        {
            if (AppHost.Current?.GetService(typeof(OperationOverrideCatalog)) is OperationOverrideCatalog catalog)
            {
                hostCatalog = catalog;
                return true;
            }
        }
        catch (ObjectDisposedException)
        {
            // A previous test or stopped host may still sit in AppHost.Current after disposal.
        }
        hostCatalog = null!;
        return false;
    }

    internal sealed class OperationOverrideCatalog
    {
        private readonly object _gate = new();
        private volatile OperationOverrideDescriptor[] _snapshot = [];
        public bool IsEmpty => _snapshot.Length == 0;

        public void Register(OperationOverrideDescriptor descriptor)
        {
            lock (_gate)
            {
                if (_snapshot.Any(item => string.Equals(item.Field, descriptor.Field, StringComparison.Ordinal))) return;
                _snapshot = [.. _snapshot, descriptor];
            }
        }

        public OperationOverrideDescriptor? ForDelete(Type type)
        {
            foreach (var descriptor in _snapshot)
                if (descriptor.AppliesTo(type)) return descriptor;
            return null;
        }

        public void Reset()
        {
            lock (_gate) _snapshot = [];
        }
    }
}
