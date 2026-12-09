---
uid: reference.modules.Koan.data.vector.searchengine
title: Koan.Data.Vector.SearchEngine - Technical Reference
description: Shared Lucene search-engine vector repository, filter projection, and HTTP transport mechanics for Koan vector providers.
packages: [Sylin.Koan.Data.Vector.SearchEngine]
source: src/Koan.Data.Vector.SearchEngine/
---

## Ownership

Concrete providers own configuration sections, service discovery, `[KoanService]` container metadata, provider identity,
health contributors, and startup provenance reporting. This mechanism package owns only their shared Lucene
search-engine vector execution path and receives dialect differences through `ISearchEngineVectorDialect` and provider
settings through `SearchEngineVectorOptions`.

- `ISearchEngineVectorDialect`: isolates provider identity, HTTP client name, retry policy, metric token mapping, index
  creation JSON, engine-specific mapping validation, and kNN query body serialization.
- `SearchEngineRoute`: resolves immutable endpoint URI, credentials (`ApiKey` or `Basic`), and `DataSourcePlan` policy.
- `SearchEngineClient`: owns bounded HTTP transport, response buffer ceilings, safe status errors, and narrow read-only
  transient retries (`429`, `502`, `503`, `504`).
- `SearchEngineFilter`: compiles the declared neutral `Filter` subset (`Eq`, `Ne`, ranges, `In`, `Nin`, `Has`, `HasAny`,
  `HasAll`, `HasNone`, `HasContains`, `Size`, `Exists`, `AllOf`, `AnyOf`, `Not`) against hashed nested path/value
  projections, leaving undeclared operators to Koan as residuals over widening candidates; a declared clause it cannot spell exactly
  throws `NotSupportedException`.
- `SearchEngineVectorRepository<TEntity, TKey>`: owns write-alias validation, complete point reads, ordered bulk
  upserts and deletes, tie-expanding search, score normalization, scoped clear, and disposal.
- `SearchEngineOptionsConfigurator<TOptions>`, `SearchEngineVectorAdapterFactoryBase<TOptions>`, and
  `SearchEngineHealthContributorBase<TOptions>`: share options binding, route resolution, naming capability, and
  participation-aware readiness checks across connectors.

## Module boundary

This assembly intentionally defines no `KoanModule`, so referencing it alone performs no DI
registration and activates no vector provider.
