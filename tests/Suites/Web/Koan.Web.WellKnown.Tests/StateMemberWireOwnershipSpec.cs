using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Web.Context;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class StateMemberWireOwnershipSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A caller without the transition's role cannot move the state member by replacing the entity.
    [Fact]
    public async Task Put_by_caller_without_the_transition_role_does_not_move_the_state()
    {
        using var host = await Start();
        using var client = Client(host, user: "alice");

        (await client.PostAsJsonAsync("/api/tickets", new { id = "own-put", title = "Put check" }, Ct)).EnsureSuccessStatusCode();
        var body = JsonNode.Parse(await client.GetStringAsync("/api/tickets/own-put", Ct))!.AsObject();
        body["status"] = "Resolved";
        body["resolution"] = "Forged";

        using var put = await client.PutAsync("/api/tickets/own-put",
            new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), Ct);

        var after = JsonNode.Parse(await client.GetStringAsync("/api/tickets/own-put", Ct))!.AsObject();
        after["status"]!.GetValue<string>().Should().Be("Open");
        await host.StopAsync(Ct);
    }

    // A caller without the transition's role cannot move the state member through a merge patch.
    [Fact]
    public async Task Patch_by_caller_without_the_transition_role_does_not_move_the_state()
    {
        using var host = await Start();
        using var client = Client(host, user: "alice");

        (await client.PostAsJsonAsync("/api/tickets", new { id = "own-patch", title = "Patch check" }, Ct)).EnsureSuccessStatusCode();

        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/tickets/own-patch")
        {
            Content = new StringContent("{\"status\":\"Resolved\",\"resolution\":\"Forged\"}", Encoding.UTF8, "application/merge-patch+json")
        };
        using var patch = await client.SendAsync(request, Ct);

        var after = JsonNode.Parse(await client.GetStringAsync("/api/tickets/own-patch", Ct))!.AsObject();
        after["status"]!.GetValue<string>().Should().Be("Open");
        await host.StopAsync(Ct);
    }

    private static HttpClient Client(IHost host, string user)
    {
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Ticket-Subject", user);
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
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://state-wire-{Guid.NewGuid():N}",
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
