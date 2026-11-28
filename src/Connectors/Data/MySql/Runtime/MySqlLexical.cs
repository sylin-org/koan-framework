using System.Security.Cryptography;
using System.Text;
using Koan.Core.Naming;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Connector.MySql.Runtime;

/// <summary>
/// How MySQL and MariaDB spell an entity's lexical index: one stored generated <c>LONGTEXT</c> column computed via
/// <c>CONCAT_WS</c> on every write and a <c>FULLTEXT</c> index over it.
/// </summary>
internal static class MySqlLexical
{
    /// <summary>The generated column, named like a managed field so it is never mistaken for application data.</summary>
    internal const string ColumnName = "__koan_lexical";

    private const string IndexPrefix = "LX_";
    private const int MaxIdentifierBytes = 64;

    private static readonly CompositionPolicy IndexNamePolicy =
        new("_", VerbatimParticleFormatter.Instance, MaxIdentifierBytes);

    internal static string IndexName(RelationalTableDefinition table) =>
        IdentifierComposer.Compose(IndexPrefix + table.Name, [], IndexNamePolicy);

    /// <summary>The declared values concatenated into one text value, each coalesced to empty string when null.</summary>
    internal static string Text(IRelationalMappingDialect dialect, RelationalLexicalDefinition lexical)
    {
        var parts = lexical.Parts.Select(part =>
            $"COALESCE({dialect.Read(part.Path, MappingValueShape.Scalar, part.PhysicalType)}, '')");
        return $"CONCAT_WS(' ', {string.Join(", ", parts)})";
    }

    /// <summary>
    /// Fingerprint of the lexical declaration stored in <c>COLUMN_COMMENT</c> so field or language changes trigger
    /// column and index recreation without exceeding MySQL's 1024-byte comment limit.
    /// </summary>
    internal static string Stamp(IRelationalMappingDialect dialect, RelationalLexicalDefinition lexical)
    {
        var recipe = $"{lexical.Language}|{Text(dialect, lexical)}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(recipe)))[..24].ToLowerInvariant();
        return $"koan.lexical|{hash}";
    }

    /// <summary>
    /// Formats a <see cref="LexicalQuery"/> for MySQL/MariaDB <c>IN BOOLEAN MODE</c>, preserving quoted
    /// <c>"phrases"</c>, <c>prefix*</c>, <c>-excluded</c>, and plain terms while sanitizing punctuation so raw
    /// boolean operators cannot trigger FTS query syntax errors.
    /// </summary>
    internal static string Match(LexicalQuery query)
    {
        var text = query.Text;
        var tokens = new List<string>();
        var index = 0;

        while (index < text.Length)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length) break;

            var negated = false;
            if (text[index] == '-' && index + 1 < text.Length &&
                (text[index + 1] == '"' || char.IsLetterOrDigit(text[index + 1])))
            {
                negated = true;
                index++;
            }

            if (text[index] == '"')
            {
                index++;
                var close = text.IndexOf('"', index);
                var end = close < 0 ? text.Length : close;
                var words = ExtractWords(text.AsSpan(index, end - index));
                if (words.Count == 1)
                    tokens.Add((negated ? "-" : string.Empty) + words[0]);
                else if (words.Count > 1)
                    tokens.Add((negated ? "-" : string.Empty) + $"\"{string.Join(' ', words)}\"");
                index = close < 0 ? text.Length : close + 1;
                continue;
            }

            var start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '"') index++;
            var segment = text.AsSpan(start, index - start);
            var wordsInSegment = ExtractWordsWithSuffix(segment);
            for (var i = 0; i < wordsInSegment.Count; i++)
            {
                var (word, hasWildcard) = wordsInSegment[i];
                var prefix = i == 0 && negated ? "-" : string.Empty;
                var wildcard = hasWildcard || (!negated && i == wordsInSegment.Count - 1 &&
                    index == text.Length && query.IsTyping(word));
                tokens.Add(prefix + word + (wildcard ? "*" : string.Empty));
            }
        }

        if (tokens.Count == 0)
            return string.Join(' ', query.Terms.Select(term => query.IsTyping(term) ? term + "*" : term));

        return string.Join(' ', tokens);
    }

    private static List<string> ExtractWords(ReadOnlySpan<char> span)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= span.Length; i++)
        {
            var inWord = i < span.Length && char.IsLetterOrDigit(span[i]);
            if (inWord && start < 0) start = i;
            if (inWord || start < 0) continue;
            words.Add(span[start..i].ToString());
            start = -1;
        }
        return words;
    }

    private static List<(string Word, bool Wildcard)> ExtractWordsWithSuffix(ReadOnlySpan<char> span)
    {
        var words = new List<(string, bool)>();
        var start = -1;
        for (var i = 0; i <= span.Length; i++)
        {
            var inWord = i < span.Length && char.IsLetterOrDigit(span[i]);
            if (inWord && start < 0) start = i;
            if (inWord || start < 0) continue;
            var hasWildcard = i < span.Length && span[i] == '*';
            words.Add((span[start..i].ToString(), hasWildcard));
            start = -1;
        }
        return words;
    }
}
