using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Diagnostics;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Search;

namespace Koan.Data.Core;

public static partial class Data<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    public static async Task<IReadOnlyList<TEntity>> Search(
        string query,
        int limit = 20,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default)
    {
        var hits = await SearchScored(query, limit, scope, partition, minScore, ct).ConfigureAwait(false);
        return hits.Select(static hit => hit.Entity).ToArray();
    }

    public static async Task<IReadOnlyList<EntitySearchHit<TEntity>>> SearchScored(
        string query,
        int limit = 20,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (limit <= 0)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "Search limit must be positive.");
        if (limit > LexicalQuery.MaximumSize)
            throw new ArgumentOutOfRangeException(nameof(limit), limit, $"Search limit cannot exceed {LexicalQuery.MaximumSize}.");
        if (minScore is { } min && (double.IsNaN(min) || double.IsInfinity(min)))
            throw new ArgumentOutOfRangeException(nameof(minScore), minScore, "Minimum score must be finite.");

        ct.ThrowIfCancellationRequested();
        using var partitionScope = WithPartition(partition);
        var snapshotScope = Filter.Snapshot(scope);

        var parsed = SearchQueryParser.Parse(query);
        if (!parsed.HasPositiveClauses) return [];

        // Tier 1: Hybrid search provider (semantic + full-text fusion via Koan.Data.AI).
        if (AppHost.Current?.GetService<IEntityHybridSearchProvider>() is { } hybrid &&
            hybrid.IsActiveFor(typeof(TEntity)))
        {
            var hybridHits = await hybrid.SearchHybrid(
                typeof(TEntity), query, limit, snapshotScope, partition, minScore, ct).ConfigureAwait(false);
            RecordSearchMode("hybrid");
            var mapped = new List<EntitySearchHit<TEntity>>(hybridHits.Count);
            foreach (var hit in hybridHits)
            {
                if (hit.Entity is TEntity typed)
                    mapped.Add(new EntitySearchHit<TEntity>(typed, hit.Score, hit.Snippet));
            }
            return mapped;
        }

        var searchable = Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Search;
        var repo = Repo;
        var capabilities = DataCapabilities.For(repo, repo.GetType().Name);

        // Tier 2: Native full-text index (SQLite FTS5 / PostgreSQL tsvector / MySQL FULLTEXT / Mongo $text)
        // for explicit [Searchable] entities.
        if (searchable is { HasExplicitAttribute: true } &&
            capabilities.Lexical &&
            repo is ILexicalSearchRepository<TEntity, TKey> fts)
        {
            RecordSearchMode("native-fts");

            var needsPostVerification = parsed.ExcludedTerms.Count > 0 ||
                parsed.ExcludedPrefixes.Count > 0 ||
                parsed.ExcludedPhrases.Count > 0 ||
                parsed.Phrases.Count > 0;

            var filterSupport = capabilities.FilterSupport;
            var split = snapshotScope is null
                ? new FilterSplit(null, null)
                : FilterSplitter.Split(snapshotScope, filterSupport, typeof(TEntity));

            var firstTake = split.Residual is null && !needsPostVerification
                ? limit
                : Math.Min(LexicalQuery.MaximumSize, Math.Max(limit * 4, 100));
            var residualPredicate = split.Residual is null
                ? null
                : InMemoryFilterEvaluator.Compile<TEntity>(split.Residual);

            // The index ranks by score and cannot seek, so a take Koan's filters empty is widened by the one widen rule.
            return await WidenRule.Until(firstTake, LexicalQuery.MaximumSize, async (take, token) =>
            {
                var lexicalQuery = BuildLexicalQuery(parsed, take);
                if (lexicalQuery is null) return new WidenRead<IReadOnlyList<EntitySearchHit<TEntity>>>([], 0, true);

                var matches = await fts.Search(lexicalQuery, split.Pushable, token).ConfigureAwait(false);
                if (matches.Count == 0) return new WidenRead<IReadOnlyList<EntitySearchHit<TEntity>>>([], 0, true);

                var loaded = await repo.GetMany(matches.Select(static m => m.Id), token).ConfigureAwait(false);
                var hits = new List<EntitySearchHit<TEntity>>(Math.Min(limit, matches.Count));
                // Matches arrive best score first: a match under the minimum ends the result, whatever a wider take adds.
                var belowMinimum = false;
                for (var i = 0; i < matches.Count && hits.Count < limit; i++)
                {
                    var entity = i < loaded.Count ? loaded[i] : null;
                    if (entity is null) continue;
                    if (residualPredicate is not null && !residualPredicate(entity)) continue;
                    if (needsPostVerification &&
                        !Bm25Scorer.MatchesClauses(entity, searchable.Fields, parsed))
                    {
                        continue;
                    }

                    var match = matches[i];
                    if (minScore is { } minThreshold && match.Score < minThreshold)
                    {
                        belowMinimum = true;
                        break;
                    }
                    var snippet = match.Snippet ?? SearchSnippetBuilder.Build(entity, searchable.Fields, parsed);
                    hits.Add(new EntitySearchHit<TEntity>(entity, match.Score, snippet));
                }
                return new WidenRead<IReadOnlyList<EntitySearchHit<TEntity>>>(hits, matches.Count, hits.Count >= limit || belowMinimum);
            }, ct).ConfigureAwait(false);
        }

        // Tier 3: Portable filter + multi-field BM25 fallback across all queryable stores.
        RecordSearchMode("portable-filter");

        var fields = searchable?.Fields ?? Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).PortableSearchFields;
        if (fields.Count == 0) return [];

        var repoFilterCaps = capabilities.FilterSupport;
        var candidateFilter = BuildCandidateFilter(parsed, fields, repoFilterCaps);
        var effectiveFilter = Filter.And(snapshotScope, candidateFilter);
        var candidates = await QueryItems(QueryDefinition.All.Where(effectiveFilter), ct).ConfigureAwait(false);
        if (candidates.Count == 0) return [];

        return Bm25Scorer.Score(candidates, fields, parsed, limit, minScore);
    }

    private static LexicalQuery? BuildLexicalQuery(ParsedSearchQuery parsed, int fetchLimit)
    {
        if (parsed.ExcludedTerms.Count == 0 &&
            parsed.ExcludedPrefixes.Count == 0 &&
            parsed.ExcludedPhrases.Count == 0 &&
            parsed.Phrases.Count == 0 &&
            parsed.Prefixes.Count == 0)
        {
            return new LexicalQuery(parsed.RawQuery, page: 1, size: fetchLimit, snippet: new LexicalSnippet());
        }

        var sb = new StringBuilder();
        foreach (var phrase in parsed.Phrases)
        {
            foreach (var token in phrase)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(token);
            }
        }

        foreach (var term in parsed.Terms)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(term);
        }

        foreach (var prefix in parsed.Prefixes)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(prefix);
        }

        if (sb.Length == 0) return null;

        return new LexicalQuery(
            sb.ToString(),
            page: 1,
            size: fetchLimit,
            snippet: new LexicalSnippet(),
            typed: parsed.Prefixes.Count > 0);
    }

    private static Filter? BuildCandidateFilter(
        ParsedSearchQuery parsed,
        IReadOnlyList<SearchableFieldSpec> fields,
        FilterSupport filterSupport)
    {
        // Only push ASCII-clean Contains filters on stores that do not apply OrdinalIgnoreCase in memory
        // (and when every searchable field is CaseSensitive), so diacritic folding ("cafe" -> "Café")
        // is never pre-filtered out before Bm25Scorer runs.
        if (!parsed.IsAsciiClean ||
            filterSupport.IgnoreCase ||
            !filterSupport.CanPush(FilterOperator.Contains, collectionField: false) ||
            !fields.All(static field => field.CaseSensitive))
        {
            return null;
        }

        var anchors = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var term in parsed.Terms)
        {
            if (seen.Add(term)) anchors.Add(term);
        }

        foreach (var prefix in parsed.Prefixes)
        {
            if (seen.Add(prefix)) anchors.Add(prefix);
        }

        foreach (var phrase in parsed.Phrases)
        {
            if (phrase.Count == 0) continue;
            var longest = phrase[0];
            for (var i = 1; i < phrase.Count; i++)
            {
                if (phrase[i].Length > longest.Length)
                    longest = phrase[i];
            }
            if (seen.Add(longest)) anchors.Add(longest);
        }

        if (anchors.Count == 0) return null;

        var predicates = new List<Filter>(fields.Count * anchors.Count);
        for (var f = 0; f < fields.Count; f++)
        {
            var fieldPath = FieldPath.Of(fields[f].Property.Name);
            for (var a = 0; a < anchors.Count; a++)
            {
                predicates.Add(new FieldFilter(
                    fieldPath,
                    FilterOperator.Contains,
                    FilterValue.Of(anchors[a]),
                    IgnoreCase: false));
            }
        }

        return predicates.Count == 1 ? predicates[0] : new AnyOf(predicates);
    }

    private static void RecordSearchMode(string mode)
    {
        AppHost.Current?.GetService<IKoanRuntimeFactRecorder>()?.Record(new KoanFactDescriptor(
            Infrastructure.Constants.Diagnostics.Codes.SearchMode,
            KoanFactKind.Capability,
            KoanFactState.Selected,
            $"search:{typeof(TEntity).Name}",
            $"Selected '{mode}' search for {typeof(TEntity).Name}.",
            mode,
            null,
            "Koan.Data.Core",
            typeof(TEntity).FullName ?? typeof(TEntity).Name));
    }
}
