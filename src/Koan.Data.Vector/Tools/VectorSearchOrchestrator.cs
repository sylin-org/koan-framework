using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Querying;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Tools;

/// <summary>
/// Orchestrates vector search: validation, boundary tie-widening, residual filtering, canonical similarity, and
/// deterministic ordering (vector §3.2, §3.3, §5).
/// </summary>
public static class VectorSearchOrchestrator
{
    public static void ValidateRequest(
        VectorSpace space,
        VectorSearchRequest request,
        VectorProfile vectorProfile)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(vectorProfile);

        VectorEmbeddings.Validate(request.Embedding.Span, space.Plan, nameof(request.Embedding));
        if (request.Top <= 0)
            throw new ArgumentOutOfRangeException(nameof(request.Top));
        if (request.Top > vectorProfile.MaxSearchCandidates)
            throw new InvalidOperationException(
                $"Vector Top({request.Top}) exceeds the provider maximum candidate count of {vectorProfile.MaxSearchCandidates}.");
        if (!string.Equals(request.Space, space.Plan.Name, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"Vector request targets space '{request.Space}', but this repository is bound to '{space.Plan.Name}'.");
        if (request.Text is not null || request.SemanticWeight is not null)
            throw new NotSupportedException("This vector store does not support lexical or hybrid search.");
        if (request.Continuation is not null)
            throw new NotSupportedException("This vector store does not support snapshot continuation tokens.");
    }

    public static async Task<VectorSearchResult<TKey>> Search<TKey>(
        IVectorStore<TKey> store,
        VectorSpace space,
        VectorSearchRequest request,
        Filter? residualFilter,
        VectorProfile vectorProfile,
        StoreProfile storeProfile,
        Func<NearestRequest, CancellationToken, Task<IReadOnlyList<NativeHit>>>? invokeNearest,
        CancellationToken ct)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(storeProfile);
        ValidateRequest(space, request, vectorProfile);

        var predicate = residualFilter is null ? null : DictionaryFilterEvaluator.Compile(residualFilter);
        var maxCandidates = vectorProfile.MaxSearchCandidates;
        var candidates = residualFilter is null
            ? Math.Min(maxCandidates, request.Top + 1)
            : Math.Min(maxCandidates, Math.Max(request.Top + 1, request.Top * 2));

        // The store ranks by score and cannot seek: a take the residual shortens, or that ends inside a tie at the
        // boundary, is widened by the one widen rule (the same one search uses).
        var (surviving, considered) = await WidenRule.Until(candidates, maxCandidates, async (take, token) =>
        {
            var nearest = new NearestRequest(request.Embedding, take);
            var hits = invokeNearest is not null
                ? await invokeNearest(nearest, token).ConfigureAwait(false)
                : await store.Nearest(nearest, space, token).ConfigureAwait(false);

            var kept = new List<RankedHit>(hits.Count);
            var seen = 0;

            for (var i = 0; i < hits.Count; i++)
            {
                var hit = hits[i];
                if (predicate is not null && !predicate(VectorCanonicalValues.ToMetadataBag(hit.Metadata)))
                    continue;

                seen++;
                var canonical = store.ToCanonical(space.Plan.Metric, hit.NativeScore);
                var similarity = VectorSimilarity.FromCanonical(space.Plan.Metric, canonical);
                if (request.MinimumSimilarity is { } minimum && similarity < minimum)
                    continue;

                var logicalKey = !string.IsNullOrEmpty(hit.Id.LogicalKey)
                    ? hit.Id.LogicalKey
                    : VectorCanonicalValues.TryReadLogicalId(hit.Metadata)
                      ?? throw new InvalidOperationException(
                          $"Vector hit '{hit.Id.Value}' is missing logical identity metadata.");
                kept.Add(new RankedHit(logicalKey, hit.Id.Value, similarity, hit.Metadata));
            }

            kept.Sort(static (left, right) =>
            {
                var similarity = right.Similarity.CompareTo(left.Similarity);
                return similarity != 0
                    ? similarity
                    : StringComparer.Ordinal.Compare(left.LogicalKey, right.LogicalKey);
            });

            var boundaryTie = kept.Count > request.Top &&
                              kept[request.Top - 1].Similarity == kept[^1].Similarity;
            var shortResidual = predicate is not null && kept.Count < request.Top;
            return new WidenRead<(List<RankedHit> Surviving, int Considered)>((kept, seen), hits.Count, !shortResidual && !boundaryTie);
        }, ct).ConfigureAwait(false);

        var count = Math.Min(request.Top, surviving.Count);
        var items = new VectorMatch<TKey>[count];
        for (var i = 0; i < count; i++)
        {
            var hit = surviving[i];
            var key = VectorStorageIds.ParseKey<TKey>(hit.LogicalKey);
            var cleaned = VectorCanonicalValues.StripReservedKeys(hit.Metadata, storeProfile.ReservedMetadataPrefix);
            items[i] = new VectorMatch<TKey>(key, hit.Similarity, cleaned);
        }

        var accuracy = residualFilter is not null ? VectorSearchAccuracy.Approximate : vectorProfile.Accuracy;
        return new VectorSearchResult<TKey>(
            Array.AsReadOnly(items),
            null,
            new VectorSearchExecution(space.Plan.Metric, accuracy, considered));
    }

    private sealed record RankedHit(
        string LogicalKey,
        string StorageKey,
        double Similarity,
        DataObject? Metadata);
}
