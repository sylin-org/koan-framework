---
type: REFERENCE
domain: operations
title: "Proof and observability"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: cold-executed by an external agent on the SQLite path against the published coherent set; updated for KoanWebTestHost, EntityConformanceSpecs<TEntity, TKey>, koan.data.search.mode, and Step telemetry
---

# Proof and observability

Prove one meaningful Entity journey, inspect which providers actually participated, and make failure
actionable without reconstructing composition from source code.

## You need

| Piece | Package | Note |
|---|---|---|
| Facts, health, and `koan.lock.json` | no additional package | arrive with the foundation |
| Real-host & web integration tests | `Sylin.Koan.Testing` · `Sylin.Koan.Testing.Hosting` | exercise the compiled Koan host (`KoanTestHost.StartAsync()`) or full HTTP `TestServer` with `FakeTimeProvider` & `AsUser(...)` (`KoanWebTestHost.StartAsync()`), plus `EntityConformanceSpecs<TEntity, TKey>` |
| Real backing services in tests (optional) | `Sylin.Koan.Testing.Containers` | required when the claim depends on provider behavior |
| OpenTelemetry traces and metrics (optional) | `Sylin.Koan.Observability` | add only when export has a destination and owner |

## The constraint box

> **The constraint:** Behavior, composition, and correction are separate proofs. A green request or
> test does not prove the intended provider participated. Health is not a metric system, facts are
> not an audit log, and OpenTelemetry export does not guarantee collector availability, delivery,
> retention, or safe application-specific dimensions.

## Ask the running application

| Question | Surface |
|---|---|
| Is the process alive? | `/health/live` |
| Are selected dependencies ready? | `/health/ready` |
| What composed, which provider/search tier won? | startup report · `/.well-known/Koan/facts` · `koan://facts` (includes `koan.data.search.mode`, `koan.data.schema.{aliases,drift,backfill}`, and `AiPlaybook.Step` / `JobContext.Step` progress) · `GET /_koan` Unified Development Studio (`Sylin.Koan.Web.Admin`: `StudioEnabled`, `StudioRoute`) |
| What is the search or schema backfill state? | `TEntity.SearchIndex.Status()` / `Rebuild()`, `TEntity.Schema.Backfill(batchSize, ct)` |
| What did package references compose? | `koan.lock.json` |
| Does the real public journey work? | a test through the real host and selected provider |

## Leaves

- **Build and proof recipe:** [know it works](../../recipes/know-it-works.md)
- **Test contract:** [testing guide](../../guides/testing-your-app.md)
- **Runtime contract:** [operations reference](../../reference/operations/index.md)
- **Telemetry contract:** [observability reference](../../reference/operations/observability.md)

Do not substitute a development identity, disposable store, or hidden fallback to make a production
proof green.
