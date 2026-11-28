---
id: WEB-0093
slug: truthful-openapi-3-1-entity-and-command-schemas
domain: Web
status: Accepted
date: 2026-11-27
title: Project exact OpenAPI 3.1 request, response, field-policy, state-transition, and Problem schemas across EntityController and [Command] endpoints
related:
  - WEB-0086
  - WEB-0087
  - WEB-0092
  - SEC-0041
  - DATA-0177
  - DATA-0178
---

# WEB-0093: Project exact OpenAPI 3.1 request, response, field-policy, state-transition, and Problem schemas across EntityController and [Command] endpoints

## Context

Because `EntityReadController<T>`, `EntityWriteController<T>`, and `EntityBulkController<T>` return untyped `Task<IActionResult>` and accept raw JSON streams on `Patch`, ASP.NET Core's default OpenAPI 3.1 generator previously emitted empty `200` response schemas, untyped `Query` and `Patch` request bodies, full `TEntity` schemas on `[Declared]` `[Writes(...)]` endpoints, and unmarked `[Secret]` / `[Timestamp]` properties.

**The business sentence:** every `EntityController<T>`, `Lifecycle.States` transition route, and `[Command]` endpoint emits an exact OpenAPI 3.1 contract ready for zero-hand-editing SDK generation.

## Decision

1. **Register `EntityOperationOpenApiTransformer` (`IOpenApiOperationTransformer`) in `Koan.Web.OpenApi`.**
   - Uses compiled `EntityOperation` metadata to document admitted query parameters (`set`, `view`, `with`, `[Input<T>]`), narrow `[Declared]` `[Writes(...)]` `POST`/`PUT`/`PATCH` request bodies to admitted writable members, emit RFC 7396 (`application/merge-patch+json`) and RFC 6902 (`application/json-patch+json`) `Patch` schemas, type `POST query` and `bulk` payloads, type `Lifecycle.States` transition endpoints, and emit exact `200`/`201` `TEntity`, `TEntity[]`, `KeysetPage<T>`, search-hit, `ETag`/`If-Match`, and `application/problem+json` `Problem` responses.
2. **Register `EntitySchemaTransformer` (`IOpenApiSchemaTransformer`) in `Koan.Web.OpenApi`.**
   - Excludes `[IgnoreStorage]`, `[NotMapped]`, and `WirePolicy.WriteOnly`/`Redact` properties where appropriate (`writeOnly: true` for `[Secret]`, `readOnly: true` for `[Timestamp]` and server-computed `BlobRef`/`MediaRef` metadata), and populates `OpenApiDiscriminator` for polymorphic entities.

## Consequences

- **Positive:** `/openapi/v1.json` accurately reflects runtime admission, field policies, keyset envelopes, state transitions, and problem details for external clients and typed code generators.

## Coalescence

- **Owners:** `Koan.Web.OpenApi` (`OpenApiModule`, `EntityOperationOpenApiTransformer`, `EntitySchemaTransformer`).
