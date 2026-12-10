using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Hosting.App;
using Koan.Core.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Data.Vector.Tools;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class VectorProvisioningAndVisibilitySpec
{
    [VectorAdapter("v5-shape")]
    public sealed class ShapeDoc : Entity { }

    [VectorAdapter("v5-restricted")]
    public sealed class DotDoc : Entity { }

    [VectorAdapter("v5-restricted")]
    public sealed class WideDoc : Entity { }

    [VectorAdapter("v5-delayed")]
    public sealed class BarrierDoc : Entity { }

    [VectorAdapter("v5-delayed")]
    public sealed class EventualDoc : Entity { }

    [Fact]
    public async Task Missing_space_creates_in_Development_refuses_in_Production_without_consent_and_serves_when_present()
    {
        var devStore = new ShapeConfigurableVectorStore(dimensions: 2, metric: VectorMetric.Cosine, exists: false);
        await using (var host = await BootShapeHost(devStore, Environments.Development))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<ShapeDoc>.Save("a", [1f, 0f]);
            devStore.Exists.Should().BeTrue();
            (await Vector<ShapeDoc>.Get("a")).Should().NotBeNull();

            var variantNode = await GetVariantNodeAsync<ShapeDoc>(host.Services);
            variantNode.Status.State.Should().Be(NodeState.Ready);
            variantNode.Status.Message.Should().Contain("visibility=native");

            var factsJson = KoanFactJson.Serialize(host.Services.GetRequiredService<IKoanRuntimeFacts>().Current);
            factsJson.Should().Contain("visibility=native");
        }

        var prodMissing = new ShapeConfigurableVectorStore(dimensions: 2, metric: VectorMetric.Cosine, exists: false);
        await using (var host = await BootShapeHost(prodMissing, Environments.Production))
        {
            using var scope = AppHost.PushScope(host.Services);
            var error = await FluentActions.Invoking(() => Vector<ShapeDoc>.Save("a", [1f, 0f]))
                .Should().ThrowAsync<NodeNotReadyException>();
            error.Which.Message.Should().Contain(ProvisioningGate.Refusal);
            prodMissing.Exists.Should().BeFalse();
        }

        var prodMagic = new ShapeConfigurableVectorStore(dimensions: 2, metric: VectorMetric.Cosine, exists: false);
        await using (var host = await BootShapeHost(prodMagic, Environments.Production, allowMagic: true))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<ShapeDoc>.Save("a", [1f, 0f]);
            prodMagic.Exists.Should().BeTrue();
        }

        var prodPresent = new ShapeConfigurableVectorStore(dimensions: 2, metric: VectorMetric.Cosine, exists: true);
        await using (var host = await BootShapeHost(prodPresent, Environments.Production))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<ShapeDoc>.Save("a", [1f, 0f]);
            (await Vector<ShapeDoc>.Get("a")).Should().NotBeNull();
        }
    }

    [Fact]
    public async Task Shape_mismatch_is_a_corrective_verdict_and_failed_verdict_is_not_kept()
    {
        var store = new ShapeConfigurableVectorStore(dimensions: 4, metric: VectorMetric.Euclidean, exists: true);
        await using var host = await BootShapeHost(store, Environments.Development);

        using var scope = AppHost.PushScope(host.Services);
        var err = await FluentActions.Invoking(() => Vector<ShapeDoc>.Save("a", [1f, 0f]))
            .Should().ThrowAsync<NodeNotReadyException>();
        err.Which.Reason.Should().Be(AdapterReason.Misconfigured);
        err.Which.Message.Should().Contain("Dimensions").And.Contain("Metric");

        // Reconcile native shape; because the failed verdict was not kept, the next use validates and succeeds.
        store.ActualDimensions = 2;
        store.ActualMetric = VectorMetric.Cosine;

        await Vector<ShapeDoc>.Save("a", [1f, 0f]);
        (await Vector<ShapeDoc>.Get("a")).Should().NotBeNull();
    }

    [Fact]
    public async Task Undeclared_metric_and_exceeded_MaxDimensions_are_refused_at_compose()
    {
        var store = new ShapeConfigurableVectorStore(dimensions: 2, metric: VectorMetric.Cosine, exists: true);
        var factory = new TestVectorStoreFactory(
            "v5-restricted",
            store,
            new StoreProfile(),
            new VectorProfile(
                metrics: new HashSet<VectorMetric> { VectorMetric.Cosine },
                maxDimensions: 4));

        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Development)
            .ConfigureServices(services =>
            {
                services.AddKoan(koan =>
                {
                    var source = koan.Data.Source("Default");
                    source.Vector<DotDoc>(v => v.Name("dot").Dimensions(2).Metric(VectorMetric.DotProduct));
                    source.Vector<WideDoc>(v => v.Name("wide").Dimensions(8).Metric(VectorMetric.Cosine));
                });
                services.RemoveAll<IVectorAdapterFactory>();
                services.AddSingleton<IVectorAdapterFactory>(factory);
            })
            .Start(TestContext.Current.CancellationToken);

        using var scope = AppHost.PushScope(host.Services);

        var metricError = await FluentActions.Invoking(() => Vector<DotDoc>.Save("a", [1f, 0f]))
            .Should().ThrowAsync<NotSupportedException>();
        metricError.Which.Message.Should().Contain("DotProduct").And.Contain("Cosine");

        var dimError = await FluentActions.Invoking(() => Vector<WideDoc>.Save("a", [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f]))
            .Should().ThrowAsync<InvalidOperationException>();
        dimError.Which.Message.Should().Contain("8").And.Contain("4");
    }

    [Fact]
    public async Task Barrier_store_passes_ReadYourWrites_with_IVisibilityBarrier_fails_without_it_and_Eventual_skips_barrier()
    {
        // Without IVisibilityBarrier, delayed store hides the just-written point from the immediate search.
        var bareStore = new DelayedVectorStore();
        await using (var host = await BootDelayedHost(bareStore, VectorVisibility.Session))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<BarrierDoc>.Save("k1", [1f, 0f]);
            var immediate = await Vector<BarrierDoc>.Search([1f, 0f], q => q.Top(5));
            immediate.Items.Should().BeEmpty("without a visibility barrier the immediate search misses the delayed write");
        }

        // With IVisibilityBarrier + Session, Save and Delete wait for Nearest polling before returning.
        var barrierStore = new DelayedVectorStoreWithBarrier();
        await using (var host = await BootDelayedHost(barrierStore, VectorVisibility.Session))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<BarrierDoc>.Save("k1", [1f, 0f]);
            barrierStore.MakeVisibleCalls.Should().Be(1);
            var afterWrite = await Vector<BarrierDoc>.Search([1f, 0f], q => q.Top(5));
            afterWrite.Items.Select(static i => i.Id).Should().Equal("k1");

            (await Vector<BarrierDoc>.Delete("k1")).Should().BeTrue();
            barrierStore.MakeVisibleCalls.Should().Be(2);
            var afterDelete = await Vector<BarrierDoc>.Search([1f, 0f], q => q.Top(5));
            afterDelete.Items.Should().BeEmpty();

            var variantNode = await GetVariantNodeAsync<BarrierDoc>(host.Services);
            variantNode.Status.Message.Should().Contain("visibility=barrier");
        }

        // With IVisibilityBarrier + Eventual, the barrier is skipped and recorded in Verify fact.
        var eventualStore = new DelayedVectorStoreWithBarrier();
        await using (var host = await BootDelayedHost(eventualStore, VectorVisibility.Eventual))
        {
            using var scope = AppHost.PushScope(host.Services);
            await Vector<EventualDoc>.Save("k1", [1f, 0f]);
            eventualStore.MakeVisibleCalls.Should().Be(0);

            var variantNode = await GetVariantNodeAsync<EventualDoc>(host.Services);
            variantNode.Status.Message.Should().Contain("visibility=eventual");
        }
    }

    [Fact]
    public async Task VectorVisibilityPoll_uses_host_TimeProvider_and_times_out_when_clock_advances()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var polls = 0;

        var waiting = VectorVisibilityPoll.WaitUntil(
            _ =>
            {
                Interlocked.Increment(ref polls);
                return Task.FromResult(false);
            },
            maxWait: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromSeconds(1),
            clock: clock,
            description: "test visibility probe",
            ct: TestContext.Current.CancellationToken);

        await Task.Delay(30, TestContext.Current.CancellationToken);
        waiting.IsCompleted.Should().BeFalse("WaitUntil must wait on the host clock rather than wall time");

        for (var i = 0; i < 6 && !waiting.IsCompleted; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        var error = await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<TimeoutException>();
        error.Which.Message.Should().Contain("test visibility probe");
        Volatile.Read(ref polls).Should().BeGreaterThanOrEqualTo(1);
    }

    private static async Task<AdapterNode> GetVariantNodeAsync<TEntity>(IServiceProvider services)
    {
        var bindings = services.GetRequiredService<SourceBindings>();
        var routeKey = $"{(int)RouteKind.None}:";
        await using var lease = await bindings.RentFamily(
            "vector",
            typeof(TEntity),
            routeKey,
            static (_, _, _) => throw new InvalidOperationException("Expected cached vector binding."),
            TestContext.Current.CancellationToken);
        return ((IDataStoreBinding)lease.Binding).VariantNode(lease.Binding.Variants.Variant(null).Container);
    }

    private static Task<IntegrationHost> BootShapeHost(
        ShapeConfigurableVectorStore store,
        string environment,
        bool allowMagic = false)
    {
        var factory = new TestVectorStoreFactory("v5-shape", store, new StoreProfile(), new VectorProfile());
        var builder = KoanIntegrationHost.Configure()
            .WithEnvironment(environment)
            // This assembly declares classified fixtures; the gate under test here is provisioning.
            .WithSetting("Koan:Data:AllowUnencryptedClassified", "true");
        if (allowMagic) builder = builder.WithSetting("Koan:AllowMagicInProduction", "true");
        return builder
            .ConfigureServices(services =>
            {
                services.AddKoan(koan =>
                    koan.Data.Source("Default").Vector<ShapeDoc>(v => v.Name("shape").Dimensions(2).Metric(VectorMetric.Cosine)));
                services.RemoveAll<IVectorAdapterFactory>();
                services.AddSingleton<IVectorAdapterFactory>(factory);
            })
            .Start(TestContext.Current.CancellationToken);
    }

    private static Task<IntegrationHost> BootDelayedHost(IVectorStore<string> store, VectorVisibility visibility)
    {
        var factory = new TestVectorStoreFactory("v5-delayed", store, new StoreProfile(), new VectorProfile());
        return KoanIntegrationHost.Configure()
            .WithEnvironment(Environments.Development)
            .ConfigureServices(services =>
            {
                services.AddKoan(koan =>
                {
                    var source = koan.Data.Source("Default");
                    if (visibility == VectorVisibility.Eventual)
                        source.Vector<EventualDoc>(v => v.Name("delayed").Dimensions(2).Visibility(visibility));
                    else
                        source.Vector<BarrierDoc>(v => v.Name("delayed").Dimensions(2).Visibility(visibility));
                });
                services.RemoveAll<IVectorAdapterFactory>();
                services.AddSingleton<IVectorAdapterFactory>(factory);
            })
            .Start(TestContext.Current.CancellationToken);
    }

    private sealed class TestVectorStoreFactory(
        string provider,
        IVectorStore<string> store,
        StoreProfile storeProfile,
        VectorProfile vectorProfile) : IVectorStoreFactory, IDataSourceNodeFactory
    {
        public string Provider { get; } = provider;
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
            => (IVectorStore<TKey>)store;
    }

    private sealed class ShapeConfigurableVectorStore(int dimensions, VectorMetric metric, bool exists = true) :
        IVectorStore<string>,
        IVectorSpaceShape
    {
        private readonly Dictionary<string, StoredVector> _points = new(StringComparer.Ordinal);
        public int ActualDimensions { get; set; } = dimensions;
        public VectorMetric ActualMetric { get; set; } = metric;
        public bool Exists { get; set; } = exists;

        public double ToCanonical(VectorMetric m, double nativeScore) => nativeScore;

        public Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct) =>
            Task.FromResult<NativeShape?>(Exists ? new NativeShape(ActualDimensions, ActualMetric) : null);

        public Task Create(VectorSpace space, CancellationToken ct)
        {
            Exists = true;
            return Task.CompletedTask;
        }

        public IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found)
        {
            var list = new List<ShapeMismatch>();
            if (found.Dimensions != space.Plan.Dimensions)
                list.Add(new ShapeMismatch("Dimensions", space.Plan.Dimensions.ToString(), found.Dimensions.ToString()));
            if (found.Metric != space.Plan.Metric)
                list.Add(new ShapeMismatch("Metric", space.Plan.Metric.ToString(), found.Metric?.ToString() ?? "unknown"));
            return list;
        }

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            var outcomes = new WriteOutcome[batch.Items.Count];
            for (var i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                var existed = _points.ContainsKey(item.Id.Value);
                _points[item.Id.Value] = new StoredVector(item.Id, item.Embedding, item.Metadata);
                outcomes[i] = existed ? WriteOutcome.Updated : WriteOutcome.Inserted;
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredVector?>>(ids.Select(id => _points.GetValueOrDefault(id.Value)).ToArray());

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<bool>>(ids.Select(id => _points.Remove(id.Value)).ToArray());

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<NativeHit>>(_points.Values
                .Select(p => new NativeHit(p.Id, 1d, p.Metadata))
                .Take(request.Candidates)
                .ToArray());

        public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            long count = _points.Count;
            _points.Clear();
            return Task.FromResult<long?>(count);
        }
    }

    private class DelayedVectorStore : IVectorStore<string>
    {
        private readonly Dictionary<string, (StoredVector Point, int PollsUntilVisible)> _points = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _pendingDeletes = new(StringComparer.Ordinal);

        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
        {
            var outcomes = new WriteOutcome[batch.Items.Count];
            for (var i = 0; i < batch.Items.Count; i++)
            {
                var item = batch.Items[i];
                var existed = _points.ContainsKey(item.Id.Value) && !_pendingDeletes.ContainsKey(item.Id.Value);
                _pendingDeletes.Remove(item.Id.Value);
                _points[item.Id.Value] = (new StoredVector(item.Id, item.Embedding, item.Metadata), 2);
                outcomes[i] = existed ? WriteOutcome.Updated : WriteOutcome.Inserted;
            }
            return Task.FromResult<IReadOnlyList<WriteOutcome>?>(outcomes);
        }

        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<StoredVector?>>(ids.Select(id =>
                _points.TryGetValue(id.Value, out var entry) && !_pendingDeletes.ContainsKey(id.Value)
                    ? entry.Point
                    : null).ToArray());

        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
        {
            var removed = new bool[ids.Count];
            for (var i = 0; i < ids.Count; i++)
            {
                var key = ids[i].Value;
                if (_points.ContainsKey(key) && !_pendingDeletes.ContainsKey(key))
                {
                    _pendingDeletes[key] = 2;
                    removed[i] = true;
                }
            }
            return Task.FromResult<IReadOnlyList<bool>>(removed);
        }

        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct)
        {
            foreach (var key in _points.Keys.ToArray())
            {
                var entry = _points[key];
                if (entry.PollsUntilVisible > 0)
                    _points[key] = (entry.Point, entry.PollsUntilVisible - 1);
            }

            foreach (var key in _pendingDeletes.Keys.ToArray())
            {
                var remaining = _pendingDeletes[key] - 1;
                if (remaining <= 0)
                {
                    _pendingDeletes.Remove(key);
                    _points.Remove(key);
                }
                else
                {
                    _pendingDeletes[key] = remaining;
                }
            }

            var hits = _points.Values
                .Where(static entry => entry.PollsUntilVisible == 0)
                .Select(static entry => new NativeHit(entry.Point.Id, 1d, entry.Point.Metadata))
                .Take(request.Candidates)
                .ToArray();
            return Task.FromResult<IReadOnlyList<NativeHit>>(hits);
        }

        public Task<long?> Clear(VectorSpace space, CancellationToken ct)
        {
            long count = _points.Count;
            _points.Clear();
            _pendingDeletes.Clear();
            return Task.FromResult<long?>(count);
        }
    }

    private sealed class DelayedVectorStoreWithBarrier : DelayedVectorStore, IVisibilityBarrier
    {
        private int _makeVisibleCalls;

        public int MakeVisibleCalls => Volatile.Read(ref _makeVisibleCalls);

        public TimeSpan MaxWait => TimeSpan.FromSeconds(5);

        public Task MakeVisible(VectorSpace space, IReadOnlyList<StorageId> written, bool present, CancellationToken ct)
        {
            Interlocked.Increment(ref _makeVisibleCalls);
            return VectorVisibilityPoll.WaitByNearest(
                this,
                space,
                written,
                present,
                MaxWait,
                pollInterval: TimeSpan.FromMilliseconds(5),
                ct: ct);
        }
    }
}
