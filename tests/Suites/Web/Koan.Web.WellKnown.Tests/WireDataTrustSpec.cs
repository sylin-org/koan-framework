using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.SoftDelete;
using Koan.Web.Authorization;
using Koan.Web.Context;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

// Wire writes hold two trust boundaries Data leaves to trusted code: a soft-deleted row comes back only for a caller who may
// remove it, and a body's __koan_type picks only a variant the caller may write.
public sealed class WireDataTrustSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_writer_without_remove_cannot_restore_a_soft_deleted_row_by_replacing_it()
    {
        using var host = await Start();
        var deleted = await SeedDeleted();

        using var put = await Client(host, "bob").PutAsJsonAsync($"/api/wire-notes/{deleted.Id}", new { title = "revived" }, Ct);

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireNote.Get(deleted.Id, Ct)).Should().BeNull("the row stays deleted");
    }

    [Fact]
    public async Task A_writer_without_remove_cannot_restore_a_soft_deleted_row_by_posting_its_id()
    {
        using var host = await Start();
        var deleted = await SeedDeleted();

        using var post = await Client(host, "bob").PostAsJsonAsync("/api/wire-notes", new { id = deleted.Id, title = "revived" }, Ct);

        post.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireNote.Get(deleted.Id, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_bulk_write_naming_a_soft_deleted_row_is_refused_whole()
    {
        using var host = await Start();
        var deleted = await SeedDeleted();
        var fresh = Guid.NewGuid().ToString("N");

        using var bulk = await Client(host, "bob").PostAsJsonAsync("/api/wire-notes/bulk",
            new[] { new { id = fresh, title = "new" }, new { id = deleted.Id, title = "revived" } }, Ct);

        bulk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireNote.Get(deleted.Id, Ct)).Should().BeNull();
        (await WireNote.Get(fresh, Ct)).Should().BeNull("a refused batch writes nothing");
    }

    [Fact]
    public async Task A_caller_who_may_remove_restores_a_soft_deleted_row_with_a_write()
    {
        using var host = await Start();
        var deleted = await SeedDeleted();

        using var put = await Client(host, "ada", admin: true).PutAsJsonAsync($"/api/wire-notes/{deleted.Id}", new { title = "revived" }, Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        (await WireNote.Get(deleted.Id, Ct))!.Title.Should().Be("revived");
    }

    [Fact]
    public async Task A_writer_still_creates_and_replaces_live_rows_with_a_chosen_id()
    {
        using var host = await Start();
        var fresh = Guid.NewGuid().ToString("N");
        var client = Client(host, "bob");

        using var created = await client.PutAsJsonAsync($"/api/wire-notes/{fresh}", new { title = "first" }, Ct);
        using var replaced = await client.PutAsJsonAsync($"/api/wire-notes/{fresh}", new { title = "second" }, Ct);

        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));
        replaced.StatusCode.Should().Be(HttpStatusCode.OK, await replaced.Content.ReadAsStringAsync(Ct));
        (await WireNote.Get(fresh, Ct))!.Title.Should().Be("second");
    }

    [Fact]
    public async Task In_process_restore_stays_trusted()
    {
        using var host = await Start();
        var deleted = await SeedDeleted();

        using (WireNote.WithDeleted())
            await (await WireNote.Get(deleted.Id, Ct))!.Restore(Ct);

        (await WireNote.Get(deleted.Id, Ct)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_body_naming_a_variant_the_caller_may_not_write_is_refused()
    {
        using var host = await Start();
        var anime = EntityTypeCatalog.TypeId(typeof(WireAnime));

        using var post = await Client(host, "bob").PostAsJsonAsync("/api/wire-media",
            new Dictionary<string, object> { ["__koan_type"] = anime, ["title"] = "sneaky" }, Ct);

        post.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireMedia.All(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_variant_body_is_refused_on_replace_and_in_a_batch_too()
    {
        using var host = await Start();
        var anime = EntityTypeCatalog.TypeId(typeof(WireAnime));
        var existing = await new WireMedia { Title = "plain" }.Save(Ct);
        var client = Client(host, "bob");

        using var put = await client.PutAsJsonAsync($"/api/wire-media/{existing.Id}",
            new Dictionary<string, object> { ["__koan_type"] = anime, ["title"] = "sneaky" }, Ct);
        using var bulk = await client.PostAsJsonAsync("/api/wire-media/bulk",
            new[] { new Dictionary<string, object> { ["__koan_type"] = anime, ["title"] = "sneaky" } }, Ct);

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        bulk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await WireMedia.Get(existing.Id, Ct))!.Should().BeOfType<WireMedia>().Which.Title.Should().Be("plain");
    }

    [Fact]
    public async Task A_caller_admitted_to_write_the_variant_may_name_it()
    {
        using var host = await Start();
        var anime = EntityTypeCatalog.TypeId(typeof(WireAnime));

        using var post = await Client(host, "ada", admin: true).PostAsJsonAsync("/api/wire-media",
            new Dictionary<string, object> { ["__koan_type"] = anime, ["title"] = "allowed" }, Ct);

        post.IsSuccessStatusCode.Should().BeTrue(await post.Content.ReadAsStringAsync(Ct));
        (await WireMedia.All(Ct)).Should().ContainSingle().Which.Should().BeOfType<WireAnime>();
    }

    [Fact]
    public async Task A_body_naming_no_variant_or_the_route_type_behaves_as_before()
    {
        using var host = await Start();
        var root = EntityTypeCatalog.TypeId(typeof(WireMedia));
        var client = Client(host, "bob");

        using var bare = await client.PostAsJsonAsync("/api/wire-media", new { title = "bare" }, Ct);
        using var named = await client.PostAsJsonAsync("/api/wire-media",
            new Dictionary<string, object> { ["__koan_type"] = root, ["title"] = "named" }, Ct);

        bare.IsSuccessStatusCode.Should().BeTrue(await bare.Content.ReadAsStringAsync(Ct));
        named.IsSuccessStatusCode.Should().BeTrue(await named.Content.ReadAsStringAsync(Ct));
        (await WireMedia.All(Ct)).Should().HaveCount(2).And.AllBeOfType<WireMedia>();
    }

    private static async Task<WireNote> SeedDeleted()
    {
        var note = await new WireNote { Title = "gone" }.Save(Ct);
        await note.Remove(Ct);
        (await WireNote.Get(note.Id, Ct)).Should().BeNull("the removal soft-deleted the row");
        return note;
    }

    private static HttpClient Client(IHost host, string subject, bool admin = false)
    {
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Subject", subject);
        if (admin) client.DefaultRequestHeaders.Add("X-Test-Role", "admin");
        return client;
    }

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
                services.AddKoanControllersFrom<WireNotesController>();
                services.AddScoped<IWebContextContributor, WireTrustContext>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

public sealed class WireTrustContext : IWebContextContributor
{
    public ValueTask Contribute(WebContext context)
    {
        var path = context.HttpContext.Request.Path;
        if (!path.StartsWithSegments("/api/wire-notes") && !path.StartsWithSegments("/api/wire-media"))
            return ValueTask.CompletedTask;
        var subject = context.HttpContext.Request.Headers["X-Test-Subject"].ToString();
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, subject)], "test");
        if (context.HttpContext.Request.Headers["X-Test-Role"] == "admin")
            identity.AddClaim(new Claim(ClaimTypes.Role, "admin"));
        context.UsePrincipal(new ClaimsPrincipal(identity));
        return ValueTask.CompletedTask;
    }
}

[SoftDelete]
[Access(read: Access.Anyone, write: Access.Authenticated, remove: "is:admin")]
public sealed class WireNote : Entity
{
    public string Title { get; set; } = "";
}

[Route("api/wire-notes")]
public sealed class WireNotesController : EntityController<WireNote>;

[Access(read: Access.Anyone, write: Access.Authenticated, remove: Access.Authenticated)]
public class WireMedia : Entity
{
    public string Title { get; set; } = "";
}

// SEC-0047: a variant declares no [Access] of its own (its family's gate is its root's); its stricter write is the
// application's realization for it.
public sealed class WireAnime : WireMedia
{
    public int? Episodes { get; set; }
}

public sealed class WireAnimeAccess : EntityAccess<WireAnime>
{
    protected override ActionGate WriteGate => Gate.Is("admin");
}

[Route("api/wire-media")]
public sealed class WireMediaController : EntityController<WireMedia>;
