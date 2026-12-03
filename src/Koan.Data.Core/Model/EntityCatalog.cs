namespace Koan.Data.Core.Model;

/// <summary>
/// A host's Entity catalog (data 2): the descriptors it composed, in one array read by
/// <see cref="EntityDescriptor.Number"/>. Built once at composition from every declared Entity; bindings and variants
/// hang from it (D3). A type first described after composition (one the generator did not see) is read from
/// <see cref="EntityDescriptor.For(System.Type)"/>. A declaration the descriptor refuses does not fail the host: it is kept
/// in <see cref="Refused"/>, composition warns once, and the Entity refuses its own first use with the same correction.
/// </summary>
public sealed class EntityCatalog
{
    private readonly EntityDescriptor?[] _byNumber;

    internal EntityCatalog(
        IReadOnlyList<EntityDescriptor> descriptors,
        IReadOnlyDictionary<Type, InvalidOperationException> refused)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(refused);
        Refused = refused;
        _byNumber = new EntityDescriptor?[descriptors.Count == 0 ? 0 : descriptors.Max(static d => d.Number) + 1];
        foreach (var descriptor in descriptors) _byNumber[descriptor.Number] = descriptor;
        Descriptors = descriptors;
    }

    /// <summary>The descriptors this host composed, in number order.</summary>
    public IReadOnlyList<EntityDescriptor> Descriptors { get; }

    /// <summary>The declared Entities whose declaration is invalid, each with the corrective error its first use throws.</summary>
    public IReadOnlyDictionary<Type, InvalidOperationException> Refused { get; }

    /// <summary>The descriptor numbered <paramref name="number"/>, when this host composed it.</summary>
    public EntityDescriptor? this[int number]
        => (uint)number < (uint)_byNumber.Length ? _byNumber[number] : null;
}
