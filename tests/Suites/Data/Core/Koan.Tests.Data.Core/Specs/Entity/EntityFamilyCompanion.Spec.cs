using System.Reflection;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Tests.Data.Core.EntityFamilyFixtures;
using Koan.Core;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Specs.Entities;

public sealed class EntityFamilyCompanionSpec
{
    [Fact]
    public async Task Insert_through_a_variant_preserves_root_identity_collisions()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .ConfigureServices(services => services.AddKoan()).Start(TestContext.Current.CancellationToken);
        using var route = EntityContext.With(adapter: "inmemory", partition: Guid.NewGuid().ToString("N"));
        var root = await new GeneratedFamilyMedia { Kind = "root" }.Save();
        var repository = host.Services.GetRequiredService<IDataService>().GetRepository<GeneratedFamilyAnime, string>();
        var inserts = (IInsertOnlyRepository<GeneratedFamilyAnime, string>)repository;
        var conflict = await inserts.Insert(new GeneratedFamilyAnime { Id = root.Id, Kind = "anime", Episodes = 12 });
        conflict.Outcome.Should().Be(MutationOutcome.Conflict);
        conflict.Entity.Should().BeNull();
        (await GeneratedFamilyMedia.Get(root.Id))!.Kind.Should().Be("root");
        var inserted = await inserts.Insert(new GeneratedFamilyAnime { Kind = "new", Episodes = 24 });
        inserted.Outcome.Should().Be(MutationOutcome.Inserted);
        (await GeneratedFamilyAnime.Get(inserted.Key))!.Episodes.Should().Be(24);
    }

    [Fact]
    public void Plain_variant_preserves_the_root_and_shape_metadata()
    {
        typeof(GeneratedFamilyAnime).BaseType.Should().Be(typeof(GeneratedFamilyMedia));

        var rootShape = EntityDescriptor.For<GeneratedFamilyMedia>();
        rootShape.RootType.Should().Be(typeof(GeneratedFamilyMedia));
        rootShape.IsRoot.Should().BeTrue();
        rootShape.IsVariant.Should().BeFalse();

        var variantShape = EntityDescriptor.For<GeneratedFamilyAnime>();
        variantShape.RootType.Should().Be(typeof(GeneratedFamilyMedia));
        variantShape.VariantType.Should().Be(typeof(GeneratedFamilyAnime));
        variantShape.IsRoot.Should().BeFalse();
        variantShape.IsVariant.Should().BeTrue();
    }

    [Fact]
    public void Entity_type_catalog_tracks_variants_and_exact_typed_get_binds_cleanly()
    {
        EntityTypeCatalog.HasVariants(typeof(GeneratedFamilyMedia)).Should().BeTrue();

        Func<string, CancellationToken, Task<GeneratedFamilyAnime?>> single = BindSingle;
        Func<IEnumerable<string>, CancellationToken, Task<IReadOnlyList<GeneratedFamilyAnime?>>> many = BindMany;
        Func<string, string, CancellationToken, Task<GeneratedFamilyAnime?>> partitionedSingle = BindPartitionedSingle;
        Func<IEnumerable<string>, string, CancellationToken, Task<IReadOnlyList<GeneratedFamilyAnime?>>> partitionedMany = BindPartitionedMany;
        Func<string, CancellationToken, Task<CrossAssemblyFamilyAnime?>> importedSingle = BindImportedSingle;

        single.Should().NotBeNull();
        many.Should().NotBeNull();
        partitionedSingle.Should().NotBeNull();
        partitionedMany.Should().NotBeNull();
        importedSingle.Should().NotBeNull();
    }

    [Fact]
    public void Variant_is_registered_for_discovery()
    {
        KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
            .Should().Contain(typeof(GeneratedFamilyAnime));
    }

    [Fact]
    public void Variant_of_an_imported_root_is_registered_in_the_consumer_assembly()
    {
        (typeof(ImportedFamilyMedia).Assembly
            == typeof(CrossAssemblyFamilyAnime).Assembly)
            .Should().BeFalse();
        EntityDescriptor.For<CrossAssemblyFamilyAnime>().RootType
            .Should().Be(typeof(ImportedFamilyMedia));
        EntityDescriptor.For<CrossAssemblyFamilyAnime>().IsVariant
            .Should().BeTrue();
        KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
            .Should().Contain(typeof(CrossAssemblyFamilyAnime));
        EntityTypeCatalog.HasVariants(typeof(ImportedFamilyMedia))
            .Should().BeTrue();
    }

    // These assignments are compile-time evidence that ordinary point syntax binds every generated overload to
    // GeneratedFamilyAnime rather than to the GeneratedFamilyMedia root.
    private static Task<GeneratedFamilyAnime?> BindSingle(string id, CancellationToken ct)
        => GeneratedFamilyAnime.Get(id, ct);

    private static Task<IReadOnlyList<GeneratedFamilyAnime?>> BindMany(
        IEnumerable<string> ids,
        CancellationToken ct)
        => GeneratedFamilyAnime.Get(ids, ct);

    private static Task<GeneratedFamilyAnime?> BindPartitionedSingle(
        string id,
        string partition,
        CancellationToken ct)
        => GeneratedFamilyAnime.Get(id, partition, ct);

    private static Task<IReadOnlyList<GeneratedFamilyAnime?>> BindPartitionedMany(
        IEnumerable<string> ids,
        string partition,
        CancellationToken ct)
        => GeneratedFamilyAnime.Get(ids, partition, ct);

    private static Task<CrossAssemblyFamilyAnime?> BindImportedSingle(string id, CancellationToken ct)
        => CrossAssemblyFamilyAnime.Get(id, ct);
}

public class GeneratedFamilyMedia : Entity
{
    public string Kind { get; set; } = "";
}

public sealed class GeneratedFamilyAnime : GeneratedFamilyMedia
{
    public int? Episodes { get; set; }
}

public sealed class CrossAssemblyFamilyAnime : ImportedFamilyMedia
{
    public int? Episodes { get; set; }
}
