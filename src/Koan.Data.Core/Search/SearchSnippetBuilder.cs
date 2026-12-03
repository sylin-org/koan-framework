using System.Text;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Search;

/// <summary>
/// Builds highlighted <c>&lt;mark&gt;…&lt;/mark&gt;</c> snippets over the highest-scoring searchable field
/// using a 12-word (<see cref="LexicalSnippet.DefaultWords"/>) sliding window while preserving original casing
/// and punctuation.
/// </summary>
public static class SearchSnippetBuilder
{
    public static string? Build<TEntity>(
        TEntity entity,
        IReadOnlyList<SearchableFieldSpec> fields,
        ParsedSearchQuery query)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(query);

        if (fields.Count == 0 || !query.HasPositiveClauses) return null;

        var descriptor = EntityDescriptor.For<TEntity>();
        string? bestValue = null;
        IReadOnlyList<SearchToken>? bestTokens = null;
        List<MatchRange>? bestRanges = null;
        double bestFieldScore = -1;

        string? firstNonEmptyValue = null;
        IReadOnlyList<SearchToken>? firstNonEmptyTokens = null;

        for (var f = 0; f < fields.Count; f++)
        {
            var field = fields[f];
            if (descriptor.RequireMember(field.Property.Name).Get(entity) is not string value ||
                string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var tokens = SearchTextNormalizer.Tokenize(value, field.CaseSensitive);
            if (tokens.Count == 0) continue;

            if (firstNonEmptyValue is null)
            {
                firstNonEmptyValue = value;
                firstNonEmptyTokens = tokens;
            }

            var ranges = CollectMatches(tokens, query, field.CaseSensitive, out var matchedTokenHits);
            if (matchedTokenHits == 0) continue;

            var fieldScore = field.Weight * matchedTokenHits;
            if (fieldScore > bestFieldScore)
            {
                bestFieldScore = fieldScore;
                bestValue = value;
                bestTokens = tokens;
                bestRanges = ranges;
            }
        }

        if (bestValue is null || bestTokens is null)
        {
            if (firstNonEmptyValue is null || firstNonEmptyTokens is null)
                return null;

            return FormatWindow(firstNonEmptyValue, firstNonEmptyTokens, ranges: null, windowStart: 0);
        }

        var merged = MergeRanges(bestRanges!);
        var windowStart = FindDensestWindowStart(bestTokens, merged, LexicalSnippet.DefaultWords);
        return FormatWindow(bestValue, bestTokens, merged, windowStart);
    }

    private static List<MatchRange> CollectMatches(
        IReadOnlyList<SearchToken> tokens,
        ParsedSearchQuery query,
        bool caseSensitive,
        out int matchedHitWeight)
    {
        var ranges = new List<MatchRange>();
        matchedHitWeight = 0;

        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var matchedToken = false;

            for (var t = 0; t < query.Terms.Count; t++)
            {
                if (query.ScoreTerm(t, token.Normalized, caseSensitive) > 0)
                {
                    ranges.Add(new MatchRange(token.Start, token.Start + token.Length, i, i));
                    matchedToken = true;
                    break;
                }
            }

            if (!matchedToken)
            {
                for (var p = 0; p < query.Prefixes.Count; p++)
                {
                    if (query.MatchesPrefix(p, token.Normalized, caseSensitive))
                    {
                        ranges.Add(new MatchRange(token.Start, token.Start + token.Length, i, i));
                        matchedToken = true;
                        break;
                    }
                }
            }

            if (matchedToken) matchedHitWeight++;

            for (var ph = 0; ph < query.Phrases.Count; ph++)
            {
                var phraseLen = query.Phrases[ph].Count;
                if (query.MatchesPhraseAt(ph, tokens, i, caseSensitive))
                {
                    var endToken = tokens[i + phraseLen - 1];
                    ranges.Add(new MatchRange(
                        token.Start,
                        endToken.Start + endToken.Length,
                        i,
                        i + phraseLen - 1));
                    matchedHitWeight += phraseLen;
                }
            }
        }

        return ranges;
    }

    private static List<MatchRange> MergeRanges(List<MatchRange> ranges)
    {
        if (ranges.Count <= 1) return ranges;

        ranges.Sort(static (a, b) =>
        {
            var byStart = a.CharStart.CompareTo(b.CharStart);
            return byStart != 0 ? byStart : a.CharEnd.CompareTo(b.CharEnd);
        });

        var merged = new List<MatchRange>(ranges.Count) { ranges[0] };
        for (var i = 1; i < ranges.Count; i++)
        {
            var next = ranges[i];
            var prev = merged[^1];
            if (next.CharStart <= prev.CharEnd)
            {
                merged[^1] = new MatchRange(
                    prev.CharStart,
                    Math.Max(prev.CharEnd, next.CharEnd),
                    Math.Min(prev.TokenStart, next.TokenStart),
                    Math.Max(prev.TokenEnd, next.TokenEnd));
            }
            else
            {
                merged.Add(next);
            }
        }

        return merged;
    }

    private static int FindDensestWindowStart(
        IReadOnlyList<SearchToken> tokens,
        List<MatchRange> mergedRanges,
        int windowWords)
    {
        if (tokens.Count <= windowWords || mergedRanges.Count == 0)
            return 0;

        var matched = new int[tokens.Count];
        for (var r = 0; r < mergedRanges.Count; r++)
        {
            var range = mergedRanges[r];
            for (var k = range.TokenStart; k <= range.TokenEnd && k < matched.Length; k++)
                matched[k] = 1;
        }

        var currentCount = 0;
        for (var k = 0; k < windowWords; k++)
            currentCount += matched[k];

        var bestCount = currentCount;
        var minBestStart = 0;
        var maxBestStart = 0;

        var maxStart = tokens.Count - windowWords;
        for (var start = 1; start <= maxStart; start++)
        {
            currentCount += matched[start + windowWords - 1] - matched[start - 1];
            if (currentCount > bestCount)
            {
                bestCount = currentCount;
                minBestStart = start;
                maxBestStart = start;
            }
            else if (currentCount == bestCount)
            {
                maxBestStart = start;
            }
        }

        return (minBestStart + maxBestStart) / 2;
    }

    private static string FormatWindow(
        string value,
        IReadOnlyList<SearchToken> tokens,
        List<MatchRange>? ranges,
        int windowStart)
    {
        var windowEnd = Math.Min(tokens.Count - 1, windowStart + LexicalSnippet.DefaultWords - 1);
        var leadingClipped = windowStart > 0;
        var trailingClipped = windowEnd < tokens.Count - 1;

        var charStart = leadingClipped ? tokens[windowStart].Start : 0;
        var charEnd = trailingClipped
            ? tokens[windowEnd].Start + tokens[windowEnd].Length
            : value.Length;

        var sb = new StringBuilder(charEnd - charStart + 32);
        if (leadingClipped) sb.Append('…');

        var cursor = charStart;
        if (ranges is not null)
        {
            for (var i = 0; i < ranges.Count; i++)
            {
                var range = ranges[i];
                if (range.CharEnd <= charStart || range.CharStart >= charEnd)
                    continue;

                var markStart = Math.Max(charStart, range.CharStart);
                var markEnd = Math.Min(charEnd, range.CharEnd);
                if (markStart > cursor)
                    sb.Append(value.AsSpan(cursor, markStart - cursor));

                sb.Append("<mark>").Append(value.AsSpan(markStart, markEnd - markStart)).Append("</mark>");
                cursor = markEnd;
            }
        }

        if (cursor < charEnd)
            sb.Append(value.AsSpan(cursor, charEnd - cursor));

        if (trailingClipped) sb.Append('…');
        return sb.ToString();
    }

    private readonly record struct MatchRange(int CharStart, int CharEnd, int TokenStart, int TokenEnd);
}
