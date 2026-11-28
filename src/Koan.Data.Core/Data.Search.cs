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

        var terms = ExtractSearchTerms(query);
        var searchable = SearchableMetadata.Get(typeof(TEntity));
        var repo = Repo;
        var capabilities = DataCaps.Describe(repo, repo.GetType().Name);

        // Tier 2: Native full-text index (SQLite FTS5 / PostgreSQL tsvector) for explicit [Searchable] entities.
        if (searchable is { HasExplicitAttribute: true } &&
            capabilities.Has(DataCaps.Query.Lexical) &&
            repo is ILexicalSearchRepository<TEntity, TKey> fts)
        {
            RecordSearchMode("native-fts");
            if (terms.Count == 0) return [];

            var filterSupport = capabilities.Detail<FilterSupport>(DataCaps.Query.Filter) ?? FilterSupport.None;
            var split = snapshotScope is null
                ? new FilterSplit(null, null)
                : FilterSplitter.Split(snapshotScope, filterSupport, typeof(TEntity));

            var fetchLimit = split.Residual is null
                ? limit
                : Math.Min(LexicalQuery.MaximumSize, Math.Max(limit * 4, 100));

            var matches = await fts.Search(
                new LexicalQuery(query, page: 1, size: fetchLimit, snippet: new LexicalSnippet()),
                split.Pushable,
                ct).ConfigureAwait(false);
            if (matches.Count == 0) return [];

            var loaded = await repo.GetMany(matches.Select(static m => m.Id), ct).ConfigureAwait(false);
            var residualPredicate = split.Residual is null
                ? null
                : InMemoryFilterEvaluator.Compile<TEntity>(split.Residual);

            var hits = new List<EntitySearchHit<TEntity>>(Math.Min(limit, matches.Count));
            for (var i = 0; i < matches.Count && hits.Count < limit; i++)
            {
                var entity = i < loaded.Count ? loaded[i] : null;
                if (entity is null) continue;
                if (residualPredicate is not null && !residualPredicate(entity)) continue;
                var match = matches[i];
                if (minScore is { } minThreshold && match.Score < minThreshold) continue;
                hits.Add(new EntitySearchHit<TEntity>(entity, match.Score, match.Snippet));
            }
            return hits;
        }

        // Tier 3: Portable filter fallback across all queryable stores.
        RecordSearchMode("portable-filter");
        if (terms.Count == 0) return [];

        var fields = searchable?.Fields ?? SearchableMetadata.GetPortableFallbackFields(typeof(TEntity));
        if (fields.Count == 0) return [];

        var termFilters = new Filter[terms.Count];
        for (var t = 0; t < terms.Count; t++)
        {
            var term = terms[t];
            if (fields.Count == 1)
            {
                var field = fields[0];
                termFilters[t] = new FieldFilter(
                    FieldPath.Of(field.Property.Name),
                    FilterOperator.Contains,
                    FilterValue.Of(term),
                    IgnoreCase: !field.CaseSensitive);
            }
            else
            {
                var fieldFilters = new Filter[fields.Count];
                for (var f = 0; f < fields.Count; f++)
                {
                    var field = fields[f];
                    fieldFilters[f] = new FieldFilter(
                        FieldPath.Of(field.Property.Name),
                        FilterOperator.Contains,
                        FilterValue.Of(term),
                        IgnoreCase: !field.CaseSensitive);
                }
                termFilters[t] = new AnyOf(fieldFilters);
            }
        }

        var tokenFilter = termFilters.Length == 1 ? termFilters[0] : new AllOf(termFilters);
        var effectiveFilter = Filter.And(snapshotScope, tokenFilter);
        var candidates = await QueryItems(QueryDefinition.All.Where(effectiveFilter), ct).ConfigureAwait(false);
        if (candidates.Count == 0) return [];

        var shape = EntityShape<TEntity>.Current;
        var getters = new Func<object, object?>[fields.Count];
        for (var f = 0; f < fields.Count; f++)
            getters[f] = shape.GetPropertyGetter(fields[f].Property.Name);

        var scored = new List<(EntitySearchHit<TEntity> Hit, string IdKey)>(candidates.Count);
        foreach (var candidate in candidates)
        {
            double score = 0;
            string? snippet = null;
            for (var f = 0; f < fields.Count; f++)
            {
                if (getters[f](candidate) is not string value || value.Length == 0) continue;
                var field = fields[f];
                var cmp = field.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                for (var t = 0; t < terms.Count; t++)
                {
                    var term = terms[t];
                    if (value.Contains(term, cmp))
                    {
                        score += field.Weight;
                        snippet ??= BuildPortableSnippet(value, term, cmp);
                    }
                }
            }

            if (score <= 0) continue;
            if (minScore is { } minThreshold && score < minThreshold) continue;
            var idKey = shape.FormatKey(candidate.Id) ?? string.Empty;
            scored.Add((new EntitySearchHit<TEntity>(candidate, score, snippet), idKey));
        }

        scored.Sort(static (left, right) =>
        {
            var byScore = right.Hit.Score.CompareTo(left.Hit.Score);
            return byScore != 0 ? byScore : string.CompareOrdinal(left.IdKey, right.IdKey);
        });

        var resultCount = Math.Min(limit, scored.Count);
        var results = new EntitySearchHit<TEntity>[resultCount];
        for (var i = 0; i < resultCount; i++)
            results[i] = scored[i].Hit;
        return results;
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

    private static IReadOnlyList<string> ExtractSearchTerms(string text)
    {
        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;
        for (var index = 0; index <= text.Length; index++)
        {
            var inTerm = index < text.Length && char.IsLetterOrDigit(text[index]);
            if (inTerm && start < 0) start = index;
            if (inTerm || start < 0) continue;
            var term = text[start..index];
            start = -1;
            if (seen.Add(term)) terms.Add(term);
        }
        return terms;
    }

    private static string BuildPortableSnippet(string text, string term, StringComparison cmp)
    {
        var matchIndex = text.IndexOf(term, cmp);
        if (matchIndex < 0) return text.Length <= 120 ? text : text[..120];
        var start = Math.Max(0, matchIndex - 40);
        var end = Math.Min(text.Length, matchIndex + term.Length + 60);
        var sb = new StringBuilder(end - start + 24);
        if (start > 0) sb.Append("...");
        sb.Append(text.AsSpan(start, matchIndex - start));
        sb.Append("<mark>").Append(text.AsSpan(matchIndex, term.Length)).Append("</mark>");
        sb.Append(text.AsSpan(matchIndex + term.Length, end - (matchIndex + term.Length)));
        if (end < text.Length) sb.Append("...");
        return sb.ToString();
    }
}
