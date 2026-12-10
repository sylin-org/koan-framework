using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Koan.Core;
using Koan.Web.Authorization;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Canon.Integration.Specs;

public sealed class CanonWriteGateSpec
{
    private const string Route = "/api/canon/gated-ledger-account";

    // A Canon model's [Access] write gate refuses an anonymous POST to its HTTP intake route.
    [Fact]
    public async Task Anonymous_intake_of_a_write_gated_model_is_refused()
    {
        using var host = await StartHost();
        var client = Client(host);

        var response = await client.PostAsJsonAsync(Route, new { accountNumber = "ACC-REFUSED-1" }, TestContext.Current.CancellationToken);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
    }

    // A refused anonymous intake persists nothing: the open read route lists no record with the posted match key.
    [Fact]
    public async Task Refused_anonymous_intake_persists_no_record()
    {
        using var host = await StartHost();
        var client = Client(host);

        await client.PostAsJsonAsync(Route, new { accountNumber = "ACC-REFUSED-2" }, TestContext.Current.CancellationToken);

        var listing = await client.GetAsync(Route, TestContext.Current.CancellationToken);
        var body = await listing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        listing.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().NotContain("ACC-REFUSED-2");
    }

    private static HttpClient Client(IHost host)
    {
        var client = host.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    // This suite holds deliberately malformed Canon models (see CanonHostIsolationSpec), so the host's discovered
    // pipeline plan cannot compile here. The runtime is compiled over the one model under test; the HTTP intake
    // route, catalog, and persistence are the host's own.
    private static void OwnRuntime(IServiceCollection services)
        => services.AddSingleton(sp =>
        {
            var builder = new CanonRuntimeBuilder();
            builder.UsePersistence(sp.GetRequiredService<ICanonPersistence>());
            builder.UseAuditSink(sp.GetRequiredService<ICanonAuditSink>());
            builder.UseGateways(sp.GetRequiredService<CanonGatewayCatalog>());
            CanonCompositionCompiler.Configure(
                builder,
                sp,
                new CanonCompositionPlan([new CanonModelPlan(typeof(GatedLedgerAccount), [])]));
            return builder.BuildConfiguration();
        });

    private static async Task<IHost> StartHost()
    {
        _ = typeof(GatedLedgerAccount);
        return await Host.CreateDefaultBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .UseEnvironment("Development")
                .ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["Koan:Environment"] = "Development",
                        ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                        ["Koan:BackgroundServices:Enabled"] = "false"
                    }))
                .ConfigureServices(services => { OwnRuntime(services); services.AddKoan().AsWebApi(); })
                .Configure(_ => { }))
            .StartAsync(TestContext.Current.CancellationToken);
    }
}

[Access(write: "is:admin")]
public sealed class GatedLedgerAccount : CanonEntity
{
    [MatchKey]
    public string AccountNumber { get; set; } = "";
}
