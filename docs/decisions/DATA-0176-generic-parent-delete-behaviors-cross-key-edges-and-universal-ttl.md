---
id: DATA-0176
slug: generic-parent-delete-behaviors-cross-key-edges-and-universal-ttl
domain: Data
status: Accepted
date: 2026-11-27
title: Introduce generic [Parent<TParent>] with OnDelete policies, cross-TKey relationship coercion, selective ?with= expansion, and universal [Ttl] / [ExpiresAfter]
related:
  - ARCH-0112
  - DATA-0172
  - DATA-0174
  - WEB-0090
---

# DATA-0176: Introduce generic [Parent<TParent>] with OnDelete policies, cross-TKey relationship coercion, selective ?with= expansion, and universal [Ttl] / [ExpiresAfter]

## Context

Pre-2.0 audits of `Koan.Data.Core`, `Koan.Data.Relational`, and `Koan.Web` exposed two portability and ceremony gaps on `Entity`:

1. **Relationships lacked generic declarations, cross-`TKey` edges, delete policies, and selective expansion.** `[Parent(typeof(Customer))]` required `typeof(...)`, `RelationshipGraphLoader` and `GovernedRelationshipExpander` threw `InvalidOperationException` whenever a parent and child used different `TKey` types (such as `Entity<int>` parent and `Entity` child), deleting a parent left orphan child rows unless applications hand-wrote `Lifecycle.AfterRemove` loops, and `?with=all` expanded every edge rather than allowing selective `?with=customer,orders`.
2. **TTL expiration silently no-oped on every relational and floor store.** `[Index(Ttl = true)]` was enforced only by MongoDB and Redis (`DataCaps.Retention.TtlIndex`). On SQLite, PostgreSQL, SQL Server, MySQL, DuckDB, Firebird, and `InMemory`, expired rows remained visible to reads and unpurged on disk forever.

**The business sentence:** declare parent relationships with `[Parent<Customer>(OnDelete = DeleteBehavior.Cascade)]` across any key types and expiration with `[Ttl, ExpiresAfter("24h")]`, and get identical referential delete semantics, selective graph expansion, and millisecond-accurate expiration across SQL, document, key-value, and in-memory stores.

```csharp
public class Session : Entity
{
    [Parent<Customer>(OnDelete = DeleteBehavior.Cascade)]
    public string CustomerId { get; set; } = "";

    [Ttl, ExpiresAfter("24h")]
    public DateTimeOffset ExpiresAt { get; set; }
}
```

## Decision

1. **Introduce `DeleteBehavior` and generic `ParentAttribute<TParent>` (`Koan.Data.Core.Relationships`).** `DeleteBehavior` (`None`, `Restrict`, `Cascade`, `SetNull`) sits on `ParentAttribute` (`ParentAttribute<TParent>() : ParentAttribute(typeof(TParent))`). `EntityInterceptorPipeline` enforces `Restrict` (`Refusal` `has-children` → HTTP `409 Conflict` before mutating state), bounded `Cascade` child removal (with `AsyncLocal` cycle protection), and bounded `SetNull` foreign-key clearing across `Delete`, `DeleteWithOutcome`, `DeleteMany`, `DeleteAll`/`RemoveAll`, `ConditionalDeleteAsync`, and `Batch` deletes.
2. **Lift the same-`TKey` relationship restriction and add selective `?with=` / `.Include(...)`.** `EntityShape`, `RelationshipQueryExecutor`, `RelationshipGraphLoader`, and `GovernedRelationshipExpander` coerce foreign keys across heterogeneous `TKey` types (`string`, `Guid`, `int`, `long`). `EntityEndpointService` and `GovernedRelationshipExpander` accept comma-separated `?with=customer,orders` relationship tokens alongside `?with=all`, mirrored in code via `EntityScope<T>.Include(...)`.
3. **Introduce universal `[Ttl]` and `[ExpiresAfter]` (`Koan.Data.Abstractions.Annotations`).**
   - `TtlAttribute` marks an entity's expiry property (`DateTimeOffset`, `DateTimeOffset?`, `DateTime`, `DateTime?`) and compiles an `IndexSpec` with `Ttl = true, FallbackPlainIndex = true` (provisioning native TTL indexes on MongoDB/Redis and ordinary B-tree indexes on relational stores while leaving legacy raw `[Index(Ttl = true)]` behavior unchanged).
   - `ExpiresAfterAttribute` (`int seconds` or compact duration string `"30s"`, `"15m"`, `"24h"`, `"7d"`) stamps unset `[Ttl]` properties in `StorageWritePlan` (`TtlWriteStamp`) using `EntityContext.Clock.GetUtcNow()`.
   - `TtlReadFilterContributor` (`IReadFilterContributor`, `IsIsolationScope = false`) folds `ExpiresAt == null || ExpiresAt > now` into queryable stores so expired rows become invisible at the exact millisecond of expiry (deterministic under `FakeTimeProvider`), while `TtlPurgeService` sweeps expired rows in bounded batches on non-native-TTL stores.
4. **Extend `EntityAnnotationAnalyzer` with `KOAN014`–`KOAN015`:**
   - **`KOAN014`:** `[Ttl]` requires a property of type `DateTimeOffset`, `DateTimeOffset?`, `DateTime`, or `DateTime?`.
   - **`KOAN015`:** `[Parent]` / `[Parent<TParent>]` with `OnDelete = DeleteBehavior.SetNull` cannot be declared on a non-nullable value-type property.

## Consequences

- **Positive:** Parent/child deletion rules (`Restrict`, `Cascade`, `SetNull`) and cross-key graphs work consistently without manual `AfterRemove` boilerplate.
- **Positive:** `[Ttl]` and `[ExpiresAfter]` behave portably on SQLite, Postgres, SQL Server, MongoDB, Redis, and `InMemory`, testable deterministically by advancing `TimeProvider`.
- **Neutral:** Stores advertising `DataCaps.Retention.TtlIndex` without `IQueryRepository` (Redis) rely directly on native key expiration without adding read-filter overhead.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`DeleteBehavior`, `TtlAttribute`, `ExpiresAfterAttribute`), `Koan.Data.Core` (`ParentAttribute<TParent>`, `EntityShape`, `RelationshipQueryExecutor`, `RelationshipGraphLoader`, `EntityInterceptorPipeline`, `TtlPropertyBag`, `TtlWriteStamp`, `TtlReadFilterContributor`, `TtlPurgeService`), `Koan.Data.Relational` (`RelationalSchemaOrchestrator`), `Koan.Web` (`EntityEndpointService`, `GovernedRelationshipExpander`, `EndpointReadProof`), and `Koan.Core.Registry.Generators` (`EntityAnnotationAnalyzer` `KOAN014`–`KOAN015`).
