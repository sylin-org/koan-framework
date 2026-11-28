using System.Globalization;
using System.Text;

namespace Koan.Data.Core.Search;

/// <summary>
/// A normalized lexical token anchored to its character span in the original field value.
/// </summary>
public readonly record struct SearchToken(string Normalized, int Start, int Length);

/// <summary>
/// Diacritic-folding and case-folding text normalizer and span-preserving tokenizer.
/// </summary>
public static class SearchTextNormalizer
{
    /// <summary>
    /// Folds Unicode diacritics (<c>FormD</c> -> strip <see cref="UnicodeCategory.NonSpacingMark"/> -> <c>FormC</c>)
    /// and optionally folds casing via <see cref="string.ToLowerInvariant"/>.
    /// </summary>
    public static string Normalize(string text, bool caseSensitive = false)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0) return string.Empty;

        if (Ascii.IsValid(text))
            return caseSensitive ? text : text.ToLowerInvariant();

        var decomposed = text.Normalize(NormalizationForm.FormD);
        var hasMarks = false;
        for (var i = 0; i < decomposed.Length; i++)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(decomposed[i]) == UnicodeCategory.NonSpacingMark)
            {
                hasMarks = true;
                break;
            }
        }

        string folded;
        if (!hasMarks)
        {
            folded = text;
        }
        else
        {
            var sb = new StringBuilder(decomposed.Length);
            for (var i = 0; i < decomposed.Length; i++)
            {
                var ch = decomposed[i];
                if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                    sb.Append(ch);
            }

            folded = sb.ToString().Normalize(NormalizationForm.FormC);
        }

        return caseSensitive ? folded : folded.ToLowerInvariant();
    }

    /// <summary>
    /// Splits <paramref name="text"/> into maximal letter-or-digit tokens, preserving the character
    /// <see cref="SearchToken.Start"/> and <see cref="SearchToken.Length"/> over <paramref name="text"/>.
    /// </summary>
    public static IReadOnlyList<SearchToken> Tokenize(string? text, bool caseSensitive = false)
    {
        if (string.IsNullOrEmpty(text)) return [];

        var tokens = new List<SearchToken>();
        var start = -1;

        for (var index = 0; index <= text.Length; index++)
        {
            if (start < 0)
            {
                if (index < text.Length && char.IsLetterOrDigit(text[index]))
                    start = index;
                continue;
            }

            var inToken = index < text.Length &&
                (char.IsLetterOrDigit(text[index]) ||
                 CharUnicodeInfo.GetUnicodeCategory(text[index]) == UnicodeCategory.NonSpacingMark);
            if (inToken) continue;

            var raw = text[start..index];
            var normalized = Normalize(raw, caseSensitive);
            if (normalized.Length > 0)
                tokens.Add(new SearchToken(normalized, start, index - start));

            start = -1;
        }

        return tokens;
    }
}
