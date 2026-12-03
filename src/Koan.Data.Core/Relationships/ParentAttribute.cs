using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Relationships;

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public class ParentAttribute : Attribute, IEntityDeclaration
{
    public Type ParentType { get; }

    public DeleteBehavior OnDelete { get; init; } = DeleteBehavior.None;

    public ParentAttribute(Type parentType)
    {
        ParentType = parentType ?? throw new ArgumentNullException(nameof(parentType));
    }
}

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ParentAttribute<TParent>() : ParentAttribute(typeof(TParent))
    where TParent : class, IEntity;
