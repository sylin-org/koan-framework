namespace Koan.Data.Abstractions.Annotations;

[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class TtlAttribute : Attribute
{
    public string? Name { get; init; }
}
