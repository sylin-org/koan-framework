using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.AI;
using Koan.Data.AI.Attributes;
using Koan.Data.Core;
using Koan.Data.Core.Mapping.Runtime;
using Koan.Data.Core.Model;
using Koan.Data.Core.Querying;
using Koan.Data.Core.Sorting;
using Koan.Tests.Data.Core.Support;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Security;

public sealed class ClassifiedCrossPillarGuardSpec
{
    private sealed class GuardedEntity : Entity
    {
        public string Title { get; set; } = "";

        [Secret]
        public string Secret { get; set; } = "";

        [IgnoreStorage]
        public string Computed { get; set; } = "";

        [NotMapped]
        public string Transient { get; set; } = "";
    }

#pragma warning disable KOAN001
    private sealed class IndexedClassifiedEntity
    {
        public string Id { get; set; } = "";

        [Index]
        [Pii]
        public string Email { get; set; } = "";
    }

    private sealed class IndexedIgnoredEntity
    {
        public string Id { get; set; } = "";

        [Index]
        [IgnoreStorage]
        public string Ephemeral { get; set; } = "";
    }

    private sealed class IndexedNotMappedEntity
    {
        public string Id { get; set; } = "";

        [Index]
        [NotMapped]
        public string Ephemeral { get; set; } = "";
    }

    [Index(Name = "ix_class_classified", Fields = [nameof(Secret)])]
    private sealed class ClassIndexedClassifiedEntity
    {
        public string Id { get; set; } = "";

        [Secret]
        public string Secret { get; set; } = "";
    }

    private sealed class LexicalClassifiedEntity
    {
        public string Id { get; set; } = "";

        [Searchable]
        [Pii]
        public string Notes { get; set; } = "";
    }

    private sealed class LexicalIgnoredEntity
    {
        public string Id { get; set; } = "";

        [Searchable]
        [IgnoreStorage]
        public string Notes { get; set; } = "";
    }

    private sealed class LexicalNotMappedEntity
    {
        public string Id { get; set; } = "";

        [Searchable]
        [NotMapped]
        public string Notes { get; set; } = "";
    }
#pragma warning restore KOAN001

    [Embedding(Policy = EmbeddingPolicy.AllPublic)]
    private sealed class EmbeddedAllPublicEntity : Entity
    {
        public string PublicTitle { get; set; } = "Public";

        [Secret]
        public string Secret { get; set; } = "ClassifiedSecret";

        [IgnoreStorage]
        public string Computed { get; set; } = "IgnoredValue";

        [NotMapped]
        public string Transient { get; set; } = "NotMappedValue";
    }

    [Embedding(Policy = EmbeddingPolicy.FullJson)]
    private sealed class EmbeddedFullJsonEntity : Entity
    {
        public string PublicTitle { get; set; } = "Public";

        [Secret]
        public string Secret { get; set; } = "ClassifiedSecret";

        [IgnoreStorage]
        public string Computed { get; set; } = "IgnoredValue";

        [NotMapped]
        public string Transient { get; set; } = "NotMappedValue";
    }

#pragma warning disable KOAN012 // Intentional fixtures proving runtime [Embedding] guard against [Secret]
    [Embedding(Properties = [nameof(PublicTitle), nameof(Secret)])]
    private sealed class EmbeddedExplicitClassifiedEntity
    {
        public string Id { get; set; } = "";

        public string PublicTitle { get; set; } = "Public";

        [Secret]
        public string Secret { get; set; } = "ClassifiedSecret";
    }

    [Embedding(Template = "{PublicTitle} {Secret}")]
    private sealed class EmbeddedTemplateClassifiedEntity
    {
        public string Id { get; set; } = "";

        public string PublicTitle { get; set; } = "Public";

        [Secret]
        public string Secret { get; set; } = "ClassifiedSecret";
    }
#pragma warning restore KOAN012

    [Fact]
    public async Task Query_over_classified_field_throws_NotSupportedException_and_never_downgrades_to_ClrFilter()
    {
        await using var runtime = await DataCoreRuntimeFixture.Create();
        using var partition = runtime.UsePartition();

        Func<Filter> compile = () => LinqFilterCompiler.Compile<GuardedEntity>(x => x.Secret == "x");
        compile.Should().Throw<NotSupportedException>();

        var query = async () => await GuardedEntity.Query(x => x.Secret == "x");
        await query.Should().ThrowAsync<NotSupportedException>();
    }

    [Fact]
    public void Json_filter_DSL_over_classified_field_throws_NotSupportedException()
    {
        Action act = () => JsonFilterParser.Parse(typeof(GuardedEntity), """{"Secret":"x"}""");
        act.Should().Throw<NotSupportedException>();
    }

    [Theory]
    [InlineData("""{"Computed":"x"}""")]
    [InlineData("""{"Transient":"x"}""")]
    public void FilterSplitter_keeps_IgnoreStorage_and_NotMapped_fields_residual(string json)
    {
        var filter = JsonFilterParser.Parse(typeof(GuardedEntity), json);
        var split = FilterSplitter.Split(filter, FilterSupport.Full, typeof(GuardedEntity));

        split.Pushable.Should().BeNull();
        split.Residual.Should().NotBeNull();
    }

    [Theory]
    [InlineData("Secret")]
    [InlineData("-Secret")]
    [InlineData("Computed")]
    [InlineData("Transient")]
    public void SortSpecParser_strict_and_lenient_refuse_classified_and_unpersisted_fields(string sort)
    {
        Action strict = () => SortSpecParser.ParseStrict<GuardedEntity>(sort);
        strict.Should().Throw<NotSupportedException>();

        Action lenient = () => SortSpecParser.ParseLenient<GuardedEntity>(sort);
        lenient.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void SortBuilder_refuses_classified_and_unpersisted_fields()
    {
        Action classified = () => SortBuilder<GuardedEntity>.Build(o => o.OrderBy(x => x.Secret));
        classified.Should().Throw<NotSupportedException>();

        Action ignored = () => SortBuilder<GuardedEntity>.Build(o => o.OrderByDescending(x => x.Computed));
        ignored.Should().Throw<NotSupportedException>();

        Action notMapped = () => SortBuilder<GuardedEntity>.Build(o => o.OrderBy(x => x.Transient));
        notMapped.Should().Throw<NotSupportedException>();
    }

    [Fact]
    public void Keyset_refuses_classified_and_unpersisted_fields()
    {
        Action byClassifiedExpr = () => Keyset<GuardedEntity>.By(o => o.OrderBy(x => x.Secret));
        byClassifiedExpr.Should().Throw<NotSupportedException>();

        Action byClassifiedString = () => Keyset<GuardedEntity>.By("Secret");
        byClassifiedString.Should().Throw<NotSupportedException>();

        Action byIgnoredExpr = () => Keyset<GuardedEntity>.By(o => o.OrderBy(x => x.Computed));
        byIgnoredExpr.Should().Throw<NotSupportedException>();

        Action byNotMappedString = () => Keyset<GuardedEntity>.By("Transient");
        byNotMappedString.Should().Throw<NotSupportedException>();
    }

    [Theory]
    [InlineData(typeof(IndexedClassifiedEntity))]
    [InlineData(typeof(IndexedIgnoredEntity))]
    [InlineData(typeof(IndexedNotMappedEntity))]
    [InlineData(typeof(ClassIndexedClassifiedEntity))]
    public void Descriptor_indexes_and_MappingIndexCompiler_refuse_classified_and_unpersisted_fields(Type entityType)
    {
        Action metadata = () => _ = Koan.Data.Core.Model.EntityDescriptor.For(entityType).Indexes;
        metadata.Should().Throw<InvalidOperationException>();

        var convention = new MappingConvention(StorageAddress.From(entityType.Name), "Id", "Doc");
        var descriptor = MappingPlanCompiler.Convention("test", entityType, convention);
        Action compile = () => MappingPlanCompiler.Compile(descriptor);
        compile.Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData(typeof(LexicalClassifiedEntity))]
    [InlineData(typeof(LexicalIgnoredEntity))]
    [InlineData(typeof(LexicalNotMappedEntity))]
    public void LexicalMetadata_and_MappingLexicalCompiler_refuse_classified_and_unpersisted_fields(Type entityType)
    {
        Action metadata = () => LexicalMetadata.Get(entityType);
        metadata.Should().Throw<InvalidOperationException>();

        var convention = new MappingConvention(StorageAddress.From(entityType.Name), "Id", "Doc");
        var descriptor = MappingPlanCompiler.Convention("test", entityType, convention);
        Action compile = () => MappingPlanCompiler.Compile(descriptor);
        compile.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Embedding_and_VectorFilterableMetadata_exclude_classified_and_unpersisted_fields()
    {
        var convention = EmbeddingMetadata.Resolve<GuardedEntity>();
        convention.Properties.Should().Equal("Title");

        var allPublic = EmbeddingMetadata.Resolve<EmbeddedAllPublicEntity>();
        allPublic.Properties.Should().Equal("PublicTitle");

        var fullJson = EmbeddingMetadata.Resolve<EmbeddedFullJsonEntity>();
        var json = fullJson.BuildEmbeddingText(new EmbeddedFullJsonEntity());
        json.Should().Contain("Public");
        json.Should().NotContain("ClassifiedSecret").And.NotContain("IgnoredValue").And.NotContain("NotMappedValue");

        var facets = VectorFilterableMetadata.Extract(new GuardedEntity
        {
            Title = "Visible",
            Secret = "ClassifiedSecret",
            Computed = "IgnoredValue",
            Transient = "NotMappedValue"
        });
        facets.Should().ContainKey("Title");
        facets.Should().NotContainKey("Secret").And.NotContainKey("Computed").And.NotContainKey("Transient");
    }

    [Theory]
    [InlineData(typeof(EmbeddedExplicitClassifiedEntity))]
    [InlineData(typeof(EmbeddedTemplateClassifiedEntity))]
    public void Embedding_explicit_or_template_referencing_classified_field_throws_InvalidOperationException(Type entityType)
    {
        Action resolve = () => EmbeddingMetadata.Resolve(entityType);
        resolve.Should().Throw<InvalidOperationException>();
    }
}
