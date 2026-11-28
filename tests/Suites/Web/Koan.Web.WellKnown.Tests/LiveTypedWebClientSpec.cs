using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Net;
using System.Text.Json.Serialization;
using AwesomeAssertions;
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core;
using Koan.Data.Core.Commands;
using Koan.Data.Core.Model;
using Koan.Testing.Integration;
using Koan.Web.Attributes;
using Koan.Web.Authorization;
using Koan.Web.Client;
using Koan.Web.Controllers;
using Koan.Web.Extensions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Koan.Web.WellKnown.Tests;

public sealed class LiveTypedWebClientSpec
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Typed_client_endpoints_respect_environment_and_ExposeTypedClient_gate()
    {
        // Development -> 200 OK by default
        await using (var devHost = await KoanWebTestHost.Start(environment: "Development", ct: Ct))
        {
            var scriptResp = await devHost.Client.GetAsync("/_koan/client.mjs", Ct);
            scriptResp.StatusCode.Should().Be(HttpStatusCode.OK);
            scriptResp.Headers.CacheControl!.NoStore.Should().BeTrue();
            scriptResp.Content.Headers.ContentType!.MediaType.Should().Be("application/javascript");

            var dtsResp = await devHost.Client.GetAsync("/_koan/client.d.ts", Ct);
            dtsResp.StatusCode.Should().Be(HttpStatusCode.OK);
            dtsResp.Headers.CacheControl!.NoStore.Should().BeTrue();
        }

        // Development with ExposeTypedClient = false -> 404 NotFound
        await using (var devOptOutHost = await KoanWebTestHost.Start(
            environment: "Development",
            settings: new Dictionary<string, string?> { ["Koan:Web:ExposeTypedClient"] = "false" },
            ct: Ct))
        {
            (await devOptOutHost.Client.GetAsync("/_koan/client.mjs", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await devOptOutHost.Client.GetAsync("/_koan/client.d.ts", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // Production -> 404 NotFound by default
        await using (var prodHost = await KoanWebTestHost.Start(environment: "Production", ct: Ct))
        {
            (await prodHost.Client.GetAsync("/_koan/client.mjs", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await prodHost.Client.GetAsync("/_koan/client.d.ts", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // Production with ExposeTypedClient = true -> 200 OK
        await using (var prodOptInHost = await KoanWebTestHost.Start(
            environment: "Production",
            settings: new Dictionary<string, string?> { ["Koan:Web:ExposeTypedClient"] = "true" },
            ct: Ct))
        {
            (await prodOptInHost.Client.GetAsync("/_koan/client.mjs", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
            (await prodOptInHost.Client.GetAsync("/_koan/client.d.ts", Ct)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Generated_client_mjs_and_dts_reflect_entities_capabilities_field_policies_transitions_and_commands()
    {
        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);

        var script = await host.Client.GetStringAsync("/_koan/client.mjs", Ct);
        var dts = await host.Client.GetStringAsync("/_koan/client.d.ts", Ct);

        // Runtime client exports, helpers, and error class
        script.Should().Contain("export class KoanApiError extends Error");
        script.Should().Contain("export function createKoanClient(options = {})");
        script.Should().Contain("export const koan = createKoanClient();");
        script.Should().Contain("Idempotency-Key");
        script.Should().Contain("If-Match");
        script.Should().Contain("Object.defineProperty(value, \"$etag\"");
        script.Should().Contain("EventSource");
        script.Should().Contain("/api/live-todos/stream");

        // Exposed entity collections, search, transitions, live(), and [Command]
        script.Should().Contain("liveTodos:");
        script.Should().Contain("liveTickets:");
        script.Should().Contain("liveVaultItems:");
        script.Should().Contain("\"triage\"");
        script.Should().Contain("\"resolve\"");
        script.Should().Contain("\"reopen\"");
        script.Should().Contain("issueLiveReceipt:");
        script.Should().Contain("api.live =");

        // TypeScript declarations
        dts.Should().Contain("export declare const koan: KoanClient;");
        dts.Should().Contain("export interface KoanLiveSubscription<T>");
        dts.Should().Contain("export interface KoanProblemDetails");
        dts.Should().Contain("liveTodos:");
        dts.Should().Contain("search(q: string");
        dts.Should().Contain("live(onChange:");
        dts.Should().Contain("\"reopen\" | \"resolve\" | \"triage\"");
        dts.Should().Contain("issueLiveReceipt(payload: IssueLiveReceiptCommandInput");

        // FieldPolicy, [Secret], Redact, [IgnoreStorage], [NotMapped], [Timestamp], [JsonPropertyName]
        var readInterfaceStart = dts.IndexOf("export interface LiveVaultItem {", StringComparison.Ordinal);
        readInterfaceStart.Should().BeGreaterThanOrEqualTo(0);
        var readInterfaceEnd = dts.IndexOf('}', readInterfaceStart);
        var readInterface = dts[readInterfaceStart..readInterfaceEnd];

        readInterface.Should().Contain("display_label: string;");
        readInterface.Should().Contain("readonly createdAt: string;");
        readInterface.Should().NotContain("apiSecret");
        readInterface.Should().NotContain("redactedNote");
        readInterface.Should().NotContain("ephemeralScratch");
        readInterface.Should().NotContain("unmappedTag");

        var inputInterfaceStart = dts.IndexOf("export interface LiveVaultItemInput {", StringComparison.Ordinal);
        inputInterfaceStart.Should().BeGreaterThanOrEqualTo(0);
        var inputInterfaceEnd = dts.IndexOf('}', inputInterfaceStart);
        var inputInterface = dts[inputInterfaceStart..inputInterfaceEnd];

        inputInterface.Should().Contain("display_label: string;");
        inputInterface.Should().Contain("apiSecret?: string;");
        inputInterface.Should().Contain("@writeOnly");
        inputInterface.Should().NotContain("redactedNote");
        inputInterface.Should().NotContain("ephemeralScratch");
        inputInterface.Should().NotContain("unmappedTag");
    }

    [Fact]
    public async Task KoanEntityClient_executes_CRUD_ETag_IfMatch_Search_Transition_and_Command_with_idempotency()
    {
        IssueLiveReceiptCommand.Reset();
        await using var host = await KoanWebTestHost.Start(
            configureServices: services => services.AddKoanEntityClient<LiveTodo>("/api/live-todos"),
            environment: "Development",
            ct: Ct);

        // DI registration helper resolves KoanEntityClient<TEntity>
        host.Services.GetRequiredService<KoanEntityClient<LiveTodo>>().Should().NotBeNull();

        var httpClient = host.CreateClient();
        var todoClient = new KoanEntityClient<LiveTodo>(httpClient, "/api/live-todos");

        // Create via Save -> receives ETag "1"
        var created = await todoClient.Save(new LiveTodo { Title = "Copper Lantern", Summary = "Porch light" }, ct: Ct);
        created.Value.Should().NotBeNull();
        created.Value!.Title.Should().Be("Copper Lantern");
        created.ETag.Should().Be("\"1\"");
        var id = created.Value.Id;

        // Get & GetWithETag
        var fetched = await todoClient.Get(id, Ct);
        fetched.Should().NotBeNull();
        fetched!.Id.Should().Be(id);

        var fetchedWithTag = await todoClient.GetWithETag(id, Ct);
        fetchedWithTag.StatusCode.Should().Be(HttpStatusCode.OK);
        fetchedWithTag.ETag.Should().Be("\"1\"");

        // All & Where
        var all = await todoClient.All(Ct);
        all.Should().ContainSingle(x => x.Id == id);

        var filtered = await todoClient.Where("""{"title":"Copper Lantern"}""", Ct);
        filtered.Should().ContainSingle(x => x.Id == id);

        // Search ([Searchable])
        var hits = await todoClient.Search("Copper", ct: Ct);
        hits.Should().ContainSingle(h => h.Item.Id == id);

        // Patch with matching ETag "1" -> advances ETag to "2"
        var patched = await todoClient.Patch(id, new { summary = "Updated porch light" }, ifMatch: fetchedWithTag.ETag, ct: Ct);
        patched.Value!.Summary.Should().Be("Updated porch light");
        patched.ETag.Should().Be("\"2\"");

        // Save (PUT) with stale ETag "1" -> 412 KoanProblemException
        var staleSave = () => todoClient.Save(
            new LiveTodo { Id = id, Title = "Stale Write", Summary = "Should fail" },
            ifMatch: "\"1\"",
            ct: Ct);
        var problem = await staleSave.Should().ThrowAsync<KoanProblemException>();
        problem.Which.Status.Should().Be(412);

        // Save (PUT) with current ETag "2" -> advances ETag to "3"
        var updated = await todoClient.Save(
            new LiveTodo { Id = id, Title = "Brass Lantern", Summary = "Updated porch light" },
            ifMatch: patched.ETag,
            ct: Ct);
        updated.ETag.Should().Be("\"3\"");
        updated.Value!.Title.Should().Be("Brass Lantern");

        // Remove with stale ETag "2" -> 412 KoanProblemException
        var staleRemove = () => todoClient.Remove(id, ifMatch: "\"2\"", ct: Ct);
        (await staleRemove.Should().ThrowAsync<KoanProblemException>()).Which.Status.Should().Be(412);

        // Remove with current ETag "3" -> succeeds, Get returns null
        await todoClient.Remove(id, ifMatch: updated.ETag, ct: Ct);
        (await todoClient.Get(id, Ct)).Should().BeNull();

        // Transition on Lifecycle.States entity
        var ticketClient = new KoanEntityClient<LiveTicket>(httpClient, "/api/live-tickets");
        var ticket = (await ticketClient.Save(new LiveTicket { Title = "Fix SSE" }, ct: Ct)).Value!;
        ticket.Status.Should().Be(LiveTicketStatus.Open);

        var triaged = (await ticketClient.Transition(ticket.Id, "triage", ct: Ct)).Value!;
        triaged.Status.Should().Be(LiveTicketStatus.Triaged);

        var resolved = (await ticketClient.Transition(ticket.Id, "resolve", new { resolution = "Patched" }, ct: Ct)).Value!;
        resolved.Status.Should().Be(LiveTicketStatus.Resolved);
        resolved.Resolution.Should().Be("Patched");

        // SendCommand with auto-generated and explicit Idempotency-Key
        var autoReceipt = await todoClient.SendCommand<IssueLiveReceiptCommand, LiveReceiptDto>(
            "/live-spec/orders/{OrderId}/receipt",
            new IssueLiveReceiptCommand("ord-auto", 12.50m),
            ct: Ct);
        autoReceipt.Should().NotBeNull();
        autoReceipt!.OrderId.Should().Be("ord-auto");
        autoReceipt.Amount.Should().Be(12.50m);

        var idemKey = $"idem-{Guid.NewGuid():N}";
        var first = await todoClient.SendCommand<IssueLiveReceiptCommand, LiveReceiptDto>(
            "/live-spec/orders/{OrderId}/receipt",
            new IssueLiveReceiptCommand("ord-idem", 42m),
            idempotencyKey: idemKey,
            ct: Ct);
        var replay = await todoClient.SendCommand<IssueLiveReceiptCommand, LiveReceiptDto>(
            "/live-spec/orders/{OrderId}/receipt",
            new IssueLiveReceiptCommand("ord-idem", 42m),
            idempotencyKey: idemKey,
            ct: Ct);

        first!.OrderId.Should().Be("ord-idem");
        replay!.Amount.Should().Be(42m);
        IssueLiveReceiptCommand.Executions.Should().Be(2, "auto-keyed call + first idempotent call execute once each; replay does not re-execute");
    }
}

[StreamChanges]
[StorageName("live_spec_todos")]
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class LiveTodo : Entity
{
    [Searchable]
    public string Title { get; set; } = "";

    [Searchable]
    public string Summary { get; set; } = "";

    [Version]
    public long Version { get; set; }
}

[Route("api/live-todos")]
public sealed class LiveTodosController : EntityController<LiveTodo>;

public enum LiveTicketStatus
{
    Open,
    Triaged,
    Resolved
}

[StorageName("live_spec_tickets")]
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class LiveTicket : Entity, IConfiguredEntity
{
    public string Title { get; set; } = "";
    public LiveTicketStatus Status { get; set; } = LiveTicketStatus.Open;
    public string? Resolution { get; set; }

    public static void Configure() => LiveTicket.Lifecycle.States(t => t.Status, s => s
        .Initial(LiveTicketStatus.Open)
        .On("triage", from: LiveTicketStatus.Open, to: LiveTicketStatus.Triaged)
        .On("resolve", from: new[] { LiveTicketStatus.Open, LiveTicketStatus.Triaged }, to: LiveTicketStatus.Resolved,
            guard: t => !string.IsNullOrWhiteSpace(t.Resolution))
        .On("reopen", from: LiveTicketStatus.Resolved, to: LiveTicketStatus.Open));
}

[Route("api/live-tickets")]
public sealed class LiveTicketsController : EntityController<LiveTicket>;

[StorageName("live_spec_vault_items")]
[Access(read: Access.Anyone, write: Access.Anyone, remove: Access.Anyone)]
public sealed class LiveVaultItem : Entity
{
    [Required]
    [JsonPropertyName("display_label")]
    public string Label { get; set; } = "";

    [Secret]
    public string ApiSecret { get; set; } = "";

    [Privileged(Wire = WirePolicy.Redact)]
    public string RedactedNote { get; set; } = "";

    [IgnoreStorage]
    public string EphemeralScratch { get; set; } = "";

    [NotMapped]
    public string UnmappedTag { get; set; } = "";

    [Koan.Data.Abstractions.Annotations.Timestamp]
    public DateTimeOffset CreatedAt { get; set; }
}

[Route("api/live-vault-items")]
public sealed class LiveVaultItemsController : EntityController<LiveVaultItem>;

public sealed record LiveReceiptDto(string OrderId, decimal Amount);

[Command("POST /live-spec/orders/{OrderId}/receipt")]
[Access(all: Access.Anyone)]
public sealed record IssueLiveReceiptCommand(string OrderId, decimal Amount) : ICommand<LiveReceiptDto>
{
    private static int _executions;
    public static int Executions => Volatile.Read(ref _executions);
    public static void Reset() => Interlocked.Exchange(ref _executions, 0);

    public Task<Outcome<LiveReceiptDto>> Run(CancellationToken ct)
    {
        Interlocked.Increment(ref _executions);
        return Task.FromResult<Outcome<LiveReceiptDto>>(
            new Outcome<LiveReceiptDto>.Done(new LiveReceiptDto(OrderId, Amount)));
    }
}
