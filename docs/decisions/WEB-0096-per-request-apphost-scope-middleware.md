---
id: WEB-0096
slug: per-request-apphost-scope-middleware
type: ARCHITECTURE
domain: web
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-01
last_updated: 2026-12-01
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: accepted decision record from the v2.1 Principal Release Review (Decision D); anchors verified by reading the tree at 21cbb4980; implemented by WP-S3 (KoanWebStartupFilter) and proven by WP-S4 (MultiNodeContention)
title: Push a per-request AppHost scope from the outermost Koan.Web middleware so every HTTP request, on Kestrel or TestServer, resolves Entity statics from its own host
related:
  - ARCH-0144
  - TEST-0003
  - DATA-0184
  - WEB-0092
---

# WEB-0096: Push a per-request AppHost scope from the outermost Koan.Web middleware so every HTTP request, on Kestrel or TestServer, resolves Entity statics from its own host

> **Status: accepted on 2026-12-01** as Decision D of the v2.1 Principal Release Review. It is v2.1
> release-blocking. `WP-S3` adds the middleware; `WP-S4` lifts the transition race in
> `Koan.Tests.MultiNodeContention` to four in-process hosts on the strength of it.

## Context

Entity statics (`Todo.Get`, `Data<TEntity, TKey>`, the transition executor) resolve services through
`AppHost.Current` (`src/Koan.Core/Hosting/App/AppHost.cs`). `AppHost` holds one process-wide root
that a host attaches for its lifetime, and an `AsyncLocal` override that `AppHost.PushScope(sp)`
installs for the current async flow only.

Koan already pushes that scope on several paths:

- `KoanWebStartupFilter.Configure` (`src/Koan.Web/Hosting/KoanWebStartupFilter.cs`) pushes
  `app.ApplicationServices` while it builds the pipeline, and disposes it when construction ends.
- `KoanWebPipeline.Send` (`src/Koan.Web/Hosting/KoanWebPipeline.cs`), the in-process request path of
  `ARCH-0144`, pushes `http.RequestServices ?? services` around every request it serves.
- `KoanWebTestHost` (`src/Koan.Testing.Hosting/KoanWebTestHost.cs`, `TEST-0003`) pushes the host's
  provider for the async flow that started it.

Requests that arrive through the ASP.NET Core server, Kestrel or `TestServer`, get no per-request
push. They run on the server's own flow and fall through to the process-wide root. With one host per
process that is invisible. With several `KoanWebTestHost` replicas in one test process, every HTTP
request on every replica resolves Entity statics against whichever host attached the root last. T5
could therefore not test a cross-replica HTTP race in process; its transition race stayed single-host
(`DATA-0184`), and the Principal review ruled that proof must be upgraded.

## Decision

`KoanWebStartupFilter.Configure` registers one outermost per-request middleware, ahead of every other
Koan stage:

```csharp
app.Use(async (ctx, nextMiddleware) =>
{
    using var requestScope = Koan.Core.Hosting.App.AppHost.PushScope(ctx.RequestServices);
    await nextMiddleware().ConfigureAwait(false);
});
```

1. **Every request runs under its own host's request provider.** `AppHost.Current` inside the request
   is that request's `RequestServices`, so Entity statics, hooks and scoped services resolve from the
   host and the request scope that received the request.
2. **Server requests match in-process requests.** Kestrel and `TestServer` requests get the same
   ambient scope `KoanWebPipeline.Send` already gives in-process requests, so one request behaves the
   same whichever way it arrived.
3. **The push is flow-scoped and restored.** `PushScope` returns a disposable that restores the
   previous value when the request completes; nothing leaks to sibling requests or background work.
4. **No new public surface.** The middleware is internal to `Koan.Web` composition; applications do
   not register it and `Program.cs` keeps the canonical `AddKoan()` grammar.

## Failure boundary

- The scope covers the request pipeline only. Work a request hands to a background service, a job, or
  the outbox runs under that worker's own scope, as it does today.
- Middleware an application registers ahead of Koan's startup filter (an `IStartupFilter` inserted
  before Koan's, such as `KoanWebTestHost`'s test-principal filter) runs before the push and sees the
  process root. Koan's own stages all run inside the push.
- A request whose `RequestServices` is absent is not expected on the ASP.NET Core server path; the
  in-process `KoanWebPipeline.Send` path keeps its `?? services` fallback.
- The decision isolates hosts in one process. It does not make two hosts over one store
  transactionally independent; concurrency between them is governed by the store contracts in
  `DATA-0184`.

## Consequences

- **Positive:** Several `KoanWebTestHost` replicas in one process are genuinely isolated per HTTP
  request, so multi-replica HTTP races (transitions, outbox claims, schema evolution) become
  deterministic in-process tests instead of Docker-only claims.
- **Positive:** Request-scoped services resolved through Entity statics come from the request scope,
  not the root provider, on every server path.
- **Positive:** One rule for every request path removes a difference between Kestrel, `TestServer`
  and `KoanWebPipeline.Send` that tests could not see.
- **Negative / Neutral:** One extra delegate and one `AsyncLocal` write and restore per request. The
  in-process path already pays the same cost.
- **Neutral:** Single-host production behavior is unchanged except that Entity statics inside a
  request now see the request provider rather than the root.

## Red-without-fix proof

Boot four `KoanWebTestHost` replicas in one process (and, separately, two replicas over distinct
InMemory stores) and distribute twenty concurrent `POST /{id}/approve` requests across them. Without
the middleware, a request served by host A resolves host D's `AppHost.Current`: the distinct-store
pair reads and writes the wrong store (RED). With the middleware, stores stay isolated per host, and
the four-host race over one shared SQLite WAL file yields one `200 OK` and nineteen `409`s (GREEN).

## Alternatives considered

- **A per-host scope inside `KoanWebTestHost`.** Rejected: it would fix tests only, leaving Kestrel and
  `TestServer` requests on the process root in every other host shape, and the test harness would
  prove an isolation production does not have. The middleware fixes the owner (`Koan.Web`) and the
  test host inherits it.
- **Remove the process-wide `AppHost` root.** Rejected for v2.1: Entity statics outside any request
  (background services, startup modules, console hosts) rely on it, and removing it is a breaking
  change to the terse application grammar.
- **One test process per replica.** Rejected: it makes multi-replica contention proofs slow and
  container-shaped, which is what pushed T5 to narrow them in the first place.
- **Push the scope only around Entity controller actions.** Rejected: hooks, MCP endpoints, health
  and every other Koan stage would still see the root. The outermost middleware covers the whole
  pipeline once.
