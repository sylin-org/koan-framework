# Sylin.Koan.Data.Vector.Abstractions

Supported provider-neutral contracts behind Koan's Entity Vector runtime and provider packages.

Provider-neutral contracts for Koan vector search: the store factory and store a provider implements, the search request
and result shapes, the vector space plan and shape, write and export batches, schema descriptions, and the
provider-selection annotation. Referencing this package alone does not register a vector runtime or select a backend.

## Install

```powershell
dotnet add package Sylin.Koan.Data.Vector.Abstractions
```

Application developers normally reference `Sylin.Koan.Data.Vector` and a provider. Reference Abstractions directly
when authoring a vector provider, shared query library, or projection that must not activate the runtime.

## Smallest meaningful use

A provider-neutral library can construct the exact search handed to the runtime:

```csharp
using Koan.Data.Vector.Abstractions;

var request = new VectorSearchRequest(
    Embedding: embedding,
    Top: 10,
    Text: "annual revenue",
    SemanticWeight: 0.65);
```

A provider implements `IVectorStoreFactory` (a `StoreProfile`, a `VectorProfile` and `CreateStore`) and returns an
`IVectorStore<TKey>` of five operations: write, read, remove, nearest and clear, over a `VectorSpace`. Optional
mechanics are separate interfaces the store implements only when the backend has them: `IVectorSpaceShape`,
`IFilteredNearest<TNode>` and `IVisibilityBarrier`. `VectorAdapterAttribute` is the explicit entity-level provider
request.

## Guarantees and boundaries

- This package depends on entity/filter/naming vocabulary from `Sylin.Koan.Data.Abstractions`; it does not depend on
  Data.Core, dependency injection, the vector runtime, or any provider client.
- A store implements only what its backend does. Hybrid text search, filter pushdown, continuation, export and
  visibility waits are declared by the interfaces and profile members a store implements; the runtime supplies what a
  store lacks where it can, and a request the store cannot serve fails with a corrective `NotSupportedException`.
- Provider election, naming of vector spaces, storage-id issuing, embedding validation, batching, residual filtering,
  canonical similarity, ordering and entity facades belong to `Sylin.Koan.Data.Vector`.
- Score scale, consistency, indexing latency, dimensionality, and distance behavior are backend guarantees; a store
  maps its native score into the canonical scale once, in `ToCanonical`.

See [TECHNICAL.md](./TECHNICAL.md) for the complete SPI and schema boundary.
