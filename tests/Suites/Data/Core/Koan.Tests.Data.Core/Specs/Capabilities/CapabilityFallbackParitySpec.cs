using System.Runtime.CompilerServices;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Connector.InMemory;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Pipeline;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Routing;
using Koan.Data.Core.Scope;
using Koan.Data.Core.Sorting;
using Koan.Data.Core.Stores;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Capabilities;

/// <summary>
/// D6 proof: for every mechanism in data §5, compares the bound capabilities and runtime answers of a store
/// implementing the native interface(s) on top of InMemory against the same InMemory backing store with the optional
/// interfaces hidden behind a plain <see cref="IDataStore{TEntity, TKey}"/>.
/// </summary>
public sealed class CapabilityFallbackParitySpec
{
    public sealed class ParityItem : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Category { get; set; } = "";
        public int Score { get; set; }
    }

    public sealed class ExpiringItem : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        [Ttl]
        public DateTimeOffset? ExpiresAt { get; set; }
    }

    public sealed class GeneratedIntItem : IEntity<int>
    {
        public int Id { get; set; }
        public string Label { get; set; } = "";
    }

    [Fact]
    public async Task InMemory_store_with_all_optional_interfaces_hidden_matches_native_answers()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ParityItem));
        var factory = new InMemoryAdapterFactory();
        var nativeStore = factory.Create<ParityItem, string>(host.Services, binding);
        var hiddenStore = new BareDataStore<ParityItem, string>(nativeStore);

        var nativePath = new PrimitivePath<ParityItem, string>(binding, nativeStore, factory.Profile);
        var hiddenPath = new PrimitivePath<ParityItem, string>(binding, hiddenStore, factory.Profile);

        nativePath.Capabilities.Bound.BulkRead.Should().BeTrue();
        nativePath.Capabilities.Bound.BulkWrite.Should().BeTrue();
        nativePath.Capabilities.Bound.BulkRemove.Should().BeTrue();
        nativePath.Capabilities.Bound.FastCount.Should().BeTrue();
        nativePath.Capabilities.Bound.FastClear.Should().BeTrue();
        nativePath.Capabilities.Bound.ConditionalReplace.Should().BeTrue();
        nativePath.Capabilities.Bound.ConditionalDelete.Should().BeTrue();
        nativePath.Capabilities.Bound.InsertOnly.Should().BeTrue();

        hiddenPath.Capabilities.Bound.BulkRead.Should().BeFalse();
        hiddenPath.Capabilities.Bound.BulkWrite.Should().BeFalse();
        hiddenPath.Capabilities.Bound.BulkRemove.Should().BeFalse();
        hiddenPath.Capabilities.Bound.FastCount.Should().BeFalse();
        hiddenPath.Capabilities.Bound.FastClear.Should().BeFalse();
        hiddenPath.Capabilities.Bound.ConditionalReplace.Should().BeFalse();
        hiddenPath.Capabilities.Bound.ConditionalDelete.Should().BeFalse();
        hiddenPath.Capabilities.Bound.InsertOnly.Should().BeFalse();

        var nativeRepo = new EntityInterceptorPipeline<ParityItem, string>(
            inner: null,
            path: nativePath,
            services: host.Services);
        var hiddenRepo = new EntityInterceptorPipeline<ParityItem, string>(
            inner: null,
            path: hiddenPath,
            services: host.Services);

        var seed = new[]
        {
            new ParityItem { Id = "a", Category = "keep", Score = 10 },
            new ParityItem { Id = "b", Category = "keep", Score = 20 },
            new ParityItem { Id = "c", Category = "drop", Score = 30 }
        };

        (await nativeRepo.UpsertMany(seed, ct)).Should().Be(3);
        var nativeMany = await nativeRepo.GetMany(["b", "missing", "a"], ct);
        var nativeFastCount = await nativeRepo.Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Fast), ct);

        await hiddenRepo.UpsertMany(seed, ct);
        var hiddenMany = await hiddenRepo.GetMany(["b", "missing", "a"], ct);
        var hiddenFastCount = await hiddenRepo.Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Fast), ct);

        hiddenMany.Select(static x => x?.Id).Should().Equal(nativeMany.Select(static x => x?.Id));
        hiddenFastCount.Value.Should().Be(nativeFastCount.Value);

        (await nativeRepo.DeleteMany(["a", "missing"], ct)).Should().Be(1);
        (await hiddenRepo.DeleteMany(["b", "missing"], ct)).Should().Be(1);
        (await nativeRepo.Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Fast), ct)).Value.Should().Be(1);

        await nativeRepo.RemoveAll(RemoveStrategy.Fast, ct);
        await hiddenRepo.UpsertMany(seed, ct);
        await hiddenRepo.RemoveAll(RemoveStrategy.Fast, ct);
        (await hiddenRepo.Count(QueryDefinition.All, ct)).Value.Should().Be(0);
    }

    [Fact]
    public async Task All_data_section_5_interfaces_match_native_behavior_and_fall_back_cleanly_when_hidden()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        await using var hostHidden = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var factory = new InMemoryAdapterFactory();
        var binding = host.Services.GetRequiredService<SourceBindings>().For(typeof(ParityItem));
        var hiddenBinding = hostHidden.Services.GetRequiredService<SourceBindings>().For(typeof(ParityItem));

        var nativeBacking = factory.Create<ParityItem, string>(host.Services, binding);
        var hiddenBacking = factory.Create<ParityItem, string>(hostHidden.Services, hiddenBinding);

        var nativeStore = new FullNativeStore<ParityItem, string>(nativeBacking);
        var hiddenStore = new BareDataStore<ParityItem, string>(hiddenBacking);

        var nativePath = new PrimitivePath<ParityItem, string>(binding, nativeStore, factory.Profile);
        var hiddenPath = new PrimitivePath<ParityItem, string>(binding, hiddenStore, factory.Profile);

        // Capability assertions for every §5 mechanism + limits
        var nc = nativePath.Capabilities.Bound;
        nc.Query.Should().BeTrue();
        nc.Linq.Should().BeTrue();
        nc.FilterSupport.Should().Be(FilterSupport.Full);
        nc.BoundedPaging.Should().BeTrue();
        nc.Projection.Should().BeTrue();
        nc.OptimizedCount.Should().BeTrue();
        nc.FastCount.Should().BeTrue();
        nc.BulkRead.Should().BeTrue();
        nc.MaxReadKeys.Should().Be(2);
        nc.BulkWrite.Should().BeTrue();
        nc.MaxWriteItems.Should().Be(2);
        nc.ReportsWriteOutcomes.Should().BeTrue();
        nc.BulkRemove.Should().BeTrue();
        nc.MaxRemoveItems.Should().Be(2);
        nc.ReportsRemoveOutcomes.Should().BeTrue();
        nc.Aggregate.Should().BeTrue();
        nc.FastClear.Should().BeTrue();
        nc.NativeExpiry.Should().BeTrue();
        nc.PartialWrite.Should().BeTrue();
        nc.RevisionedWrite.Should().BeTrue();
        nc.ConditionalReplace.Should().BeTrue("IRevisionedWrite provides compare-and-swap parity");
        nc.ConditionalDelete.Should().BeTrue("IRevisionedWrite provides conditional-delete parity");
        nc.AtomicBatch.Should().BeTrue();
        nc.IndexStore.Should().BeTrue();
        nc.StoreGeneratedIdentity.Should().BeFalse();

        var hc = hiddenPath.Capabilities.Bound;
        hc.BoundedPaging.Should().BeFalse();
        hc.Projection.Should().BeFalse();
        hc.OptimizedCount.Should().BeFalse();
        hc.FastCount.Should().BeFalse();
        hc.BulkRead.Should().BeFalse();
        hc.MaxReadKeys.Should().BeNull();
        hc.BulkWrite.Should().BeFalse();
        hc.MaxWriteItems.Should().BeNull();
        hc.ReportsWriteOutcomes.Should().BeFalse();
        hc.BulkRemove.Should().BeFalse();
        hc.MaxRemoveItems.Should().BeNull();
        hc.ReportsRemoveOutcomes.Should().BeFalse();
        hc.Aggregate.Should().BeFalse();
        hc.FastClear.Should().BeFalse();
        hc.NativeExpiry.Should().BeFalse();
        hc.PartialWrite.Should().BeFalse();
        hc.RevisionedWrite.Should().BeFalse();
        hc.ConditionalReplace.Should().BeFalse();
        hc.ConditionalDelete.Should().BeFalse();
        hc.AtomicBatch.Should().BeFalse();
        hc.IndexStore.Should().BeFalse();

        var nativePipeline = new EntityInterceptorPipeline<ParityItem, string>(null, path: nativePath, services: host.Services);
        var hiddenPipeline = new EntityInterceptorPipeline<ParityItem, string>(null, path: hiddenPath, services: host.Services);

        var items = new[]
        {
            new ParityItem { Id = "1", Category = "alpha", Score = 10 },
            new ParityItem { Id = "2", Category = "alpha", Score = 30 },
            new ParityItem { Id = "3", Category = "beta", Score = 20 },
            new ParityItem { Id = "4", Category = "alpha", Score = 50 },
            new ParityItem { Id = "5", Category = "alpha", Score = 40 }
        };

        // 1. IBulkWrite (MaxItems=2 chunked) vs Write loop
        (await nativePipeline.UpsertMany(items, ct)).Should().Be(5);
        (await hiddenPipeline.UpsertMany(items, ct)).Should().Be(5);
        nativeStore.WriteManyCalls.Should().Be(3, "5 items with MaxItems=2 dispatch in chunks of 2, 2, 1");

        // 2. IBulkRead (MaxKeys=2 chunked) vs Read loop
        var keys = new[] { "5", "missing", "2", "1", "4" };
        var nMany = await nativePipeline.GetMany(keys, ct);
        var hMany = await hiddenPipeline.GetMany(keys, ct);
        hMany.Select(static x => x?.Score).Should().Equal(nMany.Select(static x => x?.Score));
        nativeStore.ReadManyCalls.Should().Be(3);

        // 3. IQueryRepository (Query + Count + BoundedCandidates) vs Scan + pipeline
        var queryDef = QueryDefinition.All
            .Where(Filter.Eq(nameof(ParityItem.Category), "alpha"))
            .WithSort<ParityItem>(sort => sort.OrderByDescending(item => item.Score))
            .WithPagination(page: 1, pageSize: 2)
            .WithCountStrategy(CountStrategy.Exact);
        var nPage = await nativePipeline.Query(queryDef, ct);
        var hPage = await hiddenPipeline.Query(queryDef, ct);
        hPage.Items.Select(static x => x.Id).Should().Equal(nPage.Items.Select(static x => x.Id));
        hPage.TotalCount.Should().Be(nPage.TotalCount).And.Be(4);
        nativeStore.NativeQueryCalls.Should().BeGreaterThan(0);

        // 4. IFastCount vs Scan
        (await hiddenPipeline.Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Fast), ct)).Value
            .Should().Be((await nativePipeline.Count(QueryDefinition.All.WithCountStrategy(CountStrategy.Fast), ct)).Value);
        nativeStore.FastCountCalls.Should().BeGreaterThan(0);

        // 5. IAggregateRepository vs pipeline scalar aggregate
        var nSum = await nativePipeline.Aggregate(QueryDefinition.All, ScalarAggregateKind.Sum, FieldPath.Of(nameof(ParityItem.Score)), typeof(int), ct);
        var hSum = await hiddenPipeline.Aggregate(QueryDefinition.All, ScalarAggregateKind.Sum, FieldPath.Of(nameof(ParityItem.Score)), typeof(int), ct);
        hSum.Should().Be(nSum).And.Be(150);

        var nMax = await nativePipeline.Aggregate(QueryDefinition.All, ScalarAggregateKind.Max, FieldPath.Of(nameof(ParityItem.Score)), typeof(int), ct);
        var hMax = await hiddenPipeline.Aggregate(QueryDefinition.All, ScalarAggregateKind.Max, FieldPath.Of(nameof(ParityItem.Score)), typeof(int), ct);
        hMax.Should().Be(nMax).And.Be(50);

        // 6. IPartialWrite vs read-merge-write fallback
        var op = DataOperationContext.Capture(DataSubjectScope.Empty, "patch", false, null, TimeProvider.System, ct);
        (await nativePath.Patch(op, StoreCall.None, "3", new Dictionary<string, object?> { [nameof(ParityItem.Score)] = 77 }, Filter.Eq(nameof(ParityItem.Category), "beta"), ct)).Should().BeTrue();
        (await hiddenPath.Patch(op, StoreCall.None, "3", new Dictionary<string, object?> { [nameof(ParityItem.Score)] = 77 }, Filter.Eq(nameof(ParityItem.Category), "beta"), ct)).Should().BeTrue();
        (await nativePath.Get(op, "3", ct))!.Score.Should().Be(77);
        (await hiddenPath.Get(op, "3", ct))!.Score.Should().Be(77);
        nativeStore.PartialPatchCalls.Should().Be(1);

        // 7. IRevisionedWrite serving ConditionalReplace / ConditionalDelete natively vs NotSupportedException when hidden
        (await nativePipeline.ConditionalReplace(new ParityItem { Id = "3", Category = "beta", Score = 88 }, Filter.Eq(nameof(ParityItem.Score), 77), ct)).Should().BeTrue();
        (await nativePipeline.Get("3", ct))!.Score.Should().Be(88);
        await FluentActions.Invoking(() => hiddenPipeline.ConditionalReplace(new ParityItem { Id = "3", Category = "beta", Score = 88 }, Filter.Eq(nameof(ParityItem.Score), 77), ct))
            .Should().ThrowAsync<NotSupportedException>();

        (await nativePipeline.ConditionalDelete("3", Filter.Eq(nameof(ParityItem.Score), 88), ct)).Should().BeTrue();
        (await nativePipeline.Get("3", ct)).Should().BeNull();
        await FluentActions.Invoking(() => hiddenPipeline.ConditionalDelete("3", Filter.Eq(nameof(ParityItem.Score), 77), ct))
            .Should().ThrowAsync<NotSupportedException>();

        // 8. IAtomicBatch native vs non-atomic error when hidden
        var nBatch = nativePipeline.CreateBatch();
        nBatch.IsAtomic.Should().BeTrue();
        var nBatchResult = await nBatch.Add(new ParityItem { Id = "6", Category = "batch", Score = 60 })
            .Save(new BatchOptions(RequireAtomic: true), ct);
        nBatchResult.Atomicity.Should().Be(BatchAtomicity.Atomic);

        var hBatch = hiddenPipeline.CreateBatch();
        hBatch.IsAtomic.Should().BeFalse();
        await FluentActions.Invoking(() => hBatch.Add(new ParityItem { Id = "6", Category = "batch", Score = 60 })
                .Save(new BatchOptions(RequireAtomic: true), ct))
            .Should().ThrowAsync<NotSupportedException>();

        // 9. IBulkRemove (MaxItems=2 chunked) vs Remove loop
        (await nativePipeline.DeleteMany(["1", "2", "missing"], ct)).Should().Be(2);
        (await hiddenPipeline.DeleteMany(["1", "2", "missing"], ct)).Should().Be(2);
        nativeStore.RemoveManyCalls.Should().Be(2);

        // 10. IFastClear vs Clear
        await nativePipeline.RemoveAll(RemoveStrategy.Fast, ct);
        await hiddenPipeline.RemoveAll(RemoveStrategy.Fast, ct);
        nativeStore.FastClearCalls.Should().Be(1);
        (await nativePipeline.Count(QueryDefinition.All, ct)).Value.Should().Be(0);
        (await hiddenPipeline.Count(QueryDefinition.All, ct)).Value.Should().Be(0);

        // 11. IIndexStore member probe
        var indexStore = (IIndexStore)nativeStore;
        indexStore.CanIndex(typeof(string)).Should().BeTrue();
        indexStore.SupportsUnique.Should().BeTrue();
        await indexStore.EnsureIndexes(new ContainerName("ParityItem"), [new IndexSpecification("idx_cat", ["Category"], Unique: true)], ct);
        nativeStore.EnsureIndexCalls.Should().Be(1);
    }

    [Fact]
    public async Task Native_expiry_and_store_generated_identity_match_fallback_when_hidden()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        await using var hostHidden = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var factory = new InMemoryAdapterFactory();
        var bindings = host.Services.GetRequiredService<SourceBindings>();
        var ttlBinding = bindings.For(typeof(ExpiringItem));
        var hiddenTtlBinding = hostHidden.Services.GetRequiredService<SourceBindings>().For(typeof(ExpiringItem));
        var intBinding = bindings.For(typeof(GeneratedIntItem));

        // 12. INativeExpiry vs TtlReadFilterContributor fallback
        var nativeTtlStore = new FullNativeStore<ExpiringItem, string>(
            factory.Create<ExpiringItem, string>(host.Services, ttlBinding));
        var hiddenTtlStore = new BareDataStore<ExpiringItem, string>(
            factory.Create<ExpiringItem, string>(hostHidden.Services, hiddenTtlBinding));

        var nativeTtlPipeline = new EntityInterceptorPipeline<ExpiringItem, string>(
            null,
            readContributors: [new TtlReadFilterContributor()],
            path: new PrimitivePath<ExpiringItem, string>(ttlBinding, nativeTtlStore, factory.Profile),
            services: host.Services);
        var hiddenTtlPipeline = new EntityInterceptorPipeline<ExpiringItem, string>(
            null,
            readContributors: [new TtlReadFilterContributor()],
            path: new PrimitivePath<ExpiringItem, string>(ttlBinding, hiddenTtlStore, factory.Profile),
            services: host.Services);

        var past = DateTimeOffset.UtcNow.AddMinutes(-1);
        var future = DateTimeOffset.UtcNow.AddMinutes(10);
        await nativeTtlPipeline.Upsert(new ExpiringItem { Id = "expired", Name = "old", ExpiresAt = past }, ct);
        await nativeTtlPipeline.Upsert(new ExpiringItem { Id = "live", Name = "fresh", ExpiresAt = future }, ct);
        await hiddenTtlPipeline.Upsert(new ExpiringItem { Id = "expired", Name = "old", ExpiresAt = past }, ct);
        await hiddenTtlPipeline.Upsert(new ExpiringItem { Id = "live", Name = "fresh", ExpiresAt = future }, ct);

        nativeTtlStore.NativeExpiryWrites.Should().Be(2);
        var nVisible = await nativeTtlPipeline.Query(QueryDefinition.All, ct);
        var hVisible = await hiddenTtlPipeline.Query(QueryDefinition.All, ct);
        nVisible.Items.Select(static x => x.Id).Should().Equal("live");
        hVisible.Items.Select(static x => x.Id).Should().Equal("live");

        // 13. IStoreGeneratedIdentity vs hidden
        var nativeIntStore = new FullNativeStore<GeneratedIntItem, int>(
            factory.Create<GeneratedIntItem, int>(host.Services, intBinding));
        var hiddenIntStore = new BareDataStore<GeneratedIntItem, int>(nativeIntStore);

        var nativeIntPath = new PrimitivePath<GeneratedIntItem, int>(intBinding, nativeIntStore, factory.Profile);
        var hiddenIntPath = new PrimitivePath<GeneratedIntItem, int>(intBinding, hiddenIntStore, factory.Profile);

        nativeIntPath.Capabilities.Bound.StoreGeneratedIdentity.Should().BeTrue();
        (await nativeIntPath.Capabilities.Identity!.IdentityIsStoreGenerated(ct)).Should().BeTrue();
        hiddenIntPath.Capabilities.Bound.StoreGeneratedIdentity.Should().BeFalse();
        hiddenIntPath.Capabilities.Identity.Should().BeNull();
    }

    private sealed class BareDataStore<TEntity, TKey>(IDataStore<TEntity, TKey> inner) : IDataStore<TEntity, TKey>
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct = default)
            => inner.Read(key, container, ct);

        public Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct = default)
            => inner.Write(key, record, container, ct);

        public Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct = default)
            => inner.Remove(key, container, ct);

        public IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container, CancellationToken ct = default)
            => inner.Scan(request, container, ct);

        public Task<long?> Clear(ContainerName container, CancellationToken ct = default)
            => inner.Clear(container, ct);
    }

    private sealed class FullNativeStore<TEntity, TKey>(IDataStore<TEntity, TKey> inner) :
        IDataStore<TEntity, TKey>,
        IStoreQuery<TEntity, TKey>,
        IBulkRead<TEntity, TKey>,
        IBulkWrite<TEntity, TKey>,
        IBulkRemove<TKey>,
        IStoreAggregate<TEntity, TKey>,
        IFastCount<TEntity, TKey>,
        IFastClear,
        INativeExpiry<TEntity, TKey>,
        IPartialWrite<TEntity, TKey>,
        IRevisionedWrite<TEntity, TKey>,
        IAtomicBatch<TEntity, TKey>,
        IIndexStore,
        IStoreGeneratedIdentity
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        private readonly Dictionary<string, long> _revisions = new(StringComparer.Ordinal);
        private long _seq;

        public int NativeQueryCalls { get; private set; }
        public int ReadManyCalls { get; private set; }
        public int WriteManyCalls { get; private set; }
        public int RemoveManyCalls { get; private set; }
        public int FastCountCalls { get; private set; }
        public int FastClearCalls { get; private set; }
        public int NativeExpiryWrites { get; private set; }
        public int PartialPatchCalls { get; private set; }
        public int EnsureIndexCalls { get; private set; }

        public int? MaxKeys => 2;
        public int? MaxItems => 2;
        public bool ReportsItemOutcomes => true;
        public FilterSupport FilterSupport => FilterSupport.Full;
        public FilterExecutionProfile FilterExecution => new(FilterExecutionKind.InMemory, SupportsBoundedCandidates: true);
        public bool SupportsBoundedPaging => true;
        public bool SupportsOptimizedCount => true;
        public bool SupportsProjection => true;

        private string BumpRevision(RecordKey<TKey> key)
        {
            var next = ++_seq;
            _revisions[key.Text] = next;
            return next.ToString();
        }

        private string CurrentRevision(RecordKey<TKey> key)
            => _revisions.TryGetValue(key.Text, out var rev) ? rev.ToString() : "0";

        public Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct = default)
            => inner.Read(key, container, ct);

        public async Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct = default)
        {
            await inner.Write(key, record, container, ct);
            BumpRevision(key);
        }

        public async Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct = default)
        {
            var removed = await inner.Remove(key, container, ct);
            if (removed) _revisions.Remove(key.Text);
            return removed;
        }

        public async IAsyncEnumerable<StoredRecord<TEntity>> Scan(
            ScanRequest request, ContainerName container, [EnumeratorCancellation] CancellationToken ct = default)
        {
            var now = DateTimeOffset.UtcNow;
            await foreach (var record in inner.Scan(request, container, ct))
            {
                if (record.ExpiresAt is { } exp && exp <= now) continue;
                yield return record;
            }
        }

        public async Task<long?> Clear(ContainerName container, CancellationToken ct = default)
        {
            _revisions.Clear();
            return await inner.Clear(container, ct);
        }

        public async Task<RepositoryQueryResult<TEntity>> Query(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            NativeQueryCalls++;
            var match = query.Filter is { } f ? StoredRecordFilter.Compile<TEntity>(f) : null;
            var eligible = new List<TEntity>();
            await foreach (var rec in Scan(new ScanRequest(query.PageSize), container, ct))
                if (match is null || match(rec)) eligible.Add(rec.Entity);

            var sorted = Koan.Data.Core.Sorting.InMemorySorter.Apply(eligible, QueryStreamCoordinator.EnsureTotalOrder<TEntity, TKey>(query).Sort);
            var skip = query.EffectiveOffset();
            var page = query.HasPagination ? sorted.Skip(skip).Take(query.EffectivePageSize()).ToArray() : sorted;
            return new RepositoryQueryResult<TEntity>
            {
                Items = page,
                FilterHandled = query.HasFilter,
                SortHandled = query.Sort.ToHashSet(),
                PaginationHandled = query.HasPagination,
                TotalCount = query.CountStrategy is null ? null : eligible.Count,
                CountExecution = query.CountStrategy is null ? CountExecutionKind.None : CountExecutionKind.Exact,
                MaterializedAllCandidates = true
            };
        }

        public async Task<CountResult> Count(QueryDefinition query, ContainerName container, CancellationToken ct = default)
        {
            var match = query.Filter is { } f ? StoredRecordFilter.Compile<TEntity>(f) : null;
            long count = 0;
            await foreach (var rec in Scan(new ScanRequest(KeysOnly: match is null), container, ct))
                if (match is null || match(rec)) count++;
            return CountResult.Exact(count);
        }

        public async Task<IReadOnlyList<StoredRecord<TEntity>?>> ReadMany(
            IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct = default)
        {
            ReadManyCalls++;
            var results = new StoredRecord<TEntity>?[keys.Count];
            for (var i = 0; i < keys.Count; i++)
                results[i] = await inner.Read(keys[i], container, ct);
            return results;
        }

        public async Task WriteMany(
            IReadOnlyList<(RecordKey<TKey> Key, StoredRecord<TEntity> Record)> entries, ContainerName container, CancellationToken ct = default)
        {
            WriteManyCalls++;
            foreach (var (key, record) in entries)
            {
                await inner.Write(key, record, container, ct);
                BumpRevision(key);
            }
        }

        public async Task<int> RemoveMany(
            IReadOnlyList<RecordKey<TKey>> keys, ContainerName container, CancellationToken ct = default)
        {
            RemoveManyCalls++;
            var removed = 0;
            foreach (var key in keys)
            {
                if (await inner.Remove(key, container, ct))
                {
                    _revisions.Remove(key.Text);
                    removed++;
                }
            }
            return removed;
        }

        public async Task<object?> Aggregate(
            QueryDefinition query, ScalarAggregateKind kind, FieldPath field, Type resultType, ContainerName container, CancellationToken ct = default)
        {
            var res = await Query(query with { Page = null, PageSize = null, CountStrategy = null }, container, ct);
            var prop = typeof(TEntity).GetProperty(field.Segments[0])!;
            var values = res.Items.Select(x => Convert.ToDouble(prop.GetValue(x))).ToList();
            if (values.Count == 0) return null;
            var computed = kind switch
            {
                ScalarAggregateKind.Sum => values.Sum(),
                ScalarAggregateKind.Average => values.Average(),
                ScalarAggregateKind.Min => values.Min(),
                ScalarAggregateKind.Max => values.Max(),
                _ => throw new NotSupportedException()
            };
            return Convert.ChangeType(computed, resultType);
        }

        public async Task<CountResult> CountFast(Filter? filter, ContainerName container, CancellationToken ct = default)
        {
            FastCountCalls++;
            return await Count(filter is null ? QueryDefinition.All : QueryDefinition.All.Where(filter), container, ct);
        }

        public async Task<long?> ClearFast(ContainerName container, CancellationToken ct = default)
        {
            FastClearCalls++;
            return await Clear(container, ct);
        }

        public Task WriteExpiring(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct = default)
        {
            NativeExpiryWrites++;
            return Write(key, record, container, ct);
        }

        public async Task<bool> Patch(
            RecordKey<TKey> key, IReadOnlyDictionary<string, object?> members, Filter? guard, ContainerName container, CancellationToken ct = default)
        {
            PartialPatchCalls++;
            var existing = await inner.Read(key, container, ct);
            if (existing is null) return false;
            if (guard is not null && !StoredRecordFilter.Compile<TEntity>(guard, exact: true)(existing)) return false;

            foreach (var (name, value) in members)
                typeof(TEntity).GetProperty(name)?.SetValue(existing.Entity, value);
            await Write(key, existing, container, ct);
            return true;
        }

        public async Task<RevisionedRecord<TEntity>?> ReadWithRevision(
            RecordKey<TKey> key, ContainerName container, CancellationToken ct = default)
        {
            var existing = await inner.Read(key, container, ct);
            return existing is null ? null : new RevisionedRecord<TEntity>(existing, CurrentRevision(key));
        }

        public async Task<bool> ReplaceIfRevision(
            RecordKey<TKey> key, StoredRecord<TEntity> record, string expectedRevision, ContainerName container, CancellationToken ct = default)
        {
            var existing = await inner.Read(key, container, ct);
            if (existing is null || !string.Equals(CurrentRevision(key), expectedRevision, StringComparison.Ordinal))
                return false;
            await Write(key, record, container, ct);
            return true;
        }

        public async Task<bool> RemoveIfRevision(
            RecordKey<TKey> key, string expectedRevision, ContainerName container, CancellationToken ct = default)
        {
            var existing = await inner.Read(key, container, ct);
            if (existing is null || !string.Equals(CurrentRevision(key), expectedRevision, StringComparison.Ordinal))
                return false;
            return await Remove(key, container, ct);
        }

        public async Task<BatchResult> WriteAtomic(
            IReadOnlyList<AtomicBatchMutation<TEntity, TKey>> mutations, ContainerName container, CancellationToken ct = default)
        {
            int adds = 0, updates = 0, deletes = 0;
            var items = new BatchItemResult[mutations.Count];
            for (var i = 0; i < mutations.Count; i++)
            {
                var m = mutations[i];
                if (m.Operation == BatchOperation.Add && m.Record is not null)
                {
                    await Write(m.Key, m.Record, container, ct);
                    adds++;
                    items[i] = new BatchItemResult(i, m.Operation, BatchItemOutcome.Applied);
                }
                else if (m.Operation == BatchOperation.Update && m.Record is not null)
                {
                    await Write(m.Key, m.Record, container, ct);
                    updates++;
                    items[i] = new BatchItemResult(i, m.Operation, BatchItemOutcome.Applied);
                }
                else if (m.Operation == BatchOperation.Delete)
                {
                    var removed = await Remove(m.Key, container, ct);
                    if (removed) deletes++;
                    items[i] = new BatchItemResult(i, m.Operation, removed ? BatchItemOutcome.Applied : BatchItemOutcome.Missing);
                }
                else
                {
                    items[i] = new BatchItemResult(i, m.Operation, BatchItemOutcome.Missing);
                }
            }
            return new BatchResult(adds, updates, deletes)
            {
                Atomicity = BatchAtomicity.Atomic,
                HasCompleteItemOutcomes = true,
                Items = items
            };
        }

        public bool CanIndex(Type memberType) => memberType == typeof(string) || memberType == typeof(int);
        public bool SupportsUnique => true;

        public Task EnsureIndexes(ContainerName container, IReadOnlyList<IndexSpecification> indexes, CancellationToken ct = default)
        {
            EnsureIndexCalls++;
            return Task.CompletedTask;
        }

        public bool CanGenerate(Type keyType) => keyType == typeof(int);
        public ValueTask<bool> IdentityIsStoreGenerated(CancellationToken ct) => ValueTask.FromResult(typeof(TKey) == typeof(int));
    }
}
