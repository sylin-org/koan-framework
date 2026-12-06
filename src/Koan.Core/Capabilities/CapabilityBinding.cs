using System.Collections.Frozen;

namespace Koan.Core.Capabilities;

/// <summary>
/// Implemented by a composed adapter or family store whose optional capabilities depend on its underlying provider
/// rather than on a separate CLR type per combination. <see cref="CapabilityBinding.Of"/> reads this once so callers
/// still dispatch on interface presence alone.
/// </summary>
public interface ICapabilitySource
{
    /// <summary>The immutable capability binding exposed by this instance.</summary>
    CapabilityBinding Capabilities { get; }
}

/// <summary>
/// The capabilities of one adapter, read once (core layer 4): one typed reference per interface the adapter
/// implements. A layer asks the binding, keeps the reference it gets, and tests it for null on the hot path; it never
/// casts an adapter.
/// </summary>
public sealed class CapabilityBinding
{
    private readonly FrozenDictionary<Type, object> _references;

    private CapabilityBinding(FrozenDictionary<Type, object> references) => _references = references;

    /// <summary>The binding of nothing: every capability is absent.</summary>
    public static CapabilityBinding None { get; } = new(FrozenDictionary<Type, object>.Empty);

    /// <summary>Inspects <paramref name="adapter"/> once and binds every interface it implements.</summary>
    public static CapabilityBinding Of(object adapter)
    {
        ArgumentNullException.ThrowIfNull(adapter);
        if (adapter is ICapabilitySource source)
            return source.Capabilities ?? throw new InvalidOperationException(
                $"{adapter.GetType().Name} implements {nameof(ICapabilitySource)} but returned a null capability binding.");
        return new(adapter.GetType().GetInterfaces().ToFrozenDictionary(static type => type, _ => adapter));
    }

    /// <summary>
    /// Binds every interface <paramref name="primary"/> directly implements (excluding <see cref="ICapabilitySource"/>)
    /// together with any composed capability facets supplied by <paramref name="configure"/>.
    /// </summary>
    public static CapabilityBinding Build(object primary, Action<Builder> configure)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(configure);
        var map = new Dictionary<Type, object>();
        foreach (var iface in primary.GetType().GetInterfaces())
        {
            if (iface == typeof(ICapabilitySource)) continue;
            map[iface] = primary;
        }
        var builder = new Builder(map);
        configure(builder);
        return new(map.ToFrozenDictionary());
    }

    /// <summary>Mutable builder used inside <see cref="Build"/> to attach provider-backed capability facets.</summary>
    public sealed class Builder
    {
        private readonly Dictionary<Type, object> _map;

        internal Builder(Dictionary<Type, object> map) => _map = map;

        /// <summary>Binds <paramref name="implementation"/> as <typeparamref name="TCapability"/>.</summary>
        public Builder Add<TCapability>(TCapability implementation) where TCapability : class
        {
            ArgumentNullException.ThrowIfNull(implementation);
            var type = typeof(TCapability);
            if (!type.IsInterface)
                throw new ArgumentException($"Capability type '{type.Name}' must be an interface.", nameof(TCapability));
            if (type == typeof(ICapabilitySource))
                throw new ArgumentException($"{nameof(ICapabilitySource)} cannot be bound as a capability.", nameof(TCapability));
            _map[type] = implementation;
            return this;
        }
    }

    /// <summary>The interfaces bound.</summary>
    public IReadOnlyCollection<Type> Interfaces => _references.Keys;

    /// <summary>The adapter as <typeparamref name="TCapability"/>; null when it does not implement it.</summary>
    public TCapability? Get<TCapability>() where TCapability : class
        => _references.TryGetValue(typeof(TCapability), out var reference) ? (TCapability)reference : null;

    /// <summary>Whether the adapter implements <paramref name="capability"/>.</summary>
    public bool Has(Type capability)
    {
        ArgumentNullException.ThrowIfNull(capability);
        return _references.ContainsKey(capability);
    }
}
