using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class VersionETagSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Version_emits_ETag_and_enforces_IfMatch_across_Put_Patch_and_Delete()
    {
        using var host = await Start();
        var client = host.GetTestClient();

        // Create via POST -> emits ETag "1"
        var created = await client.PostAsJsonAsync("/versioned-items", new { id = "v-1", title = "V1" }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK);
        created.Headers.ETag!.Tag.Should().Be("\"1\"");

        // GET by id -> emits ETag "1"
        var fetched = await client.GetAsync("/versioned-items/v-1", Ct);
        fetched.StatusCode.Should().Be(HttpStatusCode.OK);
        fetched.Headers.ETag!.Tag.Should().Be("\"1\"");

        // PUT with matching If-Match "1" -> 200 and ETag "2"
        using (var putOk = new HttpRequestMessage(HttpMethod.Put, "/versioned-items/v-1")
        {
            Content = JsonContent.Create(new { title = "V2" })
        })
        {
            putOk.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            var resp = await client.SendAsync(putOk, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            resp.Headers.ETag!.Tag.Should().Be("\"2\"");
        }

        // PUT with stale If-Match "1" -> 412 Precondition Failed
        using (var putStale = new HttpRequestMessage(HttpMethod.Put, "/versioned-items/v-1")
        {
            Content = JsonContent.Create(new { title = "Stale" })
        })
        {
            putStale.Headers.TryAddWithoutValidation("If-Match", "\"1\"");
            var resp = await client.SendAsync(putStale, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        }

        // PUT with stale body version and NO If-Match -> 409 Conflict
        var putConflict = await client.PutAsJsonAsync("/versioned-items/v-1", new { title = "Conflict", version = 1L }, Ct);
        putConflict.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // PATCH with unparseable If-Match -> 412 Precondition Failed
        using (var patchBad = new HttpRequestMessage(HttpMethod.Patch, "/versioned-items/v-1")
        {
            Content = new StringContent("""{"title":"Bad"}""", Encoding.UTF8, "application/json")
        })
        {
            patchBad.Headers.TryAddWithoutValidation("If-Match", "\"not-a-long\"");
            var resp = await client.SendAsync(patchBad, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        }

        // PATCH with matching If-Match "2" -> 200 and ETag "3"
        using (var patchOk = new HttpRequestMessage(HttpMethod.Patch, "/versioned-items/v-1")
        {
            Content = new StringContent("""{"title":"V3"}""", Encoding.UTF8, "application/json")
        })
        {
            patchOk.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
            var resp = await client.SendAsync(patchOk, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
            resp.Headers.ETag!.Tag.Should().Be("\"3\"");
        }

        // DELETE with stale If-Match "2" -> 412 Precondition Failed
        using (var delStale = new HttpRequestMessage(HttpMethod.Delete, "/versioned-items/v-1"))
        {
            delStale.Headers.TryAddWithoutValidation("If-Match", "\"2\"");
            var resp = await client.SendAsync(delStale, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);
        }

        // DELETE with matching If-Match "3" -> 200
        using (var delOk = new HttpRequestMessage(HttpMethod.Delete, "/versioned-items/v-1"))
        {
            delOk.Headers.TryAddWithoutValidation("If-Match", "\"3\"");
            var resp = await client.SendAsync(delOk, Ct);
            resp.StatusCode.Should().Be(HttpStatusCode.OK);
        }

        (await client.GetAsync("/versioned-items/v-1", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        await host.StopAsync(Ct);
    }

    private static async Task<IHost> Start()
    {
        var host = Host.CreateDefaultBuilder().ConfigureWebHost(web =>
        {
            web.UseTestServer();
            web.UseEnvironment("Test");
            web.ConfigureAppConfiguration((_, cfg) => cfg.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Koan:Environment"] = "Test",
                ["Koan:Data:Sources:Default:Adapter"] = "inmemory",
                ["Koan:Data:Sources:Default:ConnectionString"] = $"memory://version-{Guid.NewGuid():N}",
                ["Koan:BackgroundServices:Enabled"] = "false",
            }));
            web.ConfigureServices(services =>
            {
                services.AddKoan();
                services.AddKoanControllersFrom<VersionedItemsController>();
            });
            web.Configure(_ => { });
        }).Build();
        await host.StartAsync(Ct);
        return host;
    }
}

[StorageName("versioned_items")]
public sealed class VersionedItem : Entity
{
    public string Title { get; set; } = "";

    [Version]
    public long Version { get; set; }
}

[Route("versioned-items")]
public sealed class VersionedItemsController : EntityController<VersionedItem>;
