using System.Net;
using System.Security.Claims;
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

/// <summary>
/// Two rules of one verb in different states, each declaring its own access: the rule the row's state matches decides,
/// so a caller admitted by the other rule's access is refused.
/// </summary>
public sealed class TransitionMatchedRuleAccessWebSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_caller_admitted_by_another_state_rule_is_refused_by_the_matched_rule()
    {
        using var host = await Start();
        using var triager = Client(host, "alice", "triager");

        (await triager.PostAsync("/api/escalation-tickets/e-1/escalate", content: null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var second = await triager.PostAsync("/api/escalation-tickets/e-1/escalate", content: null, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await EscalationTicket.Get("e-1", Ct))!.Status.Should().Be(TransitionTicketStatus.Triaged);
    }

    [Fact]
    public async Task A_caller_the_matched_rule_admits_transitions_the_row()
    {
        using var host = await Start();
        using var triager = Client(host, "alice", "triager");
        using var approver = Client(host, "bob", "approver");
        (await triager.PostAsync("/api/escalation-tickets/e-1/escalate", content: null, Ct)).StatusCode.Should().Be(HttpStatusCode.OK);

        using var second = await approver.PostAsync("/api/escalation-tickets/e-1/escalate", content: null, Ct);

        second.StatusCode.Should().Be(HttpStatusCode.OK);
        (await EscalationTicket.Get("e-1", Ct))!.Status.Should().Be(TransitionTicketStatus.Resolved);
    }

    private static HttpClient Client(IHost host, string user, string role)
    {
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Escalation-Subject", user);
        client.DefaultRequestHeaders.Add("X-Escalation-Role", role);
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
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://matched-rule-{Guid.NewGuid():N}",
                ["Koan:BackgroundServices:Enabled"] = "false",
            }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<EscalationTicketsController>();
                services.AddSingleton<IWebContextContributor, EscalationWebContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        await new EscalationTicket { Id = "e-1", Title = "Escalate me" }.Save(Ct);
        return host;
    }
}

public sealed class EscalationWebContext : IWebContextContributor
{
    public ValueTask Contribute(WebContext context)
    {
        var request = context.HttpContext.Request;
        var subject = request.Headers["X-Escalation-Subject"].ToString();
        if (subject.Length == 0) return ValueTask.CompletedTask;
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "escalation-test");
        var role = request.Headers["X-Escalation-Role"].ToString();
        if (role.Length > 0) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        context.UsePrincipal(new ClaimsPrincipal(identity));
        return ValueTask.CompletedTask;
    }
}

[StorageName("escalation_tickets")]
public sealed class EscalationTicket : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";
    public TransitionTicketStatus Status { get; set; } = TransitionTicketStatus.Open;

    public static void Configure() => EscalationTicket.Lifecycle.States(t => t.Status, s => s
        .Initial(TransitionTicketStatus.Open)
        .On("escalate", from: TransitionTicketStatus.Open, to: TransitionTicketStatus.Triaged, access: "role:triager")
        .On("escalate", from: TransitionTicketStatus.Triaged, to: TransitionTicketStatus.Resolved, access: "role:approver"));
}

[Route("api/escalation-tickets")]
public sealed class EscalationTicketsController : EntityController<EscalationTicket>;
