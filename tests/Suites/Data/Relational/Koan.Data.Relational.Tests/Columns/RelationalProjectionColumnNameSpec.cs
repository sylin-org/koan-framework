using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;
using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Data.Relational.Tests.Columns;

/// <summary>
/// Ruling Q1 (DATA-0183): on the Document layout, a <c>[Column]</c> names the column a store projects out of the
/// document, through the same resolver Classification and Vector read; the projection still reads the document path.
/// Only stores with persisted computed columns build one.
/// </summary>
public sealed class RelationalProjectionColumnNameSpec
{
    [Fact]
    public void A_declared_column_names_the_projection_and_an_undeclared_one_keeps_the_property_name()
    {
        using var provider = Host();
        var mapping = provider.GetRequiredService<IDataMappingPlans>().GetOrAdd<Named>(
            "Legacy", new MappingConvention(StorageAddress.From("main", "NAMED"), "Id", "Json"));

        var plan = new RelationalSchemaOrchestrator(Hosts.Production()).Plan(
            mapping, new ProjectingFeatures(), new RelationalSchemaPolicy { DefaultSchema = "main" });

        var projected = plan.Table.Columns.Where(static column => column.IsProjected).ToDictionary(static column => column.Name);
        projected.Keys.Should().BeEquivalentTo(new[] { "cust_nm", nameof(Named.Rank) });
        projected["cust_nm"].ProjectedFrom.Should().Be(new PhysicalPath("Json", nameof(Named.CustomerName)));
        projected[nameof(Named.Rank)].ProjectedFrom.Should().Be(new PhysicalPath("Json", nameof(Named.Rank)));
    }

    [Fact]
    public void Managed_scope_fields_are_projected_when_the_dialect_both_projects_columns_and_indexes_managed_fields()
    {
        using var provider = Host();
        var mapping = provider.GetRequiredService<IDataMappingPlans>().GetOrAdd<Named>(
            "Legacy", new MappingConvention(StorageAddress.From("main", "NAMED"), "Id", "Json"));
        var scope = provider.GetRequiredService<DataScopePlan>();

        var withManaged = new RelationalSchemaOrchestrator(Hosts.Production(), scope).Plan(
            mapping, new ProjectingManagedFeatures(), new RelationalSchemaPolicy { DefaultSchema = "main" });
        var withoutManaged = new RelationalSchemaOrchestrator(Hosts.Production(), scope).Plan(
            mapping, new ProjectingFeatures(), new RelationalSchemaPolicy { DefaultSchema = "main" });

        var withProjected = withManaged.Table.Columns.Where(static c => c.IsProjected).ToDictionary(static c => c.Name);
        withProjected.Keys.Should().Contain("__koan_tenant");
        withProjected["__koan_tenant"].ProjectedFrom.Should().Be(new PhysicalPath("Json", "__koan_tenant"));

        withoutManaged.Table.Columns.Where(static c => c.IsProjected).Select(static c => c.Name)
            .Should().NotContain("__koan_tenant");
    }

    [Fact]
    public void MaxDepth_one_dialects_compile_non_projected_shadow_columns_for_scalars_and_scope_fields()
    {
        using var provider = Host();
        var mapping = provider.GetRequiredService<IDataMappingPlans>().GetOrAdd<IndexedNamed>(
            "Legacy", new MappingConvention(StorageAddress.From("main", "NAMED_SHADOW"), "Id", "Json"));
        var scope = provider.GetRequiredService<DataScopePlan>();

        var plan = new RelationalSchemaOrchestrator(Hosts.Production(), scope).Plan(
            mapping, new ShadowFeatures(), new RelationalSchemaPolicy { DefaultSchema = "main" });

        plan.Table.Columns.Should().NotContain(static c => c.IsProjected);
        var columns = plan.Table.Columns.ToDictionary(static c => c.Name);
        columns.Should().ContainKeys("Id", "Json", nameof(IndexedNamed.Email), nameof(IndexedNamed.Rank));
        columns[nameof(IndexedNamed.Email)].IsIndexed.Should().BeTrue();
        columns[nameof(IndexedNamed.Rank)].IsIndexed.Should().BeFalse();
    }

    private static ServiceProvider Host()
    {
        var services = new ServiceCollection();
        services.AddKoan(koan => koan.Data.Source("Legacy"));
        return services.BuildServiceProvider();
    }

    public sealed class Named : IEntity<string>
    {
        public string Id { get; set; } = "n";
        [Column("cust_nm")] public string CustomerName { get; set; } = "";
        public int Rank { get; set; }
    }

    public sealed class NamedTenantScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
    {
        public void Contribute(ScopeContributionTarget target) => target.Optional(
            "tenant",
            static () => ScopeValue.For("acme"),
            static type => type == typeof(Named),
            IsolationGrade.Logical);
    }

    public sealed class IndexedNamed : IEntity<string>
    {
        public string Id { get; set; } = "n";
        [Koan.Data.Abstractions.Annotations.Index] public string Email { get; set; } = "";
        public int Rank { get; set; }
    }

    private sealed class ProjectingFeatures()
        : TestJsonRelationalDialect("mysql", maxDepth: int.MaxValue, projectsScalarColumns: true);

    private sealed class ProjectingManagedFeatures()
        : TestJsonRelationalDialect("mysql", maxDepth: int.MaxValue, projectsScalarColumns: true, indexesManagedFields: true);

    private sealed class ShadowFeatures()
        : TestJsonRelationalDialect("firebird", maxDepth: 1, projectsScalarColumns: false, indexesManagedFields: true);
}
