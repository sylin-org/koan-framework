using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Abstractions.Pipeline;

/// <summary>
/// One entity type's classified fields, read from its descriptor: each <c>[Classified]</c> member (incl. the
/// <c>[Pii]</c> / <c>[Phi]</c> / <c>[Pci]</c> / <c>[Secret]</c> sugar) with its category and the member table's accessors,
/// then each one nested in an owned object or a list element, with the owners its path reaches (SEC-0045).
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
    /// A round-trip classified member has a setter, of any accessibility (the read reverse sets plaintext back through the
    /// member table); the descriptor refuses a get-only one.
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

        // SEC-0045 §2: a classified member nested in an owned object or a list element, at the path the descriptor folded.
        foreach (var nested in descriptor.NestedMembers)
        {
            if (!nested.Policy.EncryptAtRest || nested.Policy.Category is not { } category) continue;
            descriptors.Add(new ClassifiedFieldDescriptor(
                nested.Property,
                nested.ColumnPath,
                category,
                nested.Get,
                nested.Set)
            {
                Owners = nested.Owners,
            });
        }

        Descriptors = descriptors;
        HasClassifiedFields = descriptors.Count > 0;
    }
}
