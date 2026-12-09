using System.Reflection;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Mapping;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

public sealed class EntityDescriptorStoredAndConverterFoldSpec
{
    public enum StatusKind
    {
        [StoredValue("DR")] Draft = 1,
        [StoredValue("PB")] Published = 2,
    }

    public sealed class SampleRowConverter : EntityRowConverter<ConvertedEntity>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns => ["raw_name"];
        public static IReadOnlyList<string> WriteColumns => ["raw_name"];
        public static IReadOnlyList<string> ClaimedProperties => [nameof(ConvertedEntity.Display)];

        public override void Read(IReadOnlyDictionary<string, object?> row, ConvertedEntity entity)
        {
            entity.Display = Convert.ToString(row["raw_name"]) ?? "";
        }

        public override void Write(ConvertedEntity entity, IDictionary<string, object?> row) =>
            row["raw_name"] = entity.Display;
    }

    [RowConverter<SampleRowConverter>]
    public class ConvertedEntity : Entity
    {
        public string Display { get; set; } = "";

        [Stored(True = "Y", False = "N", Fallback = "N")]
        public bool Active { get; set; }

        public StatusKind Status { get; set; }
    }

    public sealed class DerivedFromConverted : ConvertedEntity
    {
        public string Extra { get; set; } = "";
    }

    [Fact]
    public void RowConverter_attribute_folds_into_Policy_on_owner_only_and_not_inherited()
    {
        var generated = EntityDescriptor.For<ConvertedEntity>();
        var reflected = EntityDescriptor.Reflect(typeof(ConvertedEntity));

        generated.Policy.RowConverter.Should().NotBeNull();
        generated.Policy.RowConverter!.ConverterType.Should().Be(typeof(SampleRowConverter));
        reflected.Policy.RowConverter.Should().NotBeNull();
        reflected.Policy.RowConverter!.ConverterType.Should().Be(typeof(SampleRowConverter));

        var derived = EntityDescriptor.For<DerivedFromConverted>();
        derived.Policy.RowConverter.Should().BeNull("storage policy attributes like [RowConverter] are never inherited");
    }

    [Fact]
    public void Stored_attribute_and_enum_StoredValue_codes_fold_into_EntityMember_equally_across_builds()
    {
        var generated = EntityDescriptor.For<ConvertedEntity>();
        var reflected = EntityDescriptor.Reflect(typeof(ConvertedEntity));

        var genActive = generated.Member(nameof(ConvertedEntity.Active))!.Stored;
        var refActive = reflected.Member(nameof(ConvertedEntity.Active))!.Stored;
        genActive.Should().NotBeNull();
        genActive!.Attribute.Should().NotBeNull();
        genActive.Attribute!.True.Should().Be("Y");
        genActive.Attribute.False.Should().Be("N");
        genActive.Attribute.Fallback.Should().Be("N");
        refActive!.Attribute!.True.Should().Be("Y");

        var genStatus = generated.Member(nameof(ConvertedEntity.Status))!.Stored;
        var refStatus = reflected.Member(nameof(ConvertedEntity.Status))!.Stored;
        genStatus.Should().NotBeNull();
        genStatus!.Codes.Should().HaveCount(2);
        genStatus.Codes.Select(static c => (c.Name, c.Code))
            .Should().BeEquivalentTo([("Draft", "DR"), ("Published", "PB")]);
        refStatus!.Codes.Select(static c => (c.Name, c.Code))
            .Should().BeEquivalentTo(genStatus.Codes.Select(static c => (c.Name, c.Code)));
    }
}
