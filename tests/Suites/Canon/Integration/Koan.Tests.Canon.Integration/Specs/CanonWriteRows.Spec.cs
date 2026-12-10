using System.Net;
using System.Net.Http.Json;
using Koan.Core;
using Koan.Web.Authorization;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Canon.Integration.Specs;

// SEC-0043 on the Canon intake: the write admission carries the rows the caller may write, and an arrival outside them is
// refused before canonization rather than written.
public sealed class CanonWriteRowsSpec
{
    private const string Route = "/api/canon/row-bound-account";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // An arrival the caller's write rows do not reach is refused, and nothing is stored.
    [Fact]
    public async Task Arrival_outside_the_write_rows_is_refused_and_not_stored()
    {
        using var host = await StartHost();
        var client = Client(host);

        var response = await client.PostAsJsonAsync(Route, new { accountNumber = "ACC-ROWS-OUT-1", region = "apac" }, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        (await Listing(client)).Should().NotContain("ACC-ROWS-OUT-1");
    }

    // An arrival inside the caller's write rows is canonized as before.
    [Fact]
    public async Task Arrival_inside_the_write_rows_is_accepted()
    {
        using var host = await StartHost();
        var client = Client(host);

        var response = await client.PostAsJsonAsync(Route, new { accountNumber = "ACC-ROWS-IN-1", region = "emea" }, Ct);

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync(Ct));
        (await Listing(client)).Should().Contain("ACC-ROWS-IN-1");
    }

    // The bulk intake refuses the whole batch when any item lies outside the rows, and stores none of it.
    [Fact]
    public async Task Bulk_arrival_with_an_item_outside_the_write_rows_is_refused_whole()
    {
        using var host = await StartHost();
        var client = Client(host);

        var response = await client.PostAsJsonAsync($"{Route}/bulk",
            new object[]
            {
                new { accountNumber = "ACC-ROWS-BULK-1", region = "emea" },
                new { accountNumber = "ACC-ROWS-BULK-2", region = "apac" }
            }, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        var listing = await Listing(client);
        listing.Should().NotContain("ACC-ROWS-BULK-1").And.NotContain("ACC-ROWS-BULK-2");
    }

    // An arrival inside the rows whose match key resolves to a stored record outside them is refused: canonization would merge
    // into and change that record.
    [Fact]
    public async Task Arrival_matching_a_stored_record_outside_the_write_rows_is_refused_and_leaves_it_unchanged()
    {
        using var host = await StartHost();
        var client = Client(host);
        var runtime = host.Services.GetRequiredService<ICanonRuntime>();
        await runtime.Canonize(new RowBoundAccount { AccountNumber = "ACC-ROWS-STORED-1", Region = "apac" }, CanonizationOptions.Default, Ct);

        var response = await client.PostAsJsonAsync(Route, new { accountNumber = "ACC-ROWS-STORED-1", region = "emea" }, Ct);

        response.StatusCode.Should().BeOneOf(HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden);
        var listing = await Listing(client);
        listing.Should().Contain("ACC-ROWS-STORED-1").And.Contain("apac").And.NotContain("emea");
    }

    private static async Task<string> Listing(HttpClient client)
    {
        var listing = await client.GetAsync(Route, Ct);
        var body = await listing.Content.ReadAsStringAsync(Ct);
        listing.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    private static HttpClient Client(IHost host)
    {
        var client = host.GetTestClient();
        client.BaseAddress = new Uri("http://localhost");
        return client;
    }

    // As in CanonWriteGateSpec: the runtime is compiled over the one model under test.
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
                new CanonCompositionPlan([new CanonModelPlan(typeof(RowBoundAccount), [])]));
            return builder.BuildConfiguration();
        });

    private static async Task<IHost> StartHost()
    {
        _ = typeof(RowBoundAccount);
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
            .StartAsync(Ct);
    }
}

[Access(read: Access.Anyone, write: Access.Anyone)]
public sealed class RowBoundAccount : CanonEntity
{
    [MatchKey]
    public string AccountNumber { get; set; } = "";

    public string Region { get; set; } = "";
}

// The caller may write only the emea rows.
public sealed class RowBoundAccountAccess : EntityAccess<RowBoundAccount>
{
    public override IAccessFilter<RowBoundAccount> Constrain(IAccessFilter<RowBoundAccount> q, AccessAction action)
        => action == AccessAction.Update ? q.Where(a => a.Region == "emea") : q;
}
