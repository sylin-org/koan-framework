using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Koan.Web.Hooks;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class EntityTiersAndExplicitEndpointsSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Read_and_write_tiers_expose_only_their_tier_routes()
    {
        var hook = new PatchAfterSaveProbeHook();
        using var host = await Start(hook: hook);
        var client = host.GetTestClient();

        var item = await new TieredItem { Name = "Initial" }.Save(Ct);

        (await client.GetAsync($"/tiers/read/{item.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync("/tiers/read", new { name = "Blocked" }, Ct)).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);
        (await client.PostAsJsonAsync("/tiers/read/bulk", new[] { new { name = "Blocked" } }, Ct)).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        var created = await client.PostAsJsonAsync("/tiers/write", new { name = "Created" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync("/tiers/write/bulk", new[] { new { name = "Blocked" } }, Ct)).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        var patched = await client.PatchAsync(
            $"/tiers/write/{item.Id}",
            new StringContent("""{"name":"Patched"}""", Encoding.UTF8, "application/json"),
            Ct);
        patched.StatusCode.Should().Be(HttpStatusCode.OK);
        hook.AfterSaveCount.Should().Be(1);
        hook.AfterPatchCount.Should().Be(1);
        hook.CallOrder.Should().Equal("AfterSave", "AfterPatch");

        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task ExplicitEndpoints_subsets_routes_without_triggering_Declared_semantics()
    {
        using var host = await Start();
        var client = host.GetTestClient();

        var a = await new TieredItem { Name = "Alpha" }.Save(Ct);
        await new TieredItem { Name = "Beta" }.Save(Ct);

        var list = await client.GetAsync("/tiers/explicit?page=1&pageSize=1&sort=Name", Ct);
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        list.Headers.TryGetValues("X-Page", out var pages).Should().BeTrue();
        pages!.Single().Should().Be("1");

        (await client.GetAsync($"/tiers/explicit/{a.Id}", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsJsonAsync("/tiers/explicit", new { name = "Gamma" }, Ct)).StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed);

        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task Aggregates_endpoint_is_gated_outside_development()
    {
        using var host = await Start(environment: "Production", exposeObservability: false);
        var client = host.GetTestClient();

        var response = await client.GetAsync("/.well-known/Koan/aggregates", Ct);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);

        await host.StopAsync(Ct);
    }

    private static async Task<IHost> Start(
        string environment = "Test",
        bool exposeObservability = true,
        PatchAfterSaveProbeHook? hook = null)
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment(environment);
            web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = environment,
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://tiers-{Guid.NewGuid():N}",
                ["Koan:BackgroundServices:Enabled"] = "false",
                ["Koan:Web:Authorization:AllowOpenRemove"] = "true", // ARCH-0155: this assembly's open Entity controllers are consented to in Production
                ["Koan:Data:AllowUnencryptedClassified"] = "true", // SEC-0045: so are its classified fixtures
                ["Koan:Web:ExposeObservabilitySnapshot"] = exposeObservability ? "true" : "false",
            }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<TieredReadController>();
                if (hook is not null) services.AddSingleton<IModelHook<TieredItem>>(hook);
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

[StorageName("tiered_items")]
public sealed class TieredItem : Entity
{
    public string Name { get; set; } = "";
}

[Route("tiers/read")]
public sealed class TieredReadController : EntityReadController<TieredItem>;

[Route("tiers/write")]
public sealed class TieredWriteController : EntityWriteController<TieredItem>;

[Route("tiers/explicit")]
[ExplicitEndpoints]
public sealed class ExplicitSubsetController : EntityController<TieredItem>
{
    [HttpGet("")]
    public override Task<IActionResult> GetCollection(CancellationToken ct) => base.GetCollection(ct);
}

internal sealed class PatchAfterSaveProbeHook : IModelHook<TieredItem>
{
    public int Order => 0;
    public int AfterSaveCount { get; private set; }
    public int AfterPatchCount { get; private set; }
    public List<string> CallOrder { get; } = new();

    public Task OnBeforeFetch(HookContext<TieredItem> context, string id) => Task.CompletedTask;
    public Task OnAfterFetch(HookContext<TieredItem> context, TieredItem? model) => Task.CompletedTask;
    public Task OnBeforeSave(HookContext<TieredItem> context, TieredItem model) => Task.CompletedTask;
    public Task OnAfterSave(HookContext<TieredItem> context, TieredItem model)
    {
        AfterSaveCount++;
        CallOrder.Add("AfterSave");
        return Task.CompletedTask;
    }
    public Task OnBeforeDelete(HookContext<TieredItem> context, TieredItem model) => Task.CompletedTask;
    public Task OnAfterDelete(HookContext<TieredItem> context, TieredItem model) => Task.CompletedTask;
    public Task OnBeforePatch(HookContext<TieredItem> context, string id, object patch) => Task.CompletedTask;
    public Task OnAfterPatch(HookContext<TieredItem> context, TieredItem model)
    {
        AfterPatchCount++;
        CallOrder.Add("AfterPatch");
        return Task.CompletedTask;
    }
}
