using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Model;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

/// <summary>
/// V2/V3 (ARCH-0151): election runs once per vector binding via <see cref="SourceBindings"/>,
/// <see cref="EntityDescriptor.VectorAdapter"/> folds <see cref="VectorAdapterAttribute"/> without runtime reflection,
/// and each binding owns and leases its repository via <see cref="Koan.Core.Concurrency.BoundedMemo{TKey, TValue}.Rent"/>.
/// </summary>
public sealed class VectorBindingSpec
{
    [VectorAdapter("probe")]
    [SourceAdapter("json")]
    public sealed class AlphaVector : Entity { }

    [VectorAdapter("probe")]
    public sealed class BetaVector : Entity { }

    [VectorAdapter("probe")]
    public sealed class GammaVector : Entity { }

    [VectorAdapter("probe")]
    public sealed class ShardedVector : Entity { }

    public sealed class UnattributedVector : Entity { }

    [Fact]
    public async Task Second_operation_on_same_entity_and_partition_elects_nothing_and_composes_no_name()
    {
        var probe = new ProbeVectorFactory("probe");
        await using var sp = Build([probe]);
        var service = sp.GetRequiredService<VectorService>();
        var bindings = sp.GetRequiredService<SourceBindings>();

        using (EntityContext.Partition("p1"))
        {
            var first = service.TryGetRepository<AlphaVector, string>();
            first.Should().NotBeNull();
            await first!.Get("one", VectorScope.Unscoped);
            probe.Composed.Should().Be(1);
            service.ElectionCount.Should().Be(1);

            var second = service.TryGetRepository<AlphaVector, string>();
            second.Should().BeSameAs(first);
            await second!.Get("two", VectorScope.Unscoped);
            probe.Composed.Should().Be(1, "the partition variant's name was issued on the first operation");
            probe.Created.Should().Be(1);
            service.ElectionCount.Should().Be(1, "election runs once per vector binding");
        }

        var defaultKey = $"{(int)RouteKind.None}:";
        await using (var lease = await bindings.RentFamily(
            "vector",
            typeof(AlphaVector),
            defaultKey,
            static (_, _, _) => throw new InvalidOperationException("Expected cached vector binding.")))
        {
            var binding = lease.Binding;
            binding.Node.Id.Should().StartWith("vector:probe:");
            var slot = ((IDataStoreBinding)binding).Slot<VectorService.VectorBindingSlot>(
                static () => throw new InvalidOperationException("Vector binding slot missing."));
            slot.Factory.Should().BeSameAs(probe);
            slot.Space.Name.Should().Be("alpha");
        }

        using (EntityContext.Partition("p2"))
        {
            var repo = service.TryGetRepository<AlphaVector, string>()!;
            await repo.Get("three", VectorScope.Unscoped);
            probe.Composed.Should().Be(2);
            service.ElectionCount.Should().Be(1, "changing partition reuses the source's vector binding");
        }

        using (EntityContext.Source("Secondary"))
        {
            var secondary = service.TryGetRepository<ShardedVector, string>()!;
            await secondary.Get("four", VectorScope.Unscoped);
            service.ElectionCount.Should().Be(2, "a distinct entity/source pair creates a distinct vector binding");
            probe.Created.Should().Be(2);
        }
    }

    [Fact]
    public void VectorAdapter_attribute_folds_into_EntityDescriptor_for_generated_and_reflective_builds()
    {
        RuntimeHelpers.RunModuleConstructor(typeof(AlphaVector).Module.ModuleHandle);

        var generated = EntityDescriptor.For<AlphaVector>();
        var reflected = EntityDescriptor.Reflect(typeof(AlphaVector));

        generated.Facet<VectorFacet>().Adapter.Should().Be("probe");
        generated.Adapter.Should().Be("json");
        reflected.Facet<VectorFacet>().Adapter.Should().Be(generated.Facet<VectorFacet>().Adapter);
        reflected.Adapter.Should().Be(generated.Adapter);

        EntityDescriptor.For<UnattributedVector>().Facet<VectorFacet>().Adapter.Should().BeNull();
    }

    [Fact]
    public async Task Koan_Providers_Vector_is_elected_once_via_ProviderElections()
    {
        var foo = new ProbeVectorFactory("foo");
        var bar = new ProbeVectorFactory("bar");
        await using var sp = Build(
            [foo, bar],
            new Dictionary<string, string?> { ["Koan:Providers:Vector"] = "bar" });
        var service = sp.GetRequiredService<VectorService>();

        var first = service.TryGetRepository<UnattributedVector, string>();
        var second = service.TryGetRepository<UnattributedVector, string>();

        first.Should().NotBeNull();
        second.Should().BeSameAs(first);
        service.ElectionCount.Should().Be(1);
        bar.Created.Should().Be(1);
        foo.Created.Should().Be(0);
    }

    [Fact]
    public async Task No_vector_adapter_returns_null_from_TryGetRepository_and_throws_from_Resolve()
    {
        await using var sp = Build([], removeDiscoveredFactories: true);
        var service = sp.GetRequiredService<VectorService>();

        service.TryGetRepository<UnattributedVector, string>().Should().BeNull();
        var act = () => ((IVectorRuntime)service).Resolve<UnattributedVector, string>(DataOperationEffect.Read, "test read");
        act.Should().Throw<InvalidOperationException>().WithMessage("*No vector adapter*");
    }

    [Fact]
    public async Task Bound_of_two_evicts_least_recently_used_and_disposes_after_in_flight_operation_completes()
    {
        var alphaStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var alphaRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var probe = new ProbeVectorFactory("probe");
        probe.SetGate(typeof(AlphaVector), alphaStarted, alphaRelease);

        var sp = Build([probe], repositoryEntries: 2);
        var service = sp.GetRequiredService<VectorService>();
        try
        {
            using (AppHost.PushScope(sp))
            {
                var inFlight = Vector<AlphaVector>.Get("one");
                await alphaStarted.Task;

                var alphaRepo = probe.StoresFor(typeof(AlphaVector)).Should().ContainSingle().Subject;
                alphaRepo.IsDisposed.Should().BeFalse();

                await Vector<BetaVector>.Get("one");
                alphaRepo.IsDisposed.Should().BeFalse();

                await Vector<GammaVector>.Get("one");
                alphaRepo.IsDisposed.Should().BeFalse("eviction must wait until the in-flight operation's lease returns");

                alphaRelease.SetResult();
                await inFlight;

                alphaRepo.DisposedDuringOperation.Should().BeFalse();
                alphaRepo.IsDisposed.Should().BeTrue("the evicted repository is disposed as soon as its last lease returns");

                probe.ClearGate(typeof(AlphaVector));
                await Vector<AlphaVector>.Get("two");

                var alphaRepos = probe.StoresFor(typeof(AlphaVector));
                alphaRepos.Should().HaveCount(2);
                alphaRepos[1].Should().NotBeSameAs(alphaRepo);
                service.ElectionCount.Should().Be(4);
                probe.Created.Should().Be(4);
            }
        }
        finally
        {
            await sp.DisposeAsync();
        }

        probe.AllStores.Should().HaveCount(4);
        probe.AllStores.Should().OnlyContain(repo => repo.IsDisposed);
    }

    [Fact]
    public async Task Idle_eviction_disposes_immediately_and_SourceBinding_stays_non_disposable()
    {
        var probe = new ProbeVectorFactory("probe");
        await using var sp = Build([probe], repositoryEntries: 2);

        typeof(IDisposable).IsAssignableFrom(typeof(SourceBinding)).Should().BeFalse();
        typeof(IAsyncDisposable).IsAssignableFrom(typeof(SourceBinding)).Should().BeFalse();

        using (AppHost.PushScope(sp))
        {
            await Vector<AlphaVector>.Get("one");
            var alphaRepo = probe.StoresFor(typeof(AlphaVector)).Should().ContainSingle().Subject;
            alphaRepo.IsDisposed.Should().BeFalse();

            await Vector<BetaVector>.Get("one");
            alphaRepo.IsDisposed.Should().BeFalse();

            await Vector<GammaVector>.Get("one");
            alphaRepo.IsDisposed.Should().BeTrue("an idle evicted binding disposes its repository immediately");
        }
    }

    private static ServiceProvider Build(
        IEnumerable<IVectorAdapterFactory> factories,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool removeDiscoveredFactories = false,
        int? repositoryEntries = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configBuilder = new ConfigurationBuilder();
        if (settings is not null) configBuilder.AddInMemoryCollection(settings);
        services.AddSingleton<IConfiguration>(configBuilder.Build());
        services.AddKoan(koan =>
        {
            var def = koan.Data.Source("Default");
            def.Vector<AlphaVector>(space => space.Name("alpha").Dimensions(1));
            def.Vector<BetaVector>(space => space.Name("beta").Dimensions(1));
            def.Vector<GammaVector>(space => space.Name("gamma").Dimensions(1));
            def.Vector<ShardedVector>(space => space.Name("sharded").Dimensions(1));
            def.Vector<UnattributedVector>(space => space.Name("unattributed").Dimensions(1));

            var sec = koan.Data.Source("Secondary");
            sec.Vector<ShardedVector>(space => space.Name("sharded").Dimensions(1));
        });
        if (repositoryEntries is { } entries)
            services.Configure<DataRuntimeOptions>(options => options.RepositoryEntries = entries);
        if (removeDiscoveredFactories) services.RemoveAll<IVectorAdapterFactory>();
        foreach (var factory in factories) services.AddSingleton(factory);
        return services.BuildServiceProvider();
    }

    private interface ITrackedStore
    {
        bool IsDisposed { get; }
        bool DisposedDuringOperation { get; }
    }

    private sealed class ProbeVectorFactory(string provider) : IVectorStoreFactory
    {
        private readonly ConcurrentDictionary<Type, (TaskCompletionSource Started, TaskCompletionSource Release)> _gates = new();
        private readonly ConcurrentDictionary<Type, ConcurrentQueue<ITrackedStore>> _stores = new();
        private int _composed;
        private int _created;

        public string Provider { get; } = provider;
        public int Composed => Volatile.Read(ref _composed);
        public int Created => Volatile.Read(ref _created);
        public StoreProfile StoreProfile { get; } = new();
        public VectorProfile VectorProfile { get; } = new();
        public IReadOnlyList<ITrackedStore> AllStores => _stores.Values.SelectMany(static q => q).ToArray();

        public IReadOnlyList<ITrackedStore> StoresFor(Type entityType) =>
            _stores.TryGetValue(entityType, out var queue) ? queue.ToArray() : [];

        public void SetGate(Type entityType, TaskCompletionSource started, TaskCompletionSource release) =>
            _gates[entityType] = (started, release);

        public void ClearGate(Type entityType) => _gates.TryRemove(entityType, out _);

        internal bool TryGetGate(Type entityType, out (TaskCompletionSource Started, TaskCompletionSource Release) gate) =>
            _gates.TryGetValue(entityType, out gate);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            NameOverride = type =>
            {
                Interlocked.Increment(ref _composed);
                return type.Name.ToLowerInvariant();
            },
            PartitionSeparator = '#'
        };

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            Interlocked.Increment(ref _created);
            var store = new ProbeVectorStore<TKey>(this, typeof(TEntity));
            _stores.GetOrAdd(typeof(TEntity), static _ => new ConcurrentQueue<ITrackedStore>()).Enqueue(store);
            return store;
        }
    }

    private sealed class ProbeVectorStore<TKey>(ProbeVectorFactory factory, Type entityType) :
        IVectorStore<TKey>,
        ITrackedStore,
        IDisposable
        where TKey : notnull
    {
        private int _inFlight;
        private int _disposed;
        private int _disposedDuringOperation;

        public bool IsDisposed => Volatile.Read(ref _disposed) != 0;
        public bool DisposedDuringOperation => Volatile.Read(ref _disposedDuringOperation) != 0;

        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public async Task<IReadOnlyList<StoredVector?>> Read(
            IReadOnlyList<StorageId> ids,
            VectorSpace space,
            bool withEmbedding,
            CancellationToken ct)
        {
            Interlocked.Increment(ref _inFlight);
            try
            {
                if (factory.TryGetGate(entityType, out var gate))
                {
                    gate.Started.TrySetResult();
                    await gate.Release.Task.WaitAsync(ct).ConfigureAwait(false);
                }
                return new StoredVector?[ids.Count];
            }
            finally
            {
                Interlocked.Decrement(ref _inFlight);
            }
        }

        public Task<IReadOnlyList<WriteOutcome>?> Write(
            VectorWriteBatch batch, VectorSpace space, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<WriteOutcome>?>(null);

        public Task<IReadOnlyList<bool>> Remove(
            IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<bool>>(new bool[ids.Count]);

        public Task<IReadOnlyList<NativeHit>> Nearest(
            NearestRequest request, VectorSpace space, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<NativeHit>>([]);

        public Task<long?> Clear(VectorSpace space, CancellationToken ct) => Task.FromResult<long?>(0);

        public void Dispose()
        {
            if (Volatile.Read(ref _inFlight) > 0) Interlocked.Exchange(ref _disposedDuringOperation, 1);
            Interlocked.Exchange(ref _disposed, 1);
        }
    }
}
