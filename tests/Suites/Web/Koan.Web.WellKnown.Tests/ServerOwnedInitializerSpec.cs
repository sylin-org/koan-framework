using System.Net;
using System.Net.Http.Json;
using System.Text;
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

// SEC-0044: whether a client supplied a server-owned member is what the wire document named, never equality with a
// new instance's initializer, so a member initialized to a moving value (now, a new Guid) is still omittable.
public sealed class ServerOwnedInitializerSpec
{
    private const string Route = "/api/owned-stamps";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Post_that_omits_initialized_server_owned_members_is_accepted()
    {
        using var host = await Start();
        using var client = host.GetTestClient();

        var id = $"stamp-create-{Guid.NewGuid():N}";
        using var created = await client.PostAsJsonAsync(Route, new { id, title = "plain" }, Ct);

        created.StatusCode.Should().BeOneOf(HttpStatusCode.OK, HttpStatusCode.Created);
        var stored = (await OwnedStamp.Get(id, Ct))!;
        stored.Title.Should().Be("plain");
        stored.CreatedAt.Should().NotBe(default);
        stored.Token.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public async Task Put_that_omits_initialized_server_owned_members_is_accepted_and_keeps_the_stored_values()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var put = await client.PutAsync($"{Route}/{seeded.Id}",
            new StringContent("""{"title":"renamed"}""", Encoding.UTF8, "application/json"), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        var stored = (await OwnedStamp.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("renamed");
        stored.CreatedAt.Should().Be(seeded.CreatedAt);
        stored.Token.Should().Be(seeded.Token);
    }

    [Fact]
    public async Task Put_that_names_a_different_server_owned_value_is_refused()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var put = await client.PutAsync($"{Route}/{seeded.Id}",
            new StringContent($$"""{"title":"renamed","token":"{{Guid.NewGuid()}}"}""", Encoding.UTF8, "application/json"), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await put.Content.ReadAsStringAsync(Ct)).Should().Contain("token");
        var stored = (await OwnedStamp.Get(seeded.Id, Ct))!;
        stored.Title.Should().Be("original");
        stored.Token.Should().Be(seeded.Token);
    }

    [Fact]
    public async Task Put_that_echoes_the_stored_server_owned_value_is_accepted()
    {
        using var host = await Start();
        using var client = host.GetTestClient();
        var seeded = await Seed();

        using var put = await client.PutAsync($"{Route}/{seeded.Id}",
            new StringContent($$"""{"title":"renamed","token":"{{seeded.Token}}"}""", Encoding.UTF8, "application/json"), Ct);

        put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync(Ct));
        (await OwnedStamp.Get(seeded.Id, Ct))!.Token.Should().Be(seeded.Token);
    }

    private static Task<OwnedStamp> Seed()
        => new OwnedStamp { Title = "original" }.Save(Ct);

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
                services.AddKoanControllersFrom<OwnedStampsController>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class OwnedStamp : Entity
{
    public string Title { get; set; } = "";

    [ServerOwned]
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    [ServerOwned]
    public Guid Token { get; set; } = Guid.NewGuid();
}

[Route("api/owned-stamps")]
public sealed class OwnedStampsController : EntityController<OwnedStamp>;
