using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Model;

/// <summary>
/// A host's Entity catalog (data 2): the descriptors it composed, in one array read by
/// <see cref="EntityDescriptor.Number"/>. Built once at composition from every declared Entity; bindings and variants
/// hang from it (D3). A declaration the descriptor refuses does not fail the host: it is kept in <see cref="Refused"/>,
/// composition warns once, and the Entity refuses its own first use with the same correction.
/// <para>
/// Child edges are the catalog's, not a descriptor's: which children a parent has depends on what this host knows.
/// They invert the <see cref="EntityDescriptor.Parents"/> of the catalog's descriptors (variants excluded, ordered by
/// child type and member). The generator declares every Entity it sees, so the catalog normally knows them all at
/// composition. An Entity no generator declared (a generic Entity closed at run time, an assembly loaded after
/// composition) is admitted the first time the catalog is read after it was described, and the edges are computed
/// again, once, under the catalog's gate.
/// </para>
/// </summary>
public sealed class EntityCatalog
{
    private readonly object _gate = new();
    private EntityDescriptor[] _descriptors;
    private EntityDescriptor?[] _byNumber;
    private int _admitted;
    private Dictionary<Type, CompiledChildEdge[]> _childEdges = new();

    internal EntityCatalog(
        IReadOnlyList<EntityDescriptor> descriptors,
        IReadOnlyDictionary<Type, InvalidOperationException> refused)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        ArgumentNullException.ThrowIfNull(refused);
        Refused = refused;
        _descriptors = [.. descriptors];
        _byNumber = new EntityDescriptor?[descriptors.Count == 0 ? 0 : descriptors.Max(static d => d.Number) + 1];
        foreach (var descriptor in descriptors) _byNumber[descriptor.Number] = descriptor;
        _admitted = _byNumber.Length;
        _childEdges = Invert(_byNumber);
    }

    /// <summary>The descriptors this host composed, in number order.</summary>
    public IReadOnlyList<EntityDescriptor> Descriptors
    {
        get
        {
            Admit();
            return Volatile.Read(ref _descriptors);
        }
    }

    /// <summary>The declared Entities whose declaration is invalid, each with the corrective error its first use throws.</summary>
    public IReadOnlyDictionary<Type, InvalidOperationException> Refused { get; }

    /// <summary>The descriptor numbered <paramref name="number"/>, when this host knows it.</summary>
    public EntityDescriptor? this[int number]
    {
        get
        {
            var known = Admit();
            return (uint)number < (uint)known.Length ? known[number] : null;
        }
    }

    /// <summary>The edges from this host's Entities whose <c>[Parent]</c> members name <paramref name="parentType"/>.</summary>
    public IReadOnlyList<CompiledChildEdge> ChildEdges(Type parentType)
    {
        ArgumentNullException.ThrowIfNull(parentType);
        Admit();
        return Volatile.Read(ref _childEdges).TryGetValue(parentType, out var edges) ? edges : [];
    }

    /// <summary>Whether a child edge to <paramref name="parentType"/> declares a delete behaviour.</summary>
    public bool HasOnDeletePolicies(Type parentType)
        => ChildEdges(parentType).Any(static edge => edge.OnDelete != DeleteBehavior.None);

    // Takes in the Entities described since this catalog last looked, and inverts the edges again once for them.
    private EntityDescriptor?[] Admit()
    {
        if (EntityDescriptor.DescribedCount == Volatile.Read(ref _admitted)) return Volatile.Read(ref _byNumber);
        lock (_gate)
        {
            var described = EntityDescriptor.Described(_admitted);
            if (described.Length == 0) return _byNumber;

            var known = new EntityDescriptor?[Math.Max(_byNumber.Length, described.Max(static d => d.Number) + 1)];
            Array.Copy(_byNumber, known, _byNumber.Length);
            foreach (var descriptor in described) known[descriptor.Number] = descriptor;
            var snapshot = known.OfType<EntityDescriptor>().ToArray();
            Volatile.Write(ref _childEdges, Invert(known));
            Volatile.Write(ref _descriptors, snapshot);
            Volatile.Write(ref _byNumber, known);
            Volatile.Write(ref _admitted, known.Length);
            return known;
        }
    }

    private static Dictionary<Type, CompiledChildEdge[]> Invert(EntityDescriptor?[] descriptors)
    {
        var edges = new Dictionary<Type, List<CompiledChildEdge>>();
        foreach (var child in descriptors.OfType<EntityDescriptor>().OrderBy(static d => d.EntityType.FullName, StringComparer.Ordinal))
        {
            if (child.IsVariant) continue;
            foreach (var member in child.Parents)
            {
                if (!edges.TryGetValue(member.Parent!, out var list)) edges[member.Parent!] = list = [];
                list.Add(new CompiledChildEdge(
                    child.EntityType,
                    child.KeyType,
                    member.Name,
                    member.OnDelete,
                    member.Get,
                    member.CanWrite ? member.Set : null));
            }
        }

        return edges.ToDictionary(static pair => pair.Key, static pair => pair.Value.ToArray());
    }
}
