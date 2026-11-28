using System.Globalization;
using System.Text;

namespace Koan.Data.Core.Search;

/// <summary>
/// Structured representation of a user search query supporting exact phrases, prefix stems,
/// bare terms, and negative exclusions.
/// </summary>
public sealed class ParsedSearchQuery
{
    private readonly IReadOnlyList<string[]> _exactTermVariants;
    private readonly IReadOnlyList<string[]> _exactPrefixVariants;
    private readonly IReadOnlyList<IReadOnlyList<string[]>> _exactPhraseVariants;
    private readonly IReadOnlyList<string[]> _exactExcludedTermVariants;
    private readonly IReadOnlyList<string[]> _exactExcludedPrefixVariants;
    private readonly IReadOnlyList<IReadOnlyList<string[]>> _exactExcludedPhraseVariants;

    internal ParsedSearchQuery(
        string rawQuery,
        IReadOnlyList<IReadOnlyList<string>> phrases,
        IReadOnlyList<string> prefixes,
        IReadOnlyList<string> terms,
        IReadOnlyList<IReadOnlyList<string>> excludedPhrases,
        IReadOnlyList<string> excludedTerms,
        IReadOnlyList<string> excludedPrefixes,
        IReadOnlyList<IReadOnlyList<string[]>> exactPhraseVariants,
        IReadOnlyList<string[]> exactPrefixVariants,
        IReadOnlyList<string[]> exactTermVariants,
        IReadOnlyList<IReadOnlyList<string[]>> exactExcludedPhraseVariants,
        IReadOnlyList<string[]> exactExcludedTermVariants,
        IReadOnlyList<string[]> exactExcludedPrefixVariants,
        bool isAsciiClean)
    {
        RawQuery = rawQuery;
        Phrases = phrases;
        Prefixes = prefixes;
        Terms = terms;
        ExcludedPhrases = excludedPhrases;
        ExcludedTerms = excludedTerms;
        ExcludedPrefixes = excludedPrefixes;
        _exactPhraseVariants = exactPhraseVariants;
        _exactPrefixVariants = exactPrefixVariants;
        _exactTermVariants = exactTermVariants;
        _exactExcludedPhraseVariants = exactExcludedPhraseVariants;
        _exactExcludedTermVariants = exactExcludedTermVariants;
        _exactExcludedPrefixVariants = exactExcludedPrefixVariants;
        IsAsciiClean = isAsciiClean;
    }

    public string RawQuery { get; }
    public IReadOnlyList<IReadOnlyList<string>> Phrases { get; }
    public IReadOnlyList<string> Prefixes { get; }
    public IReadOnlyList<string> Terms { get; }
    public IReadOnlyList<IReadOnlyList<string>> ExcludedPhrases { get; }
    public IReadOnlyList<string> ExcludedTerms { get; }
    public IReadOnlyList<string> ExcludedPrefixes { get; }

    public bool HasPositiveClauses => Phrases.Count > 0 || Prefixes.Count > 0 || Terms.Count > 0;
    public bool IsAsciiClean { get; }

    internal bool MatchesTerm(int index, string token, bool caseSensitive)
    {
        if (!caseSensitive)
            return string.Equals(token, Terms[index], StringComparison.Ordinal);

        var variants = _exactTermVariants[index];
        for (var i = 0; i < variants.Length; i++)
        {
            if (string.Equals(token, variants[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal double ScoreTerm(int index, string token, bool caseSensitive)
    {
        if (MatchesTerm(index, token, caseSensitive))
            return 1.0;

        if (!caseSensitive)
        {
            var term = Terms[index];
            return MatchesPartialTerm(term, token) ? 0.7 : 0.0;
        }

        var variants = _exactTermVariants[index];
        for (var i = 0; i < variants.Length; i++)
        {
            if (MatchesPartialTerm(variants[i], token))
                return 0.7;
        }
        return 0.0;
    }

    private static bool MatchesPartialTerm(string term, string token)
    {
        if (term.Length < 3 || token.Length < 3)
            return false;

        if (token.StartsWith(term, StringComparison.Ordinal))
            return true;

        return MatchesLightStem(term, token);
    }

    private static bool MatchesLightStem(string term, string token)
    {
        var termStem = LightStem(term);
        var tokenStem = LightStem(token);
        if (string.Equals(termStem, tokenStem, StringComparison.Ordinal))
            return true;

        // Also handle plural -es terms where singular has no trailing -e (e.g. "buses" -> "bus")
        if (term.Length >= 5 && term.EndsWith("es", StringComparison.Ordinal))
        {
            var droppedEs = term[..^2];
            if (droppedEs.Length >= 3 && string.Equals(droppedEs, tokenStem, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string LightStem(string word)
    {
        if (word.Length >= 5 && word.EndsWith("ies", StringComparison.Ordinal))
        {
            var stem = string.Concat(word.AsSpan(0, word.Length - 3), "y");
            if (stem.Length >= 3) return stem;
        }

        if (word.Length >= 5 && (word.EndsWith("sses", StringComparison.Ordinal) ||
                                  word.EndsWith("shes", StringComparison.Ordinal) ||
                                  word.EndsWith("ches", StringComparison.Ordinal) ||
                                  word.EndsWith("xes", StringComparison.Ordinal) ||
                                  word.EndsWith("zes", StringComparison.Ordinal)))
        {
            var stem = word[..^2];
            if (stem.Length >= 3) return stem;
        }

        if (word.Length >= 4 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal))
        {
            var stem = word[..^1];
            if (stem.Length >= 3) return stem;
        }

        return word;
    }

    internal bool MatchesPrefix(int index, string token, bool caseSensitive)
    {
        if (!caseSensitive)
            return token.StartsWith(Prefixes[index], StringComparison.Ordinal);

        var variants = _exactPrefixVariants[index];
        for (var i = 0; i < variants.Length; i++)
        {
            if (token.StartsWith(variants[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal bool MatchesPhraseAt(int index, IReadOnlyList<SearchToken> tokens, int startTokenIndex, bool caseSensitive)
    {
        var phrase = Phrases[index];
        if (startTokenIndex + phrase.Count > tokens.Count) return false;

        if (!caseSensitive)
        {
            for (var j = 0; j < phrase.Count; j++)
            {
                if (!string.Equals(tokens[startTokenIndex + j].Normalized, phrase[j], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        var variants = _exactPhraseVariants[index];
        for (var v = 0; v < variants.Count; v++)
        {
            var variant = variants[v];
            var allMatch = true;
            for (var j = 0; j < variant.Length; j++)
            {
                if (!string.Equals(tokens[startTokenIndex + j].Normalized, variant[j], StringComparison.Ordinal))
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch) return true;
        }
        return false;
    }

    internal bool MatchesExcludedTerm(int index, string token, bool caseSensitive)
    {
        if (!caseSensitive)
            return string.Equals(token, ExcludedTerms[index], StringComparison.Ordinal);

        var variants = _exactExcludedTermVariants[index];
        for (var i = 0; i < variants.Length; i++)
        {
            if (string.Equals(token, variants[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal bool MatchesExcludedPrefix(int index, string token, bool caseSensitive)
    {
        if (!caseSensitive)
            return token.StartsWith(ExcludedPrefixes[index], StringComparison.Ordinal);

        var variants = _exactExcludedPrefixVariants[index];
        for (var i = 0; i < variants.Length; i++)
        {
            if (token.StartsWith(variants[i], StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    internal bool MatchesExcludedPhraseAt(int index, IReadOnlyList<SearchToken> tokens, int startTokenIndex, bool caseSensitive)
    {
        var phrase = ExcludedPhrases[index];
        if (startTokenIndex + phrase.Count > tokens.Count) return false;

        if (!caseSensitive)
        {
            for (var j = 0; j < phrase.Count; j++)
            {
                if (!string.Equals(tokens[startTokenIndex + j].Normalized, phrase[j], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }

        var variants = _exactExcludedPhraseVariants[index];
        for (var v = 0; v < variants.Count; v++)
        {
            var variant = variants[v];
            var allMatch = true;
            for (var j = 0; j < variant.Length; j++)
            {
                if (!string.Equals(tokens[startTokenIndex + j].Normalized, variant[j], StringComparison.Ordinal))
                {
                    allMatch = false;
                    break;
                }
            }
            if (allMatch) return true;
        }
        return false;
    }
}

/// <summary>
/// Parses raw search queries into normalized phrases, prefix stems, bare terms, and exclusions.
/// </summary>
public static class SearchQueryParser
{
    public static ParsedSearchQuery Parse(string query)
    {
        ArgumentNullException.ThrowIfNull(query);

        var isAsciiClean = Ascii.IsValid(query);
        var phrases = new ClauseList();
        var excludedPhrases = new ClauseList();
        var terms = new TermList();
        var prefixes = new TermList();
        var excludedTerms = new TermList();
        var excludedPrefixes = new TermList();

        var i = 0;
        while (i < query.Length)
        {
            var ch = query[i];
            if (char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }

            var excluded = false;
            if (ch == '-' && IsClauseStart(query, i) && i + 1 < query.Length &&
                (query[i + 1] == '"' || char.IsLetterOrDigit(query[i + 1])))
            {
                excluded = true;
                i++;
                ch = query[i];
            }

            if (ch == '"')
            {
                var start = i + 1;
                var end = query.IndexOf('"', start);
                var slice = end < 0 ? query[start..] : query[start..end];
                i = end < 0 ? query.Length : end + 1;

                var lowerTokens = SearchTextNormalizer.Tokenize(slice, caseSensitive: false);
                if (lowerTokens.Count > 0)
                {
                    var exactTokens = SearchTextNormalizer.Tokenize(slice, caseSensitive: true);
                    var lower = new string[lowerTokens.Count];
                    var exact = new string[exactTokens.Count];
                    for (var k = 0; k < lowerTokens.Count; k++)
                    {
                        lower[k] = lowerTokens[k].Normalized;
                        exact[k] = exactTokens[k].Normalized;
                    }

                    (excluded ? excludedPhrases : phrases).Add(lower, exact);
                }

                continue;
            }

            if (char.IsLetterOrDigit(ch))
            {
                var start = i;
                i++;
                while (i < query.Length &&
                       (char.IsLetterOrDigit(query[i]) ||
                        CharUnicodeInfo.GetUnicodeCategory(query[i]) == UnicodeCategory.NonSpacingMark))
                {
                    i++;
                }

                var raw = query[start..i];
                var isPrefix = i < query.Length && query[i] == '*';
                if (isPrefix) i++;

                var lower = SearchTextNormalizer.Normalize(raw, caseSensitive: false);
                var exact = SearchTextNormalizer.Normalize(raw, caseSensitive: true);
                if (lower.Length > 0)
                {
                    if (excluded)
                        (isPrefix ? excludedPrefixes : excludedTerms).Add(lower, exact);
                    else
                        (isPrefix ? prefixes : terms).Add(lower, exact);
                }

                continue;
            }

            i++;
        }

        return new ParsedSearchQuery(
            query,
            phrases.Lower,
            prefixes.Lower,
            terms.Lower,
            excludedPhrases.Lower,
            excludedTerms.Lower,
            excludedPrefixes.Lower,
            phrases.ExactVariants,
            prefixes.ExactVariants,
            terms.ExactVariants,
            excludedPhrases.ExactVariants,
            excludedTerms.ExactVariants,
            excludedPrefixes.ExactVariants,
            isAsciiClean);
    }

    private static bool IsClauseStart(string query, int index)
    {
        if (index == 0) return true;
        var prev = query[index - 1];
        return !char.IsLetterOrDigit(prev) &&
               prev != '-' &&
               CharUnicodeInfo.GetUnicodeCategory(prev) != UnicodeCategory.NonSpacingMark;
    }

    private sealed class TermList
    {
        private readonly Dictionary<string, List<string>> _byLower = new(StringComparer.Ordinal);
        private readonly List<string> _order = new();

        public void Add(string lower, string exact)
        {
            if (!_byLower.TryGetValue(lower, out var variants))
            {
                variants = new List<string>(1);
                _byLower[lower] = variants;
                _order.Add(lower);
            }

            if (!variants.Contains(exact, StringComparer.Ordinal))
                variants.Add(exact);
        }

        public IReadOnlyList<string> Lower => _order;

        public IReadOnlyList<string[]> ExactVariants
        {
            get
            {
                var result = new string[_order.Count][];
                for (var i = 0; i < _order.Count; i++)
                    result[i] = _byLower[_order[i]].ToArray();
                return result;
            }
        }
    }

    private sealed class ClauseList
    {
        private readonly List<string[]> _lower = new();
        private readonly List<List<string[]>> _exactVariants = new();

        public void Add(string[] lower, string[] exact)
        {
            var idx = FindLowerIndex(lower);
            if (idx < 0)
            {
                _lower.Add(lower);
                _exactVariants.Add([exact]);
                return;
            }

            var variants = _exactVariants[idx];
            for (var i = 0; i < variants.Count; i++)
            {
                if (SequenceEquals(variants[i], exact))
                    return;
            }
            variants.Add(exact);
        }

        public IReadOnlyList<IReadOnlyList<string>> Lower => _lower;

        public IReadOnlyList<IReadOnlyList<string[]>> ExactVariants => _exactVariants;

        private int FindLowerIndex(string[] lower)
        {
            for (var i = 0; i < _lower.Count; i++)
            {
                if (SequenceEquals(_lower[i], lower))
                    return i;
            }
            return -1;
        }

        private static bool SequenceEquals(string[] a, string[] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++)
            {
                if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
                    return false;
            }
            return true;
        }
    }
}
