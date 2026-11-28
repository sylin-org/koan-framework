namespace Koan.Data.Core;

/// <summary>
/// Compatibility projection over <see cref="SearchableMetadata"/> for explicit <c>[Searchable]</c> entities.
/// Only entities with explicit <c>[Searchable]</c> attributes produce a <see cref="LexicalSpec"/> for relational FTS DDL.
/// </summary>
public static class LexicalMetadata
{
    public static LexicalSpec? Get(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        var spec = SearchableMetadata.Get(entityType);
        return spec is { HasExplicitAttribute: true }
            ? new LexicalSpec(spec.Properties, spec.Language)
            : null;
    }

    public static bool IsLanguageName(string language) =>
        language.Length is > 0 and <= 32 && language.All(static character => character is >= 'a' and <= 'z' or '_');
}
