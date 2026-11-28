---
type: RECIPE
recipe: publish-api-contracts-and-clients
title: "Publish OpenAPI contracts and typed clients"
domain: web
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/recipes/publish-api-contracts-and-clients.md - verified against KoanEntityClient.cs, KoanClientSurfaceBuilder.cs, ServiceCollectionExtensions.cs, docs/capabilities/web/openapi.md, and docs/guides/openapi-and-clients.md
gets_you: "Wire-faithful OpenAPI 3.1 specs and Swagger UI, a zero-build live ES module + TypeScript client at /_koan/client.mjs, a typed C# KoanEntityClient<TEntity>, and the unified /_koan Development Studio."
works_if: "Your application serves HTTP Entities or [Command] routes to browsers, TypeScript frontends, external SDK generators, or other .NET services."
costs: "Nothing extra to operate. OpenAPI, Swagger UI, /_koan/client.mjs, and /_koan Studio run inside your web host and stay disabled or auth-gated outside Development by default."
ingredients:
  - "one | EntityController<T>, /_koan/client.mjs, /_koan/client.d.ts, and KoanEntityClient<TEntity> | Sylin.Koan.Web"
  - "optional | wire-faithful OpenAPI 3.1 (/openapi/v1.json) and Swagger UI (/swagger) | Sylin.Koan.Web.OpenApi"
  - "optional | unified Development Studio (GET /_koan) with live client and facts explorer | Sylin.Koan.Web.Admin"
  - "optional | real-time [StreamChanges] SSE feed consumed by koan.<entities>.live(...) | Sylin.Koan.Web.Sse"
---

# Publish OpenAPI contracts and typed clients

One set of Entity, controller, state-machine, and `[Command]` declarations drives four synchronized
contract surfaces: a zero-build live browser client, a typed C# `HttpClient`, a wire-faithful
OpenAPI 3.1 document, and an interactive Development Studio.

## When this is the answer

"Give our browser UI a typed client without setting up Node or Vite." "Call our Koan API from
another .NET worker with `ETag` / `If-Match` and `Idempotency-Key` support." "Publish an OpenAPI 3.1
spec that actually reflects `[Declared]` `[Writes]`, `PATCH`, `KeysetPage<T>`, `[Secret]`, and
`Lifecycle.States` transitions so Kiota generates clean SDKs."

## Assembly

Start from `Sylin.Koan.App` (which includes `Sylin.Koan.Web`) and add `Sylin.Koan.Web.OpenApi`,
`Sylin.Koan.Web.Admin`, and optionally `Sylin.Koan.Web.Sse`:

```powershell
dotnet add package Sylin.Koan.App
dotnet add package Sylin.Koan.Web.OpenApi
dotnet add package Sylin.Koan.Web.Admin
dotnet add package Sylin.Koan.Web.Sse
```

Declare the model and controller once:

```csharp
using Koan.Core;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Koan.Web.Attributes;
using Koan.Web.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();

[StreamChanges]
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }

    [Version]
    public long Version { get; set; }

    [Secret]
    public string InternalWebhookSecret { get; set; } = ""; // OpenAPI: writeOnly: true, format: "password"

    [Timestamp]
    public DateTimeOffset CreatedAt { get; set; }           // OpenAPI: readOnly: true
}

[Route("api/todos")]
[Declared]
public class TodosController : EntityController<Todo>
{
    [HttpPost]
    [Writes(nameof(Todo.Title), nameof(Todo.Done), nameof(Todo.InternalWebhookSecret))]
    public override Task<IActionResult> Upsert([FromBody] Todo model, CancellationToken ct)
        => base.Upsert(model, ct);
}
```

### 1. Zero-build live ES module + TypeScript declarations (`/_koan/client.mjs`)

`Sylin.Koan.Web` projects `GET /_koan/client.mjs` and `GET /_koan/client.d.ts` straight from the
compiled MVC surface (enabled automatically in `Development`, or controlled explicitly via
`Koan:Web:ExposeTypedClient`):

```javascript
/// <reference path="/_koan/client.d.ts" />
import { koan, createKoanClient, KoanApiError } from "/_koan/client.mjs";

// Read carries `$etag` automatically; save/patch/remove/transition forward `If-Match`
const item = await koan.todos.get("todo-1");
try {
  await koan.todos.save({ ...item, done: true }); // sends PUT with If-Match: item.$etag
} catch (err) {
  if (err instanceof KoanApiError) {
    console.error(err.status, err.detail, err.errors); // RFC 9457 Problem Details
  }
}

// Idempotency-Key header is generated automatically (or passed via opts.idempotencyKey)
await koan.commands.escalateTicket({ ticketId: "t-1", note: "Escalated" });

// Real-time SSE auto-merge (snapshot, upserted, deleted) over [StreamChanges]
const sub = koan.todos.live((items, evt) => {
  console.log(evt.type, items.length);
});
```

Use `createKoanClient({ baseUrl, tenant, headers })` when targeting another origin or scoping
requests with `X-Koan-Tenant`.

### 2. Typed C# client (`KoanEntityClient<TEntity>`)

Register `AddKoanEntityClient<TEntity>()` in any .NET client or worker to get typed CRUD, `Where`,
`Search`, `ETag` / `If-Match`, `Lifecycle.States` transitions, and idempotent `[Command]` dispatch
with `KoanProblemException`:

```csharp
using Koan.Web.Client;
using Koan.Web.Extensions;

builder.Services.AddKoanEntityClient<Todo>(configure: http =>
{
    http.BaseAddress = new Uri("https://api.example.com/");
});
```

```csharp
public class TodoSyncService(KoanEntityClient<Todo> todos)
{
    public async Task CompleteAsync(string id, CancellationToken ct)
    {
        KoanEntityResponse<Todo> current = await todos.GetWithETag(id, ct);
        if (current.Value is null) return;

        try
        {
            await todos.Patch(id, new { Done = true }, ifMatch: current.ETag, ct: ct);
            // Also available: todos.All(ct), todos.Where(filterJson, ct),
            // todos.Search("release", limit: 10, ct), todos.Save(...),
            // todos.Remove(id, ifMatch, ct), todos.Transition(id, "archive", ct: ct),
            // and todos.SendCommand<EscalateTicket, string>("/api/tickets/{TicketId}/escalate", cmd, ct: ct)
        }
        catch (KoanProblemException ex)
        {
            Console.WriteLine($"{ex.Status}: {ex.Detail} ({string.Join(", ", ex.Errors?.Keys ?? [])})");
        }
    }
}
```

### 3. Truthful OpenAPI 3.1 (`Sylin.Koan.Web.OpenApi`)

Adding `Sylin.Koan.Web.OpenApi` wires `EntityOperationOpenApiTransformer` and
`EntitySchemaTransformer` automatically through `AddKoan()` — never call `AddOpenApi()` or
`MapOpenApi()` manually:

- **`[Declared]` `[Writes(...)]`:** Narrows `POST`/`PUT`/`PATCH` request schemas strictly to declared
  writable properties (`Title`, `Done`, `InternalWebhookSecret`) instead of the full Entity.
- **PATCH dialects:** Documents both RFC 7396 (`application/merge-patch+json`) and RFC 6902
  (`application/json-patch+json`) schemas.
- **Pagination, transitions, commands, and search:** Models `KeysetPage<T>` (`{ items, next, hasMore }`),
  auto-projected `Lifecycle.States` `POST /api/{entities}/{id}/{verb}` routes, `[Command]` routes
  with `Idempotency-Key` headers, and `GET /api/{entities}/search?q=...`.
- **Field sensitivity and types:** Marks `[Secret]` as `writeOnly: true` (`format: "password"`),
  `[Timestamp]` and server-computed `BlobRef`/`MediaRef` properties as `readOnly: true`, omits
  `[IgnoreStorage]` / `[NotMapped]` / `WirePolicy.Redact`, and emits `OpenApiDiscriminator` (`__koan_type`).

```json
{
  "Koan": {
    "OpenApi": {
      "Enabled": true,
      "EnableUi": true,
      "RoutePattern": "/openapi/{documentName}.json",
      "UiRoute": "swagger",
      "RequireAuthenticationOutsideDevelopment": true
    },
    "Web": {
      "ExposeTypedClient": true
    },
    "Admin": {
      "StudioEnabled": true,
      "StudioRoute": "_koan"
    }
  }
}
```

Generate external client SDKs straight from `/openapi/v1.json`:

```powershell
kiota generate -l TypeScript -c TodoApiClient -n TodoApi.Client -d http://localhost:5000/openapi/v1.json -o ./client
```

### 4. Unified Development Studio (`GET /_koan`)

With `Sylin.Koan.Web.Admin` referenced, visit `GET /_koan` in Development to inspect runtime facts
(including `koan.data.search.mode` and `koan.data.schema.*`), registered entities, endpoints, and a
live preview of `/_koan/client.mjs`.

Depth: [Truthful OpenAPI 3.1 contracts](../capabilities/web/openapi.md) ·
[OpenAPI and typed clients guide](../guides/openapi-and-clients.md) ·
[Entity HTTP API](../capabilities/web/entity-api.md).

## Prove it

1. **Behavior** — fetch `/openapi/v1.json` and confirm `Todo` marks `internalWebhookSecret` as
   `writeOnly: true`, `createdAt` as `readOnly: true`, and `POST /api/todos` narrows its request body
   to `[Writes(...)]`; load `/_koan/client.mjs` and `/_koan/client.d.ts` and verify `koan.todos.save`
   carries `$etag` as `If-Match`.
2. **Composition** — open `/swagger` and `/_koan` in Development and confirm every route and entity
   matches the compiled controllers; run `KoanEntityClient<Todo>.GetWithETag` + `Patch` against the
   running host.
3. **Correction** — send a stale `If-Match` header or invalid payload via `KoanEntityClient<Todo>` or
   `koan.todos.patch(...)` and assert `KoanProblemException` / `KoanApiError` surfaces HTTP `409` or
   `400` RFC 9457 `Problem` details; confirm `/openapi/v1.json`, `/swagger`, `/_koan/client.mjs`, and
   `/_koan` stay off or auth-gated when `ASPNETCORE_ENVIRONMENT=Production` without explicit opt-in.

## Boundaries

- `Sylin.Koan.Web.OpenApi` publishes contracts and optional Swagger UI; external SDK generation
  (Kiota, OpenAPI Generator) and API versioning stay outside the package.
- OpenAPI documentation and `/_koan/client.mjs` reflect compiled wire shapes, not authorization —
  runtime `[Access]` and `EntityAccess<T>` rules still govern every request.
- Leaving `ExposeTypedClient: true` or `RequireAuthenticationOutsideDevelopment: false` in
  Production exposes your API schema anonymously; opt in deliberately.

## Interacts with

**Web frontends.** Zero-build static UIs hosted in `wwwroot/` can import `/_koan/client.mjs`
directly with no bundler — see [give the application a web frontend](serve-a-web-frontend.md).

**Workflows and commands.** `Lifecycle.States` transitions and `[Command]` routes with
`Idempotency-Key` appear automatically in OpenAPI 3.1, `/_koan/client.mjs`, and
`KoanEntityClient<TEntity>` — see [model workflows and states](model-workflows-and-states.md).
