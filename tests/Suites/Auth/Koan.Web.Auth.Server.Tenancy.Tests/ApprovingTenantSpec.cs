using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Tenancy;
using Koan.Web.Auth.Server.Protocol;
using Koan.Web.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.Auth.Server.Tenancy.Tests;

/// <summary>
/// SEC-0033 — a code, device request or refresh token records the tenant it was approved in, and is redeemed only there;
/// and what reuse revokes is revoked where the approval lives, whichever request replayed the token.
/// </summary>
public sealed class ApprovingTenantSpec : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"koan-auth-approving-{Guid.NewGuid():n}");

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* the process-exit sweep removes what is still held */ }
    }

    private async Task<IHost> Boot()
    {
        var host = Host.CreateDefaultBuilder()
            .UseEnvironment("Production")
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseContentRoot(AppContext.BaseDirectory);
                web.UseEnvironment("Production");
                web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Koan:Environment"] = "Production",
                    ["Koan:Tenancy:Posture"] = "Closed",
                    ["Koan:Data:Sources:Default:Adapter"] = "sqlite",
                    ["Koan:Data:Sources:Default:ConnectionString"] = $"Data Source={Path.Combine(Directory.CreateDirectory(_folder).FullName, "approving.db")}",
                    ["Logging:LogLevel:Default"] = "Warning",
                }));
                web.ConfigureServices(services => services.AddKoan());
                web.Configure(_ => { });
            })
            .Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        return host;
    }

    [Fact(DisplayName = "A recorded approval matches only the tenant it was made in")]
    public async Task A_record_matches_only_its_tenant()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await Boot();
        await new TenantRecord { Id = "a", Name = "A" }.Save(ct);
        await new TenantRecord { Id = "b", Name = "B" }.Save(ct);
        var http = new DefaultHttpContext { RequestServices = host.Services };

        Dictionary<string, string>? recorded;
        using (Tenant.Use("a")) recorded = ApprovingScope.Capture(http);

        recorded.Should().NotBeNull();
        using (Tenant.Use("a")) ApprovingScope.Matches(http, recorded).Should().BeTrue();
        using (Tenant.Use("b")) ApprovingScope.Matches(http, recorded).Should().BeFalse("a code approved under A is not redeemed under B");
        ApprovingScope.Matches(http, recorded).Should().BeFalse("nor with no tenant in scope");
        await host.StopAsync(ct);
    }

    [Fact(DisplayName = "Revoking a grant on replay removes it from the tenant it was issued in, not the replayer's")]
    public async Task Revocation_runs_in_the_recorded_tenant()
    {
        var ct = TestContext.Current.CancellationToken;
        using var host = await Boot();
        await new TenantRecord { Id = "a", Name = "A" }.Save(ct);
        await new TenantRecord { Id = "b", Name = "B" }.Save(ct);
        var http = new DefaultHttpContext { RequestServices = host.Services };

        Dictionary<string, string>? recorded;
        using (Tenant.Use("a"))
        {
            recorded = ApprovingScope.Capture(http);
            await new AgentGrant { Id = "grant-a", Subject = "p", ClientId = "c", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) }.Save(ct);
        }

        using (Tenant.Use("b"))
        using (ApprovingScope.Enter(http, recorded))
            await OAuthGrants.RevokeGrant("grant-a", ct);

        using (Tenant.Use("a")) (await AgentGrant.Get("grant-a", ct)).Should().BeNull();
        await host.StopAsync(ct);
    }
}
