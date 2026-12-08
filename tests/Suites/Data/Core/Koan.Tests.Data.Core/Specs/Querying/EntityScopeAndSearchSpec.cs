using AwesomeAssertions;
using Koan.AI;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Relationships;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Tests.Data.Core.Support;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Querying;

[Collection(nameof(EntityScopeAndSearchSpec))]
[CollectionDefinition(nameof(EntityScopeAndSearchSpec), DisableParallelization = true)]
public sealed class EntityScopeAndSearchSpec
{
    [DataAdapter("sqlite")]
    public sealed class ScopedTask : Entity
    {
        [Searchable(Weight = 2.0)]
        public string Title { get; set; } = "";

        [Searchable]
        public string Notes { get; set; } = "";

        public bool Done { get; set; }
        public int Priority { get; set; }
    }

    [DataAdapter("inmemory")]
    public sealed class PortableDoc : Entity
    {
        [Searchable(Weight = 3.0)]
        public string Title { get; set; } = "";

        [Searchable(Weight = 1.0, CaseSensitive = true)]
        public string Code { get; set; } = "";

        public string Body { get; set; } = "";
    }

    [Searchable]
    [DataAdapter("inmemory")]
    public sealed class ClassSearchableDoc : Entity
    {
        public string Title { get; set; } = "";

        [Privileged]
        public string InternalPhone { get; set; } = "";

        [Secret]
        public string ApiSecret { get; set; } = "";
    }

    [Embed]
    [VectorAdapter("inmemory")]
    public sealed class EmbeddedFallbackDoc : Entity
    {
        public string Summary { get; set; } = "";

        [Privileged]
        public string SensitiveTag { get; set; } = "";
    }

    [DataAdapter("inmemory")]
    public sealed class UndecoratedDoc : Entity
    {
        public string Heading { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class GuidKeyTask : Entity<Guid>
    {
        public string Category { get; set; } = "";
        public bool Archived { get; set; }
    }

    [DataAdapter("inmemory")]
    public sealed class IntKeyTask : Entity<int>
    {
        public string Category { get; set; } = "";
        public bool Archived { get; set; }
    }

    [DataAdapter("sqlite")]
    public sealed class ScopeAuthor : Entity
    {
        public string Name { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class ScopeCategory : Entity
    {
        public string Label { get; set; } = "";
    }

    [DataAdapter("sqlite")]
    public sealed class ScopePost : Entity
    {
        [Parent<ScopeAuthor>]
        public string AuthorId { get; set; } = "";

        [Parent<ScopeCategory>]
        public string CategoryId { get; set; } = "";

        public string Title { get; set; } = "";
    }

    private sealed class FakeHybridSearchProvider : IEntityHybridSearchProvider
    {
        public bool IsActiveFor(Type entityType) => entityType == typeof(PortableDoc);

        public Task<IReadOnlyList<EntitySearchHit>> SearchHybrid(
            Type entityType,
            string query,
            int limit,
            Filter? scope = null,
            string? partition = null,
            double? minScore = null,
            CancellationToken ct = default)
        {
            IReadOnlyList<EntitySearchHit> hits =
            [
                new EntitySearchHit(new PortableDoc { Id = "hyb-1", Title = $"Hybrid:{query}" }, 0.99, "hybrid-snippet")
            ];
            return Task.FromResult(hits);
        }
    }

    [Fact]
    public async Task EntityScope_supports_await_first_count_paging_stream_partition_and_selective_relatives()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(includeSqlite: true);
        using var partition = runtime.UsePartition();

        await new ScopedTask { Title = "Alpha", Notes = "first", Done = false, Priority = 2 }.Save();
        await new ScopedTask { Title = "Beta", Notes = "second", Done = false, Priority = 1 }.Save();
        await new ScopedTask { Title = "Gamma", Notes = "third", Done = true, Priority = 3 }.Save();

        // Direct await on EntityScope
        var open = await ScopedTask.Where(t => !t.Done).Sort("-Priority");
        open.Select(t => t.Title).Should().Equal("Alpha", "Beta");

        // .First() and .Count.*
        var first = await ScopedTask.Where(t => !t.Done).Sort("Priority").First();
        first.Should().NotBeNull();
        first!.Title.Should().Be("Beta");

        (await ScopedTask.Where(t => !t.Done).Count).Should().Be(2);
        (await ScopedTask.Where(t => !t.Done).Count.Exact()).Should().Be(2);
        (await ScopedTask.Where(t => !t.Done).Count.Fast()).Should().Be(2);
        (await ScopedTask.Where(t => !t.Done).Count.Optimized()).Should().Be(2);

        // .WithCount() & .Page() / .FirstPage()
        var withCount = await ScopedTask.Where(t => !t.Done).Sort("Priority").WithCount();
        withCount.TotalCount.Should().Be(2);
        withCount.Items.Select(t => t.Title).Should().Equal("Beta", "Alpha");

        var firstPage = await ScopedTask.Where(t => !t.Done).Sort("Priority").FirstPage(1);
        firstPage.Should().ContainSingle().Which.Title.Should().Be("Beta");

        // Keyset paging with string token
        var keyset = Keyset<ScopedTask>.By(s => s.OrderBy(t => t.Priority));
        var kPage1 = await ScopedTask.Where(t => !t.Done).Page(keyset, (KeysetKey?)null, 1);
        kPage1.Items.Should().ContainSingle().Which.Title.Should().Be("Beta");
        kPage1.Next.Should().NotBeNull();
        var cursorToken = keyset.Write(kPage1.Next!);
        var kPage2 = await ScopedTask.Where(t => !t.Done).Page(keyset, cursorToken, 1);
        kPage2.Items.Should().ContainSingle().Which.Title.Should().Be("Alpha");

        // .Stream()
        var streamed = new List<string>();
        await foreach (var item in ScopedTask.Where(t => !t.Done).Sort("Priority").Stream(batchSize: 1))
            streamed.Add(item.Title);
        streamed.Should().Equal("Beta", "Alpha");

        // .InPartition()
        await ScopedTask.InPartition("alt-box").Where(t => t.Done).Remove();
        await new ScopedTask { Title = "AltDone", Done = true }.Save("alt-box");
        (await ScopedTask.InPartition("alt-box").Where(t => t.Done).Count.Exact()).Should().Be(1);
        (await ScopedTask.Where(t => t.Title == "AltDone")).Should().BeEmpty();

        // .Include(...).Relatives() honors selective edge filtering
        var author = await new ScopeAuthor { Name = "Ada" }.Save();
        var category = await new ScopeCategory { Label = "Engineering" }.Save();
        await new ScopePost { AuthorId = author.Id, CategoryId = category.Id, Title = "Scoped Graph" }.Save();

        var graphs = await ScopePost.Where(p => p.Title == "Scoped Graph")
            .Include(p => p.AuthorId)
            .Relatives();
        graphs.Should().ContainSingle();
        graphs[0].Parents.Should().ContainKey(nameof(ScopePost.AuthorId));
        graphs[0].Parents.Should().NotContainKey(nameof(ScopePost.CategoryId));
    }

    [Fact]
    public async Task Bounded_Remove_works_for_Guid_and_int_keys_and_handles_CLR_residuals()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(includeSqlite: true);
        using var partition = runtime.UsePartition();

        // Guid key on SQLite (provider-bounded paging)
        var g1 = await new GuidKeyTask { Id = Guid.CreateVersion7(), Category = "keep", Archived = false }.Save();
        var g2 = await new GuidKeyTask { Id = Guid.CreateVersion7(), Category = "drop", Archived = true }.Save();
        var g3 = await new GuidKeyTask { Id = Guid.CreateVersion7(), Category = "drop-2", Archived = true }.Save();

        var guidRemoved = await GuidKeyTask.Where(t => t.Archived).Remove();
        guidRemoved.Should().Be(2);
        (await GuidKeyTask.All()).Select(t => t.Id).Should().Equal(g1.Id);
        (await GuidKeyTask.Get(g2.Id)).Should().BeNull();
        (await GuidKeyTask.Get(g3.Id)).Should().BeNull();

        // int key on InMemory (FilterPushdownCoordinator fallback + CLR residual)
        await new IntKeyTask { Id = 1, Category = "ALPHA", Archived = true }.Save();
        await new IntKeyTask { Id = 2, Category = "beta", Archived = true }.Save();
        await new IntKeyTask { Id = 3, Category = "ALPHA", Archived = false }.Save();

        // Use a non-pushable CLR method (string.Equals with InvariantCultureIgnoreCase or char check) to force residual path
        var intRemoved = await IntKeyTask.Where(t => t.Archived && t.Category.ToUpperInvariant() == "ALPHA").Remove();
        intRemoved.Should().Be(1);
        (await IntKeyTask.All()).Select(t => t.Id).Should().BeEquivalentTo([2, 3]);
    }

    [Fact]
    public async Task Search_implements_all_three_tiers_and_records_search_mode_facts()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create(
            includeSqlite: true,
            configureServices: services =>
            {
                services.AddInMemoryAi(ai => ai.StubEmbed(text =>
                {
                    var vec = new float[384];
                    vec[text.Contains("vector", StringComparison.OrdinalIgnoreCase) ? 0 : 1] = 1f;
                    return vec;
                }));
                services.AddSingleton<IVectorAdapterFactory, InMemoryTestVectorFactory>();
            });
        using var partition = runtime.UsePartition();
        var facts = runtime.Services.GetRequiredService<IKoanRuntimeFacts>();

        // Tier 2: native-fts on SQLite (with scope + CLR residual)
        await new ScopedTask { Title = "Garden soil", Notes = "Compost guide", Done = false, Priority = 10 }.Save();
        await new ScopedTask { Title = "Garden tools", Notes = "Shovel and rake", Done = true, Priority = 1 }.Save();

        var ftsHits = await ScopedTask.Where(t => !t.Done && t.Title.Length > 5).Search("garden");
        ftsHits.Should().ContainSingle().Which.Title.Should().Be("Garden soil");
        facts.Current.Facts.Should().Contain(f =>
            f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SearchMode
            && f.ReasonCode == "native-fts");

        // Tier 3: portable-filter with Weight & CaseSensitive
        var titleMatch = await new PortableDoc { Title = "lantern", Code = "NONE", Body = "plain" }.Save();
        var bodyOnly = await new PortableDoc { Title = "other", Code = "lantern", Body = "plain" }.Save();
        var caseMatch = await new PortableDoc { Title = "case", Code = "ExactTag", Body = "" }.Save();

        var weighted = await PortableDoc.SearchScored("lantern");
        weighted.Should().HaveCount(2);
        weighted[0].Entity.Id.Should().Be(titleMatch.Id, "Title has Weight = 3.0 vs Code Weight = 1.0");
        weighted[0].Score.Should().BeGreaterThan(weighted[1].Score);
        weighted[1].Entity.Id.Should().Be(bodyOnly.Id);

        (await PortableDoc.Search("exacttag")).Should().BeEmpty("Code is CaseSensitive = true");
        (await PortableDoc.Search("ExactTag")).Should().ContainSingle().Which.Id.Should().Be(caseMatch.Id);

        // Class-level [Searchable] excludes [Privileged] and [Secret]
        await new ClassSearchableDoc
        {
            Title = "Public Title",
            InternalPhone = "needle-phone",
            ApiSecret = "needle-secret"
        }.Save();
        (await ClassSearchableDoc.Search("needle")).Should().BeEmpty();
        (await ClassSearchableDoc.Search("Public")).Should().ContainSingle();

        // [Embed] auto-discovery & undecorated entity fallback
        Koan.Data.Core.Model.EntityDescriptor.For(typeof(EmbeddedFallbackDoc)).Search!.FieldNames.Should().Equal(nameof(EmbeddedFallbackDoc.Summary));
        await new EmbeddedFallbackDoc { Summary = "vector-ready text", SensitiveTag = "hidden-sensitive" }.Save();
        (await EmbeddedFallbackDoc.Search("vector")).Should().ContainSingle();
        (await EmbeddedFallbackDoc.Search("hidden")).Should().BeEmpty();

        await new UndecoratedDoc { Heading = "undecorated match" }.Save();
        (await UndecoratedDoc.Search("undecorated")).Should().ContainSingle();

        // IEntitySearchProvider service resolution
        var provider = runtime.Services.GetRequiredService<IEntitySearchProvider>();
        provider.CanSearch(typeof(PortableDoc)).Should().BeTrue();
        var viaProvider = await provider.Search(typeof(PortableDoc), "lantern", 5);
        viaProvider.Should().HaveCount(2);

        // Tier 1: hybrid provider
        await using var hybridRuntime = await DataCoreRuntimeFixture.Create(
            configureServices: services => services.AddSingleton<IEntityHybridSearchProvider, FakeHybridSearchProvider>());
        var hybridFacts = hybridRuntime.Services.GetRequiredService<IKoanRuntimeFacts>();
        var hybridResults = await PortableDoc.Search("tomato");
        hybridResults.Should().ContainSingle().Which.Title.Should().Be("Hybrid:tomato");
        hybridFacts.Current.Facts.Should().Contain(f =>
            f.Code == Koan.Data.Core.Infrastructure.Constants.Diagnostics.Codes.SearchMode
            && f.ReasonCode == "hybrid");
    }

    private sealed class InMemoryTestVectorFactory : IVectorStoreFactory
    {
        private readonly InMemoryTestVectorSpaces _spaces = new();

        public string Provider => "inmemory";
        public StoreProfile StoreProfile { get; } = new();
        public VectorProfile VectorProfile { get; } = new();

        public Koan.Data.Abstractions.Naming.StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => new()
            {
                Style = Koan.Data.Abstractions.Naming.StorageNamingStyle.EntityType,
                PartitionSeparator = '#'
            };

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new InMemoryTestVectorStore<TKey>(_spaces);
    }

    private sealed class InMemoryTestVectorSpaces
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentDictionary<string, InMemoryTestVectorEntry>> Spaces { get; } = new(StringComparer.Ordinal);
    }

    private sealed record InMemoryTestVectorEntry(StorageId Id, float[] Embedding, DataObject? Metadata);

    private sealed class InMemoryTestVectorStore<TKey>(InMemoryTestVectorSpaces shared) : IVectorStore<TKey>
        where TKey : notnull
    {
        private System.Collections.Concurrent.ConcurrentDictionary<string, InMemoryTestVectorEntry> Space(VectorSpace space) =>
            shared.Spaces.GetOrAdd(space.Container.Value, static _ => new(StringComparer.Ordinal));

        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            var target = Space(space);
            var outcomes = new WriteOutcome[batch.Items.Count];
            for (var i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                outcomes[i] = target.ContainsKey(item.Id.Value) ? WriteOutcome.Updated : WriteOutcome.Inserted;
                target[item.Id.Value] = new InMemoryTestVectorEntry(item.Id, item.Embedding.ToArray(), item.Metadata);
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(
            IReadOnlyList<StorageId> ids,
            VectorSpace space,
            bool withEmbedding,
            CancellationToken ct)
        {
            var target = Space(space);
            var output = new StoredVector?[ids.Count];
            for (var i = 0; i < ids.Count; i++)
                if (target.TryGetValue(ids[i].Value, out var found))
                    output[i] = new StoredVector(found.Id, withEmbedding ? found.Embedding : ReadOnlyMemory<float>.Empty, found.Metadata);
            return Task.FromResult<IReadOnlyList<StoredVector?>>(output);
        }

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
        {
            var target = Space(space);
            var removed = new bool[ids.Count];
            for (var i = 0; i < ids.Count; i++) removed[i] = target.TryRemove(ids[i].Value, out _);
            return Task.FromResult<IReadOnlyList<bool>>(removed);
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            var query = request.Embedding.ToArray();
            var hits = Space(space).Values
                .Select(item => new NativeHit(
                    item.Id,
                    Native(item.Embedding, query, space.Plan.Metric),
                    item.Metadata))
                // The double keeps the old fake's contract: a cosine hit needs a positive dot product.
                .Where(hit => space.Plan.Metric != VectorMetric.Cosine || hit.NativeScore > 0d)
                .OrderByDescending(static hit => hit.NativeScore)
                .Take(request.Candidates)
                .ToArray();
            return Task.FromResult<IReadOnlyList<NativeHit>>(hits);
        }

        public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            var target = Space(space);
            var count = target.Count;
            target.Clear();
            return Task.FromResult<long?>(count);
        }

        private static double Native(float[] vector, float[] query, VectorMetric metric)
        {
            double dot = 0, vectorSquared = 0, querySquared = 0;
            var length = Math.Min(query.Length, vector.Length);
            for (var i = 0; i < length; i++)
            {
                dot += query[i] * vector[i];
                vectorSquared += vector[i] * vector[i];
                querySquared += query[i] * query[i];
            }
            return metric switch
            {
                VectorMetric.Cosine => vectorSquared == 0 || querySquared == 0
                    ? 0d
                    : dot / (Math.Sqrt(vectorSquared) * Math.Sqrt(querySquared)),
                VectorMetric.Euclidean => Math.Sqrt(Math.Max(0d, vectorSquared + querySquared - (2d * dot))),
                _ => dot
            };
        }
    }
}
