namespace Koan.Data.Abstractions.Annotations;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class SearchableAttribute : Attribute, IEntityDeclaration
{
    public double Weight { get; init; } = 1.0;
    public bool CaseSensitive { get; init; } = false;
    public string? Language { get; init; }
}
