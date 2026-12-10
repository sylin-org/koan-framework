using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Koan.Canon.Web.Intake;
using Koan.Core;
using Koan.Web.Authorization;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Koan.Tests.Canon.Integration.Specs;

// SEC-0044 on the Canon intake: an arrival names neither its identity nor its metadata, the source a Keep.From rule weighs
// is the admitted caller's (through the application's ICanonSourceMapping), and a tag the request supplies is recorded as
// supplied rather than as runtime lineage.
public sealed class CanonIntakeOwnershipSpec
{
    private const string Route = "/api/canon/intake-owned-account";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A body that supplies Canon metadata is refused before canonization, and nothing is stored.
    [Fact]
    public async Task Arrival_that_supplies_metadata_is_refused()
    {
        using var host = await StartHost(mapping: null);
        var client = Client(host);

        var response = await client.PostAsJsonAsync(Route,
            new { accountNumber = "ACC-META-1", metadata = new { origin = "forged-source" } }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync(Ct)).Should().Contain("metadata");
        (await Listing(client)).Should().NotContain("ACC-META-1");
    }

    // A body that names an identity is refused: an arrival's identity is resolved by its match keys.
    [Fact]
    public async Task Arrival_that_names_its_identity_is_refused()
    {
        using var host = await StartHost(mapping: null);
        var client = Client(host);

        var response = await client.PostAsJsonAsync(Route, new { id = "victim-canonical-id", accountNumber = "ACC-ID-1" }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await Listing(client)).Should().NotContain("ACC-ID-1");
        (await Listing(client)).Should().NotContain("victim-canonical-id");
    }

    // The bulk intake holds every item to the same rule.
    [Fact]
    public async Task Bulk_arrival_that_names_an_identity_is_refused()
    {
        using var host = await StartHost(mapping: null);
        var client = Client(host);

        var response = await client.PostAsJsonAsync($"{Route}/bulk",
            new object[] { new { accountNumber = "ACC-BULK-1" }, new { id = "victim-canonical-id", accountNumber = "ACC-BULK-2" } }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var listing = await Listing(client);
        listing.Should().NotContain("ACC-BULK-1").And.NotContain("ACC-BULK-2");
    }

    // A request cannot state its own source: X-Canon-Origin and ?origin= are not read.
    [Fact]
    public async Task Origin_the_request_states_is_not_the_arrival_source()
    {
        using var host = await StartHost(mapping: null);
        var client = Client(host);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{Route}?origin=forged-query")
        {
            Content = JsonContent.Create(new { accountNumber = "ACC-ORIGIN-1" })
        };
        request.Headers.Add("X-Canon-Origin", "forged-header");

        var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.IsSuccessStatusCode.Should().BeTrue(body);
        body.Should().NotContain("forged-header").And.NotContain("forged-query");
    }

    // The application's source mapping names the arrival source from the admitted caller.
    [Fact]
    public async Task Source_mapping_names_the_arrival_source()
    {
        using var host = await StartHost(new FixedSourceMapping("mapped-crm"));
        var client = Client(host);
        using var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = JsonContent.Create(new { accountNumber = "ACC-ORIGIN-2" })
        };
        request.Headers.Add("X-Canon-Origin", "forged-header");

        var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.IsSuccessStatusCode.Should().BeTrue(body);
        JsonNode.Parse(body)!["metadata"]!["origin"]!.GetValue<string>().Should().Be("mapped-crm");
        body.Should().NotContain("forged-header");
    }

    // A tag the request supplies lands under the supplied: prefix, so it can never pose as runtime lineage.
    [Fact]
    public async Task Supplied_tag_is_recorded_as_supplied_not_as_lineage()
    {
        using var host = await StartHost(mapping: null);
        var client = Client(host);
        using var request = new HttpRequestMessage(HttpMethod.Post, Route)
        {
            Content = JsonContent.Create(new { accountNumber = "ACC-TAG-1" })
        };
        request.Headers.Add("X-Canon-Tag", "identity:merged-from=victim-canonical-id");

        var response = await client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);

        response.IsSuccessStatusCode.Should().BeTrue(body);
        var tags = JsonNode.Parse(body)!["metadata"]!["tags"]!.AsObject();
        tags.ContainsKey("supplied:identity:merged-from").Should().BeTrue(body);
        tags.ContainsKey("identity:merged-from").Should().BeFalse(body);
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

    // As in CanonWriteGateSpec: the suite holds deliberately malformed Canon models, so the runtime is compiled over the
    // one model under test; the HTTP intake route, catalog, and persistence are the host's own.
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
                new CanonCompositionPlan([new CanonModelPlan(typeof(IntakeOwnedAccount), [])]));
            return builder.BuildConfiguration();
        });

    private static async Task<IHost> StartHost(ICanonSourceMapping? mapping)
    {
        _ = typeof(IntakeOwnedAccount);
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
                .ConfigureServices(services =>
                {
                    OwnRuntime(services);
                    if (mapping is not null) services.AddSingleton(mapping);
                    services.AddKoan().AsWebApi();
                })
                .Configure(_ => { }))
            .StartAsync(Ct);
    }

    private sealed class FixedSourceMapping(string source) : ICanonSourceMapping
    {
        public string? SourceOf(ClaimsPrincipal caller) => source;
    }
}

[Access(read: Access.Anyone, write: Access.Anyone)]
public sealed class IntakeOwnedAccount : CanonEntity
{
    [MatchKey]
    public string AccountNumber { get; set; } = "";
}
