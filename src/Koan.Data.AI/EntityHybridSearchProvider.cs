using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using Koan.AI;
using Koan.AI.Contracts.Options;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Querying;
using Koan.Data.Vector;

namespace Koan.Data.AI;

internal sealed class EntityHybridSearchProvider : IEntityHybridSearchProvider
{
    private delegate Task<IReadOnlyList<EntitySearchHit>> HybridSearcher(
        string query,
        int limit,
        Filter? scope,
        string? partition,
        double? minScore,
        CancellationToken ct);

    private static readonly ConcurrentDictionary<Type, Func<bool>> AvailabilityCheckers = new();
    private static readonly ConcurrentDictionary<Type, HybridSearcher> Searchers = new();

    private static readonly MethodInfo IsAvailableMethod = typeof(EntityHybridSearchProvider)
        .GetMethod(nameof(IsVectorAvailable), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo SearchCoreMethod = typeof(EntityHybridSearchProvider)
        .GetMethod(nameof(SearchCore), BindingFlags.Static | BindingFlags.NonPublic)!;

    public bool IsActiveFor(Type entityType)
    {
        if (entityType is null || !entityType.IsClass || entityType.IsAbstract) return false;
        if (!typeof(IEntity<string>).IsAssignableFrom(entityType)) return false;
        if (entityType.GetConstructor(Type.EmptyTypes) is null) return false;
        if (EmbeddingMetadata.Find(entityType) is null) return false;

        return AvailabilityCheckers.GetOrAdd(entityType, static type =>
        {
            var closed = IsAvailableMethod.MakeGenericMethod(type);
            return closed.CreateDelegate<Func<bool>>();
        })();
    }

    public Task<IReadOnlyList<EntitySearchHit>> SearchHybrid(
        Type entityType,
        string query,
        int limit,
        Filter? scope = null,
        string? partition = null,
        double? minScore = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        if (limit <= 0) throw new ArgumentOutOfRangeException(nameof(limit), limit, "Search limit must be positive.");

        if (!IsActiveFor(entityType))
            throw new NotSupportedException($"Hybrid search is not active for entity '{entityType.Name}'.");

        var searcher = Searchers.GetOrAdd(entityType, static type =>
        {
            var closed = SearchCoreMethod.MakeGenericMethod(type);
            return closed.CreateDelegate<HybridSearcher>();
        });

        return searcher(query, limit, scope, partition, minScore, ct);
    }

    private static bool IsVectorAvailable<TEntity>()
        where TEntity : class, IEntity<string>, new()
        => Vector<TEntity>.IsAvailable;

    private static async Task<IReadOnlyList<EntitySearchHit>> SearchCore<TEntity>(
        string query,
        int limit,
        Filter? scope,
        string? partition,
        double? minScore,
        CancellationToken ct)
        where TEntity : class, IEntity<string>, new()
    {
        using var _ = string.IsNullOrWhiteSpace(partition)
            ? null
            : EntityContext.With(partition: partition);

        var metadata = EmbeddingMetadata.Resolve<TEntity>();
        var queryEmbedding = await EmbedQuery(query, metadata, ct).ConfigureAwait(false);

        var filterSupport = Vector<TEntity>.FilterSupport;
        var split = scope is null
            ? new FilterSplit(null, null)
            : VectorFilterableMetadata.SplitForVector(scope, filterSupport, typeof(TEntity));

        Func<TEntity, bool>? residualPredicate = null;
        if (split.Residual is not null)
        {
            Filter.RequireRowOnly(split.Residual, "Hybrid search");
            residualPredicate = InMemoryFilterEvaluator.Compile<TEntity>(split.Residual);
        }

        // Vector order cannot seek: a take Koan's residual empties is widened by the one widen rule.
        var ceiling = Math.Max(limit, 1000);
        var firstTake = split.Residual is null ? limit : Math.Clamp(limit * 4, limit, ceiling);
        var fields = SearchFieldCache<TEntity>.Fields;
        var terms = SplitTerms(query);

        return await WidenRule.Until(firstTake, ceiling, async (take, token) =>
        {
            var vectorResults = await Vector<TEntity>.Search(
                queryEmbedding,
                vq =>
                {
                    vq.Top(take);
                    if (split.Pushable is not null)
                        vq.Where(split.Pushable);
                },
                token).ConfigureAwait(false);

            if (vectorResults.Items.Count == 0)
                return new WidenRead<IReadOnlyList<EntitySearchHit>>([], 0, true);

            var ids = vectorResults.Items.Select(static item => item.Id).Distinct(StringComparer.Ordinal).ToArray();
            var loaded = await Data<TEntity, string>.GetMany(ids, token).ConfigureAwait(false);
            var byId = new Dictionary<string, TEntity>(loaded.Count, StringComparer.Ordinal);
            foreach (var entity in loaded)
            {
                if (entity is not null)
                    byId[entity.Id] = entity;
            }

            var candidates = new List<(EntitySearchHit Hit, int VectorOrder)>(vectorResults.Items.Count);
            for (var i = 0; i < vectorResults.Items.Count; i++)
            {
                var match = vectorResults.Items[i];
                if (!byId.TryGetValue(match.Id, out var entity)) continue;
                if (residualPredicate is not null && !residualPredicate(entity)) continue;

                var keywordBoost = ComputeKeywordBoost(entity, fields, terms);
                var fusedScore = Math.Min(1.0, match.Similarity + keywordBoost);
                if (minScore.HasValue && fusedScore < minScore.Value) continue;

                candidates.Add((new EntitySearchHit(entity, fusedScore), i));
            }

            IReadOnlyList<EntitySearchHit> hits = candidates
                .OrderByDescending(static entry => entry.Hit.Score)
                .ThenBy(static entry => entry.VectorOrder)
                .Take(limit)
                .Select(static entry => entry.Hit)
                .ToArray();
            // Only a residual drops candidates the caller would otherwise have ranked, so only it asks for a wider take.
            return new WidenRead<IReadOnlyList<EntitySearchHit>>(hits, vectorResults.Items.Count,
                split.Residual is null || candidates.Count >= limit);
        }, ct).ConfigureAwait(false);
    }

    private static async Task<float[]> EmbedQuery(
        string text,
        EmbeddingMetadata metadata,
        CancellationToken ct)
    {
        using (metadata.Source is not null ? Ai.Scope(embed: metadata.Source) : null)
        {
            return metadata.Model is not null
                ? await Ai.Embed(text, new EmbedOptions { Model = metadata.Model }, ct).ConfigureAwait(false)
                : await Ai.Embed(text, ct).ConfigureAwait(false);
        }
    }

    private static double ComputeKeywordBoost<TEntity>(
        TEntity entity,
        IReadOnlyList<SearchFieldSpec<TEntity>> fields,
        IReadOnlyList<string> terms)
    {
        if (terms.Count == 0 || fields.Count == 0)
            return 0.0;

        var maxFieldWeight = 0.0;
        for (var i = 0; i < fields.Count; i++)
        {
            if (fields[i].Weight > maxFieldWeight)
                maxFieldWeight = fields[i].Weight;
        }
        if (maxFieldWeight <= 0)
            return 0.0;

        var totalScore = 0.0;
        for (var t = 0; t < terms.Count; t++)
        {
            var term = terms[t];
            var bestTermWeight = 0.0;
            for (var f = 0; f < fields.Count; f++)
            {
                var field = fields[f];
                var value = field.Getter(entity);
                if (string.IsNullOrEmpty(value)) continue;
                var comparison = field.CaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                if (value.Contains(term, comparison) && field.Weight > bestTermWeight)
                    bestTermWeight = field.Weight;
            }
            totalScore += bestTermWeight;
        }

        var ratio = totalScore / (terms.Count * maxFieldWeight);
        return Math.Clamp(ratio * 0.15, 0.0, 0.15);
    }

    private static IReadOnlyList<string> SplitTerms(string text)
    {
        var terms = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inTerm = i < text.Length && char.IsLetterOrDigit(text[i]);
            if (inTerm && start < 0) start = i;
            if (inTerm || start < 0) continue;
            var term = text[start..i];
            start = -1;
            if (seen.Add(term)) terms.Add(term);
        }
        return terms;
    }

    private readonly record struct SearchFieldSpec<TEntity>(
        Func<TEntity, string?> Getter,
        double Weight,
        bool CaseSensitive);

    private static class SearchFieldCache<TEntity>
    {
        public static readonly IReadOnlyList<SearchFieldSpec<TEntity>> Fields = BuildFields();

        private static IReadOnlyList<SearchFieldSpec<TEntity>> BuildFields()
        {
            var type = typeof(TEntity);
            var classSearchable = type.IsDefined(typeof(SearchableAttribute), inherit: true);
            var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(static p => p.CanRead && p.GetIndexParameters().Length == 0 && p.PropertyType == typeof(string))
                .Where(static p => !string.Equals(p.Name, "Id", StringComparison.OrdinalIgnoreCase)
                    && !p.IsDefined(typeof(IdentifierAttribute), inherit: true)
                    && !p.IsDefined(typeof(PrivilegedAttribute), inherit: true)
                    && !p.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
                    && !p.IsDefined(typeof(NotMappedAttribute), inherit: true)
                    && !p.IsDefined(typeof(EmbeddingIgnoreAttribute), inherit: true))
                .ToArray();

            var anyPropSearchable = props.Any(static p => p.IsDefined(typeof(SearchableAttribute), inherit: true));
            var includeAll = classSearchable || !anyPropSearchable;

            var list = new List<SearchFieldSpec<TEntity>>(props.Length);
            foreach (var prop in props)
            {
                var attr = prop.GetCustomAttribute<SearchableAttribute>(inherit: true);
                if (!includeAll && attr is null) continue;

                var getter = (Func<TEntity, string?>)Delegate.CreateDelegate(typeof(Func<TEntity, string?>), prop.GetGetMethod(false)!);
                var weight = attr?.Weight ?? 1.0;
                if (!double.IsFinite(weight) || weight <= 0) weight = 1.0;
                list.Add(new SearchFieldSpec<TEntity>(getter, weight, attr?.CaseSensitive ?? false));
            }
            return list;
        }
    }
}
