using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Naming;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Naming;
using Koan.Data.Core.Pipeline;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class VectorPipelineSpec
{
    [VectorAdapter("pipeline-fake")]
    public sealed class PipelineDoc : Entity { }

    [Fact]
    public void VectorSimilarity_converts_canonical_scores_for_all_metrics_and_non_finite_values()
    {
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, 1d).Should().BeApproximately(1d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, 0d).Should().BeApproximately(0.5d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, -1d).Should().BeApproximately(0d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, double.NaN).Should().Be(0.5d);
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, double.PositiveInfinity).Should().Be(1d);
        VectorSimilarity.FromCanonical(VectorMetric.Cosine, double.NegativeInfinity).Should().Be(0d);

        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, 0d).Should().BeApproximately(1d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, 1d).Should().BeApproximately(0.5d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, 4d).Should().BeApproximately(0.2d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, double.NaN).Should().Be(0d);
        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, double.PositiveInfinity).Should().Be(0d);
        VectorSimilarity.FromCanonical(VectorMetric.Euclidean, double.NegativeInfinity).Should().Be(1d);

        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, 0d).Should().BeApproximately(0.5d, 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, 2d).Should().BeApproximately(1d / (1d + Math.Exp(-2d)), 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, -1d).Should().BeApproximately(1d / (1d + Math.Exp(1d)), 1e-9);
        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, double.NaN).Should().Be(0.5d);
        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, double.PositiveInfinity).Should().Be(1d);
        VectorSimilarity.FromCanonical(VectorMetric.DotProduct, double.NegativeInfinity).Should().Be(0d);
    }

    [Fact]
    public async Task VectorStorageIds_issue_deterministic_ids_and_round_trip_logical_id_without_leaking()
    {
        var plan = new VectorSpacePlan("Default", "docs", 2, VectorMetric.Cosine, VectorVisibility.Session);
        var container = StorageNameGenerator.Compose(typeof(PipelineDoc), null, new StorageNamingCapability(), NameGrammar.Unbounded);
        var spaceA = new VectorSpace(container, plan, "scope-a");
        var spaceB = new VectorSpace(container, plan, "scope-b");

        var uuidA = VectorStorageIds.Issue(spaceA, "doc-1", StorageIdForm.Uuid);
        var uuidA2 = VectorStorageIds.Issue(spaceA, "doc-1", StorageIdForm.Uuid);
        var uuidB = VectorStorageIds.Issue(spaceB, "doc-1", StorageIdForm.Uuid);
        Guid.TryParseExact(uuidA.Value, "D", out _).Should().BeTrue();
        uuidA.Value.Should().Be(uuidA2.Value);
        uuidB.Value.Should().NotBe(uuidA.Value);

        var hex = VectorStorageIds.Issue(spaceA, "doc-1", StorageIdForm.Hex(24));
        hex.Value.Should().HaveLength(24);
        hex.Value.Should().Be(hex.Value.ToLowerInvariant());

        var store = new FakeVectorStore(dropLogicalKeyOnRead: true);
        var factory = new FakeVectorStoreFactory(
            store,
            new StoreProfile(),
            new VectorProfile(idForm: StorageIdForm.Uuid, reportsWriteOutcomes: false));
        await using var sp = Build(factory);

        using (AppHost.PushScope(sp))
        {
            await Vector<PipelineDoc>.Save("doc-1", [1f, 0f], new { Title = "Hello" });
            store.WrittenIds.Should().ContainSingle().Which.Value.Should().MatchRegex("^[0-9a-f-]{36}$");

            var found = await Vector<PipelineDoc>.Search([1f, 0f], q => q.Top(5));
            var hit = found.Items.Should().ContainSingle().Subject;
            hit.Id.Should().Be("doc-1");
            var meta = hit.Metadata.Should().BeOfType<DataObject>().Subject;
            meta.Properties.Select(static p => p.Name).Should().NotContain(VectorCanonicalValues.LogicalIdMetadataKey);
            meta.Properties.Select(static p => p.Name).Should().Equal("Title");
        }
    }

    [Fact]
    public async Task VectorBatching_chunks_by_points_and_bytes_and_pre_reads_when_outcomes_are_null()
    {
        var store = new FakeVectorStore();
        var factory = new FakeVectorStoreFactory(
            store,
            new StoreProfile(maxRequestBytes: 40),
            new VectorProfile(maxBatchPoints: 2, reportsWriteOutcomes: false));
        await using var sp = Build(factory);
        var repo = sp.GetRequiredService<IVectorService>().TryGetRepository<PipelineDoc, string>()!;

        var first = await repo.Save([
            new VectorPoint<string>("a", new[] { 1f, 0f }, null),
            new VectorPoint<string>("b", new[] { 0f, 1f }, null),
            new VectorPoint<string>("c", new[] { 1f, 1f }, null)
        ], VectorScope.Unscoped);
        first.Items.Select(static x => x.Outcome).Should().Equal(
            MutationOutcome.Inserted, MutationOutcome.Inserted, MutationOutcome.Inserted);
        store.BatchSizes.Should().AllSatisfy(size => size.Should().BeLessThanOrEqualTo(2));
        store.BatchSizes.Count.Should().BeGreaterThanOrEqualTo(2);

        var second = await repo.Save([
            new VectorPoint<string>("b", new[] { 0f, 1f }, null),
            new VectorPoint<string>("d", new[] { 1f, 0f }, null)
        ], VectorScope.Unscoped);
        second.Items.Select(static x => x.Outcome).Should().Equal(
            MutationOutcome.Updated, MutationOutcome.Inserted);
    }

    [Fact]
    public async Task VectorSearchOrchestrator_widens_on_boundary_ties_and_residual_filters()
    {
        var store = new FakeVectorStore();
        var factory = new FakeVectorStoreFactory(
            store,
            new StoreProfile(),
            new VectorProfile(maxSearchCandidates: 16, reportsWriteOutcomes: true));
        await using var sp = Build(factory);

        using (AppHost.PushScope(sp))
        {
            await Vector<PipelineDoc>.Save("k4", [1f, 0f], new { Group = "wanted" });
            await Vector<PipelineDoc>.Save("k3", [1f, 0f], new { Group = "other" });
            await Vector<PipelineDoc>.Save("k2", [1f, 0f], new { Group = "wanted" });
            await Vector<PipelineDoc>.Save("k1", [1f, 0f], new { Group = "other" });

            store.ReverseNearestOrder = true;

            var tieResult = await Vector<PipelineDoc>.Search([1f, 0f], q => q.Top(1));
            tieResult.Items.Select(static x => x.Id).Should().Equal("k1");
            store.RequestedCandidates.Should().ContainInOrder(2, 4);

            store.RequestedCandidates.Clear();
            var filtered = await Vector<PipelineDoc>.Search([1f, 0f], q => q.Top(2).Where(Filter.Eq("Group", "wanted")));
            filtered.Items.Select(static x => x.Id).Should().Equal("k2", "k4");
            store.RequestedCandidates.Should().Equal(4);
        }
    }

    [Fact]
    public async Task Rebuilt_store_receives_VectorSpace_without_ambient_CurrentDataOperation()
    {
        var store = new FakeVectorStore();
        var factory = new FakeVectorStoreFactory(store, new StoreProfile(), new VectorProfile());
        await using var sp = Build(factory);

        using (AppHost.PushScope(sp))
        {
            await Vector<PipelineDoc>.Save("a", [1f, 0f]);
            _ = await Vector<PipelineDoc>.Get("a");
            _ = await Vector<PipelineDoc>.Search([1f, 0f], q => q.Top(1));
        }

        store.ObservedCurrentDataOperationNonNull.Should().BeFalse("R60 forbids setting or reading CurrentDataOperation on rebuilt stores");
        store.ObservedSpaces.Should().OnlyContain(space => space.Plan.Name == "pipeline");
    }

    [Fact]
    public async Task StoreProfile_Failures_maps_native_exceptions_to_AdapterFailureException()
    {
        var failures = new FailureMap().For<InvalidOperationException>(
            static _ => ["429"],
            ("429", AdapterFailureKind.RateLimited));
        var store = new FakeVectorStore { ThrowOnNearest = new InvalidOperationException("rate limited") };
        var factory = new FakeVectorStoreFactory(
            store,
            new StoreProfile(failures: failures),
            new VectorProfile());
        await using var sp = Build(factory);

        using (AppHost.PushScope(sp))
        {
            var act = () => Vector<PipelineDoc>.Search([1f, 0f], q => q.Top(1));
            var ex = (await act.Should().ThrowAsync<AdapterFailureException>()).Which;
            ex.Kind.Should().Be(AdapterFailureKind.RateLimited);
            ex.NativeCode.Should().Be("429");
            ex.NodeId.Should().StartWith("vector:pipeline-fake:");
        }
    }

    private static ServiceProvider Build(IVectorStoreFactory factory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoan(koan => koan.Data.Source("Default").Vector<PipelineDoc>(s => s.Name("pipeline").Dimensions(2)));
        services.RemoveAll<IVectorAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(factory);
        return services.BuildServiceProvider();
    }

    private sealed class FakeVectorStoreFactory(
        FakeVectorStore store,
        StoreProfile storeProfile,
        VectorProfile vectorProfile) : IVectorStoreFactory, IDataSourceNodeFactory
    {
        public string Provider => "pipeline-fake";
        public StoreProfile StoreProfile { get; } = storeProfile;
        public VectorProfile VectorProfile { get; } = vectorProfile;

        public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan) =>
            new() { Profile = new AdapterProfile { Names = ((INamingProvider)this).Names } };

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new();

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => (IVectorStore<TKey>)(object)store;
    }

    private sealed class FakeVectorStore(bool dropLogicalKeyOnRead = false) : IVectorStore<string>
    {
        private readonly Dictionary<string, StoredVector> _points = new(StringComparer.Ordinal);

        public List<StorageId> WrittenIds { get; } = [];
        public List<int> BatchSizes { get; } = [];
        public List<int> RequestedCandidates { get; } = [];
        public List<VectorSpace> ObservedSpaces { get; } = [];
        public bool ObservedCurrentDataOperationNonNull { get; private set; }
        public bool ReverseNearestOrder { get; set; }
        public Exception? ThrowOnNearest { get; set; }

        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            ObserveAmbient(space);
            BatchSizes.Add(batch.Items.Count);
            foreach (var item in batch.Items)
            {
                WrittenIds.Add(item.Id);
                _points[item.Id.Value] = new StoredVector(item.Id, item.Embedding, VectorMetadata.Clone(item.Metadata));
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(null);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct)
        {
            ObserveAmbient(space);
            var result = ids.Select(id =>
            {
                if (!_points.TryGetValue(id.Value, out var stored)) return null;
                var exposedId = dropLogicalKeyOnRead ? new StorageId(stored.Id.Value, string.Empty) : stored.Id;
                return new StoredVector(exposedId, withEmbedding ? stored.Embedding : ReadOnlyMemory<float>.Empty, stored.Metadata);
            }).ToArray();
            return Task.FromResult<IReadOnlyList<StoredVector?>>(result);
        }

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
        {
            ObserveAmbient(space);
            return Task.FromResult<IReadOnlyList<bool>>(ids.Select(id => _points.Remove(id.Value)).ToArray());
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            ObserveAmbient(space);
            if (ThrowOnNearest is not null) throw ThrowOnNearest;
            RequestedCandidates.Add(request.Candidates);

            var entries = ReverseNearestOrder
                ? _points.Values.OrderByDescending(static p => p.Id.LogicalKey, StringComparer.Ordinal).ToArray()
                : _points.Values.OrderBy(static p => p.Id.LogicalKey, StringComparer.Ordinal).ToArray();

            var hits = entries.Take(request.Candidates).Select(stored =>
            {
                var exposedId = dropLogicalKeyOnRead ? new StorageId(stored.Id.Value, string.Empty) : stored.Id;
                var score = stored.Embedding.Span[0] * request.Embedding.Span[0] + stored.Embedding.Span[1] * request.Embedding.Span[1];
                return new NativeHit(exposedId, score, stored.Metadata);
            }).ToArray();

            return Task.FromResult<IReadOnlyList<NativeHit>>(hits);
        }

        public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            ObserveAmbient(space);
            long count = _points.Count;
            _points.Clear();
            return Task.FromResult<long?>(count);
        }

        private void ObserveAmbient(VectorSpace space)
        {
            ObservedSpaces.Add(space);
            if (CurrentDataOperation.Value is not null) ObservedCurrentDataOperationNonNull = true;
        }
    }
}
