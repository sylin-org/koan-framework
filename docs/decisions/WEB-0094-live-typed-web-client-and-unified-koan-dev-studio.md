---
id: WEB-0094
slug: live-typed-web-client-and-unified-koan-dev-studio
type: ARCHITECTURE
domain: web
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: /_koan/client.mjs, /_koan/client.d.ts, KoanEntityClient<TEntity>, and /_koan unified Development Studio
title: Synthesize zero-build live typed Web/C# entity clients (/_koan/client.mjs, client.d.ts, KoanEntityClient<TEntity>) and unify Development Studio at /_koan
related:
  - WEB-0092
  - WEB-0093
  - WEB-0061
  - WEB-0072
  - DATA-0177
  - DATA-0178
  - ARCH-0111
---

# WEB-0094: Synthesize zero-build live typed Web/C# entity clients (/_koan/client.mjs, client.d.ts, KoanEntityClient<TEntity>) and unify Development Studio at /_koan

## Context

`WEB-0092` and `WEB-0093` unified entity REST tiers, `[Command]` endpoints, `Lifecycle.States` transitions, `[StreamChanges]` SSE feeds, and truthful OpenAPI 3.1 contracts. Two developer-experience gaps remained at the application boundary:

1. **Browser, TypeScript, and C# callers still hand-wrote `fetch` / `HttpClient` wrappers.** Consuming Koan's entity routes, `ETag`/`If-Match` optimistic concurrency, `Idempotency-Key` headers on commands, RFC 7807/9457 `Problem` error parsing, and `EventSource` live SSE synchronization required repetitive client plumbing or an external OpenAPI codegen build step.
2. **Runtime diagnostics and inspection lived across fragmented admin surfaces.** Runtime facts (`/.well-known/Koan/facts`), health endpoints (`/health/live`, `/health/ready`), `/.koan/admin` status (`WEB-0061`), MCP Explorer (`WEB-0072`), OpenAPI (`/openapi/v1.json`), and `Entity`/`Lifecycle.States` shapes had no unified interactive developer workbench.

**The business sentence:** import the live ES module from `/_koan/client.mjs` (with full TypeScript declarations at `/_koan/client.d.ts`) or inject `KoanEntityClient<TEntity>` in C# for zero-build typed CRUD, search, transitions, commands, and live SSE sync, and inspect the running application from one unified Development Studio at `GET /_koan`.

```javascript
import { entities, commands, KoanProblemError } from "/_koan/client.mjs";

const stop = entities.tickets.live({
  onChange: (ev) => console.log(ev.op, ev.entity),
});
await entities.tickets.transition(ticket.id, "resolve", {
  body: { resolution: "Fixed" },
  etag: ticket._etag,
});
```

## Decision

1. **Synthesize zero-build `GET /_koan/client.mjs` and `GET /_koan/client.d.ts` plus `KoanEntityClient<TEntity>` (`Koan.Web`).**
   - **`/_koan/client.mjs` & `/_koan/client.d.ts`:** Dynamically synthesized from the application's compiled `EntityShape<TEntity>`, `EntityOperation` metadata, `Lifecycle.States` transition descriptors, `[Command]` definitions, and `[StreamChanges]` SSE discovery—requiring zero build tools or npm codegen.
   - **Typed surface:** Projects per-entity CRUD (`get`, `list`, `create`, `update`, `patch`, `remove`), `where`, `search`, `transition(id, verb, ...)`, and `[Command]` invocations, automatically propagating `ETag` / `If-Match` concurrency headers, generating `Idempotency-Key` headers for idempotent commands/retries, parsing `application/problem+json` into typed `Problem` (`KoanProblemError`) exceptions, and exposing `.live(...)` backed by `EventSource` over `[StreamChanges]` SSE endpoints.
   - **C# `KoanEntityClient<TEntity>`:** Provides a symmetric typed `HttpClient` wrapper in `Koan.Web` with the same CRUD, `Where`, `Search`, `Transition`, `SendCommand`, `ETag`/`If-Match`, `Idempotency-Key`, and `Problem` mapping semantics for Blazor, console, and integration callers.

2. **Mount unified Development Studio at `GET /_koan` (`Koan.Web.Admin`) while preserving `/.koan/admin*`.**
   - `GET /_koan` serves a self-contained single-page Development Studio uniting five live panels:
     1. **Runtime Facts** (`/.well-known/Koan/facts` + elected providers, sources, and schema drift/alias facts);
     2. **Health** (`/health/live` and `/health/ready` probe breakdown);
     3. **Entities & State Machines** (registered `EntityShape`s, field policies, `[Searchable]` status, and `Lifecycle.States` transition graphs);
     4. **OpenAPI 3.1 Explorer** (backed by `/openapi/v1.json`);
     5. **MCP Explorer** (interactive tool discovery and invocation).
   - Preserves all existing `/.koan/admin`, `/.koan/admin/status`, and `/.koan/admin/health` routes and JSON contracts without breaking changes (`WEB-0061`), and enforces `KoanEnv.Gate` / configured admin authorization rules so Production remains gated unless explicitly unlocked (`ARCH-0128`).

## Consequences

- **Positive:** Frontend, TypeScript, and C# consumers get an always-in-sync, zero-codegen client with built-in `ETag`/`If-Match`, `Idempotency-Key`, `Problem` errors, and `EventSource` live updates.
- **Positive:** Developers inspect facts, health, entities, state machines, OpenAPI, and MCP tools in one place at `/_koan` with no disruption to `/.koan/admin*`.
- **Negative / Neutral:** Dynamic `/_koan/client.*` synthesis reflects only entities and commands admitted to the HTTP surface (`EntityReadController<T>` tiers and `[Command]`), respecting `[Declared]` and field redaction policies.

## Coalescence

- **Owners:** `Koan.Web` (`ClientSynthesisController` / endpoints for `/_koan/client.mjs` and `/_koan/client.d.ts`, `KoanEntityClient<TEntity>`) and `Koan.Web.Admin` (`/_koan` Development Studio UI and preserved `/.koan/admin*` endpoints).

## Clarification (v2.1 S-B)

> **2026-12-01, Frontier dogfood #1/#10.** This note corrects the import names in the Context example; the decision itself is unchanged.

The shipped `/_koan/client.mjs` (generated by `src/Koan.Web/Client/KoanClientSurfaceBuilder.cs`) does not export `entities`, `commands`, or `KoanProblemError`. Its runtime exports are exactly:

- `koan` (also the default export), a ready client for the current origin;
- `createKoanClient(options)`, which builds a client for another `baseUrl`, `fetch`, or credentials mode;
- `KoanApiError`, the `Error` subclass a failed request rejects with (`status`, plus the `Problem` fields such as `title` and `detail`).

`client.d.ts` declares the same three plus the `Koan*` types. Entity collections are members of the client itself, and commands sit under `koan.commands`. The Context example therefore reads, against the shipped client:

```javascript
import { koan, KoanApiError } from "/_koan/client.mjs";

const subscription = koan.tickets.live((items, event) => console.log(event, items));
try {
  await koan.tickets.transition(ticket.id, "resolve", { resolution: "Fixed" }, { ifMatch: ticket.$etag });
} catch (error) {
  if (error instanceof KoanApiError && error.status === 409) { /* lost the race; refresh and retry */ }
}
```
