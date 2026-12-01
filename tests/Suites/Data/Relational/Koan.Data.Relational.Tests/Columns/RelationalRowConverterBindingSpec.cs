using AwesomeAssertions;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// The row converter binding (DATA-0183, 03a section 9, R18): claimed properties leave the column binder and are reported
/// Converted, the converter's columns resolve in catalog spelling, refusals B30-B34, the F6 query refusal, and the plan
/// guard overload that accepts exactly the converter's write bindings (03b section M).
/// </summary>
public sealed class RelationalRowConverterBindingSpec
{
    private const string UnknownBinding = "The command references an unknown binding.";

    [Fact]
    public void A_converter_binds_its_columns_in_catalog_spelling_and_its_claimed_property_is_converted_not_bound()
    {
        var resolution = Resolve<Person>(PersonCatalog());

        resolution.Mapping.Should().NotBeNull();
        var bound = resolution.Binding!;
        var converter = bound.Converter!;
        converter.ConverterType.Should().Be(typeof(PersonRow));
        converter.ReadColumns.Should().Equal("First_Name", "last_name");
        converter.WriteColumns.Should().Equal("First_Name", "last_name");
        bound.ClaimedProperties.Should().BeEquivalentTo(new[] { nameof(Person.FullName) });

        resolution.Mapping!.Bindings.Should().NotContain(binding => binding.LogicalPath.Segments.Count > 0 &&
                                                                    binding.LogicalPath.Segments[0] == nameof(Person.FullName));
        var full = resolution.Properties.Single(property => property.Property == nameof(Person.FullName));
        full.State.Should().Be(SchemaBindingState.Converted);
        full.Rule.Should().Be(RelationalColumnNames.RuleConverter);
        full.Column.Should().BeNull();

        bound.UnmappedColumns.Should().BeEmpty("both converter lists are claimed (R14)");
        resolution.Findings.Should().NotContain(finding => finding.Code == SchemaInvestigationCodes.ColumnUnmapped);
        resolution.Columns.Single(column => column.Name == "First_Name").BoundTo.Should().Be(nameof(PersonRow));
        resolution.Columns.Single(column => column.Name == "email").BoundTo.Should().Be(nameof(Person.Email));
    }

    [Fact]
    public void A_bound_plan_reads_the_claimed_property_through_the_converter_and_writes_its_columns()
    {
        var (plan, _) = Plan();

        plan.Roots.Should().Contain(new[] { "First_Name", "last_name" });
        var person = plan.Hydrate(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = "p-1",
            ["email"] = "ada@example.test",
            ["First_Name"] = "Ada",
            ["last_name"] = "Lovelace"
        });
        person.FullName.Should().Be("Ada Lovelace");
        person.Email.Should().Be("ada@example.test");

        var insert = plan.Commands.Insert(new Person { Id = "p-2", Email = "grace@example.test", FullName = "Grace Hopper" });
        insert.Values.Where(static value => value.Binding.BindingId.StartsWith("Converter:", StringComparison.Ordinal))
            .Select(static value => (value.Binding.BindingId, value.Value))
            .Should().Equal(("Converter:First_Name", (object?)"Grace"), ("Converter:last_name", (object?)"Hopper"));
    }

    [Fact]
    public void The_plan_guard_overload_accepts_the_converter_bindings_and_still_rejects_an_unknown_one()
    {
        var (plan, transform) = Plan();
        var insert = plan.Commands.Insert(new Person { Id = "p-3", Email = "x@example.test", FullName = "Alan Turing" });

        var accepted = () => RelationalPlanGuard.Validate(plan.Mapping, insert, transform.BindingIds);
        accepted.Should().NotThrow();

        var withoutOverload = () => RelationalPlanGuard.Validate(plan.Mapping, insert);
        withoutOverload.Should().Throw<MappingValueException>().Which.Correction.Should().Be(UnknownBinding);

        var ghost = Forge(insert, new RelationalPathBinding("Column:Ghost->ghost", MappingPath.Of("Ghost"),
            new PhysicalPath("ghost"), MappingValueShape.Scalar, typeof(string), RelationalColumnNames.EncodingDriver,
            IsIdentity: false));
        var unknown = () => RelationalPlanGuard.Validate(plan.Mapping, ghost, transform.BindingIds);
        unknown.Should().Throw<MappingValueException>().Which.Correction.Should().Be(UnknownBinding,
            "the overload skips only the converter's own write bindings");

        var unreceipted = Forge(insert, new RelationalPathBinding("Converter:extra", MappingPath.Of("extra"),
            new PhysicalPath("extra"), MappingValueShape.Scalar, typeof(object), "converter:spec", IsIdentity: false));
        var extended = new HashSet<string>(transform.BindingIds, StringComparer.Ordinal) { "Converter:extra" };
        var omitted = () => RelationalPlanGuard.Validate(plan.Mapping, unreceipted, extended);
        omitted.Should().Throw<MappingValueException>()
            .Which.Correction.Should().Be("The command receipt omits a physical binding used by execution.");
    }

    [Fact]
    public void A_filter_sort_or_aggregate_over_a_claimed_property_is_refused_with_F6()
    {
        var binding = Resolve<Person>(PersonCatalog()).Binding!;

        var refusal = binding.RefuseField(FieldPath.Of(nameof(Person.FullName)));

        refusal.Should().StartWith(SchemaInvestigationCodes.ConverterClaimedQuery)
            .And.Contain($"{nameof(Person)}.{nameof(Person.FullName)}")
            .And.Contain(nameof(PersonRow))
            .And.Contain("Koan never loads the table");
        binding.RefuseField(FieldPath.Of(nameof(Person.FullName), "Length")).Should().Be(refusal);
        binding.RefuseMember(nameof(Person.FullName)).Should().Be(refusal);
        binding.RefuseField(FieldPath.Of(nameof(Person.Email))).Should().BeNull();
        binding.RefuseMember(nameof(Person.Email)).Should().BeNull();
    }

    [Fact]
    public void B30_a_converter_of_another_entity_is_refused()
    {
        var resolution = Resolve<Stranger>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("email", RelationalColumnFamily.Text),
            Column("first_name", RelationalColumnFamily.Text),
            Column("last_name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().BeNull();
        resolution.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.ConverterTypeInvalid)
            .Which.Detail.Should().Contain(nameof(PersonRow)).And.Contain($"EntityRowConverter<{nameof(Stranger)}>");
    }

    [Fact]
    public void B31_a_claimed_name_that_is_not_a_persisted_property_is_refused()
    {
        var resolution = Resolve<Haunted>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("email", RelationalColumnFamily.Text),
            Column("first_name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().BeNull();
        var finding = resolution.Findings.Should()
            .ContainSingle(item => item.Code == SchemaInvestigationCodes.ConverterPropertyUnknown).Subject;
        finding.Subject.Should().Be("Nickname");
        finding.Detail.Should().Contain(nameof(GhostRow)).And.Contain("'Nickname'");
    }

    [Fact]
    public void B32_a_declared_column_the_table_does_not_have_is_refused()
    {
        var resolution = Resolve<Person>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("email", RelationalColumnFamily.Text),
            Column("first_name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().BeNull();
        resolution.Findings.Where(finding => finding.Code == SchemaInvestigationCodes.ConverterColumnAbsent)
            .Should().NotBeEmpty()
            .And.OnlyContain(finding => finding.Subject == "last_name" && finding.Detail.Contains("'last_name'"));
    }

    [Fact]
    public void B33_a_converter_column_also_bound_to_the_key_or_a_property_is_refused_naming_its_holder()
    {
        var resolution = Resolve<Clash>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("email", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().BeNull();
        var claimed = resolution.Findings.Where(finding => finding.Code == SchemaInvestigationCodes.ConverterColumnClaimed)
            .ToDictionary(static finding => finding.Subject);
        claimed.Keys.Should().BeEquivalentTo(new[] { "id", "email" });
        claimed["email"].Detail.Should().Contain($"{nameof(Clash)}.{nameof(Clash.Email)}");
        claimed["email"].Correction.Should().Be($"Mark {nameof(Clash.Email)} [NotMapped] or drop the column from the converter.");
        claimed["id"].Detail.Should().Contain($"{nameof(Clash)}.Id");
    }

    [Fact]
    public void B34_a_write_column_the_store_computes_or_generates_is_refused()
    {
        var resolution = Resolve<Person>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("email", RelationalColumnFamily.Text),
            Column("first_name", RelationalColumnFamily.Text),
            Column("last_name", RelationalColumnFamily.Text, generated: true)));

        resolution.Mapping.Should().BeNull();
        resolution.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.ConverterColumnComputed)
            .Which.Subject.Should().Be("last_name");
    }

    [Fact]
    public void A_required_column_the_converter_only_reads_still_fences_inserts_and_a_write_column_counts_as_writable()
    {
        var resolution = Resolve<Audited>(Catalog(["id"],
            Column("id", RelationalColumnFamily.Text, nullable: false),
            Column("stamp", RelationalColumnFamily.Text, nullable: false, hasDefault: false),
            Column("note", RelationalColumnFamily.Text, nullable: false, hasDefault: false)));

        var binding = resolution.Binding!;
        binding.UnmappedColumns.Should().BeEmpty();
        binding.RequiredUnmapped.Should().Equal("stamp");
        binding.InsertsRefused.Should().BeTrue();
        binding.HasWritableColumn.Should().BeTrue("the converter writes note (R15a)");
    }

    private static (SpecPlan<Person, string> Plan, RelationalRowTransform<Person> Transform) Plan()
    {
        var resolution = Resolve<Person>(PersonCatalog());
        var plan = new SpecPlan<Person, string>(resolution.Mapping!);
        plan.AttachColumns(resolution.Binding!);
        var transform = RelationalRowTransform<Person>.From(resolution.Binding!.Converter!, plan.Mapping.Id);
        plan.AttachRowTransform(transform);
        return (plan, transform);
    }

    // ColumnsSpecSupport.Resolve with the cast test the generic repository supplies (03a section 9 step 2): it shadows the
    // shared helper so every spec here binds as production does.
    private static RelationalColumnsResolution Resolve<TEntity>(RelationalTableShape catalog) where TEntity : class
    {
        var key = RelationalColumnsMapping.KeyPropertyOf(typeof(TEntity))
                  ?? throw new InvalidOperationException($"{typeof(TEntity).Name} needs a key for this spec.");
        return RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
            typeof(TEntity),
            key.PropertyType,
            Source,
            StorageAddress.From(Table),
            catalog,
            RelationalForeignValueRules.Default,
            JsonTextQueryable: false,
            new DataScopePlan(ScopePlan.Empty).For(typeof(TEntity)),
            RelationalSchemaMatchingMode.Relaxed,
            ReportMode: true)
        {
            Provider = Provider,
            Table = new RelationalTableDefinition("main", Table, [], []),
            Container = Table,
            AcceptsConverter = static converter => converter is EntityRowConverter<TEntity>
        });
    }

    private static RelationalCommandPlan Forge(RelationalCommandPlan command, RelationalPathBinding extra) =>
        new(command.Operation, command.Container, [.. command.Values, new RelationalValue(extra, "x")], command.Identity,
            command.Conditions, command.Reads, command.Filters, command.Orders, command.Query, command.Receipt);

    // The converter declares lower-case names; the catalog spells one of them differently (resolved by T2).
    private static RelationalTableShape PersonCatalog() => Catalog(["id"],
        Column("id", RelationalColumnFamily.Text, nullable: false),
        Column("email", RelationalColumnFamily.Text),
        Column("First_Name", RelationalColumnFamily.Text),
        Column("last_name", RelationalColumnFamily.Text));

    [RowConverter<PersonRow>]
    public sealed class Person : Entity
    {
        public string Email { get; set; } = "";
        public string FullName { get; set; } = "";
    }

    public sealed class PersonRow : EntityRowConverter<Person>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns => ["first_name", "last_name"];
        public static IReadOnlyList<string> WriteColumns => ["first_name", "last_name"];
        public static IReadOnlyList<string> ClaimedProperties => [nameof(Person.FullName)];

        public override void Read(IReadOnlyDictionary<string, object?> row, Person entity) =>
            entity.FullName = $"{row["first_name"]} {row["last_name"]}".Trim();

        public override void Write(Person entity, IDictionary<string, object?> row)
        {
            var parts = entity.FullName.Split(' ', 2);
            row["first_name"] = parts[0];
            row["last_name"] = parts.Length > 1 ? parts[1] : "";
        }
    }

    [RowConverter<PersonRow>]
    public sealed class Stranger : Entity
    {
        public string Email { get; set; } = "";
        public string FullName { get; set; } = "";
    }

    [RowConverter<GhostRow>]
    public sealed class Haunted : Entity
    {
        public string Email { get; set; } = "";
    }

    public sealed class GhostRow : EntityRowConverter<Haunted>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns => ["first_name"];
        public static IReadOnlyList<string> WriteColumns => [];
        public static IReadOnlyList<string> ClaimedProperties => ["Nickname"];

        public override void Read(IReadOnlyDictionary<string, object?> row, Haunted entity)
        {
        }

        public override void Write(Haunted entity, IDictionary<string, object?> row)
        {
        }
    }

    [RowConverter<ClashRow>]
    public sealed class Clash : Entity
    {
        public string Email { get; set; } = "";
        public string Display { get; set; } = "";
    }

    public sealed class ClashRow : EntityRowConverter<Clash>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns => ["email", "id"];
        public static IReadOnlyList<string> WriteColumns => [];
        public static IReadOnlyList<string> ClaimedProperties => [nameof(Clash.Display)];

        public override void Read(IReadOnlyDictionary<string, object?> row, Clash entity) =>
            entity.Display = $"{row["email"]}";

        public override void Write(Clash entity, IDictionary<string, object?> row)
        {
        }
    }

    [RowConverter<AuditRow>]
    public sealed class Audited : Entity
    {
        public string Summary { get; set; } = "";
    }

    public sealed class AuditRow : EntityRowConverter<Audited>, IRowConverterColumns
    {
        public static IReadOnlyList<string> ReadColumns => ["stamp", "note"];
        public static IReadOnlyList<string> WriteColumns => ["note"];
        public static IReadOnlyList<string> ClaimedProperties => [nameof(Audited.Summary)];

        public override void Read(IReadOnlyDictionary<string, object?> row, Audited entity) =>
            entity.Summary = $"{row["stamp"]}: {row["note"]}";

        public override void Write(Audited entity, IDictionary<string, object?> row) =>
            row["note"] = entity.Summary;
    }
}
