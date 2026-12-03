using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// One entity type's classified fields, read from its descriptor: each <c>[Classified]</c> member (incl. the
/// <c>[Pii]</c> / <c>[Phi]</c> / <c>[Pci]</c> / <c>[Secret]</c> sugar) with its category and the member table's accessors.
/// The host-owned transform plan memoizes one bag per applicable Entity type.
/// </summary>
public sealed class ClassifiedPropertyBag
{
    /// <summary>Whether this entity type declares any classified property — the per-type fast short-circuit.</summary>
    public bool HasClassifiedFields { get; }

    /// <summary>The classified-field descriptors for this type, in declaration order. Empty when none.</summary>
    public IReadOnlyList<ClassifiedFieldDescriptor> Descriptors { get; }

    /// <summary>The classified fields of <paramref name="entityType"/>'s descriptor.</summary>
    public ClassifiedPropertyBag(Type entityType)
        : this(EntityDescriptor.For(entityType ?? throw new ArgumentNullException(nameof(entityType))))
    {
    }

    /// <summary>
    /// A round-trip classified member must be writable (the read reverse sets plaintext back): a get-only one is skipped,
    /// as it cannot round-trip, and the descriptor refuses one whose setter is not public.
    /// </summary>
    public ClassifiedPropertyBag(EntityDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        var descriptors = new List<ClassifiedFieldDescriptor>();
        foreach (var member in descriptor.DeclaredMembers)
        {
            if (!member.Has(EntityMemberFlags.Classified) || !member.CanWrite) continue;
            descriptors.Add(new ClassifiedFieldDescriptor(
                member.Property,
                member.ColumnName,
                member.Declared<ClassifiedAttribute>()!.Category,
                member.Get,
                member.Set));
        }

        Descriptors = descriptors;
        HasClassifiedFields = descriptors.Count > 0;
    }
}
