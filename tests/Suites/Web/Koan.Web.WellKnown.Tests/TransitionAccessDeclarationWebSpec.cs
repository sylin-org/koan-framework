using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// SEC-0004: a transition's access declaration is checked by the Web host's own evaluator when the host starts, so a
/// malformed one stops that host whatever order its modules composed in, and never reaches a request.
/// </summary>
public sealed class TransitionAccessDeclarationWebSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_malformed_transition_access_refuses_the_web_host_start()
    {
        using var host = Build(() => MalformedAccessTicket.Lifecycle.States(t => t.Status, s => s
            .Initial(TransitionTicketStatus.Open)
            .On("triage", TransitionTicketStatus.Open, TransitionTicketStatus.Triaged, access: "role:")));

        var start = async () => await host.StartAsync(Ct);

        (await start.Should().ThrowAsync<Exception>()).Which.Message
            .Should().Contain(nameof(MalformedAccessTicket)).And.Contain("triage").And.Contain("empty role");
    }

    [Fact]
    public async Task A_well_formed_transition_access_starts_the_web_host()
    {
        using var host = Build(() => MalformedAccessTicket.Lifecycle.States(t => t.Status, s => s
            .Initial(TransitionTicketStatus.Open)
            .On("triage", TransitionTicketStatus.Open, TransitionTicketStatus.Triaged, access: "role:approver")));

        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    private static IHost Build(Action declare)
        => Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment("Test");
            web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://access-decl-{Guid.NewGuid():N}",
                ["Koan:BackgroundServices:Enabled"] = "false",
            }));
            web.ConfigureServices(services => services.AddKoan(declare));
            web.Configure(_ => { });
        }).Build();
}

/// <summary>A ticket whose transitions only the spec that composes a host declares.</summary>
[StorageName("access_declaration_tickets")]
public sealed class MalformedAccessTicket : Entity
{
    public TransitionTicketStatus Status { get; set; } = TransitionTicketStatus.Open;
}
