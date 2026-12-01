using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Capabilities;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Tests.Data.Core.Specs.Entities;

namespace Koan.Tests.Data.Core.Specs.SchemaInvestigation;

/// <summary>
/// DATA-0183 investigation (05 sections 2 and 5): an adapter that does not answer <c>data.schema.investigate</c> gets a
/// report that says only the Entity's storage policy and that nothing was read; the non-generic entry resolves an
/// Entity by full name or by a unique short name and refuses an unknown or ambiguous one.
/// </summary>
public sealed class SchemaInvestigationFallbackSpec
{
    [Fact]
    public async Task An_adapter_without_investigation_reports_the_policy_and_reads_nothing()
    {
        await using var host = await KoanIntegrationHost.Configure()
            .WithSetting("Koan:Environment", "Test")
            .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
            .ConfigureServices(services => services.AddKoan())
            .StartAsync(TestContext.Current.CancellationToken);
        using var scope = host.Enter();
        var ct = TestContext.Current.CancellationToken;

        Data<CountryReference, string>.Capabilities.Has(DataCaps.Schema.Investigation).Should().BeFalse(
            "InMemory does not answer schema investigation, so the fallback must answer");

        var report = await new EntitySchemaStatics<CountryReference>().Investigate(ct);

        report.Entity.Should().Be(typeof(CountryReference).FullName);
        report.Source.Should().Be("Default");
        report.Provider.Should().BeEquivalentTo("inmemory");
        report.Paradigm.Should().Be(SchemaParadigm.Unknown);
        report.Layout.Should().BeNull("the fallback read no catalog");
        report.ContainerExists.Should().BeNull();
        report.Container.Should().BeNull();
        report.PrimaryKey.Should().BeEmpty();
        report.Properties.Should().BeEmpty("the fallback invents no shape");
        report.Columns.Should().BeEmpty("the fallback invents no shape");
        report.ReadOnly.Should().BeTrue();
        report.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        report.LayoutReason.Should().Be(StoragePolicyCodes.LayoutDefault);
        report.ReadsServiceable.Should().BeFalse();
        report.WritesServiceable.Should().BeFalse();
        var finding = report.Findings.Should().ContainSingle().Which;
        finding.Code.Should().Be(SchemaInvestigationCodes.InvestigationUnsupported);
        finding.Severity.Should().Be(SchemaFindingSeverity.Info);
        finding.Detail.Should().Contain(report.Provider).And.Contain("'Default'");

        (await EntitySchemaInvestigation.Investigate(typeof(CountryReference), ct)).Should().BeEquivalentTo(report);
        (await Data<CountryReference, string>.All(ct)).Should().BeEmpty("investigation wrote nothing");
    }

    [Fact]
    public void TryResolve_finds_a_full_name_or_a_unique_short_name_and_refuses_the_rest()
    {
        var todo = typeof(Koan.Tests.Data.Core.Support.TodoEntity);
        EntitySchemaInvestigation.TryResolve(todo.FullName!, out var byFullName).Should().BeTrue();
        byFullName.Should().Be(todo);

        EntitySchemaInvestigation.TryResolve(typeof(ConditionalRaceProbe).Name.ToUpperInvariant(), out var byShortName)
            .Should().BeTrue("a short name one discovered Entity carries resolves case-insensitively");
        byShortName.Should().Be(typeof(ConditionalRaceProbe));

        EntitySchemaInvestigation.TryResolve(todo.Name, out var ambiguous)
            .Should().BeFalse("two discovered Entities are named TodoEntity");
        ambiguous.Should().BeNull();

        EntitySchemaInvestigation.TryResolve("No.Such.Entity", out var unknown).Should().BeFalse();
        unknown.Should().BeNull();
        EntitySchemaInvestigation.TryResolve(" ", out _).Should().BeFalse();
    }

    [Storage(ReadOnly = true)]
    private sealed class CountryReference : Entity
    {
        public string Name { get; set; } = "";
    }
}
