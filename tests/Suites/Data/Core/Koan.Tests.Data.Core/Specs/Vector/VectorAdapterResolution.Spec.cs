using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Koan.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class VectorAdapterResolutionSpec
{
    private readonly ITestOutputHelper _output;

    public VectorAdapterResolutionSpec(ITestOutputHelper output)
    {
        _output = output ?? throw new ArgumentNullException(nameof(output));
    }

    [Fact]
    public async Task Uses_vector_attribute_before_defaults()
    {
        var services = NewServices();
        Compose(services);
        var foo = new FakeVectorFactory("foo");
        var bar = new FakeVectorFactory("bar");
        var json = new FakeVectorFactory("json");
        services.AddSingleton<IVectorAdapterFactory>(foo);
        services.AddSingleton<IVectorAdapterFactory>(bar);
        services.AddSingleton<IVectorAdapterFactory>(json);
        await using var sp = services.BuildServiceProvider();

        var vector = sp.GetRequiredService<IVectorService>();
        vector.TryGetRepository<EntityWithVectorAdapter, string>().Should().NotBeNull();
        foo.Created.Should().BeTrue();
        bar.Created.Should().BeFalse();
        json.Created.Should().BeFalse();
    }

    [Fact]
    public async Task Uses_default_provider_when_attribute_missing()
    {
        var services = NewServices();
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:VectorDefaults:DefaultProvider"] = "bar"
            })
            .Build();

        services.AddSingleton<IConfiguration>(cfg);
        Compose(services);
        var foo = new FakeVectorFactory("foo");
        var bar = new FakeVectorFactory("bar");
        var json = new FakeVectorFactory("json");
        services.AddSingleton<IVectorAdapterFactory>(foo);
        services.AddSingleton<IVectorAdapterFactory>(bar);
        services.AddSingleton<IVectorAdapterFactory>(json);
        await using var sp = services.BuildServiceProvider();

        var vector = sp.GetRequiredService<IVectorService>();
        vector.TryGetRepository<EntityWithSourceOnly, string>().Should().NotBeNull();
        bar.Created.Should().BeTrue();
        foo.Created.Should().BeFalse();
        json.Created.Should().BeFalse();
    }

    [Fact]
    public async Task Falls_back_to_source_provider_when_no_defaults()
    {
        var services = NewServices();
        Compose(services);
        var foo = new FakeVectorFactory("foo");
        var bar = new FakeVectorFactory("bar");
        var json = new FakeVectorFactory("json");
        services.AddSingleton<IVectorAdapterFactory>(foo);
        services.AddSingleton<IVectorAdapterFactory>(bar);
        services.AddSingleton<IVectorAdapterFactory>(json);
        await using var sp = services.BuildServiceProvider();

        var vector = sp.GetRequiredService<IVectorService>();
        vector.TryGetRepository<EntityWithSourceOnly, string>().Should().NotBeNull();
        json.Created.Should().BeTrue();
        foo.Created.Should().BeFalse();
        bar.Created.Should().BeFalse();
    }

    [Fact]
    public async Task Preferred_record_provider_hint_falls_through_to_vector_automatic_policy()
    {
        // Record-provider correlation is advisory for the distinct vector role. When the record provider has no vector
        // counterpart, the vector pillar may continue through its own automatic policy. Registered low-then-high so
        // DI order differs from the vector catalog's deterministic priority order.
        var services = NewServices();
        Compose(services);
        var low = new LowPriorityVectorFactory();
        var high = new HighPriorityVectorFactory();
        services.AddSingleton<IVectorAdapterFactory>(low);   // registered first
        services.AddSingleton<IVectorAdapterFactory>(high);  // higher [ProviderPriority]
        await using var sp = services.BuildServiceProvider();

        sp.GetRequiredService<IVectorService>().TryGetRepository<EntityWithUnmatchedSource, string>()
            .Should().NotBeNull();
        high.Created.Should().BeTrue();
        low.Created.Should().BeFalse();
    }

    [Fact]
    public async Task Explicit_vector_attribute_never_falls_through_to_an_unrelated_provider()
    {
        var services = NewServices();
        Compose(services);
        services.AddSingleton<IVectorAdapterFactory>(new FakeVectorFactory("available"));
        await using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IVectorService>()
            .TryGetRepository<EntityWithMissingVectorAdapter, string>();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*requires vector provider 'missing'*will not substitute an unrelated provider*");
    }

    [Fact]
    public async Task Configured_vector_default_never_falls_through_to_an_unrelated_provider()
    {
        var services = NewServices();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:VectorDefaults:DefaultProvider"] = "missing"
            })
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        Compose(services);
        services.AddSingleton<IVectorAdapterFactory>(new FakeVectorFactory("available"));
        await using var provider = services.BuildServiceProvider();

        var act = () => provider.GetRequiredService<IVectorService>()
            .TryGetRepository<EntityWithSourceOnly, string>();

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*requires vector provider 'missing'*will not substitute an unrelated provider*");
    }

    // Mirrors the bespoke ServiceProviderFixture base wiring (logging + a no-op application lifetime)
    // that previously sat under .UsingServiceProvider(...), so the inlined provider matches it exactly.
    private static ServiceCollection NewServices()
    {
        var services = new ServiceCollection();
        services.AddLogging(builder =>
        {
            builder.AddConsole();
            builder.SetMinimumLevel(LogLevel.Debug);
        });
        services.AddSingleton<IHostApplicationLifetime, NoopHostApplicationLifetime>();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        return services;
    }

    private static void Compose(IServiceCollection services) => services.AddKoan(koan =>
    {
        var source = koan.Data.Source("Default");
        source.Vector<EntityWithUnmatchedSource>(space => space.Name("unmatched").Dimensions(1));
        source.Vector<EntityWithSourceOnly>(space => space.Name("source-only").Dimensions(1));
        source.Vector<EntityWithVectorAdapter>(space => space.Name("explicit").Dimensions(1));
        source.Vector<EntityWithMissingVectorAdapter>(space => space.Name("missing").Dimensions(1));
    });

    private sealed class NoopHostApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }

    private abstract class FakeStoreFactory(string provider) : IVectorStoreFactory
    {
        public string Provider => provider;
        public bool Created { get; private set; }
        public Koan.Data.Abstractions.Stores.StoreProfile StoreProfile { get; } = new();
        public Koan.Data.Vector.Abstractions.Stores.VectorProfile VectorProfile { get; } = new();

        public Koan.Data.Abstractions.Naming.StorageNamingCapability GetNamingCapability(IServiceProvider services)
            => new()
            {
                Style = Koan.Data.Abstractions.Naming.StorageNamingStyle.EntityType,
                PartitionSeparator = '#'
            };

        public Koan.Data.Vector.Abstractions.Stores.IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            Koan.Data.Abstractions.Stores.IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            Created = true;
            return new FakeVectorStore<TKey>();
        }
    }

    private sealed class FakeVectorFactory(string provider) : FakeStoreFactory(provider);

    // Two DISTINCT factory types with DISTINCT [ProviderPriority] for the priority-ranked-fallback regression
    // (ARCH-0103 §4.1). Registered low-then-high so DI order disagrees with priority order.
    [ProviderPriority(5)]
    private sealed class LowPriorityVectorFactory() : FakeStoreFactory("low");

    [ProviderPriority(50)]
    private sealed class HighPriorityVectorFactory() : FakeStoreFactory("high");

    private sealed class FakeVectorStore<TKey> : Koan.Data.Vector.Abstractions.Stores.IVectorStore<TKey>
        where TKey : notnull
    {
        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;

        public Task<IReadOnlyList<Koan.Data.Vector.Abstractions.Stores.WriteOutcome>?> Write(
            Koan.Data.Vector.Abstractions.Stores.VectorWriteBatch batch,
            Koan.Data.Vector.Abstractions.Stores.VectorSpace space,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Koan.Data.Vector.Abstractions.Stores.StoredVector?>> Read(
            IReadOnlyList<Koan.Data.Vector.Abstractions.Stores.StorageId> ids,
            Koan.Data.Vector.Abstractions.Stores.VectorSpace space,
            bool withEmbedding,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<bool>> Remove(
            IReadOnlyList<Koan.Data.Vector.Abstractions.Stores.StorageId> ids,
            Koan.Data.Vector.Abstractions.Stores.VectorSpace space,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<IReadOnlyList<Koan.Data.Vector.Abstractions.Stores.NativeHit>> Nearest(
            Koan.Data.Vector.Abstractions.Stores.NearestRequest request,
            Koan.Data.Vector.Abstractions.Stores.VectorSpace space,
            CancellationToken ct) => throw new NotSupportedException();

        public Task<long?> Clear(
            Koan.Data.Vector.Abstractions.Stores.VectorSpace space,
            CancellationToken ct) => throw new NotSupportedException();
    }

    [SourceAdapter("nomatch")]
    private sealed class EntityWithUnmatchedSource : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
    }

    [SourceAdapter("json")]
    private sealed class EntityWithSourceOnly : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
    }

    [VectorAdapter("foo")]
    [SourceAdapter("json")]
    private sealed class EntityWithVectorAdapter : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
    }

    [VectorAdapter("missing")]
    private sealed class EntityWithMissingVectorAdapter : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = default!;
    }
}
