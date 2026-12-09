using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Koan.Web.Options;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class PrivilegedWirePolicySpec
{
    [Fact]
    public async Task Secret_and_Redact_are_accepted_on_input_and_stripped_on_REST_output_while_Authorized_Pii_serializes()
    {
        await using var host = await Start();
        var client = host.Client;

        var create = await client.PostAsJsonAsync("/api/privileged-customers", new
        {
            name = "Alice",
            phone = "555-0101",
            region = "us-east",
            internalNote = "vip-tier",
            apiToken = "sk-live-12345"
        });
        create.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);

        var createdJson = JsonNode.Parse(await create.Content.ReadAsStringAsync())!.AsObject();
        var id = createdJson["id"]!.GetValue<string>();
        createdJson["name"]!.GetValue<string>().Should().Be("Alice");
        createdJson["phone"]!.GetValue<string>().Should().Be("555-0101");
        createdJson["region"]!.GetValue<string>().Should().Be("us-east");
        createdJson.ContainsKey("internalNote").Should().BeFalse();
        createdJson.ContainsKey("apiToken").Should().BeFalse();

        var stored = await PrivilegedCustomer.Get(id);
        stored.Should().NotBeNull();
        stored!.Phone.Should().Be("555-0101");
        stored.Region.Should().Be("us-east");
        stored.InternalNote.Should().Be("vip-tier");
        stored.ApiToken.Should().Be("sk-live-12345");

        var getResponse = await client.GetAsync($"/api/privileged-customers/{id}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var fetched = JsonNode.Parse(await getResponse.Content.ReadAsStringAsync())!.AsObject();
        fetched["phone"]!.GetValue<string>().Should().Be("555-0101");
        fetched["region"]!.GetValue<string>().Should().Be("us-east");
        fetched.ContainsKey("internalNote").Should().BeFalse();
        fetched.ContainsKey("apiToken").Should().BeFalse();
    }

    [Theory]
    [InlineData("filter=%7B%22ApiToken%22%3A%22sk-live-12345%22%7D")]
    [InlineData("filter=%7B%22InternalNote%22%3A%22vip-tier%22%7D")]
    [InlineData("sort=ApiToken")]
    [InlineData("sort=InternalNote")]
    public async Task Filter_and_sort_refuse_WriteOnly_and_Redact_fields_even_without_Access_attribute(string query)
    {
        await using var host = await Start();
        await new PrivilegedCustomer
        {
            Name = "Bob",
            Phone = "555-0202",
            Region = "eu-west",
            InternalNote = "vip-tier",
            ApiToken = "sk-live-12345"
        }.Save();

        var response = await host.Client.GetAsync("/api/privileged-customers?" + query);
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Forbidden, HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("sk-live-12345").And.NotContain("vip-tier");
    }

    [Fact]
    public async Task Filter_allows_Authorized_Privileged_field_when_endpoint_admits_caller()
    {
        await using var host = await Start();
        await new PrivilegedCustomer
        {
            Name = "Carol",
            Phone = "555-0303",
            Region = "ap-south",
            InternalNote = "hidden-note",
            ApiToken = "sk-secret"
        }.Save();

        var response = await host.Client.GetAsync("/api/privileged-customers?filter=%7B%22Region%22%3A%22ap-south%22%7D");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().Contain("Carol").And.Contain("ap-south").And.Contain("555-0303");
        body.Should().NotContain("hidden-note").And.NotContain("sk-secret");
    }

    [Theory]
    [InlineData("test", "/apiToken", null)]
    [InlineData("test", "/internalNote", null)]
    [InlineData("copy", "/name", "/apiToken")]
    [InlineData("move", "/name", "/internalNote")]
    public async Task Patch_denies_reading_WriteOnly_or_Redact_fields(string op, string path, string? from)
    {
        await using var host = await Start();
        var customer = await new PrivilegedCustomer
        {
            Name = "Dan",
            Phone = "555-0404",
            Region = "us-west",
            InternalNote = "vip-note",
            ApiToken = "sk-original"
        }.Save();

        var patchDoc = new JsonArray(new JsonObject { ["op"] = op, ["path"] = path, ["from"] = from, ["value"] = "x" });
        using var content = new StringContent(patchDoc.ToJsonString(), System.Text.Encoding.UTF8, "application/json-patch+json");
        var response = await host.Client.PatchAsync($"/api/privileged-customers/{customer.Id}", content);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Patch_replace_updates_Secret_without_disclosing_it_in_response()
    {
        await using var host = await Start();
        var customer = await new PrivilegedCustomer
        {
            Name = "Eve",
            Phone = "555-0505",
            Region = "us-central",
            InternalNote = "vip-note",
            ApiToken = "sk-old"
        }.Save();

        using var content = new StringContent(
            """[{"op":"replace","path":"/apiToken","value":"sk-rotated"}]""",
            System.Text.Encoding.UTF8,
            "application/json-patch+json");
        var response = await host.Client.PatchAsync($"/api/privileged-customers/{customer.Id}", content);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain("sk-rotated").And.NotContain("vip-note");
        (await PrivilegedCustomer.Get(customer.Id))!.ApiToken.Should().Be("sk-rotated");
    }

    [Fact]
    public void RequireUnconditional_rejects_types_with_WriteOnly_or_Redact_members()
    {
        Action act = () => FieldAccess.RequireUnconditional(typeof(PrivilegedCustomer));
        act.Should().Throw<NotSupportedException>();
    }

    private static async Task<RunningHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseEnvironment("Test");
            web.UseTestServer();
            web.UseSetting("Koan:BackgroundServices:Enabled", "false");
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddProblemDetails();
                services.AddKoanControllersFrom<PrivilegedCustomersController>();
                services.Configure<WebPipelineOptions>(options => options.UseExceptionHandler = true);
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync();
        return new RunningHost(host);
    }

    private sealed class RunningHost(IHost host) : IAsyncDisposable
    {
        public HttpClient Client { get; } = host.GetTestClient();

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await host.StopAsync();
            host.Dispose();
        }
    }
}

[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class PrivilegedCustomer : Entity
{
    public string Name { get; set; } = "";

    [Pii]
    public string Phone { get; set; } = "";

    [Privileged]
    public string Region { get; set; } = "";

    [Privileged(Wire = WirePolicy.Redact)]
    public string InternalNote { get; set; } = "";

    [Secret]
    public string ApiToken { get; set; } = "";
}

[Route("api/privileged-customers")]
public sealed class PrivilegedCustomersController : EntityController<PrivilegedCustomer>;
