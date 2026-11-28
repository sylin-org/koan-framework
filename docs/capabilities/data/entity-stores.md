---
type: REFERENCE
domain: data
title: "Entity stores"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/data/entity-stores.md - cold-executed via store-and-expose on the
    SQLite path: template scaffold, save/query over HTTP, restart survival, sqlite election in
    banner + lockfile + facts, and fail-closed refusal of an unreferenced adapter
---

# Entity stores

Persist business state as an `Entity` and keep using the same Entity verbs as the application
moves from a local file to a service-backed store.

Verified against the Koan 2.0 release line (`Sylin.Koan.App`, `Sylin.Koan.Data.Connector.Sqlite`, `Sylin.Koan.Templates`). Across every connector below, `[Unique]` compiles to a unique index (`409` on conflict), `[Ttl]`/`[ExpiresAfter]` enforces portable row expiration (native TTL on MongoDB/Redis; read-filter + background purge elsewhere), `[RenamedFrom("OldName")]` + `TEntity.Schema.Backfill(...)` handle zero-ceremony schema evolution, `EntityScope<T>.Select(...)` and scalar aggregates (`Exists`, `Sum`, `Avg`, `Min`, `Max`) push down on SQL/Mongo (`IAggregateRepository`), and `[Searchable]` degrades gracefully from native `FTS5`/`tsvector`/`FULLTEXT`/`` `$text` `` to weighted BM25 portable filter search without blocking writes.

Persistence is only the floor. For relationships, lifecycle, contexts, HTTP, Jobs, Events, AI,
storage, and agent projections that attach to the same type, start at
[Entity capability hooks](entities.md).

## You need

| Piece | Package | Note |
|---|---|---|
| Koan Entity semantics | arrives with the application or foundation bundle | model state as `Entity` |
| One Entity store | topology table below | pick exactly one default unless the domain owns several |
| HTTP projection (optional) | `Sylin.Koan.Web` | one `EntityController<T>` reuses the same model |

## The constraint box

> **The constraint:** One Entity syntax does not promise provider parity. Filtering, paging,
> ordering, streaming, transactions, counts, and isolation vary by store. Verify every operation
> the application promises against the selected provider; a working `Save` proves only that a
> store answered.
>
> A default route that offers holds (SQLite) makes every discovered entity's table at start, so the host
> reports started with its schema settled. Any other store, an entity naming its own source, and a
> partition's table provision at first use. Health only looks: an unprovisioned managed store reads ready,
> and an orchestrator gating traffic on `/health/ready` is not left waiting.

## Choose by topology

| First fit | Package | Operating boundary |
|---|---|---|
| Disposable tests and ephemeral work | `Sylin.Koan.Data.Connector.InMemory` | disappears with the process |
| Small file-backed exploration | `Sylin.Koan.Data.Connector.Json` | file ownership, concurrency, and growth are yours |
| Durable local or single-node state | `Sylin.Koan.Data.Connector.Sqlite` | the usual zero-service default |
| Networked documents | `Sylin.Koan.Data.Connector.Mongo` | operate MongoDB and settle query/consistency semantics |
| Networked relational state | `Sylin.Koan.Data.Connector.Postgres` | operate PostgreSQL and own schema/connection policy |
| Existing MySQL estate | `Sylin.Koan.Data.Connector.MySql` | a reachable MySQL 8.4 or MariaDB 11.8 LTS server is required |
| Microsoft relational estate | `Sylin.Koan.Data.Connector.SqlServer` | operate SQL Server and own schema/connection policy |
| Keyed state near Redis | `Sylin.Koan.Data.Connector.Redis` | query, stream, durability, and memory limits differ |
| Distributed documents and key/value state | `Sylin.Koan.Data.Connector.Couchbase` | bucket, query, consistency, and topology matter |
| Distributed PostgreSQL-shaped SQL | `Sylin.Koan.Data.Connector.Cockroach` | verify supported SQL behavior and latency |

## Leaves

- **Pasteable build:** [store and expose](../../recipes/store-and-expose.md) - template, package,
  `Entity`, `Save`, query, `EntityController<T>`, and the three-part proof
- **Tested contract:** [Data reference](../../reference/data/index.md)
- **Provider lookup:** [Data capability map](../../reference/capability-map.md#data)

Adding a second store does not move existing data. If that is the outcome, continue to
[store cutover](store-cutover.md).
