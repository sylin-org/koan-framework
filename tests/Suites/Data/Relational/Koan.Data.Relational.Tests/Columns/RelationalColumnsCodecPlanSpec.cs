using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// The Columns plan and the Document plan are two derivations of one Entity that never share an identity (DATA-0183,
/// 03a section 3.2): the Document plan keeps exactly Koan's key and document bindings, and a Columns plan is the only one
/// that carries a binding.
/// </summary>
public sealed class RelationalColumnsCodecPlanSpec
{
    [Fact]
    public void The_columns_plan_and_the_document_plan_never_share_an_identity()
    {
        var document = RelationalManagedMapping.Compile<Customer>(Source, StorageAddress.From(Table));
        var columns = Resolve<Customer>(CustomerCatalog()).Mapping!;

        columns.Id.Should().NotBe(document.Id);
    }

    [Fact]
    public void The_document_plan_keeps_exactly_the_key_and_the_document_and_carries_no_binding()
    {
        var document = RelationalManagedMapping.Compile<Customer>(Source, StorageAddress.From(Table));

        document.Bindings.Where(static binding => binding.Descriptor.Authority == MappingAuthority.Canonical)
            .Select(static binding => binding.Id)
            .Should().Equal("Key:Id->Id", "Object:$->Json");
        document.Bindings.Where(static binding => binding.Descriptor.Authority != MappingAuthority.Canonical)
            .Should().OnlyContain(static binding => binding.Id.StartsWith("Derived:", StringComparison.Ordinal));
        new SpecPlan<Customer, string>(document).Columns.Should().BeNull();
    }

    [Fact]
    public void A_bound_columns_plan_carries_its_binding_once()
    {
        var resolution = Resolve<Customer>(CustomerCatalog());
        var plan = new SpecPlan<Customer, string>(resolution.Mapping!);

        plan.AttachColumns(resolution.Binding!);
        var again = () => plan.AttachColumns(resolution.Binding!);

        plan.Columns.Should().BeSameAs(resolution.Binding);
        again.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_collection_held_in_a_json_column_mints_no_derived_bindings()
    {
        var columns = Resolve<Customer>(CustomerCatalog()).Mapping!;

        columns.Bindings.Should().ContainSingle(binding => binding.LogicalPath.Segments.Count > 0 &&
                                                           binding.LogicalPath.Segments[0] == nameof(Customer.Tags))
            .Which.Id.Should().Be("Object:Tags->tags");
        columns.Bindings.Should().OnlyContain(static binding => binding.Descriptor.Authority == MappingAuthority.Canonical);
    }

    [Fact]
    public void Codec_ids_are_physical_decisions_of_the_columns_plan()
    {
        var resolution = Resolve<Customer>(CustomerCatalog());

        resolution.Mapping!.Bindings.Single(binding => binding.LogicalPath.Leaf == nameof(Customer.Tier))
            .Descriptor.Codec!.Id.Should().Be("koan.relational.columns.enum-integer.v1");
        resolution.Properties.Single(property => property.Property == nameof(Customer.DisplayName)).Encoding
            .Should().Be("driver");
    }

    private static RelationalTableShape CustomerCatalog() => Catalog(["id"],
        Column("id", RelationalColumnFamily.Text, nullable: false),
        Column("display_name", RelationalColumnFamily.Text),
        Column("tier", RelationalColumnFamily.Integer, nullable: false),
        Column("tags", RelationalColumnFamily.Json));

    public enum Level
    {
        Bronze = 0,
        Gold = 1
    }

    public sealed class Customer : Entity
    {
        public string DisplayName { get; set; } = "";
        public Level Tier { get; set; }
        public List<string> Tags { get; set; } = [];
    }
}
