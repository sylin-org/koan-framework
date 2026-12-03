namespace Koan.Data.Abstractions.Annotations;

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TtlAttribute : Attribute, IEntityDeclaration
{
    public string? Name { get; init; }
}
