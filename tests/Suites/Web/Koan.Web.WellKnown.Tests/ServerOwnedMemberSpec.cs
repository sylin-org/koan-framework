using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Authorization;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

// SEC-0044: a server-owned member is shown on the wire and never bound from it.
public sealed class ServerOwnedMemberSpec
{
    private const string Route = "/api/owned-receipts";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A client may send back the server-owned value it read: a replacement carrying the stored value is accepted.
    [Fact]
    public async Task Put_that_sends_back_the_stored_server_owned_value_is_accepted()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        var body = JsonNode.Parse(await client.GetStringAsync($"{Route}/{seeded.Id}", Ct))!.AsObject();
        body["title"] = "renamed";

        using var put = await client.PutAsync($"{Route}/{seeded.Id}", Json(body.ToJsonString()), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var stored = (await OwnedReceipt.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("renamed");
        stored.Ledger.Should().Be("server-ledger");
        stored.Stamp!.Seal.Should().Be("server-seal");
    }

    // A replacement that changes a server-owned value is refused, names the member, and leaves the stored value.
    [Fact]
    public async Task Put_that_changes_a_server_owned_value_is_refused_and_the_stored_value_stays()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        var body = JsonNode.Parse(await client.GetStringAsync($"{Route}/{seeded.Id}", Ct))!.AsObject();
        body["title"] = "renamed";
        body["ledger"] = "client-ledger";

        using var put = await client.PutAsync($"{Route}/{seeded.Id}", Json(body.ToJsonString()), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await put.Content.ReadAsStringAsync(Ct)).Should().Contain("ledger");
        var stored = (await OwnedReceipt.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("original");
        stored.Ledger.Should().Be("server-ledger");
    }

    // A replacement that omits a server-owned member keeps the stored value instead of clearing it.
    [Fact]
    public async Task Put_that_omits_a_server_owned_value_keeps_the_stored_one()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var put = await client.PutAsync($"{Route}/{seeded.Id}",
            Json("""{"title":"renamed","stamp":{"note":"edited"}}"""), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var stored = (await OwnedReceipt.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("renamed");
        stored.Ledger.Should().Be("server-ledger");
        stored.Stamp!.Seal.Should().Be("server-seal");
        stored.Stamp.Note.Should().Be("edited");
    }

    // A create carries no stored value to send back, so any server-owned value it supplies is refused.
    [Fact]
    public async Task Post_that_supplies_a_server_owned_value_is_refused_and_stores_nothing()
    {
        using var host = await Start();
        using var client = host.GetTestClient();

        var id = $"owned-create-{Guid.NewGuid():N}";
        using var created = await client.PostAsJsonAsync(Route,
            new { id, title = "forged", stamp = new { seal = "client-seal" } }, Ct);

        created.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await created.Content.ReadAsStringAsync(Ct)).Should().Contain("seal");
        (await OwnedReceipt.Get(id, Ct)).Should().BeNull();
    }

    // A create that names no server-owned member is accepted as before.
    [Fact]
    public async Task Post_without_server_owned_values_is_accepted()
    {
        using var host = await Start();
        using var client = host.GetTestClient();

        var id = $"owned-plain-{Guid.NewGuid():N}";
        using var created = await client.PostAsJsonAsync(Route, new { id, title = "plain" }, Ct);

        created.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        (await OwnedReceipt.Get(id, Ct))!.Title.Should().Be("plain");
    }

    // A merge patch that changes a nested server-owned value is refused; the stored value stays.
    [Fact]
    public async Task Merge_patch_that_changes_a_nested_server_owned_value_is_refused()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{Route}/{seeded.Id}")
        {
            Content = new StringContent("""{"stamp":{"seal":"client-seal"}}""", Encoding.UTF8, "application/merge-patch+json")
        };
        using var patch = await client.SendAsync(request, Ct);

        patch.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await OwnedReceipt.Get(seeded.Id, Ct))!.Stamp!.Seal.Should().Be("server-seal");
    }

    // A JSON Patch that writes the stored value back is accepted, so a client may round-trip what it read.
    [Fact]
    public async Task Json_patch_that_writes_the_stored_value_back_is_accepted()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var request = new HttpRequestMessage(HttpMethod.Patch, $"{Route}/{seeded.Id}")
        {
            Content = new StringContent(
                """[{"op":"replace","path":"/ledger","value":"server-ledger"},{"op":"replace","path":"/title","value":"patched"}]""",
                Encoding.UTF8, "application/json-patch+json")
        };
        using var patch = await client.SendAsync(request, Ct);

        patch.StatusCode.Should().Be(HttpStatusCode.OK, await patch.Content.ReadAsStringAsync(Ct));
        var stored = (await OwnedReceipt.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("patched");
        stored.Ledger.Should().Be("server-ledger");
    }

    // A bulk upsert holds every item to the rule: one item that changes a server-owned value refuses the batch.
    [Fact]
    public async Task Bulk_upsert_that_changes_a_server_owned_value_is_refused()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var bulk = await client.PostAsJsonAsync($"{Route}/bulk",
            new[] { new { id = seeded.Id, title = "bulk", ledger = "client-ledger" } }, Ct);

        bulk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var stored = (await OwnedReceipt.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("original");
        stored.Ledger.Should().Be("server-ledger");
    }

    // Trusted code is unaffected: an in-process save sets a server-owned member freely.
    [Fact]
    public async Task In_process_save_sets_a_server_owned_member_freely()
    {
        using var host = await Start();
        var seeded = await Seed();

        seeded.Ledger = "rebooked";
        await seeded.Save(Ct);

        (await OwnedReceipt.Get(seeded.Id, Ct))!.Ledger.Should().Be("rebooked");
    }

    // The declaration is folded once on the Entity descriptor, where the generated registration compiles it.
    [Fact]
    public void A_server_owned_member_is_folded_on_the_descriptor()
    {
        var descriptor = EntityDescriptor.For<OwnedReceipt>();

        descriptor.Member(nameof(OwnedReceipt.Ledger))!.Policy.IsWireWriteDenied.Should().BeTrue();
        descriptor.Member(nameof(OwnedReceipt.Ledger))!.Has(EntityMemberFlags.ServerOwned).Should().BeTrue();
        descriptor.Member(nameof(OwnedReceipt.Ledger))!.Policy.IsWireReadDenied.Should().BeFalse();
        descriptor.Member(nameof(OwnedReceipt.Title))!.Policy.IsWireWriteDenied.Should().BeFalse();
    }

    private static Task<OwnedReceipt> Seed()
        => new OwnedReceipt
        {
            Title = "original",
            Ledger = "server-ledger",
            Stamp = new OwnedSeal { Seal = "server-seal", Note = "first" }
        }.Save(Ct);

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static async Task<IHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseEnvironment("Test");
            web.UseTestServer();
            web.UseSetting("Koan:BackgroundServices:Enabled", "false");
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<OwnedReceiptsController>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class OwnedReceipt : Entity
{
    public string Title { get; set; } = "";

    [ServerOwned]
    public string Ledger { get; set; } = "";

    public OwnedSeal? Stamp { get; set; }
}

public sealed record OwnedSeal
{
    [ServerOwned]
    public string Seal { get; set; } = "";

    public string? Note { get; set; }
}

[Route("api/owned-receipts")]
public sealed class OwnedReceiptsController : EntityController<OwnedReceipt>;
