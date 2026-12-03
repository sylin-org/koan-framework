using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Naming;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Vector;

/// <summary>
/// Data 3 on the vector plane: a vector repository holds its Entity's storage variants on its store and source, and
/// makes them current for each operation, so the store's <see cref="VectorAdapterNaming"/> call reads the variant's
/// issued name. A second operation on the same Entity and partition composes no name; a nested operation answers from
/// its own variants and the outer ones are restored; an operation never answers another Entity's name from its own.
/// </summary>
public sealed class VectorStorageVariantsSpec
{
    [Fact]
    public async Task A_second_vector_operation_on_the_same_entity_and_partition_composes_no_name()
    {
        var probe = new ProbeFactory();
        await using var services = Build(probe);
        var repository = Repository<Alpha>(services);

        using (EntityContext.Partition("p1"))
        {
            await repository.VectorEnsureCreated();
            var composed = probe.Composed;

            await repository.VectorEnsureCreated();

            probe.Names.Should().Equal("alpha#p1", "alpha#p1");
            probe.Composed.Should().Be(composed, "the variant's name was issued by the first operation");
        }
    }

    [Fact]
    public async Task A_nested_vector_operation_answers_from_its_own_variants_and_the_outer_ones_are_restored()
    {
        var probe = new ProbeFactory();
        await using var services = Build(probe);
        var alpha = Repository<Alpha>(services);
        var beta = Repository<Beta>(services);
        await alpha.VectorEnsureCreated();
        await beta.VectorEnsureCreated();
        probe.Names.Clear();
        var composed = probe.Composed;

        probe.Nested = () => beta.VectorEnsureCreated();
        await alpha.VectorEnsureCreated();

        probe.Names.Should().Equal("alpha", "beta", "alpha");
        probe.Composed.Should().Be(composed, "each name is its own repository's variant, issued before");
    }

    [Fact]
    public async Task A_vector_operation_on_one_entity_never_answers_another_entitys_name_from_its_variants()
    {
        var probe = new ProbeFactory();
        await using var services = Build(probe);
        var alpha = Repository<Alpha>(services);

        probe.AlsoName = typeof(Beta);
        await alpha.VectorEnsureCreated();
        var composed = probe.Composed;
        await alpha.VectorEnsureCreated();

        probe.Names.Should().Equal("alpha", "beta", "alpha", "beta");
        (probe.Composed - composed).Should().Be(1, "Beta's name is served by no variants here, so it is composed each time");
    }

    private static IVectorSearchRepository<TEntity, string> Repository<TEntity>(IServiceProvider services)
        where TEntity : class, IEntity<string>
        => services.GetRequiredService<IVectorService>().TryGetRepository<TEntity, string>()!;

    private static ServiceProvider Build(IVectorAdapterFactory factory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(factory);
        services.AddKoan(koan =>
        {
            var source = koan.Data.Source("Default");
            source.Vector<Alpha>(space => space.Name("alpha").Dimensions(1));
            source.Vector<Beta>(space => space.Name("beta").Dimensions(1));
        });
        return services.BuildServiceProvider();
    }

    [VectorAdapter("probe")]
    public sealed class Alpha : Entity<string> { }

    [VectorAdapter("probe")]
    public sealed class Beta : Entity<string> { }

    private sealed class ProbeFactory : IVectorAdapterFactory
    {
        private int _composed;

        public string Provider => "probe";
        public int Composed => Volatile.Read(ref _composed);
        public List<string> Names { get; } = [];
        public Func<Task>? Nested { get; set; }
        public Type? AlsoName { get; set; }

        public IVectorSearchRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider services, VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
            => new ProbeRepository<TEntity, TKey>(this, services, plan);

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            NameOverride = type =>
            {
                Interlocked.Increment(ref _composed);
                return type.Name.ToLowerInvariant();
            }
        };
    }

    private sealed class ProbeRepository<TEntity, TKey>(ProbeFactory factory, IServiceProvider services, VectorSpacePlan plan)
        : IVectorSearchRepository<TEntity, TKey>
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        public async Task VectorEnsureCreated(CancellationToken ct = default)
        {
            factory.Names.Add(VectorAdapterNaming.GetOrCompute<TEntity>(services, factory, plan.Source));
            if (factory.AlsoName == typeof(Beta) && typeof(TEntity) != typeof(Beta))
                factory.Names.Add(VectorAdapterNaming.GetOrCompute<Beta>(services, factory, plan.Source));
            if (typeof(TEntity) == typeof(Alpha) && factory.Nested is { } nested)
            {
                await nested();
                factory.Names.Add(VectorAdapterNaming.GetOrCompute<TEntity>(services, factory, plan.Source));
            }
        }
    }
}
