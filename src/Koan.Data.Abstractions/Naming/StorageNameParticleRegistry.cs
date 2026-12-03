using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Scope;

namespace Koan.Data.Abstractions.Naming;

/// <summary>
/// The container-name particles of an Entity: one leading particle per Container-grade scope dimension that holds a
/// concrete value (data 3). The dimension is the only source of a particle; the composer owns ordering, position,
/// separator and the byte clamp.
/// </summary>
public static class StorageNameParticleRegistry
{
    private const int DefaultScopeParticleOrder = 100;
    private const string DefaultScopeParticleSeparator = "-";

    /// <summary>True when the host declares no Container-grade scope dimension.</summary>
    public static bool IsEmpty => !HasContainerScopeDimensions();

    public static Particle[] Gather(Type entityType) => Gather(entityType, services: null);

    /// <summary>
    /// The container-name particles for <paramref name="entityType"/> under the container dimension values an operation
    /// already bound (<paramref name="bound"/>): one per bound value, ordered
    /// as the ambient form orders them. No dimension is read.
    /// </summary>
    internal static Particle[] Gather(Type entityType, IReadOnlyList<(string Id, string Value)> bound, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(bound);
        if (bound.Count == 0) return [];
        var scopePlan = (services?.GetService(typeof(ScopePlan)) as ScopePlan)
            ?? (AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan);
        if (scopePlan is null || scopePlan.IsEmpty) return [];

        List<Particle>? combined = null;
        foreach (var dimension in scopePlan.For(entityType).Dimensions)
        {
            if (dimension.Grade != IsolationGrade.Container) continue;
            string? value = null;
            for (var i = 0; i < bound.Count; i++)
                if (string.Equals(bound[i].Id, dimension.Id, StringComparison.Ordinal)) { value = bound[i].Value; break; }
            if (string.IsNullOrEmpty(value)) continue;
            combined = AddScopeParticle(combined, dimension, value);
        }

        return Sorted(combined);
    }

    public static Particle[] Gather(Type entityType, IServiceProvider? services)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var scopePlan = (services?.GetService(typeof(ScopePlan)) as ScopePlan)
            ?? (AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan);
        if (scopePlan is null || scopePlan.IsEmpty) return [];

        List<Particle>? combined = null;
        foreach (var dimension in scopePlan.For(entityType).Dimensions)
        {
            if (dimension.Grade != IsolationGrade.Container) continue;
            var current = dimension.Read();
            if (current.Kind != ScopeValueKind.Concrete || string.IsNullOrEmpty(current.Value)) continue;
            combined = AddScopeParticle(combined, dimension, current.Value);
        }

        return Sorted(combined);
    }

    private static List<Particle> AddScopeParticle(List<Particle>? combined, ScopeDimension dimension, string value)
    {
        combined ??= [];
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

    private static Particle[] Sorted(List<Particle>? combined)
    {
        if (combined is null) return [];
        if (combined.Count > 1)
            combined.Sort(static (left, right) =>
            {
                var order = left.Order.CompareTo(right.Order);
                return order != 0 ? order : string.CompareOrdinal(left.Axis, right.Axis);
            });
        return combined.ToArray();
    }

    private static bool HasContainerScopeDimensions()
    {
        var scopePlan = AppHost.Current?.GetService(typeof(ScopePlan)) as ScopePlan;
        if (scopePlan is null || scopePlan.IsEmpty) return false;
        foreach (var dimension in scopePlan.Dimensions)
            if (dimension.Grade == IsolationGrade.Container) return true;
        return false;
    }


}
