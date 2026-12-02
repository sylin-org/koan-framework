using Koan.Data.Core.Model;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Koan.Data.Core;
using Koan.Testing.Integration;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Mvc;

namespace Koan.Web.WellKnown.Tests;

public sealed class HostScopedNote : Entity
{
    public string Title { get; set; } = "";
}

[Route(PerRequestHostScopeSpec.Route)]
public sealed class HostScopedNotesController : EntityController<HostScopedNote>;

/// <summary>
/// WEB-0096 (Decision D): two in-process <c>KoanWebTestHost</c> instances, each over its own InMemory store, serve
/// Entity statics from their own host on every HTTP request. TestServer runs a request without the caller's async flow,
/// so without the per-request <c>AppHost.PushScope(ctx.RequestServices)</c> middleware every request on either host
/// resolves the process-wide root that the host started last attached, and both hosts read and write one store.
/// <para>Revert: remove the outermost <c>AppHost.PushScope(ctx.RequestServices)</c> middleware from
/// <c>KoanWebStartupFilter.Configure</c>; host A's writes then land in host B's store and B can read them.</para>
/// </summary>
public sealed class PerRequestHostScopeSpec
{
    public const string Route = "api/host-scoped-notes";

    private const string SharedId = "note-1";
    private const string OnlyOnA = "note-a";
    private const string TitleField = "title";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_hosts_over_distinct_InMemory_stores_serve_each_request_from_their_own_store()
    {
        // Started in order: B attaches the process-wide AppHost root last, which is where an unscoped request on A would land.
        await using var hostA = await KoanWebTestHost.Start(ct: Ct);
        await using var hostB = await KoanWebTestHost.Start(ct: Ct);
        using var clientA = hostA.AsUser("alice");
        using var clientB = hostB.AsUser("bob");

        await Create(clientA, OnlyOnA, "written through A");
        await Create(clientA, SharedId, "A's copy");
        await Create(clientB, SharedId, "B's copy");

        (await TitleOf(clientA, OnlyOnA)).Should().Be("written through A", "host A reads its own write");
        using (var missing = await clientB.GetAsync($"/{Route}/{OnlyOnA}", Ct))
            missing.StatusCode.Should().Be(HttpStatusCode.NotFound,
                "host B's store never received host A's write: " + await missing.Content.ReadAsStringAsync(Ct));

        (await TitleOf(clientA, SharedId)).Should().Be("A's copy", "the same id resolves in host A's store on host A");
        (await TitleOf(clientB, SharedId)).Should().Be("B's copy", "the same id resolves in host B's store on host B");
    }

    private static async Task Create(HttpClient client, string id, string title)
    {
        using var created = await client.PostAsJsonAsync($"/{Route}", new { id, title }, Ct);
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<string?> TitleOf(HttpClient client, string id)
    {
        using var read = await client.GetAsync($"/{Route}/{id}", Ct);
        var body = await read.Content.ReadAsStringAsync(Ct);
        read.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonNode.Parse(body)![TitleField]!.GetValue<string>();
    }
}
