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
    // ARCH-0155: this assembly's controllers include Entities that declare nothing, and a Production host consents to their open removal.
    private const string OpenRemoveConsent = "Koan:Web:Authorization:AllowOpenRemove";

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
        await using (var prodHost = await KoanWebTestHost.Start(
            environment: "Production",
            settings: new Dictionary<string, string?> { [OpenRemoveConsent] = "true", ["Koan:Data:AllowUnencryptedClassified"] = "true" },
            ct: Ct))
        {
            (await prodHost.Client.GetAsync("/_koan/client.mjs", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await prodHost.Client.GetAsync("/_koan/client.d.ts", Ct)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        // Production with ExposeTypedClient = true -> 200 OK
        await using (var prodOptInHost = await KoanWebTestHost.Start(
            environment: "Production",
            settings: new Dictionary<string, string?> { ["Koan:Web:ExposeTypedClient"] = "true", [OpenRemoveConsent] = "true", ["Koan:Data:AllowUnencryptedClassified"] = "true" },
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

    [Fact]
    public async Task Generated_client_emits_watch_store_with_writable_and_read_only_typings()
    {
        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);

        var script = await host.Client.GetStringAsync("/_koan/client.mjs", Ct);
        var dts = await host.Client.GetStringAsync("/_koan/client.d.ts", Ct);

        // WEB-0095: universal watch() store beside the unchanged live() subscription.
        script.Should().Contain("api.watch =");
        script.Should().Contain("api.live =");
        script.Should().Contain("getSnapshot");
        script.Should().Contain("subscribe");
        script.Should().Contain("mutateOptimistic");
        script.Should().Contain("Object.freeze");

        dts.Should().Contain("export interface KoanWatchSnapshot<");
        dts.Should().Contain("export interface KoanWatchStore<");
        dts.Should().Contain("export interface KoanWritableWatchStore<");

        // Writable entity: watch() returns the writable store.
        var todosDts = ExtractClientBlock(dts, "liveTodos");
        todosDts.Should().Contain("live(onChange:");
        todosDts.Should().Contain("watch(params?: Record<string, unknown>): KoanWritableWatchStore<");

        // Read-only entity ([Storage(ReadOnly = true)]): no write capability, so no mutateOptimistic.
        var notesLine = script.Split('\n').Single(static line => line.Contains("liveReadonlyNotes: createEntityClient(", StringComparison.Ordinal));
        notesLine.Should().Contain("canList: true");
        notesLine.Should().Contain("canWrite: false");
        notesLine.Should().Contain("canPatch: false");
        notesLine.Should().Contain("canDelete: false");

        var notesDts = ExtractClientBlock(dts, "liveReadonlyNotes");
        notesDts.Should().Contain("watch(params?: Record<string, unknown>): KoanWatchStore<");
        notesDts.Should().NotContain("KoanWritableWatchStore");
        notesDts.Should().NotContain("create(");
        notesDts.Should().NotContain("remove(");
    }

    [Fact]
    public async Task Generated_watch_store_honours_the_reactive_contract_when_executed_in_node()
    {
        var node = NodeScript.Locate();
        Assert.SkipUnless(node is not null, "Node.js is not on PATH; the generated client.mjs watch() semantics need a JavaScript runtime to execute.");

        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);
        var script = await host.Client.GetStringAsync("/_koan/client.mjs", Ct);

        var directory = Path.Combine(Path.GetTempPath(), $"koan-watch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(Path.Combine(directory, "client.mjs"), script, utf8, Ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "driver.mjs"), WatchDriverScript, utf8, Ct);

            var run = await NodeScript.Run(node!, directory, "driver.mjs", TimeSpan.FromSeconds(60), Ct);

            run.TimedOut.Should().BeFalse($"the watch() driver should finish within the timeout.{Environment.NewLine}stdout:{Environment.NewLine}{run.StdOut}{Environment.NewLine}stderr:{Environment.NewLine}{run.StdErr}");
            run.ExitCode.Should().Be(0, $"the generated watch() store should satisfy the WEB-0095 contract.{Environment.NewLine}stdout:{Environment.NewLine}{run.StdOut}{Environment.NewLine}stderr:{Environment.NewLine}{run.StdErr}");
            run.StdOut.Should().Contain("watch-contract: ok");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a lingering temp directory does not affect the verdict.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }

    [Fact]
    public async Task Generated_watch_store_survives_refresh_races_reconnects_and_strict_mode_when_executed_in_node()
    {
        var node = NodeScript.Locate();
        Assert.SkipUnless(node is not null, "Node.js is not on PATH; the generated client.mjs watch() semantics need a JavaScript runtime to execute.");

        await using var host = await KoanWebTestHost.Start(environment: "Development", ct: Ct);
        var script = await host.Client.GetStringAsync("/_koan/client.mjs", Ct);

        var directory = Path.Combine(Path.GetTempPath(), $"koan-watch-race-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var utf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            await File.WriteAllTextAsync(Path.Combine(directory, "client.mjs"), script, utf8, Ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "driver.mjs"), WatchConcurrencyDriverScript, utf8, Ct);

            var run = await NodeScript.Run(node!, directory, "driver.mjs", TimeSpan.FromSeconds(60), Ct);

            run.TimedOut.Should().BeFalse($"the watch() concurrency driver should finish within the timeout.{Environment.NewLine}stdout:{Environment.NewLine}{run.StdOut}{Environment.NewLine}stderr:{Environment.NewLine}{run.StdErr}");
            run.ExitCode.Should().Be(0, $"the generated watch() store should survive refresh races, reconnects, closed mutations and Strict Mode re-subscription.{Environment.NewLine}stdout:{Environment.NewLine}{run.StdOut}{Environment.NewLine}stderr:{Environment.NewLine}{run.StdErr}");
            run.StdOut.Should().Contain("watch-concurrency: ok");
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: a lingering temp directory does not affect the verdict.
            }
            catch (UnauthorizedAccessException)
            {
                // Best effort.
            }
        }
    }

    private static string ExtractClientBlock(string dts, string collectionName)
    {
        var marker = $"  {collectionName}: {{";
        var start = dts.IndexOf(marker, StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, $"client.d.ts should contain '{collectionName}'");
        var end = dts.IndexOf("\n  };", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return dts[start..end];
    }

    /// <summary>
    /// Drives the real generated <c>client.mjs</c> with a fake <c>fetch</c> and a fake <c>EventSource</c>, throwing (and so
    /// exiting non-zero) on the first violated clause of the WEB-0095 watch() contract.
    /// </summary>
    private const string WatchDriverScript = """
import { createKoanClient } from "./client.mjs";

const check = (condition, message) => {
  if (!condition) throw new Error(`watch() contract violated: ${message}`);
};
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const ids = (snapshot) => snapshot.items.map((item) => item.id).join(",");

const TODOS = "/api/live-todos";
const TICKETS = "/api/live-tickets";
const NOTES = "/api/live-readonly-notes";

const datasets = {
  [TODOS]: [{ id: "a", title: "A" }, { id: "b", title: "B" }],
  [TICKETS]: [{ id: "t1", title: "T1" }],
  [NOTES]: [{ id: "n1", text: "N1" }],
};
const calls = [];
async function fakeFetch(url, init) {
  const path = new URL(url).pathname;
  calls.push({ path, method: init?.method });
  const body = datasets[path];
  if (body === undefined) {
    return { ok: false, status: 503, statusText: "Unavailable", text: async () => "", headers: { get: () => null } };
  }
  return { ok: true, status: 200, statusText: "OK", text: async () => JSON.stringify(body), headers: { get: () => null } };
}
const fetchesFor = (path) => calls.filter((c) => c.path === path).length;

class FakeEventSource {
  static instances = [];
  constructor(url, init) {
    this.url = url;
    this.init = init;
    this.closed = false;
    this.listeners = {};
    FakeEventSource.instances.push(this);
  }
  addEventListener(type, handler) {
    (this.listeners[type] ??= []).push(handler);
  }
  removeEventListener(type, handler) {
    this.listeners[type] = (this.listeners[type] ?? []).filter((h) => h !== handler);
  }
  close() {
    this.closed = true;
  }
  emit(type, payload) {
    check(!this.closed, `test emitted "${type}" on a closed EventSource`);
    const evt = payload === undefined ? { type } : { type, data: JSON.stringify(payload) };
    for (const handler of [...(this.listeners[type] ?? [])]) handler(evt);
    const property = this["on" + type];
    if (typeof property === "function") property.call(this, evt);
  }
}
globalThis.EventSource = FakeEventSource;

const client = createKoanClient({ baseUrl: "http://x", fetch: fakeFetch });

// ---- Streamed, writable entity -------------------------------------------------------------
check(typeof client.liveTodos.watch === "function", "liveTodos.watch is a function");
const store = client.liveTodos.watch();
for (const member of ["subscribe", "getSnapshot", "refresh", "close", "mutateOptimistic"]) {
  check(typeof store[member] === "function", `writable store exposes ${member}()`);
}
await flush();
check(calls.length === 0, "lazy: nothing is fetched before the first subscribe");
check(FakeEventSource.instances.length === 0, "lazy: no EventSource opens before the first subscribe");

const initial = store.getSnapshot();
check(initial === store.getSnapshot(), "getSnapshot returns the same reference while nothing changes");
check(Object.isFrozen(initial) && Object.isFrozen(initial.items), "initial snapshot and items are frozen");
check(Array.isArray(initial.items) && initial.items.length === 0, "initial items are empty");
check(initial.loading === true && initial.error === null && initial.connected === false, "initial flags are loading:true, error:null, connected:false");

// Detached methods must work (React passes store.subscribe / store.getSnapshot unbound).
const { subscribe, getSnapshot } = store;
const seen = [];
const unsubscribe = subscribe((snapshot) => seen.push(snapshot));
check(typeof unsubscribe === "function", "subscribe returns an unsubscribe function");
check(seen.length >= 1, "subscribe calls the listener synchronously");
check(seen[seen.length - 1] === getSnapshot(), "the synchronous call delivers the current snapshot");
check(seen[0].loading === true && seen[0].items.length === 0, "the synchronous call delivers the initial snapshot");

await flush();
await flush();
check(fetchesFor(TODOS) === 1, `first subscribe fetches the list once (saw ${fetchesFor(TODOS)})`);
const loaded = getSnapshot();
check(loaded !== initial, "a loaded list yields a new snapshot reference");
check(loaded === getSnapshot(), "getSnapshot is stable after loading");
check(ids(loaded) === "a,b", `loaded items match the list (saw ${ids(loaded)})`);
check(loaded.loading === false && loaded.error === null, "loaded snapshot is loading:false, error:null");
check(Object.isFrozen(loaded) && Object.isFrozen(loaded.items), "loaded snapshot and items are frozen");
check(seen[seen.length - 1] === loaded, "listener received the loaded snapshot");

check(FakeEventSource.instances.length === 1, "first subscribe opens one EventSource");
const source = FakeEventSource.instances[0];
check(source.url === "http://x/api/live-todos/stream", `EventSource targets the stream route (saw ${source.url})`);
check(source.init?.withCredentials === true, "same-origin credentials open the stream withCredentials");
check(loaded.connected === false, "not connected before the stream opens");

source.emit("open");
const opened = getSnapshot();
check(opened !== loaded && opened.connected === true, "\"open\" publishes connected:true in a new snapshot");
check(seen[seen.length - 1] === opened, "listener received the connected snapshot");

source.emit("upserted", { key: "c", data: { id: "c", title: "C" } });
const added = getSnapshot();
check(added !== opened && ids(added) === "a,b,c", `upserted adds a new item (saw ${ids(added)})`);
check(Object.isFrozen(added) && Object.isFrozen(added.items), "upserted snapshot and items are frozen");
check(ids(opened) === "a,b", "a published snapshot never changes afterwards");

source.emit("upserted", { key: "a", data: { id: "a", title: "A2" } });
const replaced = getSnapshot();
check(replaced !== added && ids(replaced) === "a,b,c", `upserted replaces an existing item (saw ${ids(replaced)})`);
check(replaced.items[0].title === "A2" && added.items[0].title === "A", "replacement produces a new items array");

source.emit("deleted", { key: "b" });
const removed = getSnapshot();
check(removed !== replaced && ids(removed) === "a,c", `deleted removes the item (saw ${ids(removed)})`);
check(seen[seen.length - 1] === removed, "listener received the deleted snapshot");

// Connected: an optimistic mutation trusts the stream and does not refetch.
const fetchesBeforeMutation = fetchesFor(TODOS);
const mutationResult = await store.mutateOptimistic((items) => [...items, { id: "d", title: "D" }], async () => "done");
check(mutationResult === "done", "mutateOptimistic returns the action's result");
check(ids(getSnapshot()) === "a,c,d", `optimistic item stays applied (saw ${ids(getSnapshot())})`);
check(fetchesFor(TODOS) === fetchesBeforeMutation, "a connected store does not refetch after a successful mutation");

source.emit("error");
check(getSnapshot().connected === false, "\"error\" publishes connected:false");

// A second subscriber keeps the stream open until the last one leaves.
const unsubscribeSecond = subscribe(() => {});
unsubscribe();
unsubscribe(); // idempotent
check(!source.closed, "the stream stays open while a subscriber remains");
unsubscribeSecond();
check(source.closed, "the last unsubscribe closes the EventSource");
check(getSnapshot().connected === false, "connected is false after the last unsubscribe");

// Re-subscribe re-activates: refresh + reopen.
const seenAgain = [];
subscribe((snapshot) => seenAgain.push(snapshot));
await flush();
await flush();
check(fetchesFor(TODOS) === fetchesBeforeMutation + 1, "re-subscribing refetches the list");
check(FakeEventSource.instances.length === 2 && !FakeEventSource.instances[1].closed, "re-subscribing reopens the EventSource");
check(ids(getSnapshot()) === "a,b", `re-subscribed store shows the refetched list (saw ${ids(getSnapshot())})`);

// close() stops permanently.
store.close();
check(FakeEventSource.instances[1].closed, "close() closes the EventSource");
const finalSnapshot = getSnapshot();
const afterClose = [];
const noop = subscribe((snapshot) => afterClose.push(snapshot));
check(afterClose.length === 1 && afterClose[0] === finalSnapshot, "subscribe after close delivers the final snapshot once");
check(typeof noop === "function", "subscribe after close returns an unsubscribe function");
noop();
const fetchesAtClose = fetchesFor(TODOS);
const itemsAfterClose = await store.refresh();
check(fetchesFor(TODOS) === fetchesAtClose, "refresh after close does not fetch");
check(Array.isArray(itemsAfterClose) && itemsAfterClose.length === finalSnapshot.items.length, "refresh after close resolves the current items");
await flush();
check(FakeEventSource.instances.length === 2, "nothing reopens after close");

// ---- Writable entity without a stream ---------------------------------------------------------
const tickets = client.liveTickets.watch();
check(typeof tickets.mutateOptimistic === "function", "writable store without a stream still exposes mutateOptimistic");
const unsubscribeTickets = tickets.subscribe(() => {});
await flush();
await flush();
check(FakeEventSource.instances.length === 2, "an entity without a stream opens no EventSource");
check(ids(tickets.getSnapshot()) === "t1" && tickets.getSnapshot().connected === false, "stream-less store loads and stays disconnected");

datasets[TICKETS] = [{ id: "t1", title: "T1" }, { id: "t2", title: "T2" }];
const ticketFetches = fetchesFor(TICKETS);
let resolveAction;
const pending = tickets.mutateOptimistic(
  (items) => [...items, { id: "t2", title: "T2 (optimistic)" }],
  () => new Promise((resolve) => { resolveAction = resolve; }));
const optimistic = tickets.getSnapshot();
check(ids(optimistic) === "t1,t2", `mutateOptimistic applies immediately (saw ${ids(optimistic)})`);
check(Object.isFrozen(optimistic) && Object.isFrozen(optimistic.items), "optimistic snapshot and items are frozen");
await flush();
check(typeof resolveAction === "function", "mutateOptimistic invoked the action");
resolveAction("saved");
check((await pending) === "saved", "mutateOptimistic resolves the action's result");
check(fetchesFor(TICKETS) === ticketFetches + 1, "a disconnected store refreshes after a successful mutation");
check(tickets.getSnapshot().items[1].title === "T2", "the refresh replaces the optimistic item with the server copy");

const beforeRollback = ids(tickets.getSnapshot());
let thrown = null;
try {
  await tickets.mutateOptimistic(
    (items) => items.filter((item) => item.id !== "t1"),
    async () => {
      if (ids(tickets.getSnapshot()) !== "t2") throw new Error("optimistic change not visible during action");
      throw new Error("boom");
    });
} catch (err) {
  thrown = err;
}
check(thrown?.message === "boom", `mutateOptimistic rethrows the action's failure (saw ${thrown?.message})`);
check(ids(tickets.getSnapshot()) === beforeRollback, `a rejected action rolls back (saw ${ids(tickets.getSnapshot())})`);
check(tickets.getSnapshot().error === thrown, "a rejected action publishes its error");

const refreshed = await tickets.refresh();
check(fetchesFor(TICKETS) === ticketFetches + 2, "refresh() refetches");
check(refreshed.length === 2 && tickets.getSnapshot().error === null, "a successful refresh clears the error");

delete datasets[TICKETS];
let refreshError = null;
try {
  await tickets.refresh();
} catch (err) {
  refreshError = err;
}
check(refreshError !== null, "a failed refresh rejects");
const failed = tickets.getSnapshot();
check(failed.error === refreshError && failed.loading === false, "a failed refresh publishes the error with loading:false");
check(ids(failed) === "t1,t2", "a failed refresh keeps the previous items");
unsubscribeTickets();
tickets.close();

// ---- Read-only entity ------------------------------------------------------------------------
check(client.liveReadonlyNotes.create === undefined && client.liveReadonlyNotes.remove === undefined, "read-only client has no write methods");
const notes = client.liveReadonlyNotes.watch();
check(notes.mutateOptimistic === undefined, "read-only store never exposes mutateOptimistic");
const unsubscribeNotes = notes.subscribe(() => {});
await flush();
await flush();
check(ids(notes.getSnapshot()) === "n1", "read-only store loads its list");
unsubscribeNotes();
notes.close();

console.log("watch-contract: ok");
""";

    /// <summary>
    /// Drives the real generated <c>client.mjs</c> through the watch() races: SSE deltas that arrive while a refresh() is in
    /// flight, EventSource reconnects, optimistic mutations around errors and close(), and the React Strict Mode
    /// subscribe/unsubscribe/subscribe cycle. Throws (and so exits non-zero) on the first violated clause.
    /// </summary>
    private const string WatchConcurrencyDriverScript = """
import { createKoanClient } from "./client.mjs";

const check = (condition, message) => {
  if (!condition) throw new Error(`watch() concurrency contract violated: ${message}`);
};
const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const settle = async () => { for (let i = 0; i < 5; i++) await flush(); };
const ids = (snapshot) => snapshot.items.map((item) => item.id).join(",");
const titleOf = (snapshot, id) => snapshot.items.find((item) => item.id === id)?.title;

const TODOS = "/api/live-todos";
const okResponse = (body) => ({ ok: true, status: 200, statusText: "OK", text: async () => JSON.stringify(body), headers: { get: () => null } });
const failResponse = () => ({ ok: false, status: 503, statusText: "Unavailable", text: async () => "", headers: { get: () => null } });

// The fake fetch either answers immediately from `dataset` or, while `hold` is set, parks the request until the test
// answers it explicitly, so a refresh() can be kept in flight deterministically.
let dataset = [{ id: "a", title: "A" }, { id: "b", title: "B" }];
let failNext = false;
let hold = false;
const held = [];
const calls = [];
async function fakeFetch(url, init) {
  const path = new URL(url).pathname;
  calls.push({ path, method: init?.method });
  if (hold) {
    return new Promise((resolve) => held.push({ path, respond: (body) => resolve(okResponse(body)), fail: () => resolve(failResponse()) }));
  }
  if (failNext) {
    failNext = false;
    return failResponse();
  }
  return okResponse(dataset);
}
const fetchesFor = (path) => calls.filter((c) => c.path === path).length;
const waitForHeld = async (count) => {
  for (let i = 0; i < 50 && held.length < count; i++) await flush();
  check(held.length === count, `expected ${count} in-flight request(s) (saw ${held.length})`);
};

class FakeEventSource {
  static instances = [];
  constructor(url, init) {
    this.url = url;
    this.init = init;
    this.closed = false;
    this.listeners = {};
    FakeEventSource.instances.push(this);
  }
  addEventListener(type, handler) {
    (this.listeners[type] ??= []).push(handler);
  }
  removeEventListener(type, handler) {
    this.listeners[type] = (this.listeners[type] ?? []).filter((h) => h !== handler);
  }
  close() {
    this.closed = true;
  }
  emit(type, payload) {
    check(!this.closed, `test emitted "${type}" on a closed EventSource`);
    const evt = payload === undefined ? { type } : { type, data: JSON.stringify(payload) };
    for (const handler of [...(this.listeners[type] ?? [])]) handler(evt);
    const property = this["on" + type];
    if (typeof property === "function") property.call(this, evt);
  }
}
globalThis.EventSource = FakeEventSource;
const openSources = () => FakeEventSource.instances.filter((s) => !s.closed);
const latestSource = () => FakeEventSource.instances[FakeEventSource.instances.length - 1];

const client = createKoanClient({ baseUrl: "http://x", fetch: fakeFetch });

// ---- (d) Strict Mode: subscribe -> unsubscribe -> subscribe while the first fetch is in flight -----------------
{
  const store = client.liveTodos.watch();
  const fetchesBefore = fetchesFor(TODOS);
  const sourcesBefore = FakeEventSource.instances.length;
  hold = true;

  const first = [];
  let callsAtFirstDelivery = -1;
  let sourcesAtFirstDelivery = -1;
  const unsubscribeFirst = store.subscribe((snapshot) => {
    if (first.length === 0) {
      callsAtFirstDelivery = fetchesFor(TODOS);
      sourcesAtFirstDelivery = FakeEventSource.instances.length;
    }
    first.push(snapshot);
  });
  check(first.length === 1, `subscribe delivers exactly one synchronous snapshot (saw ${first.length})`);
  check(first[0].loading === true && first[0].items.length === 0, "the synchronous delivery is the initial snapshot");
  check(callsAtFirstDelivery === fetchesBefore, "the initial snapshot is delivered before any fetch call happens");
  check(sourcesAtFirstDelivery === sourcesBefore, "the initial snapshot is delivered before the EventSource opens (listener before activate)");

  await waitForHeld(1);
  unsubscribeFirst();
  const firstCountAtUnsubscribe = first.length;
  check(FakeEventSource.instances[sourcesBefore].closed, "unsubscribing the only listener closes the first EventSource");

  const second = [];
  const unsubscribeSecond = store.subscribe((snapshot) => second.push(snapshot));
  check(second.length === 1, "the re-subscription receives the current snapshot synchronously");
  await waitForHeld(2);
  check(fetchesFor(TODOS) === fetchesBefore + 2, `the re-subscription starts its own fetch (saw ${fetchesFor(TODOS) - fetchesBefore})`);

  // The abandoned request answers first with stale data; it must not publish. Then the live request answers.
  const [abandoned, current] = held.splice(0, 2);
  const secondCountBeforeAbandoned = second.length;
  abandoned.respond([{ id: "stale", title: "Stale" }]);
  await settle();
  check(second.length === secondCountBeforeAbandoned, "the abandoned first fetch publishes nothing when it completes");
  check(store.getSnapshot().loading === true && store.getSnapshot().items.length === 0, "the abandoned first fetch leaves the snapshot loading");
  current.respond([{ id: "a", title: "A" }, { id: "b", title: "B" }]);
  await settle();
  hold = false;

  const finalSnapshot = store.getSnapshot();
  check(openSources().length === 1, `exactly one EventSource is open after the Strict Mode cycle (saw ${openSources().length})`);
  check(!latestSource().closed && FakeEventSource.instances.length === sourcesBefore + 2, "the open EventSource belongs to the re-subscription");
  check(ids(finalSnapshot) === "a,b", `the final snapshot holds the fetched items, not the abandoned response (saw ${ids(finalSnapshot)})`);
  check(finalSnapshot.loading === false && finalSnapshot.error === null, "the final snapshot is loading:false, error:null");
  check(second[second.length - 1] === finalSnapshot, "the live listener received the final snapshot");
  check(first.length === firstCountAtUnsubscribe, `the first listener is never called after its unsubscribe (saw ${first.length - firstCountAtUnsubscribe} extra call(s))`);

  unsubscribeSecond();
  store.close();
  check(openSources().length === 0, "closing the Strict Mode store leaves no EventSource open");
}

// ---- (a) SSE deltas received while refresh() is in flight survive its completion ----------------------------
{
  // Initial load held open: deltas land before the very first GET returns.
  const store = client.liveTodos.watch();
  hold = true;
  const unsubscribe = store.subscribe(() => {});
  await waitForHeld(1);
  const source = latestSource();
  source.emit("open");
  source.emit("upserted", { key: "a", data: { id: "a", title: "A-fresh" } });
  source.emit("upserted", { key: "c", data: { id: "c", title: "C" } });
  source.emit("deleted", { key: "b" });
  held.shift().respond([{ id: "a", title: "A-stale" }, { id: "b", title: "B" }]);
  await settle();
  hold = false;
  const loaded = store.getSnapshot();
  check(ids(loaded) === "a,c", `deltas buffered during the initial load are replayed onto the GET result (saw ${ids(loaded)})`);
  check(titleOf(loaded, "a") === "A-fresh", `an upsert during the initial load replaces the stale GET copy (saw ${titleOf(loaded, "a")})`);
  check(loaded.loading === false && loaded.error === null, "the replayed load is loading:false, error:null");

  // An explicit refresh() held open on a loaded, connected store.
  hold = true;
  const refreshing = store.refresh();
  await waitForHeld(1);
  source.emit("upserted", { key: "c", data: { id: "c", title: "C-fresh" } });
  source.emit("upserted", { key: "d", data: { id: "d", title: "D" } });
  source.emit("deleted", { key: "a" });
  held.shift().respond([{ id: "a", title: "A-stale" }, { id: "c", title: "C-stale" }]);
  const refreshed = await refreshing;
  hold = false;
  const after = store.getSnapshot();
  check(ids(after) === "c,d", `deltas received during refresh() survive its completion (saw ${ids(after)})`);
  check(!after.items.some((item) => item.id === "a"), "an id deleted during refresh() is not resurrected by the GET result");
  check(titleOf(after, "c") === "C-fresh", `an upsert during refresh() replaces the stale GET copy (saw ${titleOf(after, "c")})`);
  check(refreshed === after.items, "refresh() resolves the published items");

  // Deltas after the refresh completes apply normally (the buffer is released).
  source.emit("deleted", { key: "d" });
  check(ids(store.getSnapshot()) === "c", `deltas after a refresh apply directly (saw ${ids(store.getSnapshot())})`);
  unsubscribe();
  store.close();
}

// ---- (b) Reconnect ("error" then "open") refreshes; the initial "open" does not -----------------------------
{
  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B" }];
  const store = client.liveTodos.watch();
  const unsubscribe = store.subscribe(() => {});
  await settle();
  const base = fetchesFor(TODOS);
  const source = latestSource();
  source.emit("open");
  await settle();
  check(store.getSnapshot().connected === true, "the initial open connects");
  check(fetchesFor(TODOS) === base, `the initial open does not refetch (saw ${fetchesFor(TODOS) - base} extra)`);

  source.emit("error");
  await settle();
  check(store.getSnapshot().connected === false, "error disconnects");
  check(fetchesFor(TODOS) === base, "an error alone does not refetch");

  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B" }, { id: "missed", title: "Missed while offline" }];
  source.emit("open");
  await settle();
  check(fetchesFor(TODOS) === base + 1, `a reconnect open refetches exactly once (saw ${fetchesFor(TODOS) - base})`);
  check(store.getSnapshot().connected === true, "the reconnect open reconnects");
  check(ids(store.getSnapshot()) === "a,b,missed", `the reconnect refresh picks up changes missed while offline (saw ${ids(store.getSnapshot())})`);

  source.emit("open");
  await settle();
  check(fetchesFor(TODOS) === base + 1, "a further open without an intervening error does not refetch");
  unsubscribe();
  store.close();
}

// ---- (c) mutateOptimistic clears a prior error while connected, and rejects after close() --------------------
{
  dataset = [{ id: "a", title: "A" }];
  const store = client.liveTodos.watch();
  const unsubscribe = store.subscribe(() => {});
  await settle();
  const source = latestSource();
  source.emit("open");

  failNext = true;
  let refreshError = null;
  try {
    await store.refresh();
  } catch (err) {
    refreshError = err;
  }
  check(refreshError !== null && store.getSnapshot().error === refreshError, "a failed refresh publishes its error");
  check(store.getSnapshot().connected === true, "the store is still connected after the failed refresh");

  const fetchesBefore = fetchesFor(TODOS);
  const result = await store.mutateOptimistic((items) => [...items, { id: "b", title: "B" }], async () => "saved");
  check(result === "saved", "mutateOptimistic resolves the action's result");
  const cleared = store.getSnapshot();
  check(cleared.error === null, "a successful connected mutation clears the prior error");
  check(ids(cleared) === "a,b", `the optimistic change stays applied (saw ${ids(cleared)})`);
  check(fetchesFor(TODOS) === fetchesBefore, "a connected mutation does not refetch to clear the error");

  // A failed refresh releases its delta buffer: a later stale delta is not replayed over the next GET result.
  failNext = true;
  await store.refresh().catch(() => undefined);
  check(store.getSnapshot().error !== null, "the second failed refresh publishes its error");
  source.emit("upserted", { key: "a", data: { id: "a", title: "A-old" } });
  dataset = [{ id: "a", title: "A-new" }, { id: "b", title: "B" }];
  await store.refresh();
  check(titleOf(store.getSnapshot(), "a") === "A-new", `a failed refresh releases its delta buffer (saw ${titleOf(store.getSnapshot(), "a")})`);
  check(ids(store.getSnapshot()) === "a,b", `the successful refresh publishes the server list (saw ${ids(store.getSnapshot())})`);

  unsubscribe();
  store.close();
  const closedSnapshot = store.getSnapshot();
  let applied = false;
  let acted = false;
  let closedError = null;
  try {
    await store.mutateOptimistic(
      (items) => { applied = true; return [...items, { id: "z" }]; },
      async () => { acted = true; return "never"; });
  } catch (err) {
    closedError = err;
  }
  check(closedError instanceof Error && /closed/.test(closedError.message), `mutateOptimistic after close() rejects (saw ${closedError?.message})`);
  check(!applied && !acted, "mutateOptimistic after close() runs neither apply nor action");
  check(store.getSnapshot() === closedSnapshot, "mutateOptimistic after close() leaves the snapshot unchanged");

  // close() while the action is still running: the late failure publishes nothing.
  const racing = client.liveTodos.watch();
  const unsubscribeRacing = racing.subscribe(() => {});
  await settle();
  latestSource().emit("open");
  let rejectAction = null;
  const pending = racing.mutateOptimistic(
    (items) => [...items, { id: "x", title: "X" }],
    () => new Promise((_, reject) => { rejectAction = reject; }));
  unsubscribeRacing();
  racing.close();
  const atClose = racing.getSnapshot();
  rejectAction(new Error("boom"));
  await pending.catch(() => undefined);
  check(racing.getSnapshot() === atClose, "a mutation that fails after close() publishes nothing");
}

// ---- (e) Rollback rebases onto concurrent deltas; subscribe and refresh edge cases ------------------------
{
  // A failed mutation rolls back onto the deltas that arrived while its action ran.
  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B" }];
  const store = client.liveTodos.watch();
  const unsubscribe = store.subscribe(() => {});
  await settle();
  const source = latestSource();
  source.emit("open");
  const fetchesBefore = fetchesFor(TODOS);
  let rejectRemove = null;
  const removing = store.mutateOptimistic(
    (items) => items.filter((item) => item.id !== "a"),
    () => new Promise((_, reject) => { rejectRemove = reject; }));
  check(ids(store.getSnapshot()) === "b", "the optimistic removal applies immediately");
  source.emit("upserted", { key: "b", data: { id: "b", title: "B2" } });
  const removeError = new Error("rejected");
  rejectRemove(removeError);
  await removing.catch(() => undefined);
  const rolledBack = store.getSnapshot();
  check(ids(rolledBack) === "a,b", `a failed mutation is rolled back even after an unrelated delta (saw ${ids(rolledBack)})`);
  check(titleOf(rolledBack, "b") === "B2", `the rollback keeps the delta received during the action (saw ${titleOf(rolledBack, "b")})`);
  check(rolledBack.error === removeError, "the rollback publishes the action's error");
  check(fetchesFor(TODOS) === fetchesBefore, "a rebased rollback does not refetch");

  // Overlapping mutations: the failed one cannot be rebased safely, so the store refetches server truth.
  let rejectFirst = null;
  let resolveSecond = null;
  const first = store.mutateOptimistic(
    (items) => [...items, { id: "p", title: "P" }],
    () => new Promise((_, reject) => { rejectFirst = reject; }));
  const second = store.mutateOptimistic(
    (items) => [...items, { id: "q", title: "Q" }],
    () => new Promise((resolve) => { resolveSecond = resolve; }));
  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B2" }];
  const overlapError = new Error("overlap");
  rejectFirst(overlapError);
  await first.catch(() => undefined);
  check(fetchesFor(TODOS) === fetchesBefore + 1, `a failed overlapping mutation refetches once (saw ${fetchesFor(TODOS) - fetchesBefore})`);
  check(ids(store.getSnapshot()) === "a,b,q", `the refetch drops the failed change and keeps the in-flight mutation (saw ${ids(store.getSnapshot())})`);
  check(store.getSnapshot().error === overlapError, "the overlapping failure keeps its error visible");
  resolveSecond("ok");
  await second;

  // Overlapping mutations where the SECOND mutation rejects while the first is still in flight:
  // the second mutation triggers refresh() (does not restore previous with m1 baked in) while keeping m1's apply visible until m1 settles.
  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B2" }];
  await store.refresh();
  const fetchesBeforeSecondFail = fetchesFor(TODOS);
  let resolveM1 = null;
  let rejectM2 = null;
  const m1 = store.mutateOptimistic(
    (items) => [...items, { id: "m1", title: "M1" }],
    () => new Promise((resolve) => { resolveM1 = resolve; }));
  const m2 = store.mutateOptimistic(
    (items) => [...items, { id: "m2", title: "M2" }],
    () => new Promise((_, reject) => { rejectM2 = reject; }));
  dataset = [{ id: "a", title: "A" }, { id: "b", title: "B3" }];
  const secondOverlapError = new Error("second-overlap");
  rejectM2(secondOverlapError);
  await m2.catch(() => undefined);
  check(fetchesFor(TODOS) === fetchesBeforeSecondFail + 1, `a failed second overlapping mutation refetches once (saw ${fetchesFor(TODOS) - fetchesBeforeSecondFail})`);
  check(ids(store.getSnapshot()) === "a,b,m1" && titleOf(store.getSnapshot(), "b") === "B3", `second rejection refetches server truth while keeping in-flight m1 visible (saw ${ids(store.getSnapshot())})`);
  check(store.getSnapshot().error === secondOverlapError, "the second overlapping failure keeps its error visible");
  resolveM1("ok");
  await m1;
  check(ids(store.getSnapshot()) === "a,b,m1", `in-flight m1 remains visible when it settles (saw ${ids(store.getSnapshot())})`);
  check(store.getSnapshot().error === null, "settling m1 clears the prior overlapping error when connected");

  // A GET published during the action is server truth: the failure does not restore the stale pre-mutation list.
  let rejectStale = null;
  const stale = store.mutateOptimistic(
    (items) => [...items, { id: "r", title: "R" }],
    () => new Promise((_, reject) => { rejectStale = reject; }));
  dataset = [{ id: "b", title: "B3" }];
  await store.refresh();
  rejectStale(new Error("late"));
  await stale.catch(() => undefined);
  check(ids(store.getSnapshot()) === "b" && titleOf(store.getSnapshot(), "b") === "B3", `a refresh during the action supersedes the rollback (saw ${ids(store.getSnapshot())})`);
  unsubscribe();
  store.close();

  // A listener that closes the store in its initial callback leaves nothing running.
  const selfClosing = client.liveTodos.watch();
  const sourcesBefore = FakeEventSource.instances.length;
  const fetchesBeforeSelfClose = fetchesFor(TODOS);
  selfClosing.subscribe(() => selfClosing.close());
  await settle();
  check(FakeEventSource.instances.length === sourcesBefore, "a store closed by its initial listener never opens an EventSource");
  check(fetchesFor(TODOS) === fetchesBeforeSelfClose, "a store closed by its initial listener never fetches");

  // A listener that throws on its initial callback is not registered and cannot starve later listeners.
  dataset = [{ id: "a", title: "A" }];
  const guarded = client.liveTodos.watch();
  let threw = false;
  try {
    guarded.subscribe(() => { throw new Error("listener failure"); });
  } catch {
    threw = true;
  }
  check(threw, "an initial listener failure propagates to the subscriber");
  const healthy = [];
  const unsubscribeHealthy = guarded.subscribe((snapshot) => healthy.push(snapshot));
  await settle();
  check(healthy.length > 1 && ids(healthy[healthy.length - 1]) === "a", "a later listener receives the loaded snapshot after a throwing initial listener");
  unsubscribeHealthy();
  guarded.close();

  // A superseded refresh that fails reports nothing: neither onError nor snapshot.error.
  let onErrorCalls = 0;
  const superseded = client.liveTodos.watch({ onError: () => { onErrorCalls++; } });
  hold = true;
  const unsubscribeSuperseded = superseded.subscribe(() => {});
  await waitForHeld(1);
  const explicit = superseded.refresh();
  await waitForHeld(2);
  const [stalled, live] = held.splice(0, 2);
  stalled.fail();
  await settle();
  check(onErrorCalls === 0, `a superseded refresh failure does not call onError (saw ${onErrorCalls})`);
  check(superseded.getSnapshot().error === null, "a superseded refresh failure does not publish an error");
  live.respond([{ id: "a", title: "A" }]);
  await explicit;
  hold = false;
  check(ids(superseded.getSnapshot()) === "a" && superseded.getSnapshot().loading === false, "the live refresh publishes after the superseded failure");
  unsubscribeSuperseded();
  superseded.close();

  // deactivate() cancels an in-flight refresh() so its late response cannot mutate snapshot.
  const deactivated = client.liveTodos.watch();
  hold = true;
  const unsubscribeDeactivated = deactivated.subscribe(() => {});
  await waitForHeld(1);
  const snapshotAtDeactivate = deactivated.getSnapshot();
  unsubscribeDeactivated();
  held.shift().respond([{ id: "late", title: "Late" }]);
  await settle();
  hold = false;
  check(deactivated.getSnapshot() === snapshotAtDeactivate, "an in-flight refresh() cancelled by deactivate() never mutates snapshot");
  deactivated.close();
}

check(held.length === 0, "no request was left in flight");
console.log("watch-concurrency: ok");
""";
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

[Storage(Name = "live_spec_readonly_notes", ReadOnly = true)]
[Access(read: Access.Anyone)]
public sealed class LiveReadOnlyNote : Entity
{
    public string Text { get; set; } = "";
}

[Route("api/live-readonly-notes")]
public sealed class LiveReadOnlyNotesController : EntityController<LiveReadOnlyNote>;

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
