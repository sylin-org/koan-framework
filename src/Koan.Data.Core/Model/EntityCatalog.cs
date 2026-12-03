namespace Koan.Data.Core.Model;

/// <summary>
/// A host's Entity catalog (data 2): the descriptors it composed, in one array read by
/// <see cref="EntityDescriptor.Number"/>. Built once at composition from every declared Entity; bindings and variants
/// hang from it (D3). A type first described after composition (one the generator did not see) is read from
/// <see cref="EntityDescriptor.For(System.Type)"/>.
/// </summary>
public sealed class EntityCatalog
{
    private readonly EntityDescriptor?[] _byNumber;

    internal EntityCatalog(IReadOnlyList<EntityDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        _byNumber = new EntityDescriptor?[descriptors.Count == 0 ? 0 : descriptors.Max(static d => d.Number) + 1];
        foreach (var descriptor in descriptors) _byNumber[descriptor.Number] = descriptor;
        Descriptors = descriptors;
    }

    /// <summary>The descriptors this host composed, in number order.</summary>
    public IReadOnlyList<EntityDescriptor> Descriptors { get; }

    /// <summary>The descriptor numbered <paramref name="number"/>, when this host composed it.</summary>
    public EntityDescriptor? this[int number]
        => (uint)number < (uint)_byNumber.Length ? _byNumber[number] : null;
}
