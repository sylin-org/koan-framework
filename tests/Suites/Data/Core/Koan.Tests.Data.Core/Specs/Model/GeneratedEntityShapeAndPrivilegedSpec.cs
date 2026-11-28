using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.AI;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;
using Koan.Data.Vector;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

public sealed class GeneratedEntityShapeAndPrivilegedSpec
{
    [AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
    private sealed class CustomSoftDeleteTraitAttribute : Attribute, IEntityTraitAttribute
    {
        public EntityTraitKind Traits => EntityTraitKind.SoftDelete;
    }

    [AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
    private sealed class CustomAuditTraitAttribute : Attribute, IEntityTraitAttribute
    {
        public EntityTraitKind Traits => EntityTraitKind.Audited;
    }

    [DataSource("analytics")]
    [DataAdapter("memory")]
    [Storage(Name = "generated_records", Namespace = "core")]
    [StorageNaming(StorageNamingStyle.EntityType)]
    [StreamChanges]
    public sealed class GeneratedSampleEntity : Entity
    {
        public string Title { get; set; } = "";
        public int Count { get; set; }
    }

    [CustomSoftDeleteTrait]
    [CustomAuditTrait]
    public sealed class TraitAnnotatedEntity : Entity
    {
        public string Label { get; set; } = "";
    }

    public sealed class OverrideSoftDeleteEntity : Entity
    {
        public string Label { get; set; } = "";
    }

    private sealed class PrivateRegisteredEntity : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    public sealed class PrivilegedRecord : Entity
    {
        [Index]
        [Privileged]
        public int RiskScore { get; set; }

        [Privileged]
        public string Phone { get; set; } = "";

        [Secret]
        public string ApiKey { get; set; } = "";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string WriteOnlyToken { get; set; } = "";
    }

    [AllowClassifiedAi]
    [Embedding(Policy = EmbeddingPolicy.AllPublic)]
    public sealed class AllowAiEntity : Entity
    {
        public string Title { get; set; } = "Title";

        [Privileged]
        public string Phone { get; set; } = "555-0100";

        [Pii]
        public string Email { get; set; } = "user@example.com";

        [Secret]
        public string ApiSecret { get; set; } = "never-embed-secret";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string WriteOnlyNote { get; set; } = "never-embed-writeonly";

        [EmbeddingIgnore]
        public string Ignored { get; set; } = "ignored-by-attr";
    }

    [AllowClassifiedAi]
    [Embedding(Policy = EmbeddingPolicy.FullJson)]
    public sealed class AllowAiFullJsonEntity : Entity
    {
        public string Title { get; set; } = "Title";

        [Privileged]
        public string Phone { get; set; } = "555-0100";

        [Pii]
        public string Email { get; set; } = "user@example.com";

        [Secret]
        public string ApiSecret { get; set; } = "never-embed-secret";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string WriteOnlyNote { get; set; } = "never-embed-writeonly";

        [EmbeddingIgnore]
        public string Ignored { get; set; } = "ignored-by-attr";
    }

    [Embedding(Policy = EmbeddingPolicy.AllPublic)]
    public sealed class DefaultAiExcludedEntity : Entity
    {
        public string Title { get; set; } = "Title";

        [Privileged]
        public string Phone { get; set; } = "555-0100";
    }

#pragma warning disable KOAN012 // Intentional fixture proving runtime [Embedding] guard against [Secret]
    [AllowClassifiedAi]
    [Embedding(Properties = [nameof(Title), nameof(ApiSecret)])]
    private sealed class AllowAiWithSecretExplicitEntity : Entity
    {
        public string Title { get; set; } = "Title";

        [Secret]
        public string ApiSecret { get; set; } = "secret";
    }
#pragma warning restore KOAN012

    [Fact]
    public void Generated_entity_shape_resolves_metadata_traits_and_property_getters()
    {
        var shape = EntityShape.For(typeof(GeneratedSampleEntity));

        shape.EntityType.Should().Be(typeof(GeneratedSampleEntity));
        shape.KeyType.Should().Be(typeof(string));
        shape.RootType.Should().Be(typeof(GeneratedSampleEntity));
        shape.VariantType.Should().BeNull();
        shape.IsRoot.Should().BeTrue();
        shape.IsVariant.Should().BeFalse();
        shape.IdPropertyName.Should().Be("Id");
        shape.IdProperty.Name.Should().Be("Id");
        shape.DeclaredDataSource.Should().Be("analytics");
        shape.DeclaredAdapter.Should().Be("memory");
        shape.StorageBinding.Should().NotBeNull();
        shape.StorageBinding!.Name.Should().Be("generated_records");
        shape.StorageBinding.Namespace.Should().Be("core");
        shape.StorageBinding.NamingStyle.Should().Be(StorageNamingStyle.EntityType);
        shape.StreamsChanges.Should().BeTrue();
        shape.IsSoftDelete.Should().BeFalse();
        shape.IsAudited.Should().BeFalse();

        var entity = new GeneratedSampleEntity { Title = "Hello", Count = 42 };
        shape.EnsureIdentity(entity);
        entity.Id.Should().NotBeNullOrWhiteSpace();
        shape.GetIdBoxed(entity).Should().Be(entity.Id);
        shape.SetIdBoxed!(entity, "custom-id");
        entity.Id.Should().Be("custom-id");

        shape.GetPropertyGetter(nameof(GeneratedSampleEntity.Title))(entity).Should().Be("Hello");
        shape.GetPropertyGetter(nameof(GeneratedSampleEntity.Count))(entity).Should().Be(42);
    }

    [Fact]
    public void EntityShape_detects_IEntityTraitAttribute_and_dynamic_OperationOverrideRegistry()
    {
        var traitShape = EntityShape.For(typeof(TraitAnnotatedEntity));
        traitShape.IsSoftDelete.Should().BeTrue();
        traitShape.IsAudited.Should().BeTrue();
        traitShape.StreamsChanges.Should().BeFalse();

        OperationOverrideRegistry.ResetForTesting();
        try
        {
            var dynamicShape = EntityShape.For(typeof(OverrideSoftDeleteEntity));
            dynamicShape.IsSoftDelete.Should().BeFalse();

            OperationOverrideRegistry.Register(new OperationOverrideDescriptor(
                "__deleted",
                true,
                static t => t == typeof(OverrideSoftDeleteEntity)));

            dynamicShape.IsSoftDelete.Should().BeTrue();
        }
        finally
        {
            OperationOverrideRegistry.ResetForTesting();
        }
    }

    [Fact]
    public void EntityShapeRegistry_register_factory_is_used_by_EntityShape_For()
    {
        var invoked = false;
        EntityShapeRegistry.Register<PrivateRegisteredEntity, string>(() =>
        {
            invoked = true;
            return new GeneratedEntityShapeSpec<PrivateRegisteredEntity>(
                typeof(string),
                typeof(PrivateRegisteredEntity),
                null,
                nameof(PrivateRegisteredEntity.Id),
                static e => ((PrivateRegisteredEntity)e).Id,
                static (e, v) => ((PrivateRegisteredEntity)e).Id = (string)v!,
                null,
                null,
                null,
                EntityTraitKind.StreamsChanges,
                static name => name switch
                {
                    nameof(PrivateRegisteredEntity.Id) => static e => ((PrivateRegisteredEntity)e).Id,
                    nameof(PrivateRegisteredEntity.Name) => static e => ((PrivateRegisteredEntity)e).Name,
                    _ => null
                });
        });

        var shape = EntityShape.For(typeof(PrivateRegisteredEntity));
        invoked.Should().BeTrue();
        shape.StreamsChanges.Should().BeTrue();
        var item = new PrivateRegisteredEntity { Id = "p1", Name = "PrivateName" };
        shape.GetPropertyGetter(nameof(PrivateRegisteredEntity.Name))(item).Should().Be("PrivateName");
    }

    [Fact]
    public void Non_encrypted_Privileged_fields_remain_indexable_filterable_and_sortable()
    {
        var indexes = IndexMetadata.GetIndexes(typeof(PrivilegedRecord));
        indexes.SelectMany(static ix => ix.Properties).Select(static p => p.Name).Should().Contain("RiskScore");

        var filter = LinqFilterCompiler.Compile<PrivilegedRecord>(r => r.RiskScore > 10 && r.Phone == "555");
        filter.Should().NotBeNull();

        var parsedFilter = JsonFilterParser.Parse(typeof(PrivilegedRecord), """{"Phone":"555"}""");
        parsedFilter.Should().NotBeNull();

        var sortStrict = SortSpecParser.ParseStrict<PrivilegedRecord>("RiskScore,-Phone");
        sortStrict.Should().HaveCount(2);

        var builtSort = SortBuilder<PrivilegedRecord>.Build(o => o.OrderBy(r => r.RiskScore));
        builtSort.Should().ContainSingle();

        var keyset = Keyset<PrivilegedRecord>.By(o => o.OrderBy(r => r.RiskScore));
        keyset.Should().NotBeNull();
    }

    [Fact]
    public void Privileged_fields_are_excluded_from_AI_embeddings_and_vector_metadata_unless_AllowClassifiedAi_except_WriteOnly_and_Secret()
    {
        var defaultEmbed = EmbeddingMetadata.Resolve<DefaultAiExcludedEntity>();
        defaultEmbed.Properties.Should().Equal("Title");

        var allowAllPublic = EmbeddingMetadata.Resolve<AllowAiEntity>();
        allowAllPublic.Properties.Should().Contain("Title")
            .And.Contain("Phone")
            .And.Contain("Email")
            .And.NotContain("ApiSecret")
            .And.NotContain("WriteOnlyNote")
            .And.NotContain("Ignored");

        var allowFullJson = EmbeddingMetadata.Resolve<AllowAiFullJsonEntity>();
        var json = allowFullJson.BuildEmbeddingText(new AllowAiFullJsonEntity());
        json.Should().Contain("Title").And.Contain("555-0100").And.Contain("user@example.com");
        json.Should().NotContain("never-embed-secret").And.NotContain("never-embed-writeonly").And.NotContain("ignored-by-attr");

        Action secretExplicit = () => EmbeddingMetadata.Resolve<AllowAiWithSecretExplicitEntity>();
        secretExplicit.Should().Throw<InvalidOperationException>();

        var scrubbedDefault = EntityUnderstandingExtensions.SerializeScrubbed(new PrivilegedRecord
        {
            Phone = "555-0199",
            ApiKey = "top-secret",
            WriteOnlyToken = "wo-token"
        });
        scrubbedDefault.Should().NotContain("555-0199").And.NotContain("top-secret").And.NotContain("wo-token");

        var scrubbedAllowed = EntityUnderstandingExtensions.SerializeScrubbed(new AllowAiEntity());
        scrubbedAllowed.Should().Contain("555-0100").And.Contain("user@example.com");
        scrubbedAllowed.Should().NotContain("never-embed-secret").And.NotContain("never-embed-writeonly");

        var facets = VectorFilterableMetadata.Extract(new AllowAiEntity());
        facets.Should().ContainKey("Title");
        facets.Should().NotContainKey("Phone").And.NotContainKey("Email").And.NotContainKey("ApiSecret").And.NotContainKey("WriteOnlyNote");

        var materializer = new VectorMetadataMaterializer(Options.Create(new VectorDefaultsOptions()));
        var materialized = materializer.Materialize(new AllowAiEntity())!;
        materialized.Properties.Select(static p => p.Name).Should().Contain("Title");
        materialized.Properties.Select(static p => p.Name).Should().NotContain("Phone").And.NotContain("Email").And.NotContain("ApiSecret").And.NotContain("WriteOnlyNote");
    }
}
