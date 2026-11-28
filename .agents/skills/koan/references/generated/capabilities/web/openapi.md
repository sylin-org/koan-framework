---
type: REFERENCE
domain: web
title: "Truthful OpenAPI 3.1 contracts"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: not-yet-tested
  scope: docs/capabilities/web/openapi.md - authored against Wave 14 OpenApiModule, EntityOperationOpenApiTransformer, and EntitySchemaTransformer sources (WEB-0093)
---

# Truthful OpenAPI 3.1 contracts

Generate a wire-faithful OpenAPI 3.1 document (`/openapi/v1.json`) and interactive UI (`/swagger`) reflecting exact Koan request/response shapes, `[Declared]` `[Writes]` member narrowing, RFC 7396/6902 `PATCH` schemas, `KeysetPage<T>` envelopes, `Lifecycle.States` transitions, `[Command]` routes, and `[Privileged]` / `[Secret]` field policies.

## You need

| Piece | Package | Note |
|---|---|---|
| Entity controllers, `[Command]`, and `Lifecycle.States` routes | `Sylin.Koan.Web` | supplies compiled `EntityOperation` and `[Command]` metadata |
| OpenAPI 3.1 transformers & Swagger UI | `Sylin.Koan.Web.OpenApi` | activates `EntityOperationOpenApiTransformer` and `EntitySchemaTransformer` via `AddKoan()` |

## The constraint box

> **The constraint:** Both `/openapi/v1.json` and `/swagger` are enabled by default in
> `Development` only. Outside Development, the UI stays disabled unless `Koan:OpenApi:EnableUi=true`
> and requires authentication unless `RequireAuthenticationOutsideDevelopment=false` is explicitly
> configured. OpenAPI documents the REST wire shape — it is not an authorization gate, and
> MCP-only exclusions do not silently alter the REST contract.

## What Koan's OpenAPI 3.1 transformers project

| Surface | OpenAPI 3.1 projection (`EntityOperationOpenApiTransformer` & `EntitySchemaTransformer`) |
|---|---|
| `EntityController<T>` reads | Exact `200` `TEntity` or `TEntity[]` (or `KeysetPage<T>` with `{ items, next, hasMore }` when `[Pagination]` uses keyset), admitted `set`/`view`/`with` query parameters, and `400` `application/problem+json` `Problem` responses; omits duplicate `HEAD` operations (`WEB-0091`) |
| `[Declared]` `[Writes(...)]` mutations | Narrows `POST`/`PUT`/`PATCH` request bodies strictly to the declared writable members (and `[Input<T>]` parameters) instead of exposing the full entity |
| `PATCH` endpoints | Documents both RFC 7396 (`application/merge-patch+json`) and RFC 6902 (`application/json-patch+json`) patch schemas |
| `Lifecycle.States(...)` transitions | Documents auto-projected `POST /api/{entities}/{id}/{verb}` routes with `If-Match` concurrency header (when `[Version]` is present), optional partial body, and `200`/`409`/`422` `Problem` responses |
| `[Command]` endpoints | Excludes route-bound parameters from JSON request body schema, documents the optional `Idempotency-Key` header, emits the `SuccessStatusCode` response (`TResult` or `204`), and lists `400`/`409` `Problem` responses |
| Search endpoints | Documents `GET /api/{entities}/search?q=...&topK=...&minScore=...` hit envelope for `[Searchable]` / `[Embed]` entities |
| Field sensitivity & metadata | Marks `[Secret]` (`WirePolicy.WriteOnly`) as `writeOnly: true` (`format: "password"`), omits `[IgnoreStorage]`, `[NotMapped]`, and `WirePolicy.Redact` properties, marks `[Timestamp]` and server-computed `BlobRef`/`MediaRef` properties (`size`, `contentHash`, `provider`, `width`, `height`) as `readOnly: true`, and emits `OpenApiDiscriminator` for polymorphic entity hierarchies |

## Configure and verify

```csharp
using Koan.Core;                         // AddKoan()
using Koan.Data.Abstractions.Annotations; // [Secret], [Timestamp], [IgnoreStorage]
using Koan.Data.Core.Model;              // Entity
using Koan.Web.Attributes;               // [Declared], [Writes]
using Koan.Web.Controllers;              // EntityController<T>
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan(); // OpenApiModule registers OpenAPI 3.1 automatically

var app = builder.Build();
await app.RunAsync();

public class Account : Entity
{
    public string Name { get; set; } = "";

    [Secret]
    public string ApiToken { get; set; } = ""; // OpenAPI schema: writeOnly: true, format: "password"

    [Timestamp]
    public DateTimeOffset CreatedAt { get; set; } // OpenAPI schema: readOnly: true

    [IgnoreStorage]
    public string ComputedLabel => Name; // omitted from OpenAPI schema
}

[Route("api/accounts")]
[Declared]
public class AccountsController : EntityController<Account>
{
    [HttpPost]
    [Writes(nameof(Account.Name), nameof(Account.ApiToken))]
    public override Task<IActionResult> Upsert([FromBody] Account model, CancellationToken ct)
        => base.Upsert(model, ct);
}
```

Configuration overrides in `appsettings.json`:

```json
{
  "Koan": {
    "OpenApi": {
      "Enabled": true,
      "EnableUi": true,
      "RoutePattern": "/openapi/{documentName}.json",
      "UiRoute": "swagger",
      "RequireAuthenticationOutsideDevelopment": true
    }
  }
}
```

## Do not, at this level

- Do not call `builder.Services.AddOpenApi()` or `app.MapOpenApi()` manually beside `AddKoan()` — `OpenApiModule` wires OpenAPI 3.1, transformers, JSON alignment, and endpoint mapping automatically.
- Do not add `[ProducesResponseType]` attributes on `EntityController<T>` overrides just to fix empty schemas — `EntityOperationOpenApiTransformer` derives them from compiled `EntityOperation` metadata.
- Do not leave `RequireAuthenticationOutsideDevelopment: false` in production unless anonymous contract access is explicitly desired.

## Read next

- [Entity HTTP API](entity-api.md) — `EntityController<T>`, `[Declared]`, `[Writes]`, and `PATCH` dialects
- [Commands and atomicity](../data/commands-and-atomicity.md) — `[Command]` endpoint projection and `Idempotency-Key`
- [Field-at-rest protection](../trust/field-protection.md) — `[Privileged]`, `[Secret]`, and `WirePolicy`
- [Package README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.OpenApi/README.md) — options and startup diagnostics
