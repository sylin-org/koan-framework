using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class EntityStateTransitionWebSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Auto_projected_transitions_enforce_graph_guards_and_access()
    {
        using var host = await Start();
        using var regularClient = Client(host, user: "alice");
        using var approverClient = Client(host, user: "bob", role: "approver");

        // Create ticket in initial Open state
        var created = await regularClient.PostAsJsonAsync("/api/tickets", new { id = "t-1", title = "Login broken" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK);

        // Invalid transition: reopen from Open -> 409 Conflict (word: "transition")
        using (var invalidResp = await regularClient.PostAsync("/api/tickets/t-1/reopen", content: null, Ct))
        {
            invalidResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var problem = JsonNode.Parse(await invalidResp.Content.ReadAsStringAsync(Ct))!.AsObject();
            problem["word"]!.GetValue<string>().Should().Be("transition");
        }

        // Valid transition without special role: POST /api/tickets/t-1/triage
        using (var triageResp = await regularClient.PostAsync("/api/tickets/t-1/triage", content: null, Ct))
        {
            triageResp.StatusCode.Should().Be(HttpStatusCode.OK, await triageResp.Content.ReadAsStringAsync(Ct));
            var triaged = JsonNode.Parse(await triageResp.Content.ReadAsStringAsync(Ct))!.AsObject();
            triaged["status"]!.GetValue<string>().Should().Be("Triaged");
        }

        // Transition gated by access: "role:approver" -> 403 Forbidden for regular caller
        using (var forbiddenResp = await regularClient.PostAsync("/api/tickets/t-1/resolve", JsonBody(new { resolution = "Fixed" }), Ct))
        {
            forbiddenResp.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        // Guard failure: resolve with empty Resolution by approver -> 409 Conflict
        using (var guardFailResp = await approverClient.PostAsync("/api/tickets/t-1/resolve", JsonBody(new { resolution = "" }), Ct))
        {
            guardFailResp.StatusCode.Should().Be(HttpStatusCode.Conflict);
            var problem = JsonNode.Parse(await guardFailResp.Content.ReadAsStringAsync(Ct))!.AsObject();
            problem["word"]!.GetValue<string>().Should().Be("transition");
        }

        // Valid resolve by approver with non-empty resolution -> 200 OK + stamp applied
        using (var resolveResp = await approverClient.PostAsync("/api/tickets/t-1/resolve", JsonBody(new { resolution = "Fixed" }), Ct))
        {
            resolveResp.StatusCode.Should().Be(HttpStatusCode.OK, await resolveResp.Content.ReadAsStringAsync(Ct));
            var resolved = JsonNode.Parse(await resolveResp.Content.ReadAsStringAsync(Ct))!.AsObject();
            resolved["status"]!.GetValue<string>().Should().Be("Resolved");
            resolved["resolution"]!.GetValue<string>().Should().Be("Fixed");
            resolved["resolvedAt"].Should().NotBeNull();
        }

        // Valid reopen from Resolved -> 200 OK
        using (var reopenResp = await regularClient.PostAsync("/api/tickets/t-1/reopen", content: null, Ct))
        {
            reopenResp.StatusCode.Should().Be(HttpStatusCode.OK, await reopenResp.Content.ReadAsStringAsync(Ct));
            var reopened = JsonNode.Parse(await reopenResp.Content.ReadAsStringAsync(Ct))!.AsObject();
            reopened["status"]!.GetValue<string>().Should().Be("Open");
        }

        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Explicit_HttpPost_action_override_wins_without_ambiguous_match()
    {
        using var host = await Start();
        using var client = Client(host, user: "alice");

        var created = await client.PostAsJsonAsync("/api/custom-tickets", new { id = "ct-1", title = "Override check" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK);

        using var customResp = await client.PostAsync("/api/custom-tickets/ct-1/custom", content: null, Ct);
        customResp.StatusCode.Should().Be(HttpStatusCode.OK, await customResp.Content.ReadAsStringAsync(Ct));
        var body = JsonNode.Parse(await customResp.Content.ReadAsStringAsync(Ct))!.AsObject();
        body["handledBy"]!.GetValue<string>().Should().Be("explicit");
        body["id"]!.GetValue<string>().Should().Be("ct-1");

        await host.StopAsync(Ct);
    }

    private static StringContent JsonBody(object value)
        => new(System.Text.Json.JsonSerializer.Serialize(value), Encoding.UTF8, "application/json");

    private static HttpClient Client(IHost host, string? user = null, string? role = null)
    {
        var client = host.GetTestClient();
        if (!string.IsNullOrEmpty(user)) client.DefaultRequestHeaders.Add("X-Ticket-Subject", user);
        if (!string.IsNullOrEmpty(role)) client.DefaultRequestHeaders.Add("X-Ticket-Role", role);
        return client;
    }

    private static async Task<IHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment("Test");
            web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://state-web-{Guid.NewGuid():N}",
                ["Koan:BackgroundServices:Enabled"] = "false",
            }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<TransitionTicketsController>();
                services.AddSingleton<IWebContextContributor, TransitionTicketWebContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

public sealed class TransitionTicketWebContext : IWebContextContributor
{
    public ValueTask ContributeAsync(WebContext context)
    {
        var path = context.HttpContext.Request.Path;
        if (!path.StartsWithSegments("/api/tickets") && !path.StartsWithSegments("/api/custom-tickets"))
        {
            return ValueTask.CompletedTask;
        }

        var subject = context.HttpContext.Request.Headers["X-Ticket-Subject"].ToString();
        var role = context.HttpContext.Request.Headers["X-Ticket-Role"].ToString();
        if (subject.Length == 0 && role.Length == 0)
        {
            return ValueTask.CompletedTask;
        }

        var identity = new ClaimsIdentity("ticket-test");
        if (subject.Length > 0) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, subject));
        if (role.Length > 0) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        context.UsePrincipal(new ClaimsPrincipal(identity));
        return ValueTask.CompletedTask;
    }
}

public enum TransitionTicketStatus
{
    Open,
    Triaged,
    Resolved
}

[StorageName("transition_tickets")]
public sealed class TransitionTicket : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";
    public TransitionTicketStatus Status { get; set; } = TransitionTicketStatus.Open;
    public string? Resolution { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }

    public static void Configure() => TransitionTicket.Lifecycle.States(t => t.Status, s => s
        .Initial(TransitionTicketStatus.Open)
        .On("triage", from: TransitionTicketStatus.Open, to: TransitionTicketStatus.Triaged)
        .On("resolve", from: new[] { TransitionTicketStatus.Open, TransitionTicketStatus.Triaged }, to: TransitionTicketStatus.Resolved,
            access: "role:approver",
            guard: t => !string.IsNullOrWhiteSpace(t.Resolution),
            stamp: t => t.ResolvedAt = DateTimeOffset.UtcNow)
        .On("reopen", from: TransitionTicketStatus.Resolved, to: TransitionTicketStatus.Open));
}

[Route("api/tickets")]
public sealed class TransitionTicketsController : EntityController<TransitionTicket>;

[StorageName("custom_override_tickets")]
public sealed class CustomOverrideTicket : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";
    public TransitionTicketStatus Status { get; set; } = TransitionTicketStatus.Open;

    public static void Configure() => CustomOverrideTicket.Lifecycle.States(t => t.Status, s => s
        .Initial(TransitionTicketStatus.Open)
        .On("custom", from: TransitionTicketStatus.Open, to: TransitionTicketStatus.Triaged));
}

[Route("api/custom-tickets")]
public sealed class CustomOverrideTicketsController : EntityController<CustomOverrideTicket>
{
    [HttpPost("{id}/custom")]
    public IActionResult Custom(string id) => Ok(new { handledBy = "explicit", id });
}
