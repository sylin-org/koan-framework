using System.ComponentModel.DataAnnotations.Schema;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Core;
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

    private sealed class ProjectingFeatures : IRelationalStoreFeatures
    {
        public string ProviderName => "mysql";
        public bool SupportsJsonFunctions => true;
        public bool SupportsPersistedComputedColumns => true;
    }
}
