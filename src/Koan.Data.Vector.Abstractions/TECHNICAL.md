# Sylin.Koan.Data.Vector.Abstractions — technical contract

## Responsibility

This assembly is the inert boundary shared by the vector runtime, provider packages, projections, and provider-neutral
libraries. It owns no `KoanModule`, service registration, provider catalog, ambient data context, or physical naming
policy. Its only project dependency is `Sylin.Koan.Data.Abstractions`.

## Provider SPI

- `IVectorAdapterFactory` identifies a provider (it extends `IAdapterFactory`: id, aliases, reference identities,
  automatic-floor posture). `IVectorStoreFactory` adds the `StoreProfile` (key limits, failure map, reserved metadata
  prefix), the `VectorProfile` and `CreateStore<TEntity, TKey>(services, binding, plan)`.
- `VectorProfile` states what the store is: supported metrics, maximum dimensions, batch and candidate bounds, the
  `StorageIdForm` of an id it accepts, how indexed metadata values are held (`IndexedValueForm`), whether a batch is
  atomic, whether search is exact or approximate (`VectorSearchAccuracy`), and whether writes report per-item outcomes.
- `IVectorStore<TKey>` owns the five operations over a `VectorSpace`: write a `VectorWriteBatch`, read stored vectors,
  remove, `Nearest(NearestRequest)` returning `NativeHit` values with the native score, and clear; `ToCanonical` maps a
  native score into the canonical similarity scale.
- Optional interfaces, implemented only when the backend has the mechanic: `IVectorSpaceShape` (describe, create and
  compare a space's native shape), `IFilteredNearest<TNode>` (a metadata filter spelled by the store's
  `IFilterSpelling<TNode>` and applied inside the search), `IVisibilityBarrier` (wait until written points are
  visible).
- `IVectorProviderResolver` and `IVectorAdapterParticipation` are infrastructure handoffs implemented by the runtime;
  provider packages consume the interfaces without owning election or host state.
- `VectorAdapterAttribute` requests one provider identity for an entity. The runtime fails when that exact identity is
  unavailable rather than silently substituting another backend.
- `IVectorSearchRepository<TEntity,TKey>` remains as the runtime's entity-level handle that the pipeline implements; a
  provider does not implement it.

## Request and result model

`VectorSearchRequest` carries the embedding, `Top`, a typed Filter AST, a space name, a minimum similarity, optional
hybrid `Text` with a `SemanticWeight`, and a continuation token. `VectorSearchResult<TKey>` carries matches plus the
continuation and total posture (`VectorTotalKind`); matches carry identity, canonical score, and metadata.
`VectorExportBatch<TKey>` supports bounded streaming migration and backup workflows. `VectorQueryOptions` is the
entity-facade form of the same request.

## Schema boundary

`VectorSchemaAttribute`, `VectorPropertyAttribute`, schema descriptors and properties, and `VectorSchemaRegistry`
provide a provider-neutral metadata schema. Reflection-based schema projection is cached per CLR type. Providers decide
how, and whether, the descriptor maps to their physical schema system.

## Failure boundary

- A request the store cannot serve (lexical or hybrid search, an unsupported filter clause with `Required`, export)
  fails with a corrective `NotSupportedException` naming the missing capability; the runtime evaluates an unsupported
  filter clause itself as a residual where it can.
- Invalid vector length, non-finite values and zero-norm cosine vectors are rejected by the runtime before the store.
- Provider availability, rate limits, timeouts and consistency errors are classified by the store's `FailureMap` from
  native codes.
- Contract methods carry cancellation; implementations must not swallow caller cancellation.
- Metadata is an open `DataObject`. Providers own serialization limits and supported value types; the reserved
  metadata prefix belongs to the runtime.
