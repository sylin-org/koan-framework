using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Identity.Roles;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Identity.Web.Tests;

[Collection("identity-web")]
public sealed class ImpersonationApprovalSpec
{
    [Fact]
    public async Task Approving_a_grant_is_refused_while_impersonating_another_operator()
    {
        var database = Path.Combine(Path.GetTempPath(), $"koan-imp-approve-{Guid.CreateVersion7():n}.db");
        try
        {
            using var host = await Start(database);
            using var _ = AppHost.PushScope(host.Services);
            using var client = host.GetTestClient();
            client.BaseAddress = new Uri("http://localhost");

            var requesterId = $"requester-{Guid.CreateVersion7():n}";
            var otherOperatorId = $"other-{Guid.CreateVersion7():n}";
            var approverId = $"approver-{Guid.CreateVersion7():n}";
            var targetId = $"target-{Guid.CreateVersion7():n}";

            foreach (var id in new[] { requesterId, otherOperatorId, approverId, targetId })
                await new Identity { Id = id, DisplayName = id }.Save();

            var roles = host.Services.GetRequiredService<RoleCollection>();
            if (await roles.Get(IdentityRoles.Operator) is null)
                await roles.Define(IdentityRoles.Operator, "Identity Operator", []);
            foreach (var id in new[] { requesterId, otherOperatorId, approverId })
                await roles.Add(IdentityRoles.Operator, id);

            var requesterCookie = await SignInCookie(client, requesterId);
            var approverCookie = await SignInCookie(client, approverId);

            // The requester asks to impersonate the other operator; a different operator approves; the requester starts the session.
            var impersonationGrant = await Request(client, requesterCookie, otherOperatorId);
            await Approve(client, approverCookie, impersonationGrant, HttpStatusCode.OK);
            string impersonationCookie;
            using (var start = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{impersonationGrant}/start", requesterCookie))
            {
                var startRes = await client.SendAsync(start);
                startRes.StatusCode.Should().Be(HttpStatusCode.OK);
                impersonationCookie = ExtractCookie(startRes);
            }

            // A second grant requested by the same real operator must not be approvable by that operator acting as someone else.
            var ownGrant = await Request(client, requesterCookie, targetId);
            await Approve(client, impersonationCookie, ownGrant, HttpStatusCode.Forbidden);
            var stored = await Koan.Identity.Impersonation.ImpersonationGrant.Get(ownGrant);
            stored.Should().NotBeNull();
            stored!.IsApproved.Should().BeFalse();
        }
        finally
        {
            KoanTestFolder.DeleteDatabase(database);
        }
    }

    private static async Task<string> Request(HttpClient client, string cookie, string target)
    {
        using var req = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/request", cookie);
        req.Content = JsonContent.Create(new { target, reason = "support", ticket = "T-1" });
        var res = await client.SendAsync(req);
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("id").GetString()!;
    }

    private static async Task Approve(HttpClient client, string cookie, string grantId, HttpStatusCode expected)
    {
        using var req = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{grantId}/approve", cookie);
        req.Content = JsonContent.Create(new { ttlMinutes = 15 });
        (await client.SendAsync(req)).StatusCode.Should().Be(expected);
    }

    private static async Task<IHost> Start(string database)
    {
        var builder = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment("Test");
            web.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={database};Pooling=False",
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Logging:LogLevel:Default"] = "Warning",
            }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<ImpersonationProbeController>();
            });
            web.Configure(_ => { });
        });
        return await builder.StartAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<string> SignInCookie(HttpClient client, string personId)
    {
        var res = await client.GetAsync($"/probe/impersonation-signin?person={Uri.EscapeDataString(personId)}");
        res.StatusCode.Should().Be(HttpStatusCode.OK);
        return ExtractCookie(res);
    }

    private static HttpRequestMessage WithCookie(HttpMethod method, string uri, string cookie)
    {
        var req = new HttpRequestMessage(method, uri);
        req.Headers.Add("Cookie", cookie);
        req.Headers.Accept.Add(new("application/json"));
        return req;
    }

    private static string ExtractCookie(HttpResponseMessage response)
    {
        response.Headers.TryGetValues("Set-Cookie", out var values).Should().BeTrue();
        var cookie = values!
            .Select(static header => header.Split(';', 2)[0])
            .FirstOrDefault(static pair => pair.StartsWith(".AspNetCore.Koan.cookie=", StringComparison.Ordinal));
        cookie.Should().NotBeNullOrWhiteSpace();
        return cookie!;
    }
}
