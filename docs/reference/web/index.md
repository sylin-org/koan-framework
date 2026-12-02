---
type: REFERENCE
domain: web
title: "Expose Entities through HTTP"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-10-19
  status: tested
  scope: controller/endpoint surfaces plus ordered request-context contribution and read projection; q refusal and the AllowRawQuery opt-in against SQLite and PostgreSQL (EntityController surface matrix), the hook seam, and the MCP edge
---

# Expose Entities through HTTP

Use Koan Web when the same Entity model needs a conventional HTTP API with governed CRUD, query,
paging, hooks, and inspectable correction paths.

An Entity model and an attribute-routed controller are the whole application side. Koan supplies the
CRUD and query endpoints behind them, and each one runs through the same
`IEntityEndpointService<TEntity, TKey>` — the seam that owns authorization, hooks, data access,
relationship expansion, and emission.

One seam owning those decisions is what makes a failure an HTTP result rather than a surprise. An
invalid filter, sort, or page answers `400`; a relationship expansion no adapter can serve fails
closed with `422`; a response past the safety cap answers `413`.

## Shortest supported shape

```csharp
using Koan.Data.Core.Model;      // Entity
using Koan.Web.Controllers;      // EntityController<T>
using Microsoft.AspNetCore.Mvc;  // Route
using Koan.Core;                 // AddKoan()

public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

[Route("api/todos")]
public class TodosController : EntityController<Todo>;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();
```

The package reference expresses intent; `AddKoan()` compiles and activates referenced Koan modules. Application
code still owns its model, route, authorization declarations, and any business-specific actions.
Koan.Web maps controllers by default through its startup filter (`AutoMapControllers = true`); an
application only owns explicit pipeline mapping when it disables that default.

## Optional projection references

- `Sylin.Koan.Web.Extensions` adds `[RestEntity]` terse CRUD exposure and explicit `EntityAuditController<T>`
  realizations. For approval/moderation state transitions, declare `Lifecycle.States(...)` on `Entity<T>` and expose
  `EntityController<T>` (auto-projecting `POST {id}/{verb}`). Generic controller declarations stay host-owned; package
  presence does not expose audit controllers automatically.
- `Sylin.Koan.Web.OpenApi` publishes `/openapi/v1.json` (OpenAPI 3.1) from the existing `AddKoan()`
  composition using `EntityOperationOpenApiTransformer` and `EntitySchemaTransformer`
  ([WEB-0093](../../decisions/WEB-0093-truthful-openapi-3-1-entity-and-command-schemas.md)): exact
  `TEntity` response and `ProblemDetails` schemas, `[Writes]`-narrowed request bodies, JSON Patch /
  Merge Patch media types, `ETag`/`If-Match`, `Lifecycle.States` `409` responses, `[Command]` bodies
  with `Idempotency-Key`, and `WirePolicy` (`writeOnly` / `readOnly` / redaction). Its interactive UI
  defaults to `/swagger` in Development only and fails closed for unauthenticated callers when explicitly enabled in
  another environment.
- `Sylin.Koan.Web.Sse` lets a controller return `Sse.Stream(asyncValues)`. One `SseResult` handles typed JSON, raw text,
  and explicit envelopes for both MVC and framework transports. A stream writes a heartbeat while its source is quiet, and
  `SseHub<T>` fans values out to bounded per-stream queues within one process; replay stays the application's.
- **Zero-build live typed browser client & C# client (`Sylin.Koan.Web`):** `KoanClientController` serves
  `GET /_koan/client.mjs` and `GET /_koan/client.d.ts` (auto-enabled in Development and configurable via
  `Koan:Web:ExposeTypedClient`, exposing `createKoanClient`, default `koan`, automatic `ETag`/`If-Match`,
  `Idempotency-Key`, `KoanApiError` `Problem` errors, and `live()` SSE synchronization). For .NET callers,
  register `KoanEntityClient<TEntity>` via `services.AddKoanEntityClient<TEntity>()`.
- **Unified Development Studio (`Sylin.Koan.Web.Admin`):** serves `GET /_koan` (`StudioEnabled`, `StudioRoute`)
  for inspecting live facts, entities, surfaces, and the generated `/_koan/client.mjs` module.

See the package-owned contracts for [Web Extensions](../../../src/Koan.Web.Extensions/README.md),
[OpenAPI](../../../src/Koan.Web.OpenApi/README.md), and [SSE](../../../src/Koan.Web.Sse/README.md). Each composes
through the same `AddKoan()` the application already calls.

## EntityController behavior

`EntityController<TEntity>` is the string-key alias for `EntityController<TEntity, TKey>`. Inheriting
from it and giving it a route is the whole declaration; these endpoints follow, relative to that
route.

| Route | Purpose |
| --- | --- |
| `GET /` | the collection, paged and filtered |
| `GET /search?q=...` | progressive `[Searchable]` / hybrid / portable-filter text search |
| `POST /query` | the same read with the filter in the body |
| `GET /new` | an unsaved instance carrying the model's defaults |
| `GET /{id}` | one entity |
| `POST /` | create or replace one |
| `POST /bulk` | create or replace many |
| `POST /{id}/{verb}` | execute a declared `Lifecycle.States` transition (`access` + `If-Match`) |
| `PATCH /{id}` | apply a JSON Patch or Merge Patch document |
| `DELETE /{id}` | remove one |
| `DELETE /bulk` | remove the listed ids |
| `DELETE /?q=` | remove what the JSON filter in `q` matches |
| `DELETE /all` | remove every entity in the set |

Each is `virtual`. Override one to add business behavior around it, and call `base` to keep the
governed pipeline underneath.

The controller parses request syntax and translates HTTP. `IEntityEndpointService` owns the shared
authorization, hooks, data access, relationship, and emission pipeline so other Entity surfaces do
not need to duplicate those decisions.

## Pagination and queries

```csharp
[Route("api/todos")]
[Pagination(
    Mode = PaginationMode.On,
    DefaultSize = 50,
    MaxSize = 200,
    IncludeCount = true,
    DefaultSort = "-createdAt")]
public class TodosController : EntityController<Todo>;
```

- Collection requests accept `page`, `pageSize` (`size` is accepted as an alias), sort, filter,
  shape, set, and relationship options subject to endpoint policy.

`filter` is URL-encoded JSON:

```bash
curl --get   --data-urlencode 'filter={"status":"Pending"}'   http://localhost:5000/api/todos
```

Koan parses that into one filter tree. Each adapter receives only the nodes it declares it can
execute, and Koan evaluates the remainder before sorting and pagination — so the HTTP contract
returns the same result across query-capable adapters without claiming they all push the same work
down, or at the same cost. A malformed filter, an unknown field, or unsupported input returns
`400 Bad Request`; none of them is treated as an unfiltered request.
- When count metadata is enabled, collection responses include `X-Total-Count`; paged responses can
  also include RFC-style `Link` navigation headers.
- `POST /query` accepts the provider-agnostic JSON filter shape. It is not an `IQueryable` endpoint.

### `q` is request text, never a provider query

On the collection and on `POST /query`, `q` is untrusted request text. Koan never runs it as a provider query: a
request that still carries `q` when the read executes answers `400` (`web.read.freeTextUnsupported`) naming `filter`,
and a blank `q` is ignored. MCP does not offer `q` and refuses it the same way.

Give `q` a meaning in code you own. A request-options hook turns it into a filter and clears it, so nothing is left to
refuse. Register it with DI like any hook; it serves REST and MCP alike.

```csharp
using Koan.Web.Hooks;  // IRequestOptionsHook<T>, HookContext<T>, QueryOptions, AddPredicate

public class TodoSearch : IRequestOptionsHook<Todo>
{
    public int Order => 0;

    public Task OnBuildingOptions(HookContext<Todo> context, QueryOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.Q)) return Task.CompletedTask;
        var term = options.Q;
        options.AddPredicate<Todo>(todo => todo.Title.Contains(term));
        options.Q = null;
        return Task.CompletedTask;
    }
}
```

A controller that must accept the connector's own query language from trusted callers declares it:

```csharp
[Route("api/reports")]
public class ReportsController : EntityController<Report>
{
    protected override bool AllowRawQuery => true;
}
```

`?q=` is then a provider-native query - a SQL predicate on relational connectors - run as written and alone: combined
with `filter` or a server-side constraint it answers `400` (`web.read.freeTextNotComposable`). SQLite and PostgreSQL
confine it to one read-only statement, CockroachDB to one statement (its read-only mode refuses DML, not DDL); the other
relational connectors run it as written. Either way, a caller who can read the collection can read whatever the
connector's database user can, so declare it only behind authorization you control. A terse `[RestEntity]` controller cannot declare it, and MCP never carries it.
`DELETE /?q=` is a different parameter: its `q` is the JSON filter.
- `FirstPage`/`Page` are materialized Data APIs. `EntityController` does not promise an
  `IAsyncEnumerable` HTTP response merely because the selected adapter can stream internally.

For custom business actions, use first-class model APIs such as `Todo.Query(...)` and
`Todo.FirstPage(...)`. Use `Todo.AllStream(...)` or `Todo.QueryStream(...)` for background
consumer-paced work only when the elected adapter advertises `ProviderBoundedPaging`. SQLite,
PostgreSQL, SQL Server, CockroachDB, MongoDB, and Couchbase qualify today; InMemory, JSON, and Redis
reject before query/yield.

## Request-context contributors

Use one scoped `IWebContextContributor` when request evidence establishes business context that several downstream
surfaces must share. Koan invokes contributors automatically after authentication and before endpoints. A contributor
reads the standard `HttpContext`, validates evidence against server-side authority, and uses `WebContext` to contribute
a principal, a capability scope, typed Entity predicates, or rejection.

```csharp
public class GalleryContext : IWebContextContributor
{
    public int Order => 200;

    public async ValueTask ContributeAsync(WebContext context)
    {
        var eventId = context.HttpContext.Request.Query["event"].ToString();
        if (!await Grants.Allows(context.SubjectId, eventId))
        {
            context.Reject();
            return;
        }

        context.Where<Photo>(photo => photo.EventId == eventId);
    }
}
```

The query value selects the scope to validate; it never grants access by itself. Contributors execute by `Order`, and
each contributor's accepted state is entered before the next contributor runs. Multiple predicates AND-compose and
flow through Data's existing read-filter fold, so raw Entity/key/Vector and Entity-backed Media reads inherit them.
Dynamic Entity cache access bypasses global entries while a predicate is active.

This is request-lifetime read context. Standard authorization policies still own writes. Raw storage and raw SQL do
not pass through Entity read filters, and request predicates are not serialized into durable jobs; those boundaries
must establish or re-resolve their own application authority.

## Extension seams

- `IModelHook<TEntity>` — before/after fetch, save, delete, and patch.
- `ICollectionHook<TEntity>` — before/after collection fetch.
- `IRequestOptionsHook<TEntity>` — adjust parsed query options, including giving `q` a meaning.
- `IEmitHook<TEntity>` — replace or transform emitted model/collection payloads.
- `IEntityEnricher<TEntity>` — ordered same-shape output enrichment.
- `IEntityTransformer<TEntity, TShape>` — content-negotiated terminal input/output transformation.

Hooks are ordered application policy. Keep storage rules in the Data/domain layer and transport-only
translation in Web.

## Project commands directly (`[Command]`)

Decorate an `ICommand<TResult>` or `IPortableCommand<TResult>` with `[Command("POST /api/...")]` to
project it as an HTTP endpoint (and an MCP tool when paired with `[Tool]`, `[Mcp]`, `[McpEntity]`, or
`[McpTool]`) without writing a controller action:

```csharp
[Command("POST /api/orders/{OrderId}/refund", IdempotencyTtlSeconds = 3600)]
public sealed record RefundOrder(string OrderId, decimal Amount) : ICommand<RefundReceipt>;
```

- Supports `POST` (default), `PUT`, `PATCH`, and `DELETE`; route parameters bind from the path while
  remaining properties bind from JSON.
- Honors the `Idempotency-Key` request header (default 24-hour TTL via `IdempotencyTtlSeconds`).
- Executes via `SendPortable(ct)` by default, or `Send(ct)` (strict single-store hold) when
  `StrictHold = true`.
- Maps `Outcome<TResult>` directly: `Done` returns `SuccessStatusCode` (`200` by default) with
  `TResult`; `Refused` / `Failed` map to `409 Conflict` or typed `ProblemDetails` (`400`/`403`/`404`).
- MVC filter attributes on the record (any `IFilterMetadata`: an `ActionFilterAttribute`, `[ServiceFilter]`,
  `[TypeFilter]`, `[Produces]`, `[ResponseCache]`, `[RequestSizeLimit]`) run on the projected endpoint as on a
  controller action. Authorization filters, `[Authorize]` and the access gate among them, run before them
  ([WEB-0097](../../decisions/WEB-0097-conditional-get-markdown-syndication-svg-cards-and-command-filters.md)).
- A value-type `TResult` (`ICommand<long>`) projects under the JIT. Under NativeAOT, building its route throws a
  `NotSupportedException` asking for a reference-type result ([ARCH-0150](../../decisions/ARCH-0150-nativeaot-value-key-dispatch-and-scheduled-aot-floor.md)).

## Conditional reads, Markdown and feeds

Content pages answered by your own actions can use four static helpers; nothing composes them and no Koan route
calls them. `EntityController` stamps `ETag` from `[Version]` for `If-Match` writes but does not answer
`If-None-Match` with `304`.

| Helper | Package | What it does |
| --- | --- | --- |
| `KoanConditionalGet.TryNotModified(context, etag, cacheControl)` | `Sylin.Koan.Web` | stamps `ETag` and `Cache-Control`, answers `304` on a weak `If-None-Match` match, else `null` |
| `KoanContentNegotiation.Resolve(request, slug)` / `.Markdown(text, etag, context)` | `Sylin.Koan.Web` | `.md` / `.json` / `.html` suffix or `Accept` ranking; `text/markdown` with `Vary: Accept` |
| `KoanSyndication.ServeAtom` / `ServeJsonFeed` (`ToAtomXml` / `ToJsonFeed`) | `Sylin.Koan.Web` | Atom 1.0 and JSONFeed 1.1 from a `KoanFeed`, escaped, optional `304` |
| `SocialCardSvg.ServeSvg` / `RenderSvg` | `Sylin.Koan.Web.OpenGraph` | a 1200x630 SVG share card from a `SocialCardVisual` |

The default `Cache-Control` is `private, no-cache`, which is safe for an answer that depends on the reader. Pass
`KoanConditionalGet.PublicRevalidate` (`public, max-age=0, must-revalidate`) to the helper's `cacheControl` argument
only when every reader gets the same answer and shared caches may store it. Give each representation of a URL its own ETag and `Vary: Accept`. See the
[Koan.Web README](../../../src/Koan.Web/README.md#conditional-reads-markdown-and-feeds) and WEB-0097 for the known
limits.

## Authorization, field policy, and relationships

- Base Entity operations use the shared authorization seam. Declare standard
  `[Authorize]`/`[AllowAnonymous]` and Koan scope requirements on the entity or applicable surface,
  and the same decision holds wherever that entity is read — REST and MCP alike. On an entity,
  `[Authorize]` carries roles or `Policy = "scope:<scope>"` only; any other named policy, or
  `AuthenticationSchemes`, stops boot because the entity gate cannot enforce it (SEC-0012).
- `WirePolicy` (`Authorized`, `WriteOnly` for `[Secret]`, `Redact`) controls wire visibility and query
  eligibility: `WriteOnly` and `Redact` fields are accepted on input when permitted, stripped from REST
  responses and OpenAPI read schemas, and refused in caller `?filter=` / `?sort=` queries.
- On `[Declared]` controllers, `[Writes(nameof(Entity.Prop), ...)]` on `Upsert` or `Patch` restricts
  writable fields, narrows route-tool and OpenAPI request schemas, and limits member-level `[Access]`
  evaluation to the fields the request body actually names.
- `?access=true` opts a REST collection into the per-row capability sidecar when configured.
- `?with=...` selectively expands only the requested declared direct relationships (for example
  `?with=customer,orders`) through the governed relationship executor. Native or resident execution is
  accepted by default; bounded fallback requires an explicit finite policy. Unsupported scans fail
  closed (422), and exceeded safety limits return 413.
- This contract covers direct edges. It does not promise arbitrary recursive graph traversal.

## Operator-facing behavior

- `Koan:Web:ApplicationUrl` is the application's one public URL (scheme, host, optional path). When set, Koan serves
  only under its path — `/health`, the well-known documents and static files included — and every absolute URL it
  writes (issuer, MCP resource, OpenGraph card, atproto client metadata) derives from it; each keeps its own
  override. Unset, the URL the application accepted at runtime through its `IApplicationUrlStore` stands in for it,
  read at use so accepting one needs no restart (WEB-0081); a store that declares `DerivesUntilAccepted` lets
  Production derive absolute URLs from requests until the first accept. `Koan:Web:TrustedProxies` names the proxies whose
  `X-Forwarded-Proto`, `X-Forwarded-Host` and `X-Forwarded-For` are believed, walking back to the first address nobody declared; empty honours none.
  `KoanWebOrigins` holds the origins requests arrive on other than the base URL, bounded by
  `Koan:Web:ObservedOriginLimit`, the least seen evicted, and raises `Appeared` once per new one, so an application can offer an address it
  learned (WEB-0081). See WEB-0078 and the
  [Koan.Web README](../../../src/Koan.Web/README.md#public-url-and-proxy).
- `Koan:Web:KeyRingDirectory` names the folder the ASP.NET Data Protection key ring persists in, so cookies and
  protected sessions survive a rebuilt container and every instance over the folder shares them. The folder remembers
  the application name its keys are scoped to (`koan-application-name.txt`), so renaming the application keeps them;
  `Koan:Web:KeyRingApplicationName` pins that name, and a pin the folder does not hold refuses the start. The folder
  is created owner-only on Unix and proved writable at start. An application's own `PersistKeysTo…` or
  `SetApplicationName` wins, and the `koan.web.keyring` fact says which is in effect. See WEB-0079 and the
  [Koan.Web README](../../../src/Koan.Web/README.md#key-ring).
- `Koan:Web:Auth:ReturnUrl:FailurePath` names the page a failed sign-in lands on for every provider, a rooted path
  of the application placed under its base path; the person arrives with one sanitized code in `error`. A challenge
  names its own with `failure=` beside `return`. A landing that could leave the application or its base path, or
  that already names `error`, refuses the start (or answers 400 at the challenge). See WEB-0080.
- `GET /health/live` reports process liveness without dependency checks.
- `GET /health/ready` reports aggregated dependency readiness and returns 503 when a critical
  component is unhealthy.
- `GET /.well-known/Koan/facts` returns the host's current runtime explanation envelope.
- Startup reporting and runtime facts explain discovered modules and important selections; package
  presence alone is not proof that an optional adapter capability was elected.

## Where this surface stops

Koan.Web owns the Entity path over HTTP: the endpoints above, the shared policy behind them, hooks,
transforms, health, and facts. Three things stay with the application by design.

- **Which authentication provider, configured how.** Koan enforces the decision; it does not pick one.
- **What its own data may return at once.** The safety bounds have defaults, not knowledge of your rows.
- **Which adapters and topology it deploys on.** Streaming and relationship expansion are bounded by
  what the elected adapter advertises, and the boundary is reported at startup rather than assumed.

## References

- [PATCH normalization](../../api/patch-normalization.md)
- [Pagination](pagination.md)
- [OpenAPI package](../../../src/Koan.Web.OpenApi/README.md)
- [WEB-0035 — EntityController transformers](../../decisions/WEB-0035-entitycontroller-transformers.md)
- [ARCH-0092 — Entity exposure surfaces](../../decisions/ARCH-0092-entity-exposure-surfaces.md)
- [WEB-0074 — request text is never a provider query](../../decisions/WEB-0074-request-text-is-never-a-provider-query.md)
- [ARCH-0112 — bounded relationship negotiation](../../decisions/ARCH-0112-bounded-relationship-negotiation.md)
- [DATA-0107 — provider-bounded Entity streams](../../decisions/DATA-0107-provider-bounded-entity-streams.md)
- [Koan.Web source](../../../src/Koan.Web/)
