using System.ComponentModel;
using Koan.Core.Composition;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>Host-owned operation overrides behind Koan's terse composition facade.</summary>
/// <remarks>
/// <see cref="Register"/> declares into the catalog of the host being composed and throws outside a composition.
/// Reads answer from the open composition first, then the bound host; a hostless read sees no override.
/// </remarks>
public static class OperationOverrideRegistry
{
    public static bool IsEmpty => Current()?.IsEmpty ?? true;

    public static void Register(OperationOverrideDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        KoanCompositionScope.Declare("OperationOverrideRegistry.Register", static () => new OperationOverrideCatalog())
            .Register(descriptor);
    }

    public static OperationOverrideDescriptor? ForDelete(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Current()?.ForDelete(entityType);
    }

    /// <summary>
    /// The delete override that applies to <paramref name="entityType"/> on the host <paramref name="services"/> belongs
    /// to. A reader that already holds its host's provider reads that host's catalog rather than the calling flow's.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static OperationOverrideDescriptor? ForDelete(Type entityType, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(services);
        return (services.GetService(typeof(OperationOverrideCatalog)) as OperationOverrideCatalog)?.ForDelete(entityType);
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        KoanCompositionScope.Attach(services, static () => new OperationOverrideCatalog());
    }

    private static OperationOverrideCatalog? Current() => KoanCompositionScope.Find<OperationOverrideCatalog>();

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
    }
}
