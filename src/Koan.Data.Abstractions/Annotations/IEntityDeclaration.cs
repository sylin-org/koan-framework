using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;

// The attributes this assembly does not own that the Entity descriptor folds. The generator and the reflective build
// both read this list, so it has one source.
[assembly: EntityDeclarationBase(typeof(ColumnAttribute))]
[assembly: EntityDeclarationBase(typeof(DatabaseGeneratedAttribute))]
[assembly: EntityDeclarationBase(typeof(ValidationAttribute))]

namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Marks an attribute the Entity descriptor folds (data 2). The attribute is its own parser: the generated registration
/// re-emits each application of a marked attribute as a construction, the reflective build reads the same applications,
/// and the descriptor folds the instances into its facts. A new descriptor-relevant attribute carries this marker and
/// needs no generator change.
/// </summary>
public interface IEntityDeclaration
{
}

/// <summary>
/// Names an attribute base type, owned outside Koan, whose applications the Entity descriptor folds as it folds an
/// <see cref="IEntityDeclaration"/> (for instance <see cref="ValidationAttribute"/>). Declared on this assembly only.
/// </summary>
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true, Inherited = false)]
public sealed class EntityDeclarationBaseAttribute(Type attributeType) : Attribute
{
    public Type AttributeType { get; } = attributeType ?? throw new ArgumentNullException(nameof(attributeType));
}
