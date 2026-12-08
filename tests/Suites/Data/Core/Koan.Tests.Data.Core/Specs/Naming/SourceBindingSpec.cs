using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Naming;

/// <summary>
/// D3b: an Entity's repository and its container names belong to its source binding. The route is resolved once per
/// repository lookup, as the binding's key; a store's naming call during an operation answers from the operation's own
/// binding (the bridge), and a name is issued once per storage variant.
/// </summary>
public sealed class SourceBindingSpec
{
    [DataAdapter("probe")]
    public sealed class Alpha : Entity { }

    [DataAdapter("probe")]
    public sealed class Beta : Entity { }

    [Fact]
    public async Task A_second_operation_on_the_same_entity_and_partition_composes_no_name_and_resolves_one_route()
    {
        var probe = new ProbeFactory();
        using var sp = Build(probe);
        var data = sp.GetRequiredService<IDataService>();
        var authority = sp.GetRequiredService<DefaultDataRouteAuthority>();

        using (EntityContext.Partition("p1"))
        {
            var first = data.GetRepository<Alpha, string>();
            await first.Get("one");
            probe.Names.Should().Equal("alpha#p1");

            var composed = probe.Composed;
            var resolved = authority.Resolutions;

            var second = data.GetRepository<Alpha, string>();
            await second.Get("two");

            second.Should().BeSameAs(first);
            probe.Names.Should().Equal("alpha#p1", "alpha#p1");
            probe.Composed.Should().Be(composed, "the variant's name was issued by the first operation");
            (authority.Resolutions - resolved).Should().Be(2,
                "each facade lookup resolves its route; naming reads the binding instead of an ambient operation");
        }
    }

    [Fact]
    public async Task Each_partition_is_its_own_variant()
    {
        var probe = new ProbeFactory();
        using var sp = Build(probe);
        var data = sp.GetRequiredService<IDataService>();

        await data.GetRepository<Alpha, string>().Get("one");
        using (EntityContext.Partition("p1")) await data.GetRepository<Alpha, string>().Get("one");
        await data.GetRepository<Alpha, string>().Get("two");

        probe.Names.Should().Equal("alpha", "alpha#p1", "alpha");
        probe.Composed.Should().Be(2);
    }

    [Fact]
    public async Task A_nested_operation_answers_from_its_own_binding_and_the_outer_one_is_restored()
    {
        var probe = new ProbeFactory();
        using var sp = Build(probe);
        var data = sp.GetRequiredService<IDataService>();
        var authority = sp.GetRequiredService<DefaultDataRouteAuthority>();
        await data.GetRepository<Alpha, string>().Get("warm");
        await data.GetRepository<Beta, string>().Get("warm");
        probe.Names.Clear();

        probe.Nested = () => data.GetRepository<Beta, string>().Get("inner");
        var resolved = authority.Resolutions;
        await data.GetRepository<Alpha, string>().Get("outer");

        probe.Names.Should().Equal("alpha", "beta", "alpha");
        (authority.Resolutions - resolved).Should().Be(5,
            "each lookup and each naming call resolves its route now that no ambient operation serves names; " +
            "a route-stamp cache is the recorded follow-up");
    }

    [Fact]
    public async Task An_operation_on_one_entity_never_answers_another_entitys_name_from_its_binding()
    {
        var probe = new ProbeFactory();
        using var sp = Build(probe);
        var data = sp.GetRequiredService<IDataService>();

        probe.AlsoName = typeof(Beta);
        await data.GetRepository<Alpha, string>().Get("one");

        probe.Names.Should().Equal("alpha", "beta");
    }

    [Fact]
    public async Task An_aged_out_binding_disposes_nothing_and_is_bound_again_on_its_next_use()
    {
        var probe = new ProbeFactory();
        using var sp = Build(probe, repositoryEntries: 1);
        var data = sp.GetRequiredService<IDataService>();

        var alpha = data.GetRepository<Alpha, string>();
        data.GetRepository<Beta, string>();
        var again = data.GetRepository<Alpha, string>();

        again.Should().NotBeSameAs(alpha);
        probe.Created.Should().Be(3);
        typeof(IDisposable).IsAssignableFrom(typeof(SourceBinding)).Should().BeFalse();
        typeof(IAsyncDisposable).IsAssignableFrom(typeof(SourceBinding)).Should().BeFalse();
        await alpha.Get("still-serves");
        probe.Names.Should().Equal("alpha");
    }

    [Fact]
    public void A_binding_does_not_leak_across_hosts()
    {
        using (var a = Build(new ProbeFactory { Anchor = "first" }))
            a.GetRequiredService<SourceBindings>().For(typeof(Alpha)).Variants.Variant(null).Container.Value.Should().Be("first");
        using (var b = Build(new ProbeFactory { Anchor = "second" }))
            b.GetRequiredService<SourceBindings>().For(typeof(Alpha)).Variants.Variant(null).Container.Value.Should().Be("second");
    }

    private static ServiceProvider Build(IDataAdapterFactory factory, int? repositoryEntries = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddKoanDataCore();
        services.AddSingleton(factory);
        if (repositoryEntries is { } entries) services.Configure<DataRuntimeOptions>(o => o.RepositoryEntries = entries);
        return services.BuildServiceProvider();
    }

    private sealed class ProbeFactory : IDataAdapterFactory
    {
        private int _composed;
        private int _created;

        public string Provider => "probe";
        public string? Anchor { get; init; }
        public int Composed => Volatile.Read(ref _composed);
        public int Created => Volatile.Read(ref _created);
        public List<string> Names { get; } = [];
        public Func<Task>? Nested { get; set; }
        public Type? AlsoName { get; set; }

        public StorageNamingCapability GetNamingCapability(IServiceProvider services) => new()
        {
            NameOverride = type =>
            {
                Interlocked.Increment(ref _composed);
                return Anchor ?? type.Name.ToLowerInvariant();
            }
        };

        public IDataRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider sp, string source = "Default")
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            Interlocked.Increment(ref _created);
            return new ProbeRepository<TEntity, TKey>(this, sp);
        }
    }

    private sealed class ProbeRepository<TEntity, TKey>(ProbeFactory factory, IServiceProvider services) : IDataRepository<TEntity, TKey>
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        private string Name(Type type) => factory.ResolveStorage(type, EntityContext.Current?.Partition, services);

        public async Task<TEntity?> Get(TKey id, CancellationToken ct = default)
        {
            factory.Names.Add(Name(typeof(TEntity)));
            if (factory.AlsoName is { } other) factory.Names.Add(Name(other));
            if (typeof(TEntity) == typeof(Alpha) && factory.Nested is { } nested)
            {
                await nested();
                factory.Names.Add(Name(typeof(TEntity)));
            }
            return null;
        }

        public Task<IReadOnlyList<TEntity?>> GetMany(IEnumerable<TKey> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<TEntity> Upsert(TEntity model, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool> Delete(TKey id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> UpsertMany(IEnumerable<TEntity> models, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteMany(IEnumerable<TKey> ids, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> DeleteAll(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<long> RemoveAll(RemoveStrategy strategy, CancellationToken ct = default) => throw new NotSupportedException();
        public IBatchSet<TEntity, TKey> CreateBatch() => throw new NotSupportedException();
    }
}
