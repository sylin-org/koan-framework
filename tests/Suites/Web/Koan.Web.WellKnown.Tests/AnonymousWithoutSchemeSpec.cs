using System.Net;
using Koan.Core;
using Koan.Web.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

/// <summary>
/// W401: a host that registered no authentication scheme answers an anonymous caller of a bare <c>[Authorize]</c> route
/// 401 itself, not an unhandled "No authenticationScheme was specified" 500.
/// </summary>
public sealed class AnonymousWithoutSchemeSpec
{
    private const string GuardedPath = "/guarded-probe";

    [Fact]
    public async Task An_anonymous_call_to_a_bare_authorize_route_is_401_when_no_scheme_is_registered()
    {
        using var host = Host.CreateDefaultBuilder()
            .ConfigureWebHost(web =>
            {
                web.UseTestServer();
                web.UseEnvironment("Test");
                web.UseContentRoot(AppContext.BaseDirectory);
                web.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Koan:Environment"] = "Test",
                    ["Koan:BackgroundServices:Enabled"] = "false",
                    ["Logging:LogLevel:Default"] = "Warning"
                }));
                web.ConfigureServices(services =>
                {
                    services.AddKoan();
                    services.AddSingleton<IKoanEndpointContributor, GuardedContributor>();
                });
                web.Configure(_ => { });
            })
            .Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        try
        {
            using var client = host.GetTestClient();
            using var response = await client.GetAsync(GuardedPath, TestContext.Current.CancellationToken);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        finally { await host.StopAsync(CancellationToken.None); }
    }

    private sealed class GuardedContributor : IKoanEndpointContributor
    {
        public void Map(IEndpointRouteBuilder endpoints)
            => endpoints.MapGet(GuardedPath, [Authorize] () => Results.Ok(new { guarded = true }));
    }
}
