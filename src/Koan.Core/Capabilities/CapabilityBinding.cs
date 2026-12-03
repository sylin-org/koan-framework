using System.Collections.Frozen;

namespace Koan.Core.Capabilities;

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
        return new(adapter.GetType().GetInterfaces().ToFrozenDictionary(static type => type, _ => adapter));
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
