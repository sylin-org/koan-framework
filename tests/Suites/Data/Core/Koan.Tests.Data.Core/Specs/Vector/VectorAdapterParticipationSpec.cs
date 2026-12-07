using Koan.Core;
using Koan.Core.Observability.Health;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Vector;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Vector;

public sealed class VectorAdapterParticipationSpec
{
    [Fact]
    public async Task Referenced_but_unused_provider_is_not_active()
    {
        await using var services = Build(new TestVectorFactory("test"));
        var participation = services.GetRequiredService<IVectorAdapterParticipation>();

        participation.ActiveSources("test").Should().BeEmpty();
    }

    [Fact]
    public async Task Repository_selection_activates_exact_provider_and_source()
    {
        await using var services = Build(new TestVectorFactory("test"));
        var participation = services.GetRequiredService<IVectorAdapterParticipation>();

        services.GetRequiredService<IVectorService>()
            .TryGetRepository<ParticipationEntity, string>()
            .Should().NotBeNull();

        participation.ActiveSources("test").Should().Equal("Default");
    }

    [Fact]
    public async Task Failed_first_repository_creation_remains_an_active_responsibility()
    {
        await using var services = Build(new TestVectorFactory("test", failCreate: true));
        var participation = services.GetRequiredService<IVectorAdapterParticipation>();

        var act = () => services.GetRequiredService<IVectorService>()
            .TryGetRepository<ParticipationEntity, string>();
        act.Should().Throw<InvalidOperationException>().WithMessage("factory unavailable");

        participation.ActiveSources("test").Should().Equal("Default");
    }

    [Fact]
    public async Task Vector_only_application_does_not_require_a_record_data_provider()
    {
        await using var services = Build(new TestVectorFactory("test"));

        var repository = services.GetRequiredService<IVectorService>()
            .TryGetRepository<VectorOnlyEntity, string>();

        repository.Should().NotBeNull();
    }

    private static ServiceProvider Build(IVectorAdapterFactory factory)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton<IVectorAdapterFactory>(factory);
        services.AddKoan(koan =>
        {
            var source = koan.Data.Source("Default");
            source.Vector<ParticipationEntity>(space => space.Name("participation").Dimensions(1));
            source.Vector<VectorOnlyEntity>(space => space.Name("vector-only").Dimensions(1));
        });
        return services.BuildServiceProvider();
    }

    private sealed class TestVectorFactory(string provider, bool failCreate = false) : IVectorStoreFactory
    {
        public string Provider => provider;
        public StoreProfile StoreProfile { get; } = new();
        public VectorProfile VectorProfile { get; } = new();

        public IVectorStore<TKey> CreateStore<TEntity, TKey>(
            IServiceProvider services,
            IDataStoreBinding binding,
            VectorSpacePlan plan)
            where TEntity : class, IEntity<TKey>
            where TKey : notnull =>
            failCreate
                ? throw new InvalidOperationException("factory unavailable")
                : new TestVectorStore<TKey>();

        public Koan.Data.Abstractions.Naming.StorageNamingCapability GetNamingCapability(IServiceProvider services) =>
            new()
            {
                Style = Koan.Data.Abstractions.Naming.StorageNamingStyle.EntityType,
                PartitionSeparator = '#'
            };
    }

    private sealed class TestVectorStore<TKey> : IVectorStore<TKey> where TKey : notnull
    {
        public double ToCanonical(VectorMetric metric, double nativeScore) => nativeScore;
        public Task<IReadOnlyList<WriteOutcome>?> Write(VectorWriteBatch batch, VectorSpace space, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<StoredVector?>> Read(IReadOnlyList<StorageId> ids, VectorSpace space, bool withEmbedding, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<bool>> Remove(IReadOnlyList<StorageId> ids, VectorSpace space, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<NativeHit>> Nearest(NearestRequest request, VectorSpace space, CancellationToken ct) => throw new NotSupportedException();
        public Task<long?> Clear(VectorSpace space, CancellationToken ct) => throw new NotSupportedException();
    }

    [VectorAdapter("test")]
    private sealed class ParticipationEntity : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = "";
    }

    private sealed class VectorOnlyEntity : Entity<string>
    {
        [Identifier]
        public override string Id { get; set; } = "";
    }
}
