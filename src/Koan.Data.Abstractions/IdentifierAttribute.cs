namespace Koan.Data.Abstractions;

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class IdentifierAttribute : Attribute, Annotations.IEntityDeclaration
{
}
