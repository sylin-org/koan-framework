---
type: REFERENCE
domain: web
title: "Web"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/web.md - route table verified against leaf targets including OpenAPI 3.1
---

# Web

Koan projects the Entity model rather than creating a second HTTP model. The route exists because
the Entity exists - and authorization, tenant scope, and adapter limits travel through the same
pipeline, so the API never becomes a second authority.

## Route by need

| The request says | Fetch |
|---|---|
| "expose this Entity over HTTP" (including search & `Lifecycle.States` transitions) | [Entity HTTP API](web/entity-api.md) |
| "project an `ICommand<T>` directly over HTTP with `Idempotency-Key`" | [Commands and atomicity](data/commands-and-atomicity.md) |
| "we need a wire-faithful OpenAPI 3.1 contract / Swagger UI" | [OpenAPI 3.1 contracts](web/openapi.md) |
| "import a zero-build typed browser client or C# client" | `GET /_koan/client.mjs` · `GET /_koan/client.d.ts` (`createKoanClient`, `koan`) & `KoanEntityClient<TEntity>` (`Sylin.Koan.Web`) |
| "inspect entities, facts, and surfaces in one local studio" | Unified Development Studio at `GET /_koan` (`Sylin.Koan.Web.Admin`) |
| "push live updates to the browser" | [SSE README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Web.Sse/README.md) |
| "give it a frontend / let people click it" | [frontend topology](web/frontend-topology.md) |

## Standing constraints

- Projection reuses the model: authorization, tenant scope, and lifecycle travel through the
  Entity pipeline, so the API never becomes a second authority.
- The route exists because the Entity exists - deleting the Entity deletes the surface, which is
  the contract, not a bug.

## Do not, at this level

- Do not hand-map CRUD endpoints that `EntityController<T>` already projects.
- Do not create a parallel DTO/HTTP model "for the API" without a named need.

For the one-screen maturity view, see [Web in the capability map](../reference/capability-map.md#web).
