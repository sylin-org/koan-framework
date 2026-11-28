---
id: DATA-0180
slug: typed-entity-projections-and-inline-scalar-aggregates
type: ARCHITECTURE
domain: data
audience: [developers, architects, ai-agents]
status: current
date: 2026-11-28
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: EntityScope<T>.Select<TResult>, EntityProjectionScope<T, TResult>, Exists, Sum/Avg/Min/Max, IAggregateRepository, and bounded streaming fallback
title: Introduce typed EntityScope<T>.Select<TResult> partial projections and inline scalar aggregates (Exists, Sum, Avg, Min, Max) with relational and MongoDB pushdown
related:
  - DATA-0174
  - DATA-0172
  - DATA-0113
  - DATA-0120
  - SEC-0041
---

# DATA-0180: Introduce typed EntityScope<T>.Select<TResult> partial projections and inline scalar aggregates (Exists, Sum, Avg, Min, Max) with relational and MongoDB pushdown

## Context

`DATA-0174` unified filtering, sorting, paging, counting, streaming, and bulk removal under `EntityScope<TEntity>`. Two common data-access operations still forced unnecessary over-fetching or hand-written loops:

1. **Materializing entire entities to read two fields:** Calling `await Order.Where(o => o.Open)` deserialized full entity documents (including large text blobs, nested collections, and `[Classified]` fields) even when the caller only needed `o => new OrderSummary(o.Id, o.Total)`. Worse, raw store projections without framework governance risked bypassing `[Secret]` (`WirePolicy.WriteOnly`) and `EntityRequestContext.FieldAccess` rules.
2. **Computing `Exists`, `Sum`, `Avg`, `Min`, or `Max` in memory:** Checking whether a match exists required `Count > 0` (scanning all matching rows) or `First() is not null` (hydrating a full entity), while inline totals and extrema forced callers to stream or materialize rows into application memory instead of pushing `SUM`/`AVG`/`MIN`/`MAX` to SQL or MongoDB.

**The business sentence:** chain `.Select(e => new ...)` or `.Exists()`, `.Sum(...)`, `.Avg(...)`, `.Min(...)`, `.Max(...)` directly onto `Entity.Where(...)` to push partial projections and scalar aggregates to SQL and MongoDB while honoring field policies and failing safe with bounded O(1) streaming on every other store.

```csharp
var summaries = await Order
    .Where(o => o.CustomerId == customerId && o.Status == OrderStatus.Paid)
    .Sort("-CreatedAt")
    .Select(o => new OrderSummary(o.Id, o.Total, o.CreatedAt));

bool hasOpen   = await Order.Where(o => o.CustomerId == customerId && !o.Closed).Exists();
decimal total  = await Order.Where(o => o.CustomerId == customerId && o.Paid).Sum(o => o.Total);
double? avgAge = await Order.Where(o => o.Paid).Avg(o => o.ProcessingSeconds);
```

## Decision

1. **Introduce `EntityScope<TEntity>.Select<TResult>(Expression<Func<TEntity, TResult>> selector)` returning `EntityProjectionScope<TEntity, TResult>`.**
   - Extracts referenced `FieldPath`s from `selector` (supporting anonymous types, records, constructor calls, member initializers, and single-member selectors).
   - Evaluates `FieldPolicy` and `EntityRequestContext.FieldAccess` prior to execution: any projection referencing a `[Secret]` (`WirePolicy.WriteOnly`) member or a field denied to the active caller is redacted or refused before leaving the data boundary (`SEC-0041`).
   - Supports `.Sort(...)`, `.InPartition(...)`, `.Page(...)`, `.FirstPage(...)`, `.First()`, `.Stream()`, and direct `await` (`GetAwaiter()`) on `EntityProjectionScope<TEntity, TResult>`.
   - Pushes column and JSON-path projections (`json_extract` / dialect JSON extractors + projected scalar columns) through `RelationalRepositoryBase` across all 7 SQL stores and `.Project(...)` inclusion projections through `MongoRepository`, falling back transparently in `Koan.Data.Core` on stores without native projection pushdown (materializing the scope and evaluating the compiled selector while recording `koan.data.query.fallback`).

2. **Introduce `.Exists()`, `.Sum(...)`, `.Avg(...)`, `.Min(...)`, and `.Max(...)` on `EntityScope<TEntity>`.**
   - **`.Exists(CancellationToken ct = default)`:** Issues a `Page(1, 1)` probe (`limit 1`, no full count) or store-native existence check rather than computing a full `Count`.
   - **`.Sum(selector)`, `.Avg(selector)`, `.Min(selector)`, `.Max(selector)`:** Routes through `IAggregateRepository<TEntity, TKey>` (`Koan.Data.Abstractions`) when implemented by the elected adapter:
     - `RelationalRepositoryBase` translates the active `Where` filter and projected/JSON column into parameterized SQL `SUM(...)`, `AVG(...)`, `MIN(...)`, and `MAX(...)` across all 7 relational providers.
     - `MongoRepository` translates the active filter and serialized field path into an aggregation pipeline (`$match` + `$group`).
   - **Bounded O(1) streaming fallback:** On adapters without `IAggregateRepository<TEntity, TKey>` (or when a residual CLR predicate cannot be pushed down), `Koan.Data.Core` streams matching entities in bounded batches with O(1) accumulator memory (`QueryStreamCoordinator` / `FallbackCandidateLimit`) and emits `koan.data.query.fallback` diagnostic telemetry.

## Consequences

- **Positive:** Read-heavy dashboards, summaries, and existence checks avoid transferring and hydrating full entity payloads.
- **Positive:** Scalar aggregates run inside SQL engines and MongoDB aggregation pipelines while remaining portable across `InMemory`, `Json`, `Redis`, and `Couchbase`.
- **Positive:** Field-level security (`[Secret]`, `WirePolicy.WriteOnly`, and `EntityRequestContext.FieldAccess`) applies uniformly to projected reads just as it does to full entity reads.
- **Neutral:** Complex selector expressions that invoke arbitrary CLR methods outside extractable `FieldPath`s fall back to post-materialization projection in `Koan.Data.Core`.

## Coalescence

- **Owners:** `Koan.Data.Abstractions` (`IAggregateRepository<TEntity, TKey>`, `IProjectedQueryRepository<TEntity, TKey>`, `FieldPath`), `Koan.Data.Core` (`EntityScope<TEntity>`, `EntityProjectionScope<TEntity, TResult>`, `EntityInterceptorPipeline`, `FieldPolicy`), `Koan.Data.Relational` (`RelationalRepositoryBase`), and `Koan.Data.Mongo` (`MongoRepository`).
