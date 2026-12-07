using System.Runtime.CompilerServices;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Naming;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

/// <summary>
/// V2 (ARCH-0151): election runs once per vector binding via <see cref="SourceBindings"/>,
/// <see cref="EntityDescriptor.VectorAdapter"/> folds <see cref="VectorAdapterAttribute"/> without runtime reflection,
/// and repeated operations reuse the cached <see cref="SourceBinding"/> and its <see cref="StorageVariants"/>.
/// </summary>
public sealed class VectorBindingSpec
{
    [VectorAdapter("probe")]
    [SourceAdapter("json")]
    public sealed class AlphaVector : Entity { }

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
            probe.Names.Should().Equal("alphavector#p1");
            probe.Composed.Should().Be(1);
            service.ElectionCount.Should().Be(1);

            var second = service.TryGetRepository<AlphaVector, string>();
            second.Should().BeSameAs(first);
            await second!.Get("two", VectorScope.Unscoped);

            probe.Names.Should().Equal("alphavector#p1", "alphavector#p1");
            probe.Composed.Should().Be(1, "the partition variant's name was issued on the first operation");
            probe.Created.Should().Be(1);
            service.ElectionCount.Should().Be(1, "election runs once per vector binding");
        }

        var defaultKey = $"{(int)RouteKind.None}:";
        bindings.TryGetFamily("vector", typeof(AlphaVector), defaultKey, out var binding).Should().BeTrue();
        binding.Node.Id.Should().StartWith("vector:probe:");
        var slot = binding.Slot<VectorService.VectorBindingSlot>(
            static () => throw new InvalidOperationException("Vector binding slot missing."));
        slot.Factory.Should().BeSameAs(probe);
        slot.Space.Name.Should().Be("alpha");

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

        generated.VectorAdapter.Should().Be("probe");
        generated.Adapter.Should().Be("json");
        reflected.VectorAdapter.Should().Be(generated.VectorAdapter);
        reflected.Adapter.Should().Be(generated.Adapter);

        EntityDescriptor.For<UnattributedVector>().VectorAdapter.Should().BeNull();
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

    private static ServiceProvider Build(
        IEnumerable<IVectorAdapterFactory> factories,
        IReadOnlyDictionary<string, string?>? settings = null,
        bool removeDiscoveredFactories = false)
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
            def.Vector<ShardedVector>(space => space.Name("sharded").Dimensions(1));
            def.Vector<UnattributedVector>(space => space.Name("unattributed").Dimensions(1));

            var sec = koan.Data.Source("Secondary");
            sec.Vector<ShardedVector>(space => space.Name("sharded").Dimensions(1));
        });
        if (removeDiscoveredFactories) services.RemoveAll<IVectorAdapterFactory>();
        foreach (var factory in factories) services.AddSingleton(factory);
        return services.BuildServiceProvider();
    }

    private sealed class ProbeVectorFactory(string provider) : IVectorAdapterFactory
    {
        private int _composed;
        private int _created;

        public string Provider { get; } = provider;
        public int Composed => Volatile.Read(ref _composed);
        public int Created => Volatile.Read(ref _created);
        public List<string> Names { get; } = [];

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            NameOverride = type =>
            {
                Interlocked.Increment(ref _composed);
                return type.Name.ToLowerInvariant();
            },
            PartitionSeparator = '#'
        };

        public IVectorSearchRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider sp, VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            Interlocked.Increment(ref _created);
            return new ProbeVectorRepository<TEntity, TKey>(this, plan.Source, sp);
        }
    }

    private sealed class ProbeVectorRepository<TEntity, TKey>(
        ProbeVectorFactory factory,
        string source,
        IServiceProvider services) : IVectorSearchRepository<TEntity, TKey>
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public Task<VectorPoint<TKey>?> Get(TKey id, VectorScope scope, CancellationToken ct = default)
        {
            factory.Names.Add(VectorAdapterNaming.GetOrCompute<TEntity>(services, factory, source));
            return Task.FromResult<VectorPoint<TKey>?>(null);
        }
    }
}
