---
id: SEC-0042
slug: cross-surface-entity-access-parity-across-mcp-analytics-vector-and-sse
domain: Security
status: Accepted
date: 2026-11-27
title: Enforce EntityAccess<T> and row-level read/write constraints uniformly across MCP domain verbs, Analytics, Vector search, SSE delete streams, and [Writes] inputs
related:
  - SEC-0010
  - SEC-0018
  - SEC-0041
  - WEB-0087
  - WEB-0092
---

# SEC-0042: Enforce EntityAccess<T> and row-level read/write constraints uniformly across MCP domain verbs, Analytics, Vector search, SSE delete streams, and [Writes] inputs

## Context

Pre-2.0 trust-boundary audits identified five gaps where row- and field-level `EntityAccess<T>` or `[Writes]` governance diverged outside standard REST CRUD endpoints:

1. **MCP domain-verb IDOR:** `EndpointToolExecutor.ExecuteDomainVerbTyped` checked coarse entity gates but loaded target rows via `Data<TEntity, TKey>.Get(key)` directly without evaluating `EntityAccess<TEntity>` or `IRequestOptionsHook<TEntity>`.
2. **Unscoped Analytics endpoints:** `AnalyticsController<TEntity>` and `AnalyticsCatalogController` did not enforce `EntityAuthorization.Decide` (`WEB-0083`) or fold `EntityAccess<TEntity>.Constrain(Read)` into analytical SQL composition, allowing shared unscoped projections to serve cross-owner aggregates.
3. **Post-TopK Vector search starvation:** `EntityReadController.Search` and `EndpointToolExecutor.ExecuteSemanticSearch` evaluated `EntityAccess<TEntity>` in memory *after* `Vector<T>.Search(topK)` returned, starving results when top vector matches belonged to other owners.
4. **Dropped SSE delete events under `EntityAccess<T>`:** Physical deletes without `Lifecycle.HasRemove` passed `entity: null` to `NotifyChanged(EntityChangeKind.Deleted, ...)`, causing `StreamChangesEndpointContributor` to drop all delete notifications whenever a row filter was active.
5. **`[Writes]` + property `[Access]` input deadlock:** `FieldAccessMvcOptions.Input` unconditionally called `DemandReplacement()` during `[FromBody]` deserialization before action execution, rejecting non-admin callers on `[Declared]` `[Writes("Title")]` actions whenever an unreferenced admin-only `[Access]` property existed on the entity.

**The business sentence:** declare `EntityAccess<T>` or `[Writes]` once, and get identical row-level isolation and field admission across REST, MCP domain verbs, Analytics, Vector search, and SSE change streams.

## Decision

1. **Govern `[Mcp]` domain verbs through `IEntityHookPipeline<T>` and `EntityAccess<T>`.** `EndpointToolExecutor.ExecuteDomainVerbTyped` evaluates `BuildOptions` (`Read` constraint, including counterpart predicates) before loading the entity and enforces `Update` or `Delete` `Constrain` filters on mutating verbs before invoking the domain method.
2. **Gate and scope `AnalyticsController<T>` and `AnalyticsCatalogController`.** Every analytics action enforces `EntityAuthorization.Decide` and folds `EntityAccess<T>` / `IEntityHookPipeline<T>` read filters into `AnalyticsAskOptions.Filter` (`IAnalyticsQueryComposer` / `IAnalyticsQueryExecutor`), bypassing shared materialized projections whenever a caller-specific scope filter is present.
3. **Push `EntityAccess<T>` filters into `Vector` search prior to Top-K.** `IEntitySemanticSearchProvider.Search` and `EntityEmbeddingExtensions.SemanticSearchScored` accept `Filter? filter`, splitting pushable vector metadata predicates from residuals (`FilterSplitter`) so `Vector<T>.Search` applies pushable row filters before Top-K ranking and over-fetches safely when residuals remain.
4. **Capture prior snapshots on `[StreamChanges]` deletes and fold `WebContext` filters.** `EntityInterceptorPipeline` reads visible prior snapshots before physical single, multi, and batch deletes whenever `StreamsChanges` and `_changeSinks` are active, and `StreamChangesEndpointContributor` folds `WebContext.CurrentReadFilter` alongside `EntityAccess<T>`.
5. **Scope `FieldAccessMvcOptions.Input` to `[Declared]` `[Writes]` members.** When binding a `[Declared]` controller action carrying `[Writes(...)]`, `FieldAccessMvcOptions.Input` checks `DemandWritePath` only on the declared writable members while keeping `CreateSerializerOptions` active to reject unpermitted JSON properties on the wire.

## Consequences

- **Positive:** Closes direct-ID MCP domain-verb bypasses and cross-owner analytics leaks while restoring full Top-K recall in governed semantic search and SSE delete delivery.
- **Positive:** Non-admin callers can submit `[Declared]` `[Writes]` payloads on entities that also contain admin-gated properties.

## Coalescence

- **Owners:** `Koan.Mcp` (`EndpointToolExecutor`), `Koan.Data.Abstractions` (`AnalyticsAskOptions`, `IAnalyticsQueryExecutor`, `IEntitySemanticSearchProvider`), `Koan.Data.Core` (`EntityInterceptorPipeline`, `EntityEmbeddingExtensions`), `Koan.Data.AI` (`EntitySemanticSearchProvider`), `Koan.Data.Analytics` (`AnalyticsExecution`), `Koan.Data.Analytics.Web` (`AnalyticsController`, `AnalyticsCatalogController`), `Koan.Web` (`EntityReadController`, `FieldAccessMvcOptions`), and `Koan.Web.Sse` (`StreamChangesEndpointContributor`).
