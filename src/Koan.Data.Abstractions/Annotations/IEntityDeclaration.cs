using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;

// The attributes this assembly does not own that the Entity descriptor folds. The generator and the reflective build
// both read this list, so it has one source.
[assembly: EntityDeclarationBase(typeof(ColumnAttribute))]
[assembly: EntityDeclarationBase(typeof(DatabaseGeneratedAttribute))]
[assembly: EntityDeclarationBase(typeof(ValidationAttribute))]
[assembly: EntityDeclarationBase(typeof(NotMappedAttribute))]
[assembly: EntityDeclarationBase(typeof(ConcurrencyCheckAttribute))]
[assembly: EntityDeclarationBase(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute))]

namespace Koan.Data.Abstractions.Annotations;

/// <summary>
/// Marks an attribute the Entity descriptor folds (data 2). The attribute is its own parser: the generated registration
/// re-emits each application of a marked attribute as a construction, the reflective build reads the same applications,
/// and the descriptor folds the instances into its facts. A new descriptor-relevant attribute carries this marker and
/// needs no generator change. The generator knows this marker and the identity rule (<c>[Identifier]</c>, else
/// <c>Id</c>), nothing else: the identity is structural because it shapes the generated code.
/// </summary>
public interface IEntityDeclaration
{
}

/// <summary>
/// Marks a member attribute that excludes a property from embedding text and from embedded-entity search fallback.
/// Folded into <c>EntityMemberFlags.EmbeddingIgnored</c> by the Entity descriptor without naming the attribute assembly.
/// </summary>
public interface IEmbeddingIgnoreAttribute : IEntityDeclaration
{
}

/// <summary>
/// Marks a member attribute that opts a privileged member back in to an agent input (Koan.AI's
/// <c>[AllowClassifiedAi]</c>), never past a write-only one. Read by <see cref="MemberFacts"/> without naming the
/// attribute assembly.
/// </summary>
public interface IAllowClassifiedAiAttribute
{
}

/// <summary>
/// Marks a type attribute that names a vector adapter provider. Exposed through the descriptor's compiled
/// declarations and folded by the vector pillar's facet, so Core never names the vector abstractions assembly.
/// </summary>
public interface IVectorAdapterAttribute : IEntityDeclaration
{
    string Provider { get; }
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
