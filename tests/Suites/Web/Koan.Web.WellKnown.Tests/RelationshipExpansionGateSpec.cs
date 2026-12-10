using System.Net;
using System.Security.Claims;
using System.Text.Json;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Relationships;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// SEC-0043: relationship expansion (<c>?with=</c>) asks the entity gate whether the caller may read each related Entity
/// type. A parent the caller may read still returns no rows of a child type whose <c>[Access]</c> forbids the caller.
/// </summary>
public sealed class RelationshipExpansionGateSpec
{
    [Fact]
    public async Task With_expansion_returns_no_child_rows_of_an_entity_the_caller_may_not_read()
    {
        using var host = await StartHost();
        var parent = await new GateParent { Name = "ledger" }.Save();
        await new GateChild { ParentId = parent.Id, Note = "restricted-note" }.Save();

        using var caller = ClientAs(host, role: null);
        var response = await caller.GetAsync($"/api/gate-parents/{parent.Id}?with=all", TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        using var doc = JsonDocument.Parse(text);
        doc.RootElement.GetProperty("entity").GetProperty("name").GetString().Should().Be("ledger");
        if (doc.RootElement.TryGetProperty("children", out var children))
            children.EnumerateObject().Should().BeEmpty();
        text.Should().NotContain("restricted-note");
    }

    [Fact]
    public async Task With_expansion_returns_the_child_rows_to_a_caller_the_entity_admits()
    {
        using var host = await StartHost();
        var parent = await new GateParent { Name = "ledger" }.Save();
        await new GateChild { ParentId = parent.Id, Note = "restricted-note" }.Save();

        using var caller = ClientAs(host, role: "admin");
        var response = await caller.GetAsync($"/api/gate-parents/{parent.Id}?with=all", TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var rows = doc.RootElement.GetProperty("children").GetProperty("GateChild").GetProperty("ParentId");
        rows.GetArrayLength().Should().Be(1);
        rows[0].GetProperty("note").GetString().Should().Be("restricted-note");
    }

    private static HttpClient ClientAs(IHost host, string? role)
    {
        var client = host.GetTestClient();
        if (role is not null) client.DefaultRequestHeaders.Add("X-Gate-Role", role);
        return client;
    }

    private static async Task<IHost> StartHost()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseSetting("Koan:BackgroundServices:Enabled", "false");
            web.UseEnvironment("Test");
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<GateParentsController>();
                services.AddSingleton<IWebContextContributor, GateRoleContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }
}

[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class GateParent : Entity
{
    public string Name { get; set; } = "";
}

[Access(read: "is:admin", write: "is:admin", remove: "is:admin")]
public sealed class GateChild : Entity
{
    [Parent<GateParent>]
    public string ParentId { get; set; } = "";

    public string Note { get; set; } = "";
}

[Route("api/gate-parents")]
public sealed class GateParentsController : EntityController<GateParent>;

public sealed class GateRoleContext : IWebContextContributor
{
    public ValueTask Contribute(WebContext context)
    {
        if (!context.HttpContext.Request.Path.StartsWithSegments("/api/gate-parents")) return ValueTask.CompletedTask;
        var role = context.HttpContext.Request.Headers["X-Gate-Role"].ToString();
        var identity = role.Length == 0 ? new ClaimsIdentity() : new ClaimsIdentity("gate-test");
        if (role.Length > 0) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        context.UsePrincipal(new ClaimsPrincipal(identity));
        return ValueTask.CompletedTask;
    }
}
