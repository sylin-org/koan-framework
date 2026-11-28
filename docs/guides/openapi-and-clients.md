---
type: GUIDE
domain: web
title: "OpenAPI 3.1 contracts and typed clients"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: Sylin.Koan.Web.OpenApi (WEB-0093) schema fidelity, PATCH/Keyset/State/Command contracts, and client generation
related_guides:
  - entity-capabilities-howto.md
  - patch-capabilities-howto.md
  - authorization-howto.md
---

# OpenAPI 3.1 contracts and typed clients

Reference `Sylin.Koan.Web.OpenApi` to publish a wire-faithful OpenAPI 3.1 contract (`/openapi/v1.json`) and interactive UI (`/swagger` in Development) straight from your entities, controllers, state machines, and commands ([WEB-0093](../decisions/WEB-0093-truthful-openapi-3-1-entity-and-command-schemas.md)).

## 1. Install and boot

```powershell
dotnet add package Sylin.Koan.Web.OpenApi
```

Keep the standard Koan host bootstrap — `OpenApiModule` composes automatically via `AddKoan()`:

```csharp
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

In `Development`, both `/openapi/v1.json` and `/swagger` are active automatically. Outside `Development`, both are off by default; if you enable the UI via `Koan:OpenApi:EnableUi=true`, `RequireAuthenticationOutsideDevelopment` keeps the `/swagger` route gated behind your application's default authentication scheme (`401` when unauthenticated).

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

## 2. What `EntityOperationOpenApiTransformer` projects

Because `EntityReadController<T>`, `EntityWriteController<T>`, and `EntityBulkController<T>` dispatch dynamically, `EntityOperationOpenApiTransformer` inspects compiled `EntityOperation` metadata so `/openapi/v1.json` describes the exact runtime contract:

- **Truthful responses (`200` / `201` / `400` / `404` / `409` / `422`):** Emits typed `TEntity`, `TEntity[]`, search-hit arrays, `ETag` / `If-Match` concurrency headers (when `[Version]` is declared), and `application/problem+json` `Problem` error schemas. (`HEAD` descriptions are omitted since every `GET` read answers `HEAD` identically.)
- **Admitted query parameters:** Documents `set`, `view`, `with` (selective relationship expansion), `filter`, `sort`, `page`, `pageSize`, and `[Input<T>]` query parameters.
- **`KeysetPage<T>` envelopes:** When a collection endpoint uses keyset pagination, the `200` response schema models `{ items, next, hasMore }` accurately.
- **`[Declared]` `[Writes(...)]` narrowed request bodies:** On declared entity controllers carrying `[Writes("Title", "Priority")]`, `POST`, `PUT`, and `PATCH` request bodies are narrowed to only the admitted writable members rather than exposing the full `TEntity` shape.
- **PATCH media types:** `PATCH /{id}` documents all three supported media types — `application/merge-patch+json` (RFC 7386), `application/json-patch+json` (RFC 6902 operation array), and partial `application/json`.
- **`Lifecycle.States` transition routes:** Auto-projected `POST /api/{entities}/{id}/{verb}` routes emit their transition response, optional partial body schema, `If-Match` header when versioned, and `Problem` conflict responses (`409`).
- **`[Command]` endpoints:** Auto-projected `[Command("POST /api/...")]` endpoints document bound route/body parameters, the `Outcome<T>` success payload, `Problem` refusals, and the optional `Idempotency-Key` request header (`DATA-0177`).

## 3. What `EntitySchemaTransformer` projects

`EntitySchemaTransformer` keeps component schemas aligned with `KoanJson` (`System.Text.Json`) and field-level security policies:

- **Write-only `[Secret]` fields (`SEC-0041`):** Properties decorated with `[Secret]` (`WirePolicy.WriteOnly`) are marked `writeOnly: true` (and `format: "password"` for strings) so generated clients send them on input without expecting them back on reads.
- **Excluded members:** `[IgnoreStorage]`, `[NotMapped]`, and `WirePolicy.Redact` properties are omitted from schemas.
- **Read-only server metadata:** `[Timestamp]` properties and server-computed `BlobRef` / `MediaRef` fields (`size`, `contentHash`, `provider`, `width`, `height`) are marked `readOnly: true`.
- **Polymorphic discriminators:** Inherited `Entity` families (`class Anime : Media`, `class Manga : Media`) populate `OpenApiDiscriminator` (`__koan_type`) and derived schemas automatically.

## 4. Zero-build live typed clients (`/_koan/client.mjs`, `KoanEntityClient<TEntity>`) & Studio

Even before generating an OpenAPI SDK, `Sylin.Koan.Web` serves a zero-build live typed ES module and matching TypeScript declarations straight from the compiled MVC surface (`KoanClientController`):

- **`GET /_koan/client.mjs` & `GET /_koan/client.d.ts`:** Exports `createKoanClient` and the ready-to-use `koan` client with automatic `ETag`/`If-Match` concurrency handling, `Idempotency-Key` support on `[Command]` calls, typed `KoanApiError` (`Problem` details), and `live()` SSE collection/entity synchronization. Enabled automatically in `Development`; controlled explicitly via `Koan:Web:ExposeTypedClient` (`true` / `false`).
- **Typed C# client (`KoanEntityClient<TEntity>`):** Register `services.AddKoanEntityClient<Todo>()` to inject a typed `HttpClient`-backed client supporting CRUD, `ETag`/`If-Match`, `Where`, `Search`, `Lifecycle.States` transitions, and `[Command]` dispatch.
- **Unified Development Studio (`GET /_koan`):** Reference `Sylin.Koan.Web.Admin` to browse runtime facts, entities, endpoints, and a live preview of `/_koan/client.mjs` (configured via `Koan:Admin:StudioEnabled` and `Koan:Admin:StudioRoute`).

## 5. Generating external OpenAPI clients

Because `/openapi/v1.json` is standard OpenAPI 3.1 with truthful request, response, keyset, `Problem`, `writeOnly`/`readOnly`, and discriminator schemas, standard OpenAPI client generators produce typed TypeScript, C#, or Go SDKs directly without hand-editing the spec:

```powershell
# Example with Microsoft Kiota against a running app
kiota generate -l TypeScript -c TodoApiClient -n TodoApi.Client -d http://localhost:5000/openapi/v1.json -o ./client

# Or NSwag / OpenAPI Generator
npx @openapitools/openapi-generator-cli generate -i http://localhost:5000/openapi/v1.json -g typescript-fetch -o ./client
```

> **Boundary:** `Sylin.Koan.Web.OpenApi` owns the OpenAPI 3.1 document and optional Swagger UI. Client generation, API versioning, and XML-comment aggregation stay outside the package (`src/Koan.Web.OpenApi/README.md`).

## See also

- [Entity Capabilities](entity-capabilities-howto.md) — `Lifecycle.States`, `[Command]`, `[Declared]`, and `BlobRef` / `MediaRef`
- [PATCH Capabilities](patch-capabilities-howto.md) — RFC 7386, RFC 6902, and partial JSON rules
- [Authorization How-To](authorization-howto.md) — `[Secret]`, `[Privileged]`, and `WirePolicy`
