using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core.Json;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;
using Microsoft.AspNetCore.Authorization;
using Xunit;

namespace Koan.Web.Admin.Tests;

/// <summary>
/// DATA-0183 (05 section 5, 07): Development-only <c>GET /{studio-root}/studio/schema?entity=...</c> route —
/// authentication/policy gating (401/403), 404 outside Development or when disabled, 404 for missing/unknown
/// entities, 200 with <c>Cache-Control: no-store</c> and the catalog-only report (InMemory fallback here), and
/// <c>SchemaUrl</c> advertised on <c>studio/context</c>.
/// </summary>
public sealed class KoanStudioSchemaSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Studio_schema_requires_authentication_and_admin_policy()
    {
        await using var host = await AdminWebHost.StartAsync(
            settings: new Dictionary<string, string?>
            {
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Admin:Authorization:AutoCreateDevelopmentPolicy"] = "false"
            },
            configureAuthorization: options => options.AddPolicy("KoanAdmin", policy => policy.RequireRole("admin")));

        var anon = await host.Client.GetAsync($"/_koan/studio/schema?entity={nameof(StudioSchemaProbe)}", Ct);
        anon.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");
        var forbidden = await host.Client.GetAsync($"/_koan/studio/schema?entity={nameof(StudioSchemaProbe)}", Ct);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        host.Client.DefaultRequestHeaders.Add("X-Test-Role", "admin");
        var allowed = await host.Client.GetAsync($"/_koan/studio/schema?entity={nameof(StudioSchemaProbe)}", Ct);
        allowed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Production", null, null)]
    [InlineData("Development", "false", null)]
    [InlineData("Development", null, "false")]
    public async Task Studio_schema_returns_404_outside_development_or_when_disabled(
        string environment,
        string? adminEnabled,
        string? studioEnabled)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory"
        };
        if (adminEnabled is not null) settings["Koan:Admin:Enabled"] = adminEnabled;
        if (studioEnabled is not null) settings["Koan:Admin:StudioEnabled"] = studioEnabled;

        await using var host = await AdminWebHost.StartAsync(environment, settings);
        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");

        var resp = await host.Client.GetAsync($"/_koan/studio/schema?entity={nameof(StudioSchemaProbe)}", Ct);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/_koan/studio/schema")]
    [InlineData("/_koan/studio/schema?entity=")]
    [InlineData("/_koan/studio/schema?entity=NoSuchEntityType")]
    public async Task Studio_schema_returns_404_when_entity_is_missing_or_unknown(string path)
    {
        await using var host = await AdminWebHost.StartAsync(settings: new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory"
        });
        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");

        var resp = await host.Client.GetAsync(path, Ct);
        resp.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Studio_schema_returns_no_store_fallback_report_and_context_advertises_schema_url()
    {
        await using var host = await AdminWebHost.StartAsync(settings: new Dictionary<string, string?>
        {
            ["Koan:Data:Sources:Default:Adapter"] = "inmemory"
        });
        host.Client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");

        var contextResp = await host.Client.GetAsync("/_koan/studio/context", Ct);
        contextResp.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var contextDoc = JsonDocument.Parse(await contextResp.Content.ReadAsStringAsync(Ct)))
        {
            contextDoc.RootElement.GetProperty("endpoints").GetProperty("schemaUrl").GetString()
                .Should().Be("/_koan/studio/schema");
        }

        var schemaResp = await host.Client.GetAsync($"/_koan/studio/schema?entity={Uri.EscapeDataString(typeof(StudioSchemaProbe).FullName!)}", Ct);
        schemaResp.StatusCode.Should().Be(HttpStatusCode.OK);
        schemaResp.Headers.CacheControl!.NoStore.Should().BeTrue();

        var report = await schemaResp.Content.ReadFromJsonAsync<SchemaInvestigationReport>(KoanJson.WireOptions, Ct);
        report.Should().NotBeNull();
        report!.Entity.Should().Be(typeof(StudioSchemaProbe).FullName);
        report.Source.Should().Be("Default");
        report.Provider.Should().BeEquivalentTo("inmemory");
        report.Paradigm.Should().Be(SchemaParadigm.Unknown);
        report.ReadOnly.Should().BeTrue();
        report.ReadOnlyReason.Should().Be(StoragePolicyCodes.ReadOnlyEntity);
        report.ReadsServiceable.Should().BeFalse();
        report.WritesServiceable.Should().BeFalse();
        var finding = report.Findings.Should().ContainSingle().Which;
        finding.Code.Should().Be(SchemaInvestigationCodes.InvestigationUnsupported);
        finding.Severity.Should().Be(SchemaFindingSeverity.Info);

        var shortNameResp = await host.Client.GetAsync($"/_koan/studio/schema?entity={nameof(StudioSchemaProbe)}", Ct);
        shortNameResp.StatusCode.Should().Be(HttpStatusCode.OK);
        var shortReport = await shortNameResp.Content.ReadFromJsonAsync<SchemaInvestigationReport>(KoanJson.WireOptions, Ct);
        shortReport.Should().BeEquivalentTo(report);
    }
}

[Storage(Name = "studio_schema_probes", ReadOnly = true)]
public sealed class StudioSchemaProbe : Entity
{
    public string Label { get; set; } = "";
}
