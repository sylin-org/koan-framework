using Koan.Core.Composition;
using Koan.Core.Diagnostics;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.WellKnown.Tests;

/// <summary>ARCH-0155: what a host exposes, and under which gate, is a composition fact a review can diff.</summary>
public sealed class ExposureSectionSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_known_entity_route_is_listed_with_the_gate_its_action_resolves_to()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);

        var exposure = host.Exposure().Entries;

        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "DELETE /exposure-spec/orders/{id}", nameof(ExposureOrder), "remove", KoanExposure.OpenGate));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "GET /exposure-spec/orders/{id}", nameof(ExposureOrder), "read", KoanExposure.OpenGate));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "DELETE /exposure-spec/ledgers/{id}", nameof(ExposureLedger), "remove", "requires role in [admin]"));
        exposure.Should().Contain(new KoanExposure(KoanExposure.Http, "GET /exposure-spec/ledgers/{id}", nameof(ExposureLedger), "read", KoanExposure.OpenGate));
    }

    [Fact]
    public async Task The_exposure_reaches_the_facts_the_host_projects()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);

        host.Services.GetRequiredService<IKoanRuntimeFacts>().Current.Facts.Should().Contain(fact =>
            fact.Code == "koan.composition.exposure" && fact.Subject == "http DELETE /exposure-spec/orders/{id} remove");
    }

    [Fact]
    public async Task The_checked_in_file_compares_with_what_the_host_exposes_and_can_be_rewritten_on_demand()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        var path = Path.Combine(Path.GetTempPath(), $"koan-exposure-spec-{Guid.NewGuid():n}.json");
        try
        {
            var exposure = host.Exposure();
            exposure.Drift(path).Should().NotBeEmpty("a project that keeps no file has reviewed nothing");

            exposure.Rewrite(path);
            exposure.Drift(path).Should().BeEmpty();

            File.WriteAllText(path, File.ReadAllText(path).Replace("requires role in [admin]", "open", StringComparison.Ordinal));
            exposure.Drift(path).Should().Contain("http DELETE /exposure-spec/ledgers/{id} remove@requires role in [admin]");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_host_in_production_with_an_open_remove_starts_and_reports_it_in_the_exposure()
    {
        // This assembly's classified fixtures are consented to; an open remove needs no consent (ARCH-0157).
        await using var host = await KoanWebTestHost.Start(
            environment: "Production",
            settings: new Dictionary<string, string?> { ["Koan:Data:AllowUnencryptedClassified"] = "true" },
            ct: Ct);

        host.Exposure().Entries.Should().Contain(entry => entry.IsOpenRemove);
    }
}

public sealed class ExposureOrder : Entity
{
    public string Number { get; set; } = "";
}

[Route("exposure-spec/orders")]
public sealed class ExposureOrderController : EntityController<ExposureOrder>;

[Access(remove: "is:admin", write: "is:admin")]
public sealed class ExposureLedger : Entity
{
    public string Account { get; set; } = "";
}

[Route("exposure-spec/ledgers")]
public sealed class ExposureLedgerController : EntityController<ExposureLedger>;
