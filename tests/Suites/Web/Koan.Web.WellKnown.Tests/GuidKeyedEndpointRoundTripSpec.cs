using Koan.Data.Core.Model;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.WellKnown.Tests;

public sealed class GuidKeyedGadget : Entity<Guid>
{
    public string Title { get; set; } = "";

    public int Quantity { get; set; }
}

[Route(GuidKeyedEndpointRoundTripSpec.Route)]
public sealed class GuidKeyedGadgetsController : EntityController<GuidKeyedGadget>;

/// <summary>
/// ARCH-0150: the endpoint service for a value-keyed Entity is closed through the Entity's generated operations
/// (<c>EntityOperations.Accept</c>) instead of <c>MakeGenericType(entity, key)</c>. A <see cref="Guid"/>-keyed Entity still
/// creates, reads, patches and deletes through <c>EntityController&lt;T&gt;</c>, with the route segment parsed into its
/// key type. Regression guard for the collapse (the reflective close also runs under the JIT, so this proves parity,
/// not the NativeAOT gain, which <c>aot-verify.ps1</c> owns).
/// </summary>
public sealed class GuidKeyedEndpointRoundTripSpec
{
    public const string Route = "api/guid-gadgets";

    private const string MergePatch = "application/merge-patch+json";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_Guid_keyed_entity_round_trips_GET_POST_PATCH_DELETE_through_EntityController()
    {
        await using var host = await KoanWebTestHost.Start(ct: Ct);
        using var client = host.AsUser("alice");
        var id = Guid.CreateVersion7();

        using (var created = await client.PostAsJsonAsync($"/{Route}", new { id, title = "Widget", quantity = 1 }, Ct))
            created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));

        var read = await Read(client, id);
        Guid.Parse(read["id"]!.GetValue<string>()).Should().Be(id);
        read["title"]!.GetValue<string>().Should().Be("Widget");

        using (var patch = new HttpRequestMessage(HttpMethod.Patch, $"/{Route}/{id}")
               { Content = new StringContent("{\"title\":\"Gadget\",\"quantity\":3}", Encoding.UTF8, MergePatch) })
        using (var patched = await client.SendAsync(patch, Ct))
            patched.StatusCode.Should().Be(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(Ct));

        var afterPatch = await Read(client, id);
        afterPatch["title"]!.GetValue<string>().Should().Be("Gadget");
        afterPatch["quantity"]!.GetValue<int>().Should().Be(3);
        (await GuidKeyedGadget.Get(id, Ct))!.Title.Should().Be("Gadget", "the Entity statics read the same store");

        using (var collection = await client.GetAsync($"/{Route}", Ct))
        {
            var body = await collection.Content.ReadAsStringAsync(Ct);
            collection.StatusCode.Should().Be(HttpStatusCode.OK, body);
            body.Should().Contain(id.ToString());
        }

        using (var deleted = await client.DeleteAsync($"/{Route}/{id}", Ct))
            deleted.IsSuccessStatusCode.Should().BeTrue(await deleted.Content.ReadAsStringAsync(Ct));

        using (var gone = await client.GetAsync($"/{Route}/{id}", Ct))
            gone.StatusCode.Should().Be(HttpStatusCode.NotFound, await gone.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject> Read(HttpClient client, Guid id)
    {
        using var response = await client.GetAsync($"/{Route}/{id}", Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)!.AsObject();
    }
}
