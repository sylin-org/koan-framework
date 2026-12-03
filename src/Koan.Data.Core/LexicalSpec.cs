using System.Reflection;

namespace Koan.Data.Core;

/// <summary>
/// An entity's lexical declaration, folded by its descriptor (<see cref="Model.EntityDescriptor.Lexical"/>): the string
/// properties its <c>[Searchable]</c> declarations name, in member order, and the one language they tokenize by. It stands beside <see cref="IndexSpec"/> rather than
/// inside it because a lexical index is not a key: it has no uniqueness, no order, no expression a planner matches, and
/// a store serves it from a structure of its own (an FTS5 table, a <c>tsvector</c> column) rather than from a B-tree.
/// </summary>
public sealed record LexicalSpec(IReadOnlyList<PropertyInfo> Properties, string Language)
{
    /// <summary>The language an entity takes when no declared property names one.</summary>
    public const string DefaultLanguage = "english";

    /// <summary>The declared property names, in declaration order.</summary>
    public IReadOnlyList<string> Fields { get; } = Properties.Select(static property => property.Name).ToArray();

    /// <summary>Whether a name can be a text search configuration: lower-case letters and underscores, at most 32.</summary>
    public static bool IsLanguageName(string language) =>
        language.Length is > 0 and <= 32 && language.All(static character => character is >= 'a' and <= 'z' or '_');
}
