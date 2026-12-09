using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core.Polymorphism;
using Koan.Tests.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Koan.Data.Core.Model;

namespace Koan.Tests.Data.Core.Specs.Entities
{
    using Media = Koan.Tests.Data.Core.Support.PolymorphicEntityTestMedia;
    using Anime = Koan.Tests.Data.Core.Support.PolymorphicEntityTestMedia.Anime;
    using SpecialAnime = Koan.Tests.Data.Core.Support.PolymorphicEntityTestMedia.SpecialAnime;
    using Manga = Koan.Tests.Data.Core.Support.PolymorphicEntityTestMedia.Manga;

public sealed class EntityPolymorphismRuntimeSpec
{
    private const string UnknownTypeId = "Missing.Assembly:Missing.Entity";

    [Fact]
    public void Descriptor_identifies_the_entity_root()
    {
        var descriptor = EntityDescriptor.For(typeof(Media));

        descriptor.EntityType.Should().Be(typeof(Media));
        descriptor.RootType.Should().Be(typeof(Media));
        descriptor.KeyType.Should().Be(typeof(string));
        descriptor.VariantType.Should().BeNull();
        descriptor.IsRoot.Should().BeTrue();
        descriptor.IsVariant.Should().BeFalse();
    }

    [Fact]
    public void Descriptor_identifies_a_plain_concrete_variant()
    {
        var descriptor = EntityDescriptor.For(typeof(Anime));

        descriptor.EntityType.Should().Be(typeof(Anime));
        descriptor.RootType.Should().Be(typeof(Media));
        descriptor.KeyType.Should().Be(typeof(string));
        descriptor.VariantType.Should().Be(typeof(Anime));
        descriptor.IsRoot.Should().BeFalse();
        descriptor.IsVariant.Should().BeTrue();
    }

    [Fact]
    public void Descriptor_identifies_a_multilevel_concrete_variant()
    {
        var descriptor = EntityDescriptor.For(typeof(SpecialAnime));

        descriptor.EntityType.Should().Be(typeof(SpecialAnime));
        descriptor.RootType.Should().Be(typeof(Media));
        descriptor.KeyType.Should().Be(typeof(string));
        descriptor.VariantType.Should().Be(typeof(SpecialAnime));
        descriptor.IsRoot.Should().BeFalse();
        descriptor.IsVariant.Should().BeTrue();
    }

    [Fact]
    public void The_descriptor_holds_the_type_id_and_the_root_descriptor_holds_the_family()
    {
        var root = EntityDescriptor.For(typeof(Media));
        var anime = EntityDescriptor.For(typeof(Anime));
        var special = EntityDescriptor.For(typeof(SpecialAnime));

        anime.TypeId.Should().Be($"{typeof(Anime).Assembly.GetName().Name}:{typeof(Anime).FullName}");
        EntityTypeCatalog.TypeId(typeof(Anime)).Should().Be(anime.TypeId);
        anime.Family.Should().BeSameAs(root.Family, "a variant's family is its root's");
        special.Family.Should().BeSameAs(root.Family);
        root.Family.Types.Should().Contain([typeof(Media), typeof(Anime), typeof(SpecialAnime)]);
        root.Family.HasVariants.Should().BeTrue();
        EntityTypeCatalog.Resolve(typeof(Media), special.TypeId!).Should().Be(typeof(SpecialAnime));
    }

    [Fact]
    public void Json_write_adds_the_source_type_for_every_member_of_a_known_family()
    {
        var root = Write(new Media { Kind = "Media" });
        var variant = Write(new Anime { Kind = "Anime", Episodes = 26 });

        root[EntityFamilyStorage.TypeField]!.GetValue<string>()
            .Should().Be(EntityTypeCatalog.TypeId(typeof(Media)));
        variant[EntityFamilyStorage.TypeField]!.GetValue<string>()
            .Should().Be(EntityTypeCatalog.TypeId(typeof(Anime)));
        variant[nameof(Anime.Episodes)]!.GetValue<int?>().Should().Be(26);
    }

    [Fact]
    public void Ordinary_entity_reads_keep_the_nominal_streaming_path()
    {
        EntityPolymorphicConverterFactory.Instance.CanConvert(typeof(PlainEntity)).Should().BeFalse();
    }

    [Fact]
    public void Json_member_mapping_cannot_claim_the_reserved_type_field()
    {
        var act = () => Write(new JsonMappedCollision { UserField = "spoof" });

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*JsonMappedCollision*")
            .WithMessage("*UserField*")
            .WithMessage($"*{EntityFamilyStorage.TypeField}*");
    }

    [Fact]
    public void Json_extension_data_cannot_claim_the_reserved_type_field()
    {
        var model = new JsonExtensionCollision();
        model.ExtensionData[EntityFamilyStorage.TypeField] = JsonSerializer.SerializeToElement("spoof");

        var act = () => Write(model);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*extension data*")
            .WithMessage($"*{EntityFamilyStorage.TypeField}*");
    }

    [Fact]
    public void Null_json_extension_data_remains_serializable()
    {
        var act = () => Write(new JsonNullableExtensionData());

        act.Should().NotThrow();
    }

    [Fact]
    public void Root_read_restores_the_exact_runtime_variant()
    {
        var document = Write(new Anime { Kind = "Anime", Episodes = 26 });

        var materialized = Read<Media>(document)
            .Should().BeOfType<Anime>().Which;

        materialized.Kind.Should().Be("Anime");
        materialized.Episodes.Should().Be(26);
    }

    [Fact]
    public void Typed_leaf_read_returns_the_exact_variant()
    {
        var document = Write(new Anime { Kind = "Anime", Episodes = 26 });

        var materialized = Read<Anime>(document);

        materialized.Should().BeOfType<Anime>();
        materialized.Episodes.Should().Be(26);
    }

    [Fact]
    public void Root_read_then_resave_preserves_the_variant_field_and_source_type()
    {
        var stored = Write(new Anime { Kind = "Anime", Episodes = 26 });
        var loadedThroughRoot = Read<Media>(stored);

        var resaved = Write(loadedThroughRoot);

        resaved[nameof(Anime.Episodes)]!.GetValue<int?>().Should().Be(26);
        resaved[EntityFamilyStorage.TypeField]!.GetValue<string>()
            .Should().Be(EntityTypeCatalog.TypeId(typeof(Anime)));
    }

    [Fact]
    public void Nested_entity_family_values_restore_their_own_runtime_types()
    {
        var stored = Write(new Anime
        {
            Kind = "Anime",
            Episodes = 26,
            Related = new Manga { Kind = "Manga", Volumes = 6 }
        });

        var loaded = Read<Media>(stored)
            .Should().BeOfType<Anime>().Which;

        loaded.Related.Should().BeOfType<Manga>()
            .Which.Volumes.Should().Be(6);
    }

    [Fact]
    public void Explicit_target_does_not_leak_onto_a_nested_sibling_variant()
    {
        var stored = Write(new Anime
        {
            Kind = "Anime",
            Episodes = 26,
            Related = new Manga { Kind = "Manga", Volumes = 6 }
        });

        using var _ = EntityMaterializationScope.Enter(typeof(Media), typeof(Anime));
        var loaded = Read<Media>(stored)
            .Should().BeOfType<Anime>().Which;

        loaded.Related.Should().BeOfType<Manga>()
            .Which.Volumes.Should().Be(6);
    }

    [Fact]
    public void Explicit_target_does_not_leak_onto_a_nested_root_record()
    {
        var stored = Write(new Anime
        {
            Kind = "Anime",
            Episodes = 26,
            Related = new Media { Kind = "Plain" }
        });

        using var _ = EntityMaterializationScope.Enter(typeof(Media), typeof(Anime));
        var loaded = Read<Media>(stored)
            .Should().BeOfType<Anime>().Which;

        loaded.Related.Should().BeOfType<Media>()
            .Which.Should().NotBeOfType<Anime>();
        loaded.Related.Kind.Should().Be("Plain");
    }

    [Fact]
    public void Explicit_target_recovers_a_hintless_document_when_materialized_inside_the_scope()
    {
        var legacy = new JsonObject
        {
            [nameof(Media.Kind)] = "Anime",
            [nameof(Anime.Episodes)] = 13
        };

        // This is the Data Core materializer contract. An eager store that materializes its complete file before
        // a typed point-read scope exists cannot retroactively classify old hintless rows; those rows need migration.
        using var _ = EntityMaterializationScope.Enter(typeof(Media), typeof(Anime));
        var materialized = Read<Media>(legacy)
            .Should().BeOfType<Anime>().Which;

        materialized.Kind.Should().Be("Anime");
        materialized.Episodes.Should().Be(13);
    }

    [Fact]
    public void Root_read_rejects_an_unknown_source_type()
    {
        var document = Write(new Media { Kind = "Unknown" });
        document[EntityFamilyStorage.TypeField] = UnknownTypeId;

        var act = () => Read<Media>(document);

        act.Should().Throw<InvalidDataException>()
            .WithMessage("*not a registered concrete variant*")
            .WithMessage("*PolymorphicEntityTestMedia*");
    }

    [Fact]
    public void Stored_identity_wins_so_the_variant_repository_can_reject_a_wrong_top_level_type()
    {
        var document = Write(new Manga { Kind = "Manga", Volumes = 6 });

        using var _ = EntityMaterializationScope.Enter(typeof(Media), typeof(Anime));
        Read<Media>(document).Should().BeOfType<Manga>();
    }

    [Fact]
    public async Task Cached_variant_view_resolves_the_root_repository_for_each_current_source()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId,
                ["Koan:Data:Sources:Archive:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId
            })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddSingleton<IConfiguration>(configuration);
        registrations.AddKoanDataCore();
        registrations.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();

        using var services = registrations.BuildServiceProvider();
        var data = services.GetRequiredService<IDataService>();
        var variant = data.GetRepository<Anime, string>();
        var current = new Anime { Id = "current", Kind = "Anime", Episodes = 12 };
        var archived = new Anime { Id = "archived", Kind = "Anime", Episodes = 24 };

        await variant.Upsert(current);
        using (EntityContext.Source("Archive"))
        {
            await variant.Upsert(archived);
            (await variant.Get(current.Id)).Should().BeNull();
            (await variant.Get(archived.Id)).Should().BeSameAs(archived);
        }

        (await variant.Get(current.Id)).Should().BeSameAs(current);
        (await variant.Get(archived.Id)).Should().BeNull();
    }

    [Fact]
    public async Task Variant_write_uses_the_runtime_write_plan_for_leaf_persistence_concerns()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId
            })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddSingleton<IConfiguration>(configuration);
        registrations.AddKoanDataCore();
        registrations.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();

        using var services = registrations.BuildServiceProvider();
        var variant = services.GetRequiredService<IDataService>().GetRepository<Anime, string>();
        var anime = new Anime { Kind = "Anime", Episodes = 12 };

        await variant.Upsert(anime);

        anime.UpdatedAt.Should().NotBe(default);
    }

    [Fact]
    public async Task Variant_round_trip_uses_the_runtime_field_transform_plan()
    {
        var calls = new List<string>();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId
            })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddSingleton<IConfiguration>(configuration);
        registrations.AddSingleton<IFieldTransformContributor>(
            new VariantTransformContributor(calls));
        registrations.AddKoanDataCore();
        registrations.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();

        using var services = registrations.BuildServiceProvider();
        var variant = services.GetRequiredService<IDataService>().GetRepository<Anime, string>();
        var anime = new Anime { Kind = "Anime", Episodes = 12 };

        await variant.Upsert(anime);
        var loaded = await variant.Get(anime.Id);

        loaded.Should().NotBeNull();
        calls.Should().Equal("write:Anime", "read:Anime");
    }

    /// <summary>
    /// A variant's set read is its root's read with the variant's membership and filter applied by Koan after the cut (R86,
    /// card RW4): its stream, query and count hold only the variant's rows, and its filter names the variant's own members.
    /// </summary>
    [Fact]
    public async Task A_variant_stream_query_and_count_read_the_roots_rows_that_are_the_variant()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = NonIsolatingFakeAdapterFactory.ProviderId
            })
            .Build();
        var registrations = new ServiceCollection();
        registrations.AddSingleton<IConfiguration>(configuration);
        registrations.AddKoanDataCore();
        registrations.AddSingleton<Koan.Data.Abstractions.Stores.IDataStoreFactory, NonIsolatingFakeAdapterFactory>();

        using var services = registrations.BuildServiceProvider();
        var data = services.GetRequiredService<IDataService>();
        var ct = TestContext.Current.CancellationToken;
        await data.GetRepository<Anime, string>().Upsert(new Anime { Id = "a1", Kind = "Anime", Episodes = 12 }, ct);
        await data.GetRepository<Anime, string>().Upsert(new Anime { Id = "a2", Kind = "Anime", Episodes = 24 }, ct);
        await data.GetRepository<Manga, string>().Upsert(new Manga { Id = "m1", Kind = "Manga", Volumes = 3 }, ct);
        var variant = (Koan.Data.Core.Execution.IDataQueryBoundary<Anime, string>)data.GetRepository<Anime, string>();

        var streamed = new List<string>();
        await foreach (var anime in variant.Stream(QueryDefinition.All, 1, ct: ct))
            streamed.Add(anime.Id);
        var longRunning = QueryDefinition.All.Where(Koan.Data.Abstractions.Filtering.Filter.On(
            Koan.Data.Abstractions.Filtering.FieldPath.Of(nameof(Anime.Episodes)), Koan.Data.Abstractions.Filtering.FilterOperator.Gt,
            Koan.Data.Abstractions.Filtering.FilterValue.Of(12)));
        var queried = await ((IQueryRepository<Anime, string>)variant).Query(longRunning, ct);
        var counted = await ((IQueryRepository<Anime, string>)variant).Count(QueryDefinition.All, ct);

        streamed.Should().BeEquivalentTo(["a1", "a2"], "the stream holds the root's rows that are the variant, never another variant's");
        queried.Items.Select(anime => anime.Id).Should().Equal(["a2"], "the filter names the variant's own member and is Koan's");
        counted.Value.Should().Be(2);
    }

    private static JsonObject Write(object entity)
        => JsonSerializer.SerializeToNode(entity, CreateOptions())!.AsObject();

    private static T Read<T>(JsonObject document)
        where T : class
        => document.Deserialize<T>(CreateOptions())
           ?? throw new InvalidDataException($"Could not materialize '{typeof(T).FullName}'.");

    private static JsonSerializerOptions CreateOptions()
        => EntityJsonSerialization.Apply(new JsonSerializerOptions());

    private sealed class PlainEntity : Koan.Data.Core.Model.Entity;

    private sealed class JsonMappedCollision : Koan.Data.Core.Model.Entity
    {
        [JsonPropertyName(EntityFamilyStorage.TypeField)]
        public string? UserField { get; set; }
    }

    private sealed class JsonExtensionCollision : Koan.Data.Core.Model.Entity
    {
        [JsonExtensionData]
        public IDictionary<string, JsonElement> ExtensionData { get; } =
            new Dictionary<string, JsonElement>(StringComparer.Ordinal);
    }

    private sealed class JsonNullableExtensionData : Koan.Data.Core.Model.Entity
    {
        [JsonExtensionData]
        public IDictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    private sealed class VariantTransformContributor(ICollection<string> calls) : IFieldTransformContributor
    {
        public string Id => "variant-test";

        public IFieldTransform? Build(Type entityType)
            => entityType == typeof(Anime)
                ? new VariantTransform(calls)
                : null;
    }

    private sealed class VariantTransform(ICollection<string> calls) : IFieldTransform
    {
        public void ApplyOnWrite(object entity) => calls.Add($"write:{entity.GetType().Name}");
        public void ApplyOnRead(object entity) => calls.Add($"read:{entity.GetType().Name}");
    }
}
}
