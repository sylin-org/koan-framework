---
type: REFERENCE
domain: security
title: "Entity access rules"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: cold-executed by an external agent on the SQLite path against published packages (Web, Web.Auth, Connector.Test) — [Access] gate and EntityAccess<T> cross-surface parity across REST, MCP domain verbs, Analytics, Vector, and SSE (SEC-0042)
---

# Entity access rules

Declare who may read, write, or remove an Entity once, then let every governed projection reuse that
decision.

## You need

| Piece | Package | Note |
|---|---|---|
| Entity and HTTP policy pipeline | `Sylin.Koan.Web` | owns the governed Entity endpoint seam |
| Authenticated identities and authorization | `Sylin.Koan.Web.Auth` | supplies the subject and policy runtime |
| Durable rows the rules protect | a Koan Data connector, e.g. `Sylin.Koan.Data.Connector.Sqlite` | without one, Entity requests fail: `Koan Data has no provider candidates. Reference a Data connector and call AddKoan().` |
| Richer HTTP projections (optional) | `Sylin.Koan.Web.Extensions` | must remain on the same policy path |

## The constraint box

> **The constraint:** Protect the Entity or named operation, not only its controller. A route-only
> rule does not automatically govern MCP, Jobs, or another projection. A gate that refuses an action
> and a row constraint that removes invisible records are different decisions; many products need
> both.

## Choose the policy depth

| Need | Expression | Result |
|---|---|---|
| Coarse action gate | `[Access(...)]` on the Entity, `[Command]`, or action | allow, challenge (`401`), or forbid (`403`) by operation |
| Per-row ownership and visibility | an `EntityAccess<T>` realization | one typed rule filters lists, protects one-row fetches, and stamps server truth |
| Scoped `[Declared]` writes on entities with restricted fields | `[Declared]` + `[Writes(...)]` | checks write access only on the declared writable members while still blocking unpermitted wire fields |
| Custom non-Entity action | ordinary ASP.NET Core authorization | the application owns that route-specific action |

## Cross-surface `EntityAccess<T>` parity

One `EntityAccess<T>` realization enforces row-level isolation uniformly across every governed door (`SEC-0042`):

- **REST (`EntityController<T>` & `Lifecycle.States`):** constrains queries, single-row reads, updates, transitions, and deletes.
- **MCP domain verbs (`[Mcp]` instance methods):** evaluates `Read` and `Update`/`Delete` `Constrain` filters before loading or invoking the method (preventing direct-ID bypasses).
- **Analytics (`AnalyticsController<T>` & `AnalyticsCatalogController`):** enforces `EntityAuthorization.Decide` and folds `EntityAccess<T>` read filters into analytical SQL composition (bypassing shared unscoped materialized projections when a caller scope applies).
- **Vector search (`Entity.Ai.Search` & `/search`):** pushes `EntityAccess<T>` filters into vector metadata before Top-K ranking so authorized rows are never starved by other owners' vectors.
- **SSE (`[StreamChanges]`):** captures prior snapshots on physical deletes and folds `WebContext` / `EntityAccess<T>` read filters before delivering change events.

## Leaves

- **Build and negative-path proof:** [control who can do what](../../recipes/control-who-can-do-what.md)
- **Policy contract:** [authorization guide](../../guides/authorization-howto.md)
- **Identity contract:** [auth guide](../../guides/auth-howto.md)

Prove anonymous, allowed, and forbidden callers through every exposed surface. Passing HTTP tests do
not prove the same Entity is safe through MCP.
