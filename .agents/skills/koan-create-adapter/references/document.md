# Document-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md) and the code. The general record-store sequence, failure rules and gates are in [data.md](data.md); this file covers what differs on the document seam. Exemplars: **MongoDB** (`src/Connectors/Data/Mongo/`, own client route over `Koan.Mongo`), **CouchDB** (`src/Connectors/Data/CouchDb/`, pure HTTP over `HttpSource`), **Couchbase** (`src/Connectors/Data/Couchbase/`, `CouchbaseClusters` per cluster identity).

## What the seam gives you

There is no document layer and no repository to write. A document store is an `IDataStore<TEntity, TKey>` (five primitives, plus the capabilities it serves natively) with its own filter language spelled through an `IFilterSpelling<TNode>`. `PrimitivePath` runs everything else. The tools you use instead of writing them:

| Concern | Owner |
|---|---|
| splitting a filter into pushed and residual, folding empty groups, `In` and `Nin` over `null` | `FilterWalker` (`Koan.Data.Core.Filtering`) |
| spelling the pushed part in the store's language | your `IFilterSpelling<TNode>`: `MongoBsonSpelling<TEntity, TKey>`, `CouchDbMangoSpelling`, `CouchbaseN1qlSpelling` |
| the stored body, revision and framework-managed fields written as one document | `StoredDocumentWriter` (`Koan.Data.Core.Stores`) |
| scalar encoding so a stored value and a filter operand compare alike | `ComparableScalarEncoding` (temporal and enum forms) |
| JSON options | `EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters())` |
| the per-route client | `BoundedMemo<TKey, TValue>` (Couchbase `CouchbaseClusters`), or `IMongoClientProvider` for MongoDB |
| route, credential, probe, source node (HTTP stores) | `HttpSource` and an `HttpSourceDeclaration` |
| paging, ordering, windows | the one read executor; your store declares `IStoreQuery.Window` (a `WindowSupport`) only for orders it really orders, compares and takes, with its null placement |

## What to implement

- The five primitives. `Read` returns one `StoredRecord<TEntity>?` (body, revision, managed values); `Write` is an upsert that honours the record's managed values as a guard on every mutating path; `Remove` reports whether a record existed; `Scan` is lazy and the pipeline stops it; `Clear` returns the count when the store knows it.
- `IBulkRead`, `IBulkWrite`, `IBulkRemove` with their limit members (`MaxKeys`, `MaxItems`) when the store has a native batch; `IRevisionedWrite` where the store has an optimistic revision (CouchDB `_rev`, Couchbase CAS); `IConditionalReplace`, `IInsertOnly`, `IPartialWrite` and `IFastCount` when native; `IIndexStore` and `INativeExpiry` where the store has indexes and TTL.
- `IStoreQuery<TEntity, TKey>` (`FilterSupport`, `FilterExecution`, `Window`, `Query`, `Count`) when the store has a query language. Declare exactly the operators you proved on the live store in `FilterSupport`; an operator you cannot reconcile with the `DictionaryFilterEvaluator` oracle is declined and the framework answers it as a residual.
- Receipts are truth: report `FilterHandled` only for the AST the language truly lowered, and the window only when the store applied the whole window it was sent.

## Document-specific rules

- **A dictionary key is addressed verbatim.** A dynamic path segment is escaped by the spelling, never camel-cased and never split on `.`: Mango and N1QL have their own segment escaping (`EscapeMangoSegment`, N1QL `.[$pN]` parameter syntax); MongoDB joins by field path with the dotted-key rule.
- **String patterns have no LIKE.** Mango builds its prefix, suffix and contains tests with `Regex.Escape`; a store that has a pattern language escapes in that language.
- **Probe the wire, not your mental model.** Bare equality against an array element, `$regex` across array elements and `$exists` against a stored JSON null each differ per store; the filter-convergence spec compares your store to the oracle case by case and any divergence is red.
- **Sort is where document stores cheat.** Server-side sort exists (MongoDB cursors) or is index-gated (CouchDB `_find` refuses without a matching index). Declare a window only for the orders the store really honours; an overclaim becomes a silent in-memory fallback.
- **Managed fields ride in the document**: top-level `_`-prefixed members are rejected by CouchDB (`doc_validation`), so the managed discriminators ride a `koan` subdocument (hoist on write, restore on read). CouchDB bulk writes must set `_id` explicitly or the server assigns its own.
- **A managed guard compares like with like.** A guard is a `Filter` the store spells; do not serialise it with different options than the stored document (Couchbase once compared a default-serialised guard to a `ComparableScalarEncoding` body).
- **Containers.** CouchDB has no collections: one entity container maps to one database (`{prefix}_{container}`). A declared map pins one container and rejects an ambient partition. Compare the `ContainerName` the store is given; read no ambient context.
- **Upsert outcomes are outcome-level truths.** CouchDB's MVCC makes an upsert read-rev-then-PUT; re-read once on a 409 race, never swallow it. Declare only the atomicity the store has (CouchDB `_bulk_docs` is per-document atomic, so no `IAtomicBatch`).
- **Failure by code.** CouchDB maps status and the error body's `error` field (`CouchDbClient.ReadErrorCodes`); MongoDB maps server error codes in one map (`MongoAdapterFactory.DataFailures`, shared with MongoAtlasVector); Couchbase maps SDK status codes. No message text.
- **The explicit intent.** A MongoDB connection of `zen-garden://...` is the source node's own route, resolved at reach; the client provider opens clients only on resolved routes. An HTTP store gets the same from `HttpSource`.

## Oracle

Derive `DataAdapterConformance<TFixture>` (`tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit/`) as `CouchDbConformance`, `CouchbaseConformance` and `MongoConformance` do: a fixture, two routed sources on distinct stores (provision two databases through the store's API), `Point` for the fixture endpoint and credential. Run `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane record`. Unit specs beside it cover the spelling, the failure map and the codec.
