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

public sealed class GeneratedEntityDescriptorAndPrivilegedSpec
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

    // Generic, so no generator declares a closed construction: only this spec's registration describes it.
    private sealed class PrivateRegisteredEntity<T> : IEntity<string>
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
    public void Generated_entity_descriptor_resolves_metadata_traits_and_members()
    {
        var descriptor = EntityDescriptor.For(typeof(GeneratedSampleEntity));

        descriptor.EntityType.Should().Be(typeof(GeneratedSampleEntity));
        descriptor.KeyType.Should().Be(typeof(string));
        descriptor.RootType.Should().Be(typeof(GeneratedSampleEntity));
        descriptor.VariantType.Should().BeNull();
        descriptor.IsRoot.Should().BeTrue();
        descriptor.IsVariant.Should().BeFalse();
        descriptor.Number.Should().BeGreaterThanOrEqualTo(0);
        descriptor.Identity.Name.Should().Be("Id");
        descriptor.Identity.Has(EntityMemberFlags.Identity).Should().BeTrue();
        descriptor.DataSource.Should().Be("analytics");
        descriptor.Adapter.Should().Be("memory");
        descriptor.Storage.Should().NotBeNull();
        descriptor.Storage!.Name.Should().Be("generated_records");
        descriptor.Storage.Namespace.Should().Be("core");
        descriptor.Storage.NamingStyle.Should().Be(StorageNamingStyle.EntityType);
        descriptor.StreamsChanges.Should().BeTrue();
        descriptor.IsSoftDelete.Should().BeFalse();
        descriptor.IsAudited.Should().BeFalse();

        var entity = new GeneratedSampleEntity { Title = "Hello", Count = 42 };
        descriptor.EnsureIdentity(entity);
        entity.Id.Should().NotBeNullOrWhiteSpace();
        descriptor.GetId(entity).Should().Be(entity.Id);
        descriptor.Identity.Set(entity, "custom-id");
        entity.Id.Should().Be("custom-id");

        descriptor.RequireMember(nameof(GeneratedSampleEntity.Title)).Get(entity).Should().Be("Hello");
        descriptor.RequireMember(nameof(GeneratedSampleEntity.Count)).Get(entity).Should().Be(42);
        descriptor.RequireMember(nameof(GeneratedSampleEntity.Title)).JsonName.Should().Be("title");
    }

    [Fact]
    public void EntityDescriptor_detects_IEntityTraitAttribute_and_keeps_IsSoftDelete_a_type_fact()
    {
        var traitDescriptor = EntityDescriptor.For(typeof(TraitAnnotatedEntity));
        traitDescriptor.IsSoftDelete.Should().BeTrue();
        traitDescriptor.IsAudited.Should().BeTrue();
        traitDescriptor.StreamsChanges.Should().BeFalse();

        // The override is declared into a composition of this spec's own, never into another host's catalog.
        using var composition = Koan.Core.Composition.KoanCompositionScope.Enter(new Microsoft.Extensions.DependencyInjection.ServiceCollection());
        var dynamicDescriptor = EntityDescriptor.For(typeof(OverrideSoftDeleteEntity));
        dynamicDescriptor.IsSoftDelete.Should().BeFalse();

        OperationOverrideRegistry.Register(new OperationOverrideDescriptor(
            "__deleted",
            true,
            static t => t == typeof(OverrideSoftDeleteEntity)));

        // R37: a host's delete override is the remove's fact (EntityLifecycleContext.RowKept), not the type's.
        dynamicDescriptor.IsSoftDelete.Should().BeFalse();
    }

    [Fact]
    public void EntityDescriptor_register_is_used_by_For_and_by_the_key_erased_operations()
    {
        var invoked = false;
        EntityDescriptor.Register<PrivateRegisteredEntity<int>, string>(() =>
        {
            invoked = true;
            return new EntityDescriptor(
                typeof(PrivateRegisteredEntity<int>),
                typeof(string),
                typeof(PrivateRegisteredEntity<int>),
                null,
                [
                    new EntityMember(typeof(PrivateRegisteredEntity<int>).GetProperty(nameof(PrivateRegisteredEntity<int>.Id))!,
                        static e => ((PrivateRegisteredEntity<int>)e).Id,
                        static (e, v) => ((PrivateRegisteredEntity<int>)e).Id = (string)v!,
                        EntityMemberFlags.Identity),
                    new EntityMember(typeof(PrivateRegisteredEntity<int>).GetProperty(nameof(PrivateRegisteredEntity<int>.Name))!,
                        static e => ((PrivateRegisteredEntity<int>)e).Name,
                        static (e, v) => ((PrivateRegisteredEntity<int>)e).Name = (string)v!,
                        EntityMemberFlags.None),
                ],
                [new StreamChangesAttribute()],
                null,
                EntityTraitKind.None);
        });

        var descriptor = EntityDescriptor.For(typeof(PrivateRegisteredEntity<int>));
        invoked.Should().BeTrue();
        descriptor.StreamsChanges.Should().BeTrue();
        var item = new PrivateRegisteredEntity<int> { Id = "p1", Name = "PrivateName" };
        descriptor.RequireMember(nameof(PrivateRegisteredEntity<int>.Name)).Get(item).Should().Be("PrivateName");
        EntityOperations.For(typeof(PrivateRegisteredEntity<int>)).EntityType.Should().Be(typeof(PrivateRegisteredEntity<int>));
    }

    [Fact]
    public void Non_encrypted_Privileged_fields_remain_indexable_filterable_and_sortable()
    {
        var indexes = Koan.Data.Core.Model.EntityDescriptor.For(typeof(PrivilegedRecord)).Indexes;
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
