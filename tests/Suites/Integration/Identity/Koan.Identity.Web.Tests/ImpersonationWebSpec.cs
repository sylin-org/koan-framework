using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Data.Core;
using Koan.Identity.Impersonation;
using Koan.Identity.Roles;
using Koan.Web.Auth.Extensions;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;
using Koan.Testing.Shared;

namespace Koan.Identity.Web.Tests;

[Collection("identity-web")]
public sealed class ImpersonationWebSpec
{
    [Fact]
    public async Task Impersonation_stop_restores_operator_session_revokes_impersonation_cookie_and_rejects_non_operators()
    {
        var database = Path.Combine(Path.GetTempPath(), $"koan-imp-web-{Guid.CreateVersion7():n}.db");
        try
        {
            using var host = await Start(database);
            using var _ = AppHost.PushScope(host.Services);
            using var client = host.GetTestClient();
            client.BaseAddress = new Uri("http://localhost");

            var opId = $"op-{Guid.CreateVersion7():n}";
            var approverId = $"approver-{Guid.CreateVersion7():n}";
            var targetId = $"target-{Guid.CreateVersion7():n}";

            await new Identity { Id = opId, DisplayName = "Operator" }.Save();
            await new Identity { Id = approverId, DisplayName = "Approver" }.Save();
            await new Identity { Id = targetId, DisplayName = "Target" }.Save();

            var roles = host.Services.GetRequiredService<RoleCollection>();
            if (await roles.Get(IdentityRoles.Operator) is null)
                await roles.Define(IdentityRoles.Operator, "Identity Operator", []);
            await roles.Add(IdentityRoles.Operator, opId);
            await roles.Add(IdentityRoles.Operator, approverId);

            var opCookie = await SignInCookie(client, opId);
            var approverCookie = await SignInCookie(client, approverId);
            var targetCookie = await SignInCookie(client, targetId);

            // A regular non-impersonating user receives 403 on both start and stop.
            using (var userReq = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/missing/start", targetCookie))
                (await client.SendAsync(userReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
            using (var userStopReq = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/stop", targetCookie))
                (await client.SendAsync(userStopReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // Request -> approve -> start impersonation.
            string grantId;
            using (var req = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/request", opCookie))
            {
                req.Content = JsonContent.Create(new { target = targetId, reason = "support", ticket = "T-1" });
                var res = await client.SendAsync(req);
                res.StatusCode.Should().Be(HttpStatusCode.OK);
                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
                grantId = doc.RootElement.GetProperty("id").GetString()!;
            }

            using (var approveReq = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{grantId}/approve", approverCookie))
            {
                approveReq.Content = JsonContent.Create(new { ttlMinutes = 15 });
                (await client.SendAsync(approveReq)).StatusCode.Should().Be(HttpStatusCode.OK);
            }

            string impersonationCookie;
            using (var startReq = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{grantId}/start", opCookie))
            {
                var startRes = await client.SendAsync(startReq);
                startRes.StatusCode.Should().Be(HttpStatusCode.OK);
                impersonationCookie = ExtractCookie(startRes);
            }

            // Subsequent requests with the impersonation cookie act as the target and receive 403 on operator-only endpoints.
            using (var meReq = WithCookie(HttpMethod.Get, "/api/identity/me", impersonationCookie))
            {
                var meRes = await client.SendAsync(meReq);
                meRes.StatusCode.Should().Be(HttpStatusCode.OK);
                meRes.Headers.GetValues(ImpersonationClaims.BannerHeader).Should().Contain(opId);
                using var doc = JsonDocument.Parse(await meRes.Content.ReadAsStringAsync());
                doc.RootElement.GetProperty("id").GetString().Should().Be(targetId);
            }

            using (var adminReq = WithCookie(HttpMethod.Get, "/api/identity/admin/identities", impersonationCookie))
                (await client.SendAsync(adminReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            using (var nestedStartReq = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{grantId}/start", impersonationCookie))
                (await client.SendAsync(nestedStartReq)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // Calling stop with the impersonation cookie succeeds with 200 OK, revokes the impersonation session, and restores the operator cookie.
            string restoredOpCookie;
            using (var stopReq = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/stop", impersonationCookie))
            {
                var stopRes = await client.SendAsync(stopReq);
                stopRes.StatusCode.Should().Be(HttpStatusCode.OK);
                (await stopRes.Content.ReadAsStringAsync()).Should().Contain("stopped");
                restoredOpCookie = ExtractCookie(stopRes);
            }

            // Replaying the old impersonation cookie fails authentication (session was revoked).
            using (var replayReq = WithCookie(HttpMethod.Get, "/api/identity/me", impersonationCookie))
                (await client.SendAsync(replayReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            // The restored operator cookie acts as the operator again and can reach operator-only endpoints.
            using (var restoredMeReq = WithCookie(HttpMethod.Get, "/api/identity/me", restoredOpCookie))
            {
                var restoredMeRes = await client.SendAsync(restoredMeReq);
                restoredMeRes.StatusCode.Should().Be(HttpStatusCode.OK);
                restoredMeRes.Headers.Contains(ImpersonationClaims.BannerHeader).Should().BeFalse();
                using var doc = JsonDocument.Parse(await restoredMeRes.Content.ReadAsStringAsync());
                doc.RootElement.GetProperty("id").GetString().Should().Be(opId);
            }

            using (var restoredAdminReq = WithCookie(HttpMethod.Get, "/api/identity/admin/identities", restoredOpCookie))
                (await client.SendAsync(restoredAdminReq)).StatusCode.Should().Be(HttpStatusCode.OK);

            // If the operator is stripped of IdentityRoles.Operator while impersonating, the cookie is rejected on the very next
            // request (the actor's standing is re-read per request), so Stop is never reached and the session is dead.
            string secondImpersonationCookie;
            using (var secondStartReq = WithCookie(HttpMethod.Post, $"/api/identity/admin/impersonation/{grantId}/start", restoredOpCookie))
            {
                var secondStartRes = await client.SendAsync(secondStartReq);
                secondStartRes.StatusCode.Should().Be(HttpStatusCode.OK);
                secondImpersonationCookie = ExtractCookie(secondStartRes);
            }

            await roles.Remove(IdentityRoles.Operator, opId);

            using (var strippedStopReq = WithCookie(HttpMethod.Post, "/api/identity/admin/impersonation/stop", secondImpersonationCookie))
                (await client.SendAsync(strippedStopReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            using (var strippedReplayReq = WithCookie(HttpMethod.Get, "/api/identity/me", secondImpersonationCookie))
                (await client.SendAsync(strippedReplayReq)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }
        finally
        {
            KoanTestFolder.DeleteDatabase(database);
        }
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

[ApiController]
public sealed class ImpersonationProbeController : ControllerBase
{
    [HttpGet("/probe/impersonation-signin")]
    public async Task<IActionResult> SignIn([FromQuery] string person)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, person)],
            AuthenticationExtensions.CookieScheme);
        await HttpContext.SignInAsync(AuthenticationExtensions.CookieScheme, new ClaimsPrincipal(identity));
        return Ok();
    }
}
