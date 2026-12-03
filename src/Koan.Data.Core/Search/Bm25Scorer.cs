using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;

namespace Koan.Data.Core.Search;

/// <summary>
/// Evaluates phrase/exclusion constraints and ranks candidate entities via multi-field weighted BM25.
/// </summary>
public static class Bm25Scorer
{
    private const double K1 = 1.2;
    private const double B = 0.75;
    private const double PhraseBoost = 1.5;

    public static IReadOnlyList<EntitySearchHit<TEntity>> Score<TEntity>(
        IReadOnlyList<TEntity> candidates,
        IReadOnlyList<SearchableFieldSpec> fields,
        ParsedSearchQuery query,
        int limit,
        double? minScore = null)
        where TEntity : class, IEntity
    {
        ArgumentNullException.ThrowIfNull(candidates);
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(query);

        if (candidates.Count == 0 || fields.Count == 0 || !query.HasPositiveClauses || limit <= 0)
            return [];

        var n = candidates.Count;
        var fieldCount = fields.Count;
        var descriptor = EntityDescriptor.For<TEntity>();

        var getters = new Func<object, object?>[fieldCount];
        for (var f = 0; f < fieldCount; f++)
            getters[f] = descriptor.RequireMember(fields[f].Property.Name).Get;

        var tokenized = new IReadOnlyList<SearchToken>[n, fieldCount];
        var totalTokensPerField = new long[fieldCount];

        var dfTerms = new int[query.Terms.Count];
        var dfPrefixes = new int[query.Prefixes.Count];
        var dfPhrases = new int[query.Phrases.Count];

        var seenTerm = new bool[query.Terms.Count];
        var seenPrefix = new bool[query.Prefixes.Count];
        var seenPhrase = new bool[query.Phrases.Count];

        for (var i = 0; i < n; i++)
        {
            var candidate = candidates[i];
            Array.Clear(seenTerm);
            Array.Clear(seenPrefix);
            Array.Clear(seenPhrase);

            for (var f = 0; f < fieldCount; f++)
            {
                var raw = getters[f](candidate) as string;
                var caseSensitive = fields[f].CaseSensitive;
                var tokens = SearchTextNormalizer.Tokenize(raw, caseSensitive);
                tokenized[i, f] = tokens;
                totalTokensPerField[f] += tokens.Count;

                if (tokens.Count == 0) continue;

                for (var t = 0; t < query.Terms.Count; t++)
                {
                    if (seenTerm[t]) continue;
                    for (var k = 0; k < tokens.Count; k++)
                    {
                        if (query.ScoreTerm(t, tokens[k].Normalized, caseSensitive) > 0)
                        {
                            seenTerm[t] = true;
                            break;
                        }
                    }
                }

                for (var p = 0; p < query.Prefixes.Count; p++)
                {
                    if (seenPrefix[p]) continue;
                    for (var k = 0; k < tokens.Count; k++)
                    {
                        if (query.MatchesPrefix(p, tokens[k].Normalized, caseSensitive))
                        {
                            seenPrefix[p] = true;
                            break;
                        }
                    }
                }

                for (var ph = 0; ph < query.Phrases.Count; ph++)
                {
                    if (seenPhrase[ph]) continue;
                    var phraseLen = query.Phrases[ph].Count;
                    for (var k = 0; k <= tokens.Count - phraseLen; k++)
                    {
                        if (query.MatchesPhraseAt(ph, tokens, k, caseSensitive))
                        {
                            seenPhrase[ph] = true;
                            break;
                        }
                    }
                }
            }

            for (var t = 0; t < dfTerms.Length; t++)
                if (seenTerm[t]) dfTerms[t]++;
            for (var p = 0; p < dfPrefixes.Length; p++)
                if (seenPrefix[p]) dfPrefixes[p]++;
            for (var ph = 0; ph < dfPhrases.Length; ph++)
                if (seenPhrase[ph]) dfPhrases[ph]++;
        }

        var avgdl = new double[fieldCount];
        for (var f = 0; f < fieldCount; f++)
            avgdl[f] = Math.Max(1.0, (double)totalTokensPerField[f] / n);

        var idfTerms = new double[dfTerms.Length];
        for (var t = 0; t < dfTerms.Length; t++)
            idfTerms[t] = ComputeIdf(n, dfTerms[t]);

        var idfPrefixes = new double[dfPrefixes.Length];
        for (var p = 0; p < dfPrefixes.Length; p++)
            idfPrefixes[p] = ComputeIdf(n, dfPrefixes[p]);

        var idfPhrases = new double[dfPhrases.Length];
        for (var ph = 0; ph < dfPhrases.Length; ph++)
            idfPhrases[ph] = ComputeIdf(n, dfPhrases[ph]);

        var scored = new List<(TEntity Entity, double Score, string IdKey)>(n);
        var matchedPhrases = new bool[query.Phrases.Count];

        for (var i = 0; i < n; i++)
        {
            if (HasExclusion(tokenized, i, fields, query))
                continue;

            Array.Clear(matchedPhrases);
            double score = 0;
            var anyPositiveMatch = false;

            for (var f = 0; f < fieldCount; f++)
            {
                var tokens = tokenized[i, f];
                var dl = tokens.Count;
                if (dl == 0) continue;

                var field = fields[f];
                var caseSensitive = field.CaseSensitive;
                var normBase = K1 * (1.0 - B + B * (dl / avgdl[f]));

                for (var t = 0; t < query.Terms.Count; t++)
                {
                    double tf = 0;
                    for (var k = 0; k < dl; k++)
                    {
                        tf += query.ScoreTerm(t, tokens[k].Normalized, caseSensitive);
                    }
                    if (tf > 0)
                    {
                        anyPositiveMatch = true;
                        var tfNorm = (tf * (K1 + 1.0)) / (tf + normBase);
                        score += field.Weight * idfTerms[t] * tfNorm;
                    }
                }

                for (var p = 0; p < query.Prefixes.Count; p++)
                {
                    var tf = 0;
                    for (var k = 0; k < dl; k++)
                    {
                        if (query.MatchesPrefix(p, tokens[k].Normalized, caseSensitive))
                            tf++;
                    }
                    if (tf > 0)
                    {
                        anyPositiveMatch = true;
                        var tfNorm = (tf * (K1 + 1.0)) / (tf + normBase);
                        score += field.Weight * idfPrefixes[p] * tfNorm;
                    }
                }

                for (var ph = 0; ph < query.Phrases.Count; ph++)
                {
                    var phraseLen = query.Phrases[ph].Count;
                    var tf = 0;
                    for (var k = 0; k <= dl - phraseLen; k++)
                    {
                        if (query.MatchesPhraseAt(ph, tokens, k, caseSensitive))
                        {
                            tf++;
                            k += phraseLen - 1;
                        }
                    }
                    if (tf > 0)
                    {
                        anyPositiveMatch = true;
                        matchedPhrases[ph] = true;
                        var tfNorm = (tf * (K1 + 1.0)) / (tf + normBase);
                        score += PhraseBoost * field.Weight * idfPhrases[ph] * tfNorm;
                    }
                }
            }

            if (!anyPositiveMatch || score <= 0)
                continue;

            var allPhrasesMatched = true;
            for (var ph = 0; ph < matchedPhrases.Length; ph++)
            {
                if (!matchedPhrases[ph])
                {
                    allPhrasesMatched = false;
                    break;
                }
            }
            if (!allPhrasesMatched)
                continue;

            if (minScore is { } threshold && score < threshold)
                continue;

            var candidate = candidates[i];
            var idKey = EntityDescriptor.FormatKey(descriptor.GetId(candidate)) ?? string.Empty;
            scored.Add((candidate, score, idKey));
        }

        scored.Sort(static (left, right) =>
        {
            var byScore = right.Score.CompareTo(left.Score);
            return byScore != 0 ? byScore : string.CompareOrdinal(left.IdKey, right.IdKey);
        });

        var resultCount = Math.Min(limit, scored.Count);
        var results = new EntitySearchHit<TEntity>[resultCount];
        for (var i = 0; i < resultCount; i++)
        {
            var item = scored[i];
            var snippet = SearchSnippetBuilder.Build(item.Entity, fields, query);
            results[i] = new EntitySearchHit<TEntity>(item.Entity, item.Score, snippet);
        }

        return results;
    }

    internal static bool MatchesClauses<TEntity>(
        TEntity entity,
        IReadOnlyList<SearchableFieldSpec> fields,
        ParsedSearchQuery query,
        bool checkExclusions = true,
        bool checkPhrases = true,
        bool checkAllPrefixes = false)
        where TEntity : class, IEntity
    {
        var descriptor = EntityDescriptor.For<TEntity>();
        var tokenized = new IReadOnlyList<SearchToken>[fields.Count];
        for (var f = 0; f < fields.Count; f++)
        {
            var raw = descriptor.RequireMember(fields[f].Property.Name).Get(entity) as string;
            tokenized[f] = SearchTextNormalizer.Tokenize(raw, fields[f].CaseSensitive);
        }

        if (checkExclusions && HasExclusionForEntity(tokenized, fields, query))
            return false;

        if (checkPhrases && query.Phrases.Count > 0)
        {
            for (var ph = 0; ph < query.Phrases.Count; ph++)
            {
                var found = false;
                var phraseLen = query.Phrases[ph].Count;
                for (var f = 0; f < fields.Count && !found; f++)
                {
                    var tokens = tokenized[f];
                    var caseSensitive = fields[f].CaseSensitive;
                    for (var k = 0; k <= tokens.Count - phraseLen; k++)
                    {
                        if (query.MatchesPhraseAt(ph, tokens, k, caseSensitive))
                        {
                            found = true;
                            break;
                        }
                    }
                }
                if (!found) return false;
            }
        }

        if (checkAllPrefixes && query.Prefixes.Count > 0)
        {
            var matchedAny = false;
            for (var p = 0; p < query.Prefixes.Count; p++)
            {
                for (var f = 0; f < fields.Count && !matchedAny; f++)
                {
                    var tokens = tokenized[f];
                    var caseSensitive = fields[f].CaseSensitive;
                    for (var k = 0; k < tokens.Count; k++)
                    {
                        if (query.MatchesPrefix(p, tokens[k].Normalized, caseSensitive))
                        {
                            matchedAny = true;
                            break;
                        }
                    }
                }
                if (matchedAny) break;
            }
            if (!matchedAny) return false;
        }

        return true;
    }

    private static double ComputeIdf(int corpusSize, int documentFrequency)
        => Math.Log(((corpusSize - documentFrequency + 0.5) / (documentFrequency + 0.5)) + 1.0);

    private static bool HasExclusion(
        IReadOnlyList<SearchToken>[,] tokenized,
        int candidateIndex,
        IReadOnlyList<SearchableFieldSpec> fields,
        ParsedSearchQuery query)
    {
        if (query.ExcludedTerms.Count == 0 &&
            query.ExcludedPrefixes.Count == 0 &&
            query.ExcludedPhrases.Count == 0)
        {
            return false;
        }

        for (var f = 0; f < fields.Count; f++)
        {
            if (HasExclusionInTokens(tokenized[candidateIndex, f], fields[f].CaseSensitive, query))
                return true;
        }

        return false;
    }

    private static bool HasExclusionForEntity(
        IReadOnlyList<SearchToken>[] tokenized,
        IReadOnlyList<SearchableFieldSpec> fields,
        ParsedSearchQuery query)
    {
        if (query.ExcludedTerms.Count == 0 &&
            query.ExcludedPrefixes.Count == 0 &&
            query.ExcludedPhrases.Count == 0)
        {
            return false;
        }

        for (var f = 0; f < fields.Count; f++)
        {
            if (HasExclusionInTokens(tokenized[f], fields[f].CaseSensitive, query))
                return true;
        }

        return false;
    }

    private static bool HasExclusionInTokens(
        IReadOnlyList<SearchToken> tokens,
        bool caseSensitive,
        ParsedSearchQuery query)
    {
        var dl = tokens.Count;
        if (dl == 0) return false;

        for (var k = 0; k < dl; k++)
        {
            var normalized = tokens[k].Normalized;

            for (var t = 0; t < query.ExcludedTerms.Count; t++)
            {
                if (query.MatchesExcludedTerm(t, normalized, caseSensitive))
                    return true;
            }

            for (var p = 0; p < query.ExcludedPrefixes.Count; p++)
            {
                if (query.MatchesExcludedPrefix(p, normalized, caseSensitive))
                    return true;
            }

            for (var ph = 0; ph < query.ExcludedPhrases.Count; ph++)
            {
                if (query.MatchesExcludedPhraseAt(ph, tokens, k, caseSensitive))
                    return true;
            }
        }

        return false;
    }
}
