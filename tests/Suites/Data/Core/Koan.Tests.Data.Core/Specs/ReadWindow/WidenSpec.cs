using System.Collections.Concurrent;
using System.Linq.Expressions;
using Koan.AI;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Models;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.ReadWindow;

/// <summary>
/// READ-WINDOW widen rule (§4 f): a score order cannot seek, so a search whose Koan residual empties the store's first
/// take asks the store again with a wider take until the result fills or the store is exhausted. Here the store ranks
/// more rows the residual drops ahead of the one row it keeps than one first take holds.
/// <para>Green since card RW5 (search, hybrid search, embedding search and the vector orchestrator onto one widen rule).</para>
/// </summary>
public static class WidenSpec
{
    private const int Bound = 60_000;

    /// <summary>Native full-text search over a store that ranks every row, with a scope only Koan can evaluate.</summary>
    public sealed class FullText(FullWindowHost fixture) : IClassFixture<FullWindowHost>
    {
        [Fact(Timeout = Bound)]
        public async Task A_full_text_search_whose_residual_empties_the_first_take_still_returns_limit_hits()
        {
            // The first take is max(4 x limit, 100) when a residual exists; more dropped rows than that rank first.
            var dropped = Enumerable.Range(1, 150)
                .Select(index => new SearchRecord { Id = $"dropped-{index:D3}", Title = "harbor", Kind = "dropped" });
            fixture.Rows<SearchRecord>().Reset([.. dropped, new SearchRecord { Id = "kept", Title = "harbor", Kind = "kept" }]);
            Expression<Func<SearchRecord, bool>> onlyKept = record => Kept(record.Kind);
            var ct = TestContext.Current.CancellationToken;

            // The kept row is found once the first take reaches it, so the tier under test is the one that answers.
            (await Data<SearchRecord, string>.Search("harbor", limit: 40, scope: new ClrFilter(onlyKept), ct: ct))
                .Select(hit => hit.Id).Should().Equal("kept");

            var hits = await Data<SearchRecord, string>.Search("harbor", limit: 1, scope: new ClrFilter(onlyKept), ct: ct);

            hits.Select(hit => hit.Id).Should().Equal(["kept"], "one row matches the search and the scope, and the limit is one");
        }

        [Fact(Timeout = Bound)]
        public async Task A_full_text_search_ends_at_the_first_hit_under_the_minimum_score_however_wide_the_take()
        {
            // The store scores its ranking from the row count down to one: the kept row ranks last, with score one.
            var dropped = Enumerable.Range(1, 150)
                .Select(index => new SearchRecord { Id = $"dropped-{index:D3}", Title = "harbor", Kind = "dropped" });
            fixture.Rows<SearchRecord>().Reset([.. dropped, new SearchRecord { Id = "kept", Title = "harbor", Kind = "kept" }]);
            Expression<Func<SearchRecord, bool>> onlyKept = record => Kept(record.Kind);
            var ct = TestContext.Current.CancellationToken;

            (await Data<SearchRecord, string>.Search("harbor", limit: 1, scope: new ClrFilter(onlyKept), minScore: 0.5, ct: ct))
                .Select(hit => hit.Id).Should().Equal(["kept"], "the kept row clears the minimum once the take reaches it");

            (await Data<SearchRecord, string>.Search("harbor", limit: 1, scope: new ClrFilter(onlyKept), minScore: 2, ct: ct))
                .Should().BeEmpty("the first hit the residual keeps is under the minimum, and the result ends there");
        }

        // A CLR-only leaf: no store evaluates it, so the scope is always Koan's residual.
        private static bool Kept(string kind) => kind == "kept";
    }

    /// <summary>Hybrid (vector and keyword) search over a vector store that filters nothing itself.</summary>
    public sealed class Hybrid(HybridWindowHost fixture) : IClassFixture<HybridWindowHost>
    {
        [Fact(Timeout = Bound)]
        public async Task A_hybrid_search_whose_residual_empties_the_first_take_still_returns_limit_hits()
        {
            var ct = TestContext.Current.CancellationToken;
            using var embeddings = Ai.With(new FixedEmbedding([1f, 0, 0, 0, 0]));
            var dropped = Enumerable.Range(1, 12)
                .Select(index => new HybridRecord { Id = $"dropped-{index:D2}", Title = "harbor", Kind = "dropped" })
                .ToList();
            var kept = new HybridRecord { Id = "kept", Title = "harbor", Kind = "kept" };
            fixture.Rows<HybridRecord>().Reset([.. dropped, kept]);
            fixture.Points.Clear();
            foreach (var record in dropped)
                await Vector<HybridRecord>.Save(record.Id, [1f, 0, 0, 0, 0], ct: ct);
            await Vector<HybridRecord>.Save(kept.Id, [0.6f, 0.8f, 0, 0, 0], ct: ct);

            // The kept row is found once the first take reaches it. The portable tier would find it at any limit, so a
            // short answer at limit one is the hybrid tier's.
            (await Data<HybridRecord, string>.Search("harbor", limit: 4, scope: Filter.Eq(nameof(HybridRecord.Kind), "kept"), ct: ct))
                .Select(hit => hit.Id).Should().Equal("kept");

            var hits = await Data<HybridRecord, string>.Search("harbor", limit: 1,
                scope: Filter.Eq(nameof(HybridRecord.Kind), "kept"), ct: ct);

            hits.Select(hit => hit.Id).Should().Equal(["kept"], "one row matches the search and the scope, and the limit is one");
        }
    }

    private sealed class FixedEmbedding(float[] vector) : IAiPipeline
    {
        public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default) =>
            Task.FromResult(new AiEmbeddingsResponse { Vectors = [vector], Model = "read-window-embed" });

        public Task<AiChatResponse> Prompt(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> Prompt(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(AiChatRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public IAsyncEnumerable<AiChatChunk> Stream(string message, string? model = null, AiPromptOptions? opts = null, CancellationToken ct = default) => throw new NotSupportedException();
    }
}

/// <summary>The full store, with a vector store beside it that ranks by dot product and applies no filter.</summary>
public sealed class HybridWindowHost : FullWindowHost
{
    internal ConcurrentDictionary<string, (StorageId Id, float[] Embedding)> Points { get; } = new(StringComparer.Ordinal);

    protected override void Configure(IntegrationHostBuilderSettings settings)
    {
        settings.Settings["Koan:Data:VectorDefaults:DefaultProvider"] = WindowVectorFactory.ProviderId;
        settings.Settings["Koan:Data:AI:EmbeddingWorker:Enabled"] = "false";
        settings.AfterKoan = services => services.AddSingleton<IVectorAdapterFactory>(new WindowVectorFactory(Points));
    }

    private sealed class WindowVectorFactory(ConcurrentDictionary<string, (StorageId Id, float[] Embedding)> points) : IVectorStoreFactory
    {
        public const string ProviderId = "read-window-vector";

        public string Provider => ProviderId;
        public StoreProfile StoreProfile { get; } = new();
        public VectorProfile VectorProfile { get; } = new();

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(IServiceProvider services, IDataStoreBinding binding, VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new WindowVectorStore<TKey>(points);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            Style = StorageNamingStyle.EntityType,
            PartitionSeparator = '#'
        };
    }

    private sealed class WindowVectorStore<TKey>(ConcurrentDictionary<string, (StorageId Id, float[] Embedding)> points)
        : IVectorStore<TKey> where TKey : notnull
    {
        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            var outcomes = new List<WriteOutcome>(batch.Items.Count);
            foreach (var item in batch.Items)
            {
                var inserted = points.TryAdd(item.Id.Value, (item.Id, item.Embedding.ToArray()));
                if (!inserted) points[item.Id.Value] = (item.Id, item.Embedding.ToArray());
                outcomes.Add(inserted ? WriteOutcome.Inserted : WriteOutcome.Updated);
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<StoredVector?>>(ids
                .Select(id => points.TryGetValue(id.Value, out var point)
                    ? new StoredVector(point.Id, withEmbedding ? point.Embedding : ReadOnlyMemory<float>.Empty, null)
                    : null)
                .ToList());

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<bool>>(ids.Select(id => points.TryRemove(id.Value, out _)).ToList());

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            var query = request.Embedding.ToArray();
            return Task.FromResult<IReadOnlyList<NativeHit>>(points.Values
                .Select(point => (point.Id, Score: (double)point.Embedding.Zip(query, (a, b) => a * b).Sum()))
                .OrderByDescending(hit => hit.Score)
                .ThenBy(hit => hit.Id.Value, StringComparer.Ordinal)
                .Take(request.Candidates)
                .Select(hit => new NativeHit(hit.Id, hit.Score, null))
                .ToList());
        }

        public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            var count = points.Count;
            points.Clear();
            return Task.FromResult<long?>(count);
        }
    }
}
