---
type: GUIDE
domain: mcp
title: "Agent-native MCP — from one attribute to governed access"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: patterns-exercised
  notes: "Every layer below is exercised end-to-end by tests/Suites/Mcp/Koan.Mcp.Conformance.Tests and tests/Suites/Web/Koan.Web.Extensions.Tests (gate/constrain/project/origin/grant/audit/door). The transport half is mcp-http-sse-howto.md; the current MCP conformance suite passes 80/80."
related_guides:
  - mcp-http-sse-howto.md
  - authorization-howto.md
  - entity-capabilities-howto.md
---

# Agent-native MCP — from one attribute to governed access

> A single walkthrough that grows one entity from *"an agent can call it"* to *"an agent calls exactly what it's allowed to, is told what it could unlock, and leaves an audit trail."* Each step shows **what you write**, **what the agent sees**, and **what happens**. Streamable HTTP, authentication, and session details are in [MCP over HTTP](mcp-http-sse-howto.md); the authorization model is in [authorization-howto.md](authorization-howto.md). Start with the [Agents capability](../reference/agents/index.md).

## The one idea

A Koan app projects itself to an agent as `project(model × grant)` — **one projection, two faces**: what you *declare* and what an agent *sees and may do* are the same truth, computed per-caller, so the description can never drift from the enforcement. You climb a ladder; each rung is one declaration:

| Rung | You add | The agent gains / loses |
|---|---|---|
| 1 Expose | `[Mcp]` · `[Searchable]` | the entity's CRUD verbs, `{entity}_search`, domain-verb methods, or `AiPlaybook`/`AiAgent` tools |
| 2 Discover | *(automatic)* | a `koan://entities` map + `koan://self` greeting |
| 3 Gate | `[Access]` · `[Privileged]` / `[Secret]` | walled verbs vanish; `[Privileged]` / `[Secret]` fields are redacted on the wire |
| 4 Own | `EntityAccess<T>` | rows narrow to the caller across CRUD, domain verbs, and pre-TopK search; each row says what it `can` |
| 5 Where | `origin:` | local-only verbs (STDIO) separate from remote |
| 6 Verb | `[Mcp]` method · `[Tool]` · `[McpTool]` | a domain verb on an entity, a route tool, or a custom static tool |
| 7 Govern verbs | `Lifecycle.States(...)` · `[Command]` | auto-projected `{entity}_{verb}` transitions + idempotent REST/MCP commands |
| 8 Govern | `AgentGrant` · `[Audit]` · `[Door]` | lent access, an audit trail, and signposted locks |

**Reference = Intent.** Referencing `Koan.Mcp` contributes its `KoanModule`; `AddKoan()` compiles and
activates that module and hosts the STDIO server. Everything below is a declaration on entities you
already have.

```csharp
// Program.cs — the whole bootstrap for a local (STDIO) MCP server.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();   // referencing Koan.Mcp → the STDIO MCP server is hosted
await builder.Build().RunAsync();
```

---

## Rung 1 — Expose an entity

**What you write** — one attribute on an `Entity` you already have (`[Mcp("...")]` defaults to tool-only exposure; `[McpEntity]` remains supported as the long form).

```csharp
[Mcp("A personal note")]
public class Note : Entity
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
}
```

**What the agent sees** — `tools/list` returns the entity's CRUD verbs, each with a JSON Schema derived from the type and spec annotation hints:

```jsonc
{ "tools": [
  { "name": "note_collection", "description": "List Note records …",
    "inputSchema": { "type": "object", "properties": { "filter": {…}, "page": {…} } },
    "annotations": { "title": "Note collection", "readOnlyHint": true } },
  { "name": "note_upsert", "description": "Insert or update a Note record.",
    "annotations": { "readOnlyHint": false, "idempotentHint": true } },
  { "name": "note_delete", "annotations": { "destructiveHint": true } }
  // …get-by-id, query, get-new, patch, delete-many, …
] }
```

**What happens** — a `note_upsert` call runs through the *same* governed path a REST `POST /api/note` would: identical schema, identical validation, identical visibility. The hints (`readOnlyHint`/`destructiveHint`/`idempotentHint`) are derived mechanically from the verb, so an agent knows a `delete` is dangerous without you saying so. `AllowMutations = false` makes the entity read-only.

Add `[Searchable]` on the entity (or its text properties) to also project `{entity}_search` (`note_search`), which routes progressively through hybrid vector+keyword, native full-text (SQLite FTS5 / PostgreSQL `tsvector`), or portable tokenized filtering without blocking writes on any provider (`DATA-0175`). When `[Embed]` is active, `{entity}_semantic_search` is projected as well.

---

## Rung 2 — The agent's map (automatic)

You write nothing. The framework ships two introspection **resources** so an agent can orient itself before calling anything.

**What the agent sees** — `koan://entities` (the catalog) lists each projected entity, the verbs *this caller* may use, and the navigable **edges** (your `[Parent]` relationships, as routes — never extra verbs):

```jsonc
// resources/read  koan://entities
{ "entities": [
  { "name": "note", "description": "A personal note",
    "verbs": [ { "name": "note_collection", "operation": "Collection", "isMutation": false }, … ],
    "edges": [ { "kind": "parent", "target": "author", "via": "AuthorId" } ] }
] }
```

`koan://self` is a first-person greeting in **two faces in one resource** — a `prose` menu *and* the `structured` contract beneath it:

```jsonc
// resources/read  koan://self
{ "prose": "I'm Notebook. You can work with: note. For note you can read and modify records.",
  "identity": { "name": "Notebook", … },          // from [assembly: KoanApp(...)]
  "entities": [ { "name": "note", "verbs": [ … ] } ] }
```

**What happens** — both reshape per grant: rename the app and the greeting updates; wall an entity (next rung) and it *vanishes* from the map. The menu is authored by nobody — it writes itself from your declarations.

---

## Rung 3 — Gate it (`[Access]`)

**What you write** — a per-action gate. Each of `read`/`write`/`remove` is a comma-OR of terms (`anyone` · `authenticated` · `is:role` · `has:scope:x` · `owner`); an unspecified action is open.

```csharp
[Mcp("A personal note")]
[Access(read: "anyone", write: "authenticated", remove: "is:admin")]
public class Note : Entity { public string Title { get; set; } = ""; public string Body { get; set; } = ""; }
```

**What the agent sees** — exactly the verbs it may invoke. An anonymous caller's `tools/list` and catalog show `note_collection`/`note_get_by_id` (read = anyone) but **not** `note_delete` (remove = is:admin) — a walled verb is *absent*, never a redaction (**walled-means-silent**: no name, no count, no existence signal).

**What happens** — the gate is the **same authority on REST and MCP** (one seam, no per-transport copy). If an agent calls a verb it can't see, the data-layer gate denies it and the call fails (`isError: true`, `meta.errorCode` `unauthenticated` or `forbidden`) — the MCP mirror of a REST `401`/`403`. The denial never names a role; a `[Door]` entity's non-role gate adds its `needs` (SEC-0010). The catalog never advertises what a call would deny.

> `[Authorize]` / `[RequireScope]` on the entity lower into this same gate, so a declaration written for HTTP governs the agent surface too. Full model: [SEC-0004](../decisions/SEC-0004-capability-authorization-gate-constrain-project.md).

---

## Rung 4 — Own it (`EntityAccess<T>` + `can:[]`)

A gate answers *may you write Notes at all*; ownership answers *may you write **this** Note*. Declare it **once** and it drives the row filter, the create-stamp, the 404-on-other's-row, and the per-row manifest.

**What you write** — add an owner field and a realization. Read stays open; writes/removes narrow to the owner.

```csharp
[Mcp("A personal note")]
[Access(read: "anyone", write: "owner", remove: "owner")]
public class Note : Entity
{
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string? OwnerId { get; set; }
}

public class NoteAccess : EntityAccess<Note>
{
    protected override Expression<Func<Note, bool>>? Owner => n => n.OwnerId == CurrentUserId;
    public override IAccessFilter<Note> Constrain(IAccessFilter<Note> q, AccessAction action) => action switch
    {
        AccessAction.Create => q.Stamp(n => n.OwnerId, CurrentUserId),                 // server-truth, not the payload
        AccessAction.Update => q.Where(Owner!).Stamp(n => n.OwnerId, CurrentUserId),    // own row + freeze owner
        AccessAction.Delete => q.Where(Owner!),
        _ => q,                                                                          // read open
    };
}
```

**What the agent sees** — a collection result pairs each row with the verbs it may invoke on *that* row:

```jsonc
// note.collection result metadata — the per-row can:[] manifest
{ "access": {
  "note-1": { "can": ["read", "write", "remove"] },   // the caller owns this one
  "note-2": { "can": ["read"] }                        // someone else's — read-only
} }
```

**What happens** — the agent *sees* every Note (read is public) but is *told* it can only modify its own. `create` stamps the owner from the principal (a forged `OwnerId` in the payload is overwritten); editing another's row is a `404` (existence-hiding); a mass delete is bounded to owned rows automatically. The `can:[]` is what makes allow-by-default honest — openness is advertised per row. (REST exposes the same manifest via `?access=true`.)

Under [SEC-0042](../decisions/SEC-0042-cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse.md), `EntityAccess<T>` applies with full parity across every non-CRUD surface too:
- **Domain verbs (`[Mcp]` instance methods):** `EndpointToolExecutor` evaluates `Read` and `Update`/`Delete` `EntityAccess<T>` constraints before loading or invoking the method — preventing direct-ID access to another caller's row.
- **Search (`{entity}_search` and `{entity}_semantic_search`):** pushable `EntityAccess<T>` filters are pushed into `VectorSearchRequest.Filter` *before* Top-K ranking (over-fetching safely when residual CLR predicates remain), preventing top results belonging to other owners from starving the caller's matches.

### Field redaction (`[Privileged]`, `[Pii]`/`[Phi]`/`[Pci]`, `[Secret]`)

Declare sensitive or internal-only properties once on the model ([SEC-0041](../decisions/SEC-0041-privileged-field-policy-hierarchy-and-wire-redaction.md)):

```csharp
[Mcp("A personal note")]
public class Note : Entity
{
    public string Title { get; set; } = "";

    [Privileged]
    public decimal InternalScore { get; set; }   // plaintext & SQL-indexable; stripped from MCP, SSE, & AI

    [Pii]
    public string? AuthorEmail { get; set; }     // encrypted at rest; authorized REST only; stripped from MCP

    [Secret]
    public string? WebhookToken { get; set; }    // encrypted at rest; write-only; NEVER echoed on any wire
}
```

`McpFieldPolicy` strips every `[Privileged]` (including `[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`, and `[Secret]`) property from MCP tool schemas, responses, and `koan://entities` projections automatically — without needing separate `[McpIgnore]` stacking.

---

## Rung 5 — Where, not just who (`origin:`)

Some verbs should depend on *where the call arrived*, not *who* the caller is — a maintenance action you only allow from the local box, regardless of identity.

**What you write** — an `origin` term: `local` (STDIO, same process) · `internal` (a LAN you declare) · `remote` (anything across the perimeter).

```csharp
[Access(read: "anyone", write: "owner", remove: "origin:local, is:admin")]   // local agent OR an admin may remove
```

**What the agent sees** — a STDIO agent (running beside the app) sees `note_delete`; a remote Streamable HTTP agent does not (its `can:[]` simply omits the local-only verb).

**What happens** — the framework stamps an **un-forgeable** `koan:origin` claim at the transport edge (STDIO → `local`, HTTP → `remote`, or `internal` when the source IP is in a declared trusted network — fail-closed). Origin is *orthogonal to identity*: a STDIO call is `local` yet anonymous, so it satisfies `origin:local` without signing in. Declare the LAN once (`Koan:Web:Origin:InternalNetworks`) and homelab clients are treated as `internal`.

---

## Rung 6 — A verb that isn't CRUD (`[Mcp]` domain verbs, `[Tool]`, `[McpTool]`, `AiPlaybook` / `AiAgent`)

The shortest non-CRUD verb lives right on the `[Mcp]` entity as an instance method decorated with `[Mcp("...")]`. Koan projects it as `{entity}_{method}` accepting the entity `id` plus method parameters, loading the entity under the caller's `[Access]` / `EntityAccess<T>` rules before invoking it:

```csharp
[Mcp("A personal note")]
public class Note : Entity
{
    public string Title { get; set; } = "";
    public bool Archived { get; set; }

    [Mcp("Archive this note")]
    public Task Archive(CancellationToken ct = default)
    {
        Archived = true;
        return Save(ct);
    }
}
```

Similarly, `[Mcp("...")]` on an `AiPlaybook<TIn, TOut>` or `AiAgent` projects that AI workflow directly as an MCP tool.

When the operation isn't entity CRUD and already answers at a route, say that the route is also a tool. The action stays the only definition: a tool call is a request to it, so input, gate, refusals and effect cannot differ ([ARCH-0141](../decisions/ARCH-0141-one-verb-a-route-that-is-also-a-tool.md)).

```csharp
public record ArchiveInput([Description("Days a note has been untouched.")] int Days = 90);

public class NoteArchiveController : ControllerBase
{
    [HttpPost("/notes/archive")]
    [Tool(Name = "archive_stale")]                     // or [Tool] alone, for notes_archive_post; on the class, every action
    [Access(all: "is:editor")]                         // the one gate, on the route, the call and the list
    [Description("Archive notes untouched for a number of days.")]
    public async Task<IActionResult> Archive(ArchiveInput input, CancellationToken ct)
        => this.Answer(await new ArchiveStale(input.Days).Send(ct), count => Ok(new { count }));
}
```

A tool call goes through the application's whole pipeline, so `[Authorize]`, a route constraint, `[EnableRateLimiting]` and your own middleware answer it as they answer a request. `Answer` maps a command's outcome once: invalid 400, absent 404 in one sentence, gated 401 or 403, conflict 409, and the action says what success answers. Every client reads that answer as a `Problem` in `application/problem+json`. An application that renders pages registers an ordinary `text/html` output formatter that writes `Problem` and sets `MvcOptions.RespectBrowserAcceptHeader`, so a browser that asks for HTML reads its page and every other client still reads the document (ARCH-0143). A gated reason can carry a stable word: `Reason.Gated("sign-in", "Sign in to write here.")`. A value that cannot bind is refused with its field named. With no MCP module the route is all there is.

When a verb has no route on purpose, expose a public static method.

**What you write** —

```csharp
public static class NoteTools
{
    [McpTool(Name = "archive_stale", Description = "Archive notes untouched for 90+ days.")]
    [McpDestructive]                                   // the agent sees destructiveHint: true
    public static async Task<int> ArchiveStale(CancellationToken ct)
    {
        var stale = await Note.Query(n => n.Body == "");
        foreach (var note in stale) await note.Remove();
        return stale.Count;
    }
}
```

**What the agent sees** — a new `archive_stale` tool alongside the entity verbs, with the input schema inferred from the parameters (`IServiceProvider`/`CancellationToken` are injected, not advertised) and the `destructiveHint` you marked.

**What a route says about itself** — a `[Tool]` publishes what its HTTP method promises unless it says otherwise. Of a `POST`, `PUT` or `PATCH` it says nothing about destruction or the open world, which a client following the specification reads as "it may", so a `POST` that only adds says `[Tool(Destructive = false, OpenWorld = false)]`, one that removes or bans says `Destructive = true`, one that may safely be retried says `Idempotent = true`, and one that reaches beyond the application says `OpenWorld = true`. A client decides when to ask its person from these.

**What happens** — custom verbs gain *nothing* automatically: the framework can't infer that `archive_stale` is dangerous, so you mark it (`[McpReadOnly]`/`[McpDestructive]`/`[McpIdempotent]`). A custom verb's access is the one gate: `[Access]` or `[RequireScope]` on the method or its class, and any `IAuthorizationProvider` asked for the method.

---

## Rung 7 — Governed state transitions & portable commands (`Lifecycle.States`, `[Command]`)

Instead of executing ad-hoc scripts, model multi-step business changes as **declared state transitions** or **portable idempotent commands** so every caller — HTTP clients and MCP agents alike — goes through one governed contract.

### State transitions (`Lifecycle.States(...)`)

Declare an entity's state graph once in `Configure()` ([DATA-0178](../decisions/DATA-0178-declarative-entity-state-machine-auto-rest-mcp-verbs-and-commit-safe-bridges.md)):

```csharp
[Mcp("Support ticket")]
public class Ticket : Entity, IConfiguredEntity
{
    public TicketStatus Status { get; set; } = TicketStatus.Open;
    public string? Resolution { get; set; }

    public static void Configure() => Lifecycle.States(t => t.Status, s => s
        .Initial(TicketStatus.Open)
        .On("resolve", from: TicketStatus.Open, to: TicketStatus.Resolved,
            access: "is:agent",
            guard: t => !string.IsNullOrWhiteSpace(t.Resolution))
        .On("reopen", from: TicketStatus.Resolved, to: TicketStatus.Open));
}
```

**What the agent sees** — Koan automatically projects `{entity}_{verb}` MCP tools (`ticket_resolve`, `ticket_reopen`) alongside `POST /api/{entities}/{id}/{verb}` REST routes. Each tool honors the entity's `[Access]`, the transition's `access:` gate, `EntityAccess<T>` row constraints, `guard` predicates, state-entry `stamp` mutations, and `[Privileged]`/`[Secret]` redaction — and commit-safe `.Emits(...)` / `.Enqueue(...)` bridges fire only after commit.

### Portable commands (`[Command]`)

For multi-entity workflows, decorate an `ICommand<TResult>` record with `[Command("POST /api/...")]` and `[Mcp("...")]` ([DATA-0177](../decisions/DATA-0177-entity-context-atomic-portable-commands-auto-command-endpoints-and-mutate.md)):

```csharp
[Command("POST /api/tickets/{TicketId}/escalate")]
[Access(write: "is:agent")]
[Mcp("Escalate a ticket to tier-2 support")]
public sealed record EscalateTicket(string TicketId, string Reason) : ICommand<Ticket>
{
    public async Task<Outcome<Ticket>> Run(CancellationToken ct)
    {
        if (await Ticket.Get(TicketId, ct) is not { } ticket)
            return new Outcome<Ticket>.Refused(Reason.Absent("Ticket not found."));
        ticket.Status = TicketStatus.Escalated;
        await ticket.Save(ct);
        return new Outcome<Ticket>.Done(ticket);
    }
}
```

**What happens** — `StrictHold` defaults to `false` on `[Command]`, so the command runs via `SendPortable(ct)` across both held-transaction stores (SQLite, Postgres) and non-held stores (MongoDB, `InMemory`). The framework automatically projects both the REST endpoint (with `Idempotency-Key` replay protection) and the MCP tool over the exact same `Outcome<T>` and `[Access]` gate.

---

## Rung 8 — Govern the agent (grants · audit · doors)

The final rung makes access *governed* — lent, recorded, and honestly signposted. See [SEC-0005](../decisions/SEC-0005-governed-agent-access-grants-audit-door.md).

### Lend a capability — `AgentGrant`

**What you write** — a grant is an entity; issue it, revoke it, query it.

```csharp
// "kitchen-agent may write Notes for the next 8 hours" — beyond whatever its token carries.
await new AgentGrant
{
    Subject = "kitchen-agent",
    Capability = "has:scope:notes:write",   // an [Access] term: is:role / has:scope / has:claim
    Resource = "Note",
    IssuedAt = DateTimeOffset.UtcNow,       // when it was lent; Koan's own issuers set it for you
    ExpiresAt = DateTimeOffset.UtcNow.AddHours(8),
}.Save();

// later, instantly, fleet-wide:
await grant.Remove();
```

**What happens** — when the agent's token alone is denied a gated verb, the gate loads its **active** grants for that resource, materializes them as scoped effective-claims, and re-evaluates the *same* gate — so a grant composes with the gate, origin, and ownership rather than bypassing them. Grants load fresh per request, so `Remove()`/expiry take effect on the **next** call (no epoch machinery). An anonymous caller has no subject — you grant to a *known* agent.

### Leave a trail — `[Audit]`

```csharp
[Mcp("A personal note")]
[Access(read: "anyone", write: "owner")]
[Audit]                                       // every write/remove records one AgentAction
public class Note : Entity { /* … */ }
```

**What happens** — every successful mutation writes one `AgentAction { Subject, Resource, Action, EntityId, At }` through the normal entity path — queryable like anything else (`await AgentAction.Query(a => a.Subject == "kitchen-agent")`). Reads are never audited.

### Disclose a lock — `[Door]`

By default a verb the agent can't invoke is a silent **Wall** (absent). `[Door]` turns it into a signposted **Door** instead.

```csharp
[Mcp("A personal note")]
[Access(read: "anyone", write: "has:scope:notes:write")]
[Door]                                        // disclose locked verbs with how to unlock them
public class Note : Entity { /* … */ }
```

**What the agent sees** — in the catalog, the locked verb is named with its `needs`:

```jsonc
{ "name": "note",
  "verbs": [ { "name": "note_collection", "operation": "Collection" } ],
  "doors": [ { "name": "note_upsert", "operation": "Upsert", "needs": "requires scope:notes:write" } ] }
```

**What happens** — the `needs` is rendered from the **same gate that enforces** it (Description = Enforcement — it can't drift), and the verb is still denied on call. **Admin stays a Wall:** a verb gated on a *role* is never disclosed even with `[Door]` (disclosing it would let an agent enumerate that a privileged capability exists). So `[Door]` discloses *capabilities you could be granted*, never *privilege tiers*.

---

## Rung 9 — Go remote

Everything above is transport-neutral. STDIO (rung 1's bootstrap) acts as one principal, anonymous + `origin:local`, for discovery and data alike: it lists what that principal can call (SEC-0017). To reach an agent over the network, add the HTTP transport — and you do **not** hand-roll an auth scheme: the application's own authentication is the scheme, at `/mcp` as on every route.

```csharp
// Referencing Koan.Web (for the HTTP host) + Koan.Mcp is the whole change — the framework maps the /mcp HTTP edge
// (Streamable HTTP by default; AI-0037) inside its own pipeline (no AddKoanWeb / AddKoanMcp / MapKoanMcpEndpoints).
// The transport is config-gated.
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
// appsettings: "Koan:Mcp:EnableStreamableHttpTransport": true
var app = builder.Build();
await app.RunAsync();
```

`/mcp` has no authentication of its own ([SEC-0039](../decisions/SEC-0039-a-caller-brings-its-own-credential.md)): an agent signs in with its own credential, as a person does, and the application's authentication finds it at `/mcp` as on any route. A tool call carries that credential to the route it reaches, so the *same* `[Access]`/`origin`/grant decisions (rungs 3–8) apply. A caller with none is a visitor, judged by each tool's gate; `RequireAuthentication: true` closes the door to visitors with whatever the application's authentication answers.

**If the application also issues tokens** with the embedded Authorization Server (`Koan.Web.Auth.Server`), the app owns exactly two pages: a consent page and a "you can close this page" terminal page (wired via `Koan:Web:Auth:Server:ConsentPath` / `DonePath`) — the app *renders*; the framework owns the OAuth protocol. Its token is for the application and is read at `/mcp` by Web Auth's resource edge. The full transport + auth story is in [mcp-http-sse-howto.md](mcp-http-sse-howto.md) and [oauth-server-howto.md](oauth-server-howto.md).

---

## Rung 10 — Operational toolsets (ops verbs)

Sometimes the agent's job is to *operate* the system, not just its data — trigger a background job, flush a cache. Reference **`Koan.Mcp.Operations`** to make those toolsets available, then explicitly enable the ones the host intends to expose. They use the *same* grant/audit rails as everything above (rung 8):

- `koan_jobs_trigger`, `koan_jobs_cancel`, `koan_jobs_status` · `koan_cache_flush`, `koan_cache_flush_all`

They are **off by default** — operational verbs are privileged, so each toolset is opt-in (posture, not wiring):

```jsonc
{ "Koan": { "Mcp": { "Operations": { "Jobs": true, "Cache": true } } } }   // both default OFF, incl. Development
```

A disabled toolset's verbs are simply **absent** from `tools/list`. When enabled, each verb requires an **`@ops:{jobs|cache}` `AgentGrant`** — the same revocable grant from rung 8, namespaced for operations (a blanket `"*"` entity grant does *not* confer ops; operational authority is explicit). Without it, the call fails loud, naming the grant it needs:

```text
new AgentGrant { Subject = "kitchen-agent", Resource = "@ops:jobs" }.Save();   // issue
agent → koan_jobs_trigger { "workType": "ImportJob", "action": "import" }     → { "jobId": "…" }
```

**Destructive** verbs (`cancel`, `flushAll`) require `"confirm": true`; called without it they return a **dry-run** describing what *would* happen (the safe default). Every mutating call writes an `AgentAction` audit row (rung 8). An anonymous/STDIO caller has no subject and so cannot hold an ops grant — ops are for governed *remote* agents.

The boot report names availability and effective activation: `mcp.ops: available jobs,cache · enabled jobs,cache · grants required · destructive confirm`. Exercised end-to-end (real host, real ledger, real grant + audit) in [`tests/Suites/Mcp/Koan.Mcp.Operations.IntegrationTests`](../../tests/Suites/Mcp/Koan.Mcp.Operations.IntegrationTests). *(A Data toolset — re-embed / transfer — is deliberately absent until demand exists.)*

## Recap — the ladder

```text
[Mcp] + [Searchable]   → CRUD verbs, {entity}_search, domain verbs, and AiPlaybook/AiAgent tools (+ koan://entities, koan://self)
  + [Access]           → per-action gate; walled verbs vanish; denial = isError + errorCode
  + [Privileged]/[Secret] → strip internal/encrypted fields from MCP schemas & payloads (SEC-0041)
  + EntityAccess<T>    → rows narrow to the owner across CRUD, domain verbs, and pre-TopK search (SEC-0042)
  + origin:            → where the call came from, distinct from who (STDIO local vs remote)
  + [Tool] · [McpTool] → a non-CRUD verb, on a route or with none
  + Lifecycle.States · [Command] → auto-projected {entity}_{verb} transitions and idempotent portable commands
  + AgentGrant         → lend a capability, revocable + expiring
  + [Audit]            → an AgentAction per mutation (reads never audited)
  + [Door]             → disclose a locked verb's needs (role tiers stay silent Walls)
  + Koan.Mcp.Operations → governed ops verbs (jobs/cache); opt-in + @ops grant + confirm + audit
```

Each rung is one declaration; together they are *one projection*, computed per caller, identical on REST and MCP. Where it's exercised end-to-end: [`tests/Suites/Mcp/Koan.Mcp.Conformance.Tests`](../../tests/Suites/Mcp/Koan.Mcp.Conformance.Tests) and [`tests/Suites/Web/Koan.Web.Extensions.Tests`](../../tests/Suites/Web/Koan.Web.Extensions.Tests).
