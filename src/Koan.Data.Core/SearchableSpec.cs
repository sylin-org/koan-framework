using System.Reflection;

namespace Koan.Data.Core;

/// <summary>One member a search reads, with its weight, case rule and language.</summary>
public sealed record SearchableFieldSpec(
    PropertyInfo Property,
    double Weight,
    bool CaseSensitive,
    string? Language);

/// <summary>
/// An Entity's search declaration, folded by its descriptor (<see cref="Model.EntityDescriptor.Search"/>): the
/// <c>[Searchable]</c> members (or, for a type-level <c>[Searchable]</c> or an embedded Entity, its text members) and the
/// one language they tokenize by.
/// </summary>
public sealed record SearchableSpec(
    IReadOnlyList<SearchableFieldSpec> Fields,
    string Language,
    bool HasExplicitAttribute)
{
    public const string DefaultLanguage = LexicalSpec.DefaultLanguage;

    public IReadOnlyList<PropertyInfo> Properties { get; } = Fields.Select(static field => field.Property).ToArray();

    public IReadOnlyList<string> FieldNames { get; } = Fields.Select(static field => field.Property.Name).ToArray();
}
