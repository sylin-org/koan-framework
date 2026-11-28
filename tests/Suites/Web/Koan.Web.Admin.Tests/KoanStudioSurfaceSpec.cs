using System.Net;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Options;
using Xunit;

namespace Koan.Web.Admin.Tests;

public sealed class KoanStudioSurfaceSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Studio_requires_authentication_in_development_and_serves_embedded_ui_and_assets()
    {
        await using var host = await AdminWebHost.StartAsync(
            settings: new Dictionary<string, string?>
            {
                ["Koan:Admin:Authorization:AutoCreateDevelopmentPolicy"] = "false"
            },
            configureAuthorization: options => options.AddPolicy("KoanAdmin", policy => policy.RequireRole("admin")));

        var anonIndex = await host.Client.GetAsync("/_koan", Ct);
        var anonJs = await host.Client.GetAsync("/_koan/studio/studio.js", Ct);
        var anonCss = await host.Client.GetAsync("/_koan/studio/studio.css", Ct);
        var anonCtx = await host.Client.GetAsync("/_koan/studio/context", Ct);

        anonIndex.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        anonJs.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        anonCss.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        anonCtx.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        Authenticate(host.Client);
        var forbidden = await host.Client.GetAsync("/_koan", Ct);
        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        host.Client.DefaultRequestHeaders.Add("X-Test-Role", "admin");
        var htmlResp = await host.Client.GetAsync("/_koan", Ct);
        var jsResp = await host.Client.GetAsync("/_koan/studio/studio.js", Ct);
        var cssResp = await host.Client.GetAsync("/_koan/studio/studio.css", Ct);

        htmlResp.StatusCode.Should().Be(HttpStatusCode.OK);
        htmlResp.Content.Headers.ContentType?.MediaType.Should().Be("text/html");
        var html = await htmlResp.Content.ReadAsStringAsync(Ct);
        html.Should().Contain("Unified Runtime &amp; Surface Workbench");
        html.Should().Contain("/_koan/studio/studio.css");
        html.Should().Contain("/_koan/studio/studio.js");

        jsResp.StatusCode.Should().Be(HttpStatusCode.OK);
        jsResp.Content.Headers.ContentType?.MediaType.Should().Be("application/javascript");
        (await jsResp.Content.ReadAsStringAsync(Ct)).Should().Contain("studio/context");

        cssResp.StatusCode.Should().Be(HttpStatusCode.OK);
        cssResp.Content.Headers.ContentType?.MediaType.Should().Be("text/css");
        (await cssResp.Content.ReadAsStringAsync(Ct)).Should().Contain("color-scheme: light dark");
    }

    [Theory]
    [InlineData("Production", null, null)]
    [InlineData("Development", "false", null)]
    [InlineData("Development", null, "false")]
    public async Task Studio_is_not_discoverable_outside_development_or_when_disabled(
        string environment,
        string? adminEnabled,
        string? studioEnabled)
    {
        var settings = new Dictionary<string, string?>();
        if (adminEnabled is not null) settings["Koan:Admin:Enabled"] = adminEnabled;
        if (studioEnabled is not null) settings["Koan:Admin:StudioEnabled"] = studioEnabled;

        await using var host = await AdminWebHost.StartAsync(environment, settings);

        var anonResp = await host.Client.GetAsync("/_koan", Ct);
        anonResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        Authenticate(host.Client);
        var indexResp = await host.Client.GetAsync("/_koan", Ct);
        var assetResp = await host.Client.GetAsync("/_koan/studio/studio.js", Ct);
        var ctxResp = await host.Client.GetAsync("/_koan/studio/context", Ct);

        indexResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        assetResp.StatusCode.Should().Be(HttpStatusCode.NotFound);
        ctxResp.StatusCode.Should().Be(HttpStatusCode.NotFound);

        if (environment == "Development" && adminEnabled is null && studioEnabled == "false")
        {
            var adminStatus = await host.Client.GetAsync("/.koan/admin/status", Ct);
            adminStatus.StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Studio_route_moves_when_configured_and_does_not_affect_admin_prefix()
    {
        await using var host = await AdminWebHost.StartAsync(settings: new Dictionary<string, string?>
        {
            ["Koan:Admin:StudioRoute"] = "devstudio"
        });
        Authenticate(host.Client);

        var movedHtml = await host.Client.GetAsync("/devstudio", Ct);
        var movedCss = await host.Client.GetAsync("/devstudio/studio/studio.css", Ct);
        var movedCtx = await host.Client.GetAsync("/devstudio/studio/context", Ct);
        var oldRoute = await host.Client.GetAsync("/_koan", Ct);
        var adminRoot = await host.Client.GetAsync("/.koan/admin/", Ct);

        movedHtml.StatusCode.Should().Be(HttpStatusCode.OK);
        (await movedHtml.Content.ReadAsStringAsync(Ct)).Should().Contain("/devstudio/studio/studio.js");
        movedCss.StatusCode.Should().Be(HttpStatusCode.OK);
        movedCtx.StatusCode.Should().Be(HttpStatusCode.OK);
        oldRoute.StatusCode.Should().Be(HttpStatusCode.NotFound);
        adminRoot.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("Koan:Admin:StudioRoute", "not/a/route", "*may only contain letters, digits, '.', '-', or '_' characters*")]
    [InlineData("Koan:Admin:StudioRoute", " ", "*cannot be blank*")]
    public async Task Invalid_studio_route_fails_startup_with_correction(string key, string value, string correction)
    {
        Func<Task> start = async () =>
        {
            await using var _ = await AdminWebHost.StartAsync(settings: new Dictionary<string, string?>
            {
                [key] = value
            });
        };

        var failure = await Record.ExceptionAsync(start);
        failure.Should().NotBeNull();

        var validationFailure = failure switch
        {
            OptionsValidationException validation => validation,
            AggregateException aggregate => aggregate.Flatten().InnerExceptions
                .OfType<OptionsValidationException>()
                .Single(),
            _ => throw new Xunit.Sdk.XunitException($"Expected an options-validation failure, but found {failure!.GetType().FullName}.")
        };

        validationFailure.Message.Should().Match(correction);
    }

    [Fact]
    public async Task Studio_context_returns_entities_relationships_sensitivity_and_state_machines_without_secrets_or_host_identity()
    {
        await using var host = await AdminWebHost.StartAsync();
        Authenticate(host.Client);

        var response = await host.Client.GetAsync("/_koan/studio/context", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await response.Content.ReadAsStringAsync(Ct);
        json.Should().NotContain("never-project-this");
        json.Should().NotContain("ultra-secret-field-default");
        json.Should().NotContain("internal-note-default");
        json.Should().NotContain("customer@example.com");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        // Host identity fields must never be projected
        json.Should().NotContain("\"userName\"");
        json.Should().NotContain("\"commandLine\"");
        json.Should().NotContain("\"machineName\"");
        json.Should().NotContain("\"domainName\"");

        var endpoints = root.GetProperty("endpoints");
        endpoints.GetProperty("adminStatusUrl").GetString().Should().Be("/.koan/admin/status");
        endpoints.GetProperty("adminHealthUrl").GetString().Should().Be("/.koan/admin/health");
        endpoints.GetProperty("factsUrl").GetString().Should().Be("/.well-known/Koan/facts");
        endpoints.GetProperty("clientMjsUrl").GetString().Should().Be("/_koan/client.mjs");
        endpoints.GetProperty("clientDtsUrl").GetString().Should().Be("/_koan/client.d.ts");
        endpoints.GetProperty("openApiUrl").GetString().Should().Be("/openapi/v1.json");
        endpoints.GetProperty("swaggerUrl").GetString().Should().Be("/swagger");
        endpoints.GetProperty("mcpMapUrl").GetString().Should().Be("/mcp/map.json");

        var entities = root.GetProperty("entities").EnumerateArray().ToArray();
        var order = entities.Single(e => e.GetProperty("entityName").GetString() == nameof(StudioOrder));
        order.GetProperty("keyType").GetString().Should().Be("string");
        order.GetProperty("hasRenamedMembers").GetBoolean().Should().BeTrue();
        order.GetProperty("renamedAliases").EnumerateArray().Should().ContainSingle(a =>
            a.GetProperty("propertyName").GetString() == nameof(StudioOrder.Title)
            && a.GetProperty("priorNames").EnumerateArray().Any(p => p.GetString() == "LegacyTitle"));

        var parents = order.GetProperty("parentRelationships").EnumerateArray().ToArray();
        parents.Should().ContainSingle(p =>
            p.GetProperty("propertyName").GetString() == nameof(StudioOrder.CustomerId)
            && p.GetProperty("parentType").GetString() == nameof(StudioCustomer)
            && p.GetProperty("onDelete").GetString() == nameof(DeleteBehavior.Cascade));

        var sensitive = order.GetProperty("sensitiveFields").EnumerateArray().ToArray();
        sensitive.Should().Contain(f =>
            f.GetProperty("name").GetString() == nameof(StudioOrder.ApiToken)
            && f.GetProperty("wirePolicy").GetString() == nameof(WirePolicy.WriteOnly)
            && f.GetProperty("encryptAtRest").GetBoolean());
        sensitive.Should().Contain(f =>
            f.GetProperty("name").GetString() == nameof(StudioOrder.InternalAuditNote)
            && f.GetProperty("wirePolicy").GetString() == nameof(WirePolicy.Redact)
            && !f.GetProperty("encryptAtRest").GetBoolean());

        var machines = order.GetProperty("stateMachines").EnumerateArray().ToArray();
        machines.Should().ContainSingle();
        var sm = machines[0];
        sm.GetProperty("statePropertyName").GetString().Should().Be(nameof(StudioOrder.Status));
        sm.GetProperty("initialStates").EnumerateArray().Select(x => x.GetString())
            .Should().ContainSingle().Which.Should().Be(nameof(StudioOrderStatus.Draft));

        var transitions = sm.GetProperty("transitions").EnumerateArray().ToArray();
        transitions.Should().Contain(t =>
            t.GetProperty("verb").GetString() == "submit"
            && t.GetProperty("to").GetString() == nameof(StudioOrderStatus.Submitted)
            && !t.GetProperty("hasGuard").GetBoolean());
        transitions.Should().Contain(t =>
            t.GetProperty("verb").GetString() == "approve"
            && t.GetProperty("to").GetString() == nameof(StudioOrderStatus.Approved)
            && t.GetProperty("access").GetString() == "role:approver"
            && t.GetProperty("hasGuard").GetBoolean());
    }

    private static void Authenticate(HttpClient client)
        => client.DefaultRequestHeaders.TryAddWithoutValidation("X-Test-User", "developer");
}

public sealed class StudioCustomer : Entity
{
    [Pii]
    public string Email { get; set; } = "customer@example.com";
}

public enum StudioOrderStatus
{
    Draft,
    Submitted,
    Approved
}

public sealed class StudioOrder : Entity, IConfiguredEntity
{
    [Parent<StudioCustomer>(OnDelete = DeleteBehavior.Cascade)]
    public string CustomerId { get; set; } = "";

    [RenamedFrom("LegacyTitle")]
    public string Title { get; set; } = "Order";

    [Secret]
    public string ApiToken { get; set; } = "ultra-secret-field-default";

    [Privileged(Wire = WirePolicy.Redact)]
    public string InternalAuditNote { get; set; } = "internal-note-default";

    public StudioOrderStatus Status { get; set; } = StudioOrderStatus.Draft;

    public static void Configure() => StudioOrder.Lifecycle.States(o => o.Status, sm => sm
        .Initial(StudioOrderStatus.Draft)
        .On("submit", from: StudioOrderStatus.Draft, to: StudioOrderStatus.Submitted)
        .On("approve", from: StudioOrderStatus.Submitted, to: StudioOrderStatus.Approved,
            access: "role:approver",
            guard: o => !string.IsNullOrWhiteSpace(o.Title)));
}
