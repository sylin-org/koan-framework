# MongoAtlasVector technical notes

## Ownership

The package owns vector mechanics only. The source node reads `Koan.Data.Connector.Mongo`'s route and
`Koan.Mongo`'s host-owned `IMongoClientProvider`; it registers no client cache, discovery adapter, or
second Mongo process. Vector data defaults to `KoanVectors`, independently of the record database.
Physical collection names flow through Koan naming (entity, source, partition) and receive `_vector`,
preventing record/vector collision even when a caller chooses one database deliberately.

## Native shape

Each physical collection has one Atlas Search index named `koan_vector`. Its standard Search mapping
is dynamic for filter projections and explicitly declares the embedding vector. A reserved marker
document binds dimensions, metric, model, and schema version. `Describe`, `Create`, and `Compare` own
the collection, index, and marker shape; existing mismatches are rejected at the schema boundary
before mutation.

Documents carry the framework-issued `StorageId` (its value is the document `_id` and its logical key
is stored beside it), the compiled scope, the embedding, lossless neutral metadata JSON, and a native
filter projection. Equality and collection operators use typed hashed tokens; numeric ranges and
collection sizes use path-hashed native numeric fields. The layer owns reserved-prefix rejection and
managed-field stripping.

## Search and visibility

Queries use Atlas `$search.vectorSearch` with `exact: true`; filter intent is part of that first native
stage. The store returns Atlas's native score and the layer applies the portable similarity:

- cosine and dot product: Atlas reports Lucene-style `(score + 1) / 2`, so `ToCanonical` returns
  `2 * score - 1`;
- Euclidean: Atlas reports `1 / (1 + squared distance)`, so `ToCanonical` returns
  `sqrt(1 / score - 1)`.

Atlas Search indexing is asynchronous. A successful mutation is not returned until the written point is
search-visible (or a deleted identity is absent), polled through the shared `VectorVisibilityPoll` tool
and bounded by `MutationVisibilityTimeoutSeconds`. Index creation is likewise polled to `READY` and
`queryable` within `IndexReadyTimeoutSeconds`.

## Capability boundary

The connector claims exact KNN, native metadata filters including ordered comparison, bulk
upsert/delete, per-item write outcomes, and dynamic collections. It does not claim hybrid queries,
native continuation, streaming export, multiple vectors per Entity, or atomic batches. Eventual
visibility is accepted as the weaker plan and skips the barrier.
