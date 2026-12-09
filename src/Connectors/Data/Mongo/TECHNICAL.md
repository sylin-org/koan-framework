---
uid: reference.modules.Koan.data.mongo
title: Koan.Data.Connector.Mongo - Technical Reference
description: MongoDB gold-reference adapter for Koan Data.
packages: [Sylin.Koan.Data.Connector.Mongo]
source: src/Connectors/Data/Mongo/
last_updated: 2026-09-10
---

## Contract

- Provider `mongo` (alias `mongodb`, priority 20) is registered by `AddKoan()`.
- `MongoAdapterFactory` (`IDataStoreFactory`, `IDataSourceNodeFactory`) is the sole route, node, and store authority. It also supplies source inspection and registered pipeline execution without manufacturing an Entity store.
- `IMongoClientProvider` / `MongoClientProvider` (`Koan.Mongo`) owns the bounded `RouteHolder<MongoClient>` pool per endpoint and opens a client only on a resolved route: `auto` and `zen-garden://` are read from the reached `mongo` node, never parsed as connection strings.
- One `MongoStore<TEntity,TKey>` (`IDataStore<TEntity,TKey>`) implements managed and explicit-mapping behavior through `MongoBsonDocumentCodec<TEntity,TKey>`, `MongoBsonSpelling<TEntity,TKey>`, and `MongoSchema<TEntity,TKey>`; there is no compatibility repository or alternate execution stack. Error translation declares static `FailureMap` (`MongoAdapter.Failures`) through `StoreProfile.Failures`.

## Storage representation

Managed entities are serialized through `EntityJsonSerialization.CreateOptions(...)` (supporting type-level and options-registered `JsonConverter`s as well as Koan's polymorphic discriminator) and mapped directly to native BSON with `_id` as the physical identity. Camel-case member names and Koan's polymorphic discriminator are stable adapter decisions. `DateTime` and `DateTimeOffset` are normalized to UTC BSON dates (a `DateTime` of Kind `Unspecified` is a UTC wall clock and is stored with the same ticks, never shifted through the process-local zone); `TimeSpan`, `DateOnly`, and `TimeOnly` use comparable deterministic encodings.
Typed Json.NET tokens flow directly into BSON without reparsing JSON text, retaining CLR integer widths,
decimal precision and binary token identity. Stored integer widths need not match the model exactly;
hydration succeeds whenever the value fits. The read path likewise hydrates from typed tokens. Nested JSON documents retain native dates, binary and
representable decimal values through replacement writes. URI values preserve their original escaped strings.

An explicit `MappingPlan` replaces naming conventions with compiled physical bindings. Reads hydrate through those
bindings. Writes use `$set` for each declared path and `$setOnInsert` for a mapped `_id`, preserving unbound fields and
unbound siblings inside a structured document. Managed documents use the cheaper whole-document replace path.

Mapped collections cannot also accept a partition container. Explicit maps reject framework-managed row
fields because that combination cannot preserve both external ownership and hidden scope values without another
declared physical binding.

## Query and mutation execution

`IInsertOnly<TEntity, TKey>.Insert` supports ordinary managed `_id` storage. Its native `UpdateOne` matches only `_id`
and uses only `$setOnInsert` with upsert enabled. A match performs no modification and returns a conflict without
reading the existing document. An acknowledged upsert receipt with the submitted BSON identity proves insertion.
Unacknowledged writes reject before entity persistence; uncertain driver failures remain failures. Unrelated
unique-key violations are not converted to identity conflicts. Concurrent duplicate-key failures, if returned by
the server instead of a match receipt, remain failures rather than guessed commit outcomes.

Explicit mappings do not advertise this capability and reject insert-only execution, since their identity fields
do not necessarily have a native unique index. Ordinary `Save` remains an upsert for both managed and mapped
storage. Constrained bulk requests containing create-classified items reject before persistence. This contract does
not close the separate race between authorization of an existing row and its subsequent ordinary update.

`MongoBsonSpelling` (`IFilterSpelling<BsonDocument>` over Data's `FilterWalker`) lowers the declared filter floor, nested canonical paths, the read window (an order it spells whole, with its seek and take, or none of it), and counts to driver definitions over physical BSON names. Unsupported CLR residuals stay out of the store (`PrimitivePath` evaluates them on the framework side). Identity batches are bounded; bulk writes are ordered and require acknowledged driver receipts.

Guarded upserts include Koan's managed-field write scope. A duplicate `_id` produced by an attempted cross-scope upsert
is surfaced as a corrective cross-scope failure. Conditional writes combine identity, caller predicate, and managed
scope in one native operation.

Mongo batches use one ordered `BulkWrite`. They intentionally advertise no atomic execution capability; atomic or
idempotency requirements reject before mutation. The connector does not infer topology support or replay an ambiguous
commit.

## Collection and index realization

`MongoSchema` implements `IDataTargetLifecycle` (`Validate`, `Provision`, `Verify`) per physical collection variant node, using an LRU memo of up to 1,024 ensured collections per store (forgetting the least recently used entry when a new collection is admitted; ensuring is idempotent, so a forgotten collection is ensured again on its next use and a partition past the bound keeps working, DATA-0162). `Managed` creates a missing collection and realizes declared indexes. `External` verifies existence and performs no DDL. Managed conventions and explicit mapping plans both lower their index paths through the same physical decisions used by reads and writes. TTL declarations use MongoDB's native zero-second expiry index.

For unnamed declarations, an existing index satisfies the declaration when ordered keys, uniqueness, TTL,
collation (including collection defaults), coverage and visibility agree. The existing index keeps its own
name. Explicit names must match. Incompatible definitions fail with guidance to perform an explicit migration;
Koan never drops or renames them automatically. Only missing indexes are created. Resolution and names are
cached in the repository's per-physical-collection readiness gate, shared by concurrent callers and retried
after failure. Reuse is reported at Debug level once during initialization, without further index I/O on reads.

Managed index keys are the field names the serializer writes (Newtonsoft camel case lower-cases a whole leading capital
run: `ISBN` is `isbn`, `IPAddress` is `ipAddress`), the same spelling filters and sorts use (DATA-0145). Before that
decision they lower-cased only the first letter, so an index on an acronym member covered no stored field. A collection
an older version provisioned gains the correctly keyed index beside the old one; the old index stays, is logged at
Warning with its drop command, and, when unique, rejects a second document until it is dropped. An explicitly named
index that still has the old keys stops the entity with a message naming it and the `dropIndex` call; drop it and
restart. Koan never drops it. Members whose names start with one capital (`Name`) and explicit maps are unaffected.

Under row-scoped tenancy a unique index is unique per tenant
([DATA-0150](../../../../docs/decisions/DATA-0150-unique-indexes-are-unique-per-tenant.md)): it is keyed
`{ __koan_tenant: 1, <field>: 1 }`, unnamed declarations take MongoDB's name for those keys (`__koan_tenant_1_email_1`)
and named ones gain `___koan_tenant`. A collection provisioned before keeps its global unique index (`email_1`) beside
the new one; Koan logs it at Warning with its drop command and never drops it. Until it is dropped, a value one tenant
holds is still refused for every other. Migrate by letting Koan build the new index, confirming it with
`db.getCollection("<collection>").getIndexes()`, then running the `dropIndex` from the warning.

A duplicate business key is reported as `UniqueValueConflictException`, a conflict that does not name the index; the
driver error is not passed through, because the index it names would say whether another tenant holds the value. A
duplicate is described as a cross-scope write only when a scoped identity lookup proves the existing identity lies
outside the current write guard.

## Inspection and registered operations

Inspection exposes database-relative `StorageAddress` values, collection/view traits, effective read/write operations,
bounded pagination, and bounded samples. MongoDB collections have no promised fixed shape, so `Describe` reports no
synthetic schema. A sample builds a neutral union of observed top-level fields; each record preserves missing separately
from null, retains duplicate-name occurrences by ordinal, and converts binary, temporal, and nested BSON to the neutral
value algebra. Inspection reads raw BSON so the driver's ordinary document deserializer cannot discard or reject legal
duplicate elements; raw buffers are disposed immediately after the bounded neutral copy is complete.

The native status facet issues a non-creating `ping` through the route-owned client and returns only stable, redacted
readiness codes. Cutover combines that proof with complete collection inventory; a provider-limited inventory is never
treated as complete.

`MongoPipelineBinding` stores validated JSON stages and the target collection. It rejects `$out` and `$merge` during
composition and therefore carries `ValidatedRead` proof. Execution parses immutable stages, structurally substitutes
declared `{{parameter}}` values as BSON, appends a provider bound, and returns neutral records or an exact one-record,
one-field scalar receipt.

## Discovery, readiness, and resources

Options materialization normalizes configuration without provider I/O. The node graph resolves the route at reach:
`auto` through `IServiceDiscoveryCoordinator.DiscoverService`, and an explicit `zen-garden://` intent through
`ResolveServiceIntent`, which is required and fail-closed (the node is `Misconfigured` with the explicit-intent
diagnosis and never falls back to automatic discovery). A source whose connection is an intent declares it as its own
node's route; stores read that node's resolved route. Concurrent callers share one resolution, while cancellation
abandons only the caller's wait. Concrete native endpoints bypass discovery. Health probes use the same route and client owner as data operations. Referencing
the package alone does not create a MongoDB client or start discovery.

Route clients are bounded; the per-repository collection memo evicts its least recently used entry. Driver clients are reused for the host lifetime and
disposed with the host. Collection enumeration, identity batches, pipeline results, and inspection samples all have
explicit bounds.

## Capability truth

The adapter declares native LINQ/filter execution, provider-bounded paging, bulk upsert/delete, conditional replace,
and insert-only availability qualified by the repository's identity shape,
TTL indexes, and row/container/database isolation. It does not declare `AtomicBatch` or `FastRemove`. Query receipts
report only work completed by MongoDB.

## Verification

The focused `MongoInsertOnlySpec` proves native BSON preservation after identity conflict, one committed insertion
under eight concurrent attempts, unrelated unique-index failures, and mapped-identity rejection before persistence.
It also proves that default numeric keys reject before inserting an `_id: 0` document.

The connector project and test project build with zero warnings. The real MongoDB 8.3 suite passes 40/40, covering
managed CRUD, filtering convergence, comparable values, identity types, partitions, routing, discovery, health,
instructions, batching, capability truth, managed-field isolation, explicit legacy mapping, read-only/external policy,
lossless bounded inspection, registered pipelines, pure options, single-flight first use, and cancellation-safe
discovery. Canonical Forge also executes 11 exact MongoDB rows, including provider-specific D-01 through D-05.

- [Data adapter development primer](../../../../docs/architecture/data-adapter-development-primer.md)
- [Adapter responsibility map](../../../../docs/architecture/data-adapter-responsibility-map.md)

## Enum storage contract

Default Entity storage preserves enum names as strings, including nullable values, nested values, collections,
and declared EnumMember aliases. Unnamed numeric values fail instead of silently changing the storage format.
Queries use the same spelling. Ordinary enum ordering uses declared ordinal ranks in native expressions while
the stored value stays a string; native ordering of arbitrary Flags combinations rejects correctively.
An explicit external mapping codec remains responsible for its declared physical representation.
Rows or columns that hold numeric enum values are not rewritten automatically; they require an explicit
migration to the string representation.

## Counterpart execution

`ICounterpartQueryRepository.BindCounterpartTarget(container)` captures the physical collection of the container the
operation resolved, and the selected route, without creating a client or reading candidates. Its private generic
target binds Entity and key shape. Data owns source/isolation qualification; Mongo additionally rejects a foreign target, route, key shape, or explicit mapping.
Only ordinary managed repositories advertise `FilterSupport.SupportsSameIdIn`.

The compiler requires bound nodes and fully native inner/outer predicates and ordering. One lookup per distinct
bound leaf correlates native `_id` values, matches the scoped inner predicate, limits to one result, and projects
only `_id`. All/Any/Not are evaluated over the full outer Boolean tree; no OR arm becomes an unconditional match.
Mandatory row-only conjuncts also run as a leading native match before the envelope and lookup. A keyed outer
predicate therefore uses its identity index before counterpart work. Extraction descends only through AllOf;
Any/Not subtrees containing counterparts remain intact, and the complete final predicate still runs.
Nested or residual nodes reject during compilation before collection readiness or candidate dispatch.

An internal `$$ROOT` envelope preserves every original document member. Lookup slots and computed ordering slots
live beside that envelope. The page pipeline restores the original root before hydration, so stored fields named
like internal slots survive unchanged. Native identity is the stable final sort key. Count uses the identical
qualified prefix plus `$count`; no-count and bounded reads issue only page work, while count-only issues no page.
The adapter retains separate count/page commands and makes no cross-command snapshot or cursor-retraction claim.

`MongoCounterpartQuerySpec` characterizes canonical publication/suppression/claims, orphan exclusion, translated
search and ordering, Boolean composition, source-member collisions with computed ordering, rejection, committed
authority changes, cancellation, concurrent partition binding, and native command/lookup receipts on isolated data.
Native explain confirms a keyed query examines one indexed outer document and one indexed counterpart document.
A load-hook identity-substitution spec covers both direct Data and facade query results.
`MongoCounterpartScopeSpec` covers legacy managed equality, target read contributors, same-ID tenant separation,
null/unscoped binding changes, multiple targets, and operation-local evidence invalidation.

Counterpart identity evidence is qualified for string, Guid, and the eight integral CLR
key types. Mapped identities and other key types (including mutable byte[] keys) do not advertise
SupportsSameIdIn and reject counterpart binding. Other key types keep ordinary persistence support.

Conditional replacement consumes a normalized Filter and performs one acknowledged native `_id`
ReplaceOne. Explicit mapped keys do not advertise this capability and refuse before store access:
a map alone does not prove physical uniqueness. Ordinary mapped reads/writes remain available.
