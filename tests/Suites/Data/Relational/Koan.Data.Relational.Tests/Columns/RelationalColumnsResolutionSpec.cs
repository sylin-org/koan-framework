using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Xunit;
using static Koan.Data.Relational.Tests.Columns.ColumnsSpecSupport;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// The Columns binder (DATA-0183, 03a section 6) against fake catalogs: name tiers, declared columns, prior names, key
/// rules and refusals B7-B16, Strict promotion, and the two modes. Each fact is one binding decision; a binder that
/// misbinds or silently drops a property turns it red.
/// </summary>
public sealed class RelationalColumnsResolutionSpec
{
    [Fact]
    public void Each_tier_binds_and_names_its_rule()
    {
        var resolution = Resolve<Tiered>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text, nullable: false),
            Column("Exact", RelationalColumnFamily.Text),
            Column("CASED", RelationalColumnFamily.Text),
            Column("display_name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().NotBeNull();
        Rule(resolution, nameof(Tiered.Exact)).Should().Be((SchemaBindingState.Bound, "Exact", "exact"));
        Rule(resolution, nameof(Tiered.Cased)).Should().Be((SchemaBindingState.Bound, "CASED", "case"));
        Rule(resolution, nameof(Tiered.DisplayName)).Should().Be((SchemaBindingState.Bound, "display_name", "fold"));
        resolution.Mapping!.Bindings.Select(static binding => binding.PhysicalPath.Name)
            .Should().BeEquivalentTo(new[] { "Id", "Exact", "CASED", "display_name" });
    }

    [Fact]
    public void The_first_tier_with_a_candidate_decides_and_two_candidates_are_ambiguous()
    {
        // Exact wins over the fold even though the fold also matches.
        var exact = Resolve<Tiered>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("Exact", RelationalColumnFamily.Text),
            Column("Cased", RelationalColumnFamily.Text),
            Column("CA_SED", RelationalColumnFamily.Text),
            Column("DisplayName", RelationalColumnFamily.Text)));
        Rule(exact, nameof(Tiered.Cased)).Should().Be((SchemaBindingState.Bound, "Cased", "exact"));

        var ambiguous = Resolve<Tiered>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("Exact", RelationalColumnFamily.Text),
            Column("Cased", RelationalColumnFamily.Text),
            Column("display_name", RelationalColumnFamily.Text),
            Column("DISPLAY NAME", RelationalColumnFamily.Text)));
        ambiguous.Mapping.Should().BeNull();
        ambiguous.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.AmbiguousColumn)
            .Which.Detail.Should().Contain("display_name").And.Contain("DISPLAY NAME");
    }

    [Fact]
    public void A_declared_column_binds_case_insensitively_and_never_falls_back_to_the_name()
    {
        var declared = Resolve<Declared>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("bal_cents", RelationalColumnFamily.Integer)));
        Rule(declared, nameof(Declared.Balance)).Should().Be((SchemaBindingState.Bound, "bal_cents", "declared"));

        // The property's own name is present, but a declaration that misses is a refusal, not a fallback.
        var missing = Resolve<Declared>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("Balance", RelationalColumnFamily.Integer)));
        missing.Mapping.Should().BeNull();
        missing.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.DeclaredColumnAbsent)
            .Which.Detail.Should().Contain("BAL_CENTS");
    }

    [Fact]
    public void A_prior_name_binds_by_alias_and_the_canonical_name_wins_when_both_exist()
    {
        var aliased = Resolve<Article>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("old_title", RelationalColumnFamily.Text)));
        Rule(aliased, nameof(Article.Title)).Should().Be((SchemaBindingState.BoundByAlias, "old_title", "renamed-from"));
        aliased.Findings.Should().Contain(finding =>
            finding.Code == SchemaInvestigationCodes.RenamedFrom && finding.Severity == SchemaFindingSeverity.Info);

        var both = Resolve<Article>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("old_title", RelationalColumnFamily.Text),
            Column("title", RelationalColumnFamily.Text)));
        Rule(both, nameof(Article.Title)).Should().Be((SchemaBindingState.Bound, "title", "case"));
        both.Columns.Single(column => column.Name == "old_title").BoundTo.Should().BeNull();
    }

    [Fact]
    public void The_key_binds_declared_then_by_name_then_by_entity_fold_then_by_primary_key()
    {
        Rule(Resolve<DeclaredKey>(Catalog(["cust_no"],
                Column("cust_no", RelationalColumnFamily.Integer, nullable: false),
                Column("Name", RelationalColumnFamily.Text))), nameof(DeclaredKey.Id))
            .Should().Be((SchemaBindingState.Bound, "cust_no", "declared"));

        Rule(Resolve<Customer>(Catalog(["ID"],
                Column("ID", RelationalColumnFamily.Integer, nullable: false),
                Column("Name", RelationalColumnFamily.Text))), nameof(Customer.Id))
            .Should().Be((SchemaBindingState.Bound, "ID", "case"));

        Rule(Resolve<Customer>(Catalog(["customer_id"],
                Column("customer_id", RelationalColumnFamily.Integer, nullable: false),
                Column("Name", RelationalColumnFamily.Text))), nameof(Customer.Id))
            .Should().Be((SchemaBindingState.Bound, "customer_id", "fold"));

        var byPrimaryKey = Resolve<Customer>(Catalog(["pk"],
            Column("pk", RelationalColumnFamily.Integer, nullable: false),
            Column("Name", RelationalColumnFamily.Text)));
        Rule(byPrimaryKey, nameof(Customer.Id)).Should().Be((SchemaBindingState.Bound, "pk", "primary-key"));
        byPrimaryKey.Mapping!.Identity.Parts.Single().PhysicalPath.Name.Should().Be("pk");
    }

    [Fact]
    public void Key_refusals_name_the_table_the_key_and_the_correction()
    {
        Codes(Resolve<Customer>(Catalog([], Column("Id", RelationalColumnFamily.Integer), Column("Name", RelationalColumnFamily.Text))))
            .Should().Contain(SchemaInvestigationCodes.NoPrimaryKey);
        Codes(Resolve<Customer>(Catalog(["Id", "Name"], Column("Id", RelationalColumnFamily.Integer), Column("Name", RelationalColumnFamily.Text))))
            .Should().Contain(SchemaInvestigationCodes.CompositeKey);
        Codes(Resolve<DeclaredKey>(Catalog(["Id"], Column("Id", RelationalColumnFamily.Integer), Column("Name", RelationalColumnFamily.Text))))
            .Should().Contain(SchemaInvestigationCodes.KeyUnresolved);

        var notPrimary = Resolve<Customer>(Catalog(["legacy_key"],
            Column("Id", RelationalColumnFamily.Integer),
            Column("legacy_key", RelationalColumnFamily.Integer),
            Column("Name", RelationalColumnFamily.Text)));
        notPrimary.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.KeyNotPrimary)
            .Which.Correction.Should().Contain("[Column(\"legacy_key\")]");

        Codes(Resolve<Customer>(Catalog(["Id"], Column("Id", RelationalColumnFamily.Text), Column("Name", RelationalColumnFamily.Text))))
            .Should().Contain(SchemaInvestigationCodes.KeyTypeMismatch);
        Codes(Resolve<TextKeyed>(Catalog(["Id"], Column("Id", RelationalColumnFamily.Text, generated: true), Column("Name", RelationalColumnFamily.Text))))
            .Should().Contain(SchemaInvestigationCodes.GeneratedKeyType);
    }

    [Fact]
    public void A_store_generated_integral_key_binds_as_provider_generated()
    {
        var resolution = Resolve<Customer>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Integer, nullable: false, generated: true),
            Column("Name", RelationalColumnFamily.Text)));

        var binding = resolution.Binding!;
        binding.KeyGenerated.Should().BeTrue();
        binding.KeyIntegral.Should().BeTrue();
        resolution.Mapping!.Identity.IsGenerated.Should().BeTrue();
    }

    [Fact]
    public void An_unresolved_property_names_its_tries_and_the_nearest_unclaimed_columns()
    {
        var resolution = Resolve<Customer>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Integer),
            Column("nme", RelationalColumnFamily.Text),
            Column("region", RelationalColumnFamily.Text)));

        var finding = resolution.Findings.Should().ContainSingle(item => item.Code == SchemaInvestigationCodes.UnresolvedProperty).Subject;
        finding.Subject.Should().Be(nameof(Customer.Name));
        finding.Detail.Should().Contain("fold 'name'");
        finding.Correction.Should().Contain("nearest: nme").And.Contain("[NotMapped]");
        Rule(resolution, nameof(Customer.Name)).State.Should().Be(SchemaBindingState.Unbound);
    }

    [Fact]
    public void Two_properties_declaring_one_column_are_refused()
    {
        var resolution = Resolve<Twice>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("label", RelationalColumnFamily.Text)));

        resolution.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.DuplicateColumn)
            .Which.Detail.Should().Contain(nameof(Twice.First)).And.Contain(nameof(Twice.Second));
    }

    [Fact]
    public void A_property_without_a_setter_is_not_persisted_and_is_not_refused()
    {
        var resolution = Resolve<Computed>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Text),
            Column("Name", RelationalColumnFamily.Text)));

        resolution.Mapping.Should().NotBeNull();
        Rule(resolution, nameof(Computed.Shout)).State.Should().Be(SchemaBindingState.NotPersisted);
        resolution.Mapping!.Bindings.Should().NotContain(binding => binding.LogicalPath.Leaf == nameof(Computed.Shout));
    }

    [Fact]
    public void Unmapped_columns_are_reported_and_a_required_one_refuses_inserts()
    {
        var resolution = Resolve<Customer>(Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Integer),
            Column("Name", RelationalColumnFamily.Text),
            Column("legacy_flag", RelationalColumnFamily.Integer, nullable: true),
            Column("region", RelationalColumnFamily.Text, nullable: false, hasDefault: false)));

        var binding = resolution.Binding!;
        binding.UnmappedColumns.Should().Equal("legacy_flag", "region");
        binding.RequiredUnmapped.Should().Equal("region");
        binding.InsertsRefused.Should().BeTrue();
        resolution.Findings.Count(finding => finding.Code == SchemaInvestigationCodes.ColumnUnmapped).Should().Be(2);
        resolution.Columns.Single(column => column.Name == "legacy_flag").SuggestedProperty
            .Should().Be("public int? LegacyFlag { get; set; }", "an INTEGER column suggests int (05 section 4)");
    }

    [Fact]
    public void Strict_matching_promotes_nullable_mismatch_to_a_refusal()
    {
        var catalog = Catalog(["Id"],
            Column("Id", RelationalColumnFamily.Integer),
            Column("Name", RelationalColumnFamily.Text),
            Column("Visits", RelationalColumnFamily.Integer, nullable: true));

        var relaxed = Resolve<Counted>(catalog);
        relaxed.Mapping.Should().NotBeNull();
        relaxed.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.NullableMismatch)
            .Which.Severity.Should().Be(SchemaFindingSeverity.Warning);

        var strict = Resolve<Counted>(catalog, matching: RelationalSchemaMatchingMode.Strict);
        strict.Mapping.Should().BeNull();
        strict.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.NullableMismatch)
            .Which.Severity.Should().Be(SchemaFindingSeverity.Refusal);
    }

    [Fact]
    public void Report_mode_collects_every_refusal_and_bind_mode_throws_them_with_their_codes()
    {
        var catalog = Catalog([], Column("Id", RelationalColumnFamily.Integer), Column("nme", RelationalColumnFamily.Text));

        var report = Resolve<Customer>(catalog);
        report.Mapping.Should().BeNull();
        report.Binding.Should().BeNull();
        Codes(report).Should().Contain(new[] { SchemaInvestigationCodes.NoPrimaryKey, SchemaInvestigationCodes.UnresolvedProperty });

        var bind = () => Resolve<Customer>(catalog, reportMode: false);
        var thrown = bind.Should().Throw<SchemaMismatchException>().Which;
        thrown.Findings.Select(static finding => finding.Code)
            .Should().Contain(new[] { SchemaInvestigationCodes.NoPrimaryKey, SchemaInvestigationCodes.UnresolvedProperty });
        thrown.Findings.Should().OnlyContain(static finding => finding.Corrective && finding.Kind == RelationalSchemaFindingKind.Drift);
        thrown.DdlAllowed.Should().BeFalse();
    }

    [Fact]
    public void An_absent_table_is_refused_naming_entity_source_and_correction()
    {
        var bind = () => Resolve<Customer>(catalog: null, reportMode: false);

        bind.Should().Throw<SchemaMismatchException>()
            .Which.Findings.Should().ContainSingle(finding => finding.Code == SchemaInvestigationCodes.TableAbsent)
            .Which.Detail.Should().Contain(nameof(Customer)).And.Contain($"'{Source}'").And.Contain("Create the table");
    }

    private static (SchemaBindingState State, string? Column, string? Rule) Rule(RelationalColumnsResolution resolution, string property)
    {
        var binding = resolution.Properties.Single(item => item.Property == property);
        return (binding.State, binding.Column, binding.Rule);
    }

    private static IReadOnlyList<string> Codes(RelationalColumnsResolution resolution) =>
        resolution.Findings.Where(static finding => finding.Severity == SchemaFindingSeverity.Refusal)
            .Select(static finding => finding.Code).ToArray();

    public sealed class Tiered : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Exact { get; set; } = "";
        public string Cased { get; set; } = "";
        public string DisplayName { get; set; } = "";
    }

    public sealed class Declared : IEntity<string>
    {
        public string Id { get; set; } = "";
        [Column("BAL_CENTS")] public long Balance { get; set; }
    }

    public sealed class Article : Entity
    {
        [RenamedFrom("old_title")] public string Title { get; set; } = "";
    }

    public sealed class DeclaredKey : IEntity<long>
    {
        [Column("cust_no")] public long Id { get; set; }
        public string Name { get; set; } = "";
    }

    public sealed class Customer : IEntity<long>
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
    }

    public sealed class TextKeyed : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
    }

    public sealed class Twice : IEntity<string>
    {
        public string Id { get; set; } = "";
        [Column("label")] public string First { get; set; } = "";
        [Column("label")] public string Second { get; set; } = "";
    }

    public sealed class Computed : IEntity<string>
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Shout => Name.ToUpperInvariant();
    }

    public sealed class Counted : IEntity<long>
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public int Visits { get; set; }
    }
}
