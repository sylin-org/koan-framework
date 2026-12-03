using System.ComponentModel;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Scope;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Abstractions.Naming;

/// <summary>Host-owned storage-name particles behind Koan's terse composition facade.</summary>
public static class StorageNameParticleRegistry
{
    private const int DefaultScopeParticleOrder = 100;
    private const string DefaultScopeParticleSeparator = "-";
    private static readonly StorageNameParticleCatalog FallbackCatalog = new();

    public static bool IsEmpty => (Current()?.IsEmpty ?? true) && !HasContainerScopeDimensions();

    public static void Register(IStorageNameParticleContributor contributor)
    {
        ArgumentNullException.ThrowIfNull(contributor);
        Composition().Register(contributor);
    }

    public static Particle[] Gather(Type entityType) => Gather(entityType, services: null);

    /// <summary>
    /// The container-name particles for <paramref name="entityType"/> under the container dimension values an operation
    /// already bound (<paramref name="bound"/>): the registered contributors' particles and one per bound value, ordered
    /// as the ambient form orders them. No dimension is read.
    /// </summary>
    internal static Particle[] Gather(Type entityType, IReadOnlyList<(string Id, string Value)> bound, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(bound);
        var contributed = Current()?.Gather(entityType) ?? [];
        if (bound.Count == 0) return contributed;
        var scopePlan = (services?.GetService(typeof(ScopePlan)) as ScopePlan)
            ?? (AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan);
        if (scopePlan is null || scopePlan.IsEmpty) return contributed;

        List<Particle>? combined = null;
        foreach (var dimension in scopePlan.For(entityType).Dimensions)
        {
            if (dimension.Grade != IsolationGrade.Container) continue;
            string? value = null;
            for (var i = 0; i < bound.Count; i++)
                if (string.Equals(bound[i].Id, dimension.Id, StringComparison.Ordinal)) { value = bound[i].Value; break; }
            if (string.IsNullOrEmpty(value)) continue;
            combined = AddScopeParticle(combined, contributed, dimension, value);
        }

        return Sorted(combined, contributed);
    }

    public static Particle[] Gather(Type entityType, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var contributed = Current()?.Gather(entityType) ?? [];
        var scopePlan = (services?.GetService(typeof(ScopePlan)) as ScopePlan)
            ?? (AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan);
        if (scopePlan is null || scopePlan.IsEmpty) return contributed;

        List<Particle>? combined = null;
        foreach (var dimension in scopePlan.For(entityType).Dimensions)
        {
            if (dimension.Grade != IsolationGrade.Container) continue;
            var current = dimension.Read();
            if (current.Kind != ScopeValueKind.Concrete || string.IsNullOrEmpty(current.Value)) continue;
            combined = AddScopeParticle(combined, contributed, dimension, current.Value);
        }

        return Sorted(combined, contributed);
    }

    private static List<Particle> AddScopeParticle(List<Particle>? combined, Particle[] contributed, ScopeDimension dimension, string value)
    {
        combined ??= [.. contributed];
        if (combined.Any(existing => string.Equals(existing.Axis, dimension.Id, StringComparison.Ordinal)))
            return combined;
        combined.Add(new Particle(
            dimension.Order != 0 ? dimension.Order : DefaultScopeParticleOrder,
            dimension.Id,
            value,
            ParticlePosition.Leading,
            DefaultScopeParticleSeparator));
        return combined;
    }

    private static Particle[] Sorted(List<Particle>? combined, Particle[] contributed)
    {
        if (combined is null) return contributed;
        if (combined.Count > 1)
            combined.Sort(static (left, right) =>
            {
                var order = left.Order.CompareTo(right.Order);
                return order != 0 ? order : string.CompareOrdinal(left.Axis, right.Axis);
            });
        return combined.ToArray();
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
        if (AppHost.Current?.GetService(typeof(StorageNameParticleCatalog)) is StorageNameParticleCatalog hostCatalog)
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

    private static bool HasContainerScopeDimensions()
    {
        var scopePlan = AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan;
        if (scopePlan is null || scopePlan.IsEmpty) return false;
        foreach (var dimension in scopePlan.Dimensions)
            if (dimension.Grade == IsolationGrade.Container) return true;
        return false;
    }

    private static StorageNameParticleCatalog Composition()
        => KoanCompositionScope.TryGetServices(out var services)
            ? Attach(services)
            : FallbackCatalog;

    private static StorageNameParticleCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = new StorageNameParticleCatalog();
        services.AddSingleton(catalog);
        return catalog;
    }

    private static StorageNameParticleCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(StorageNameParticleCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance).OfType<StorageNameParticleCatalog>().LastOrDefault();

    private static StorageNameParticleCatalog? Current()
    {
        if (AppHost.Current?.GetService(typeof(StorageNameParticleCatalog)) is StorageNameParticleCatalog hostCatalog)
            return hostCatalog;
        if (KoanCompositionScope.TryGetServices(out var services))
            return FindAttached(services);
        return FallbackCatalog;
    }

    internal sealed class StorageNameParticleCatalog
    {
        private readonly object _gate = new();
        private volatile IStorageNameParticleContributor[] _snapshot = [];
        public bool IsEmpty => _snapshot.Length == 0;

        public void Register(IStorageNameParticleContributor contributor)
        {
            lock (_gate)
            {
                if (_snapshot.Any(item => string.Equals(item.Axis, contributor.Axis, StringComparison.Ordinal))) return;
                _snapshot = [.. _snapshot, contributor];
            }
        }

        public Particle[] Gather(Type type)
        {
            var snapshot = _snapshot;
            List<Particle>? particles = null;
            foreach (var contributor in snapshot)
                if (contributor.GetParticle(type) is { } particle) (particles ??= []).Add(particle);
            if (particles is null) return [];
            if (particles.Count > 1)
                particles.Sort(static (left, right) =>
                {
                    var order = left.Order.CompareTo(right.Order);
                    return order != 0 ? order : string.CompareOrdinal(left.Axis, right.Axis);
                });
            return particles.ToArray();
        }

        public void Reset()
        {
            lock (_gate) _snapshot = [];
        }
    }
}
