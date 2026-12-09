---
type: GUIDE
domain: data
title: "Layer spec: data (root)"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal for the root data layer of ARCH-0151, written from the inventory of 2026-12-02; nothing is
    implemented; statements about today's code cite the inventory files, which cite source
---

# Layer spec: data (root)

Method: [README](README.md). Evidence: [data-root](../inventory/data-root.md) (**R**),
[entity model](../inventory/data-root-entity-model.md) (**E**), [relational](../inventory/relational.md) (**Rel**),
[document and key-value](../inventory/document-keyvalue.md) (**DK**), [vector](../inventory/vector.md) (**V**).
Decision: [ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).

## 1. Scope and chain

Every data adapter sits beneath this layer: 7 relational, 3 document, 4 key-value, 11 vector. The parent is the
[core adapter layer](core.md) (section 13 lists what this spec assumes from it).

The layer already has its chokepoint: every adapter repository is wrapped by `EntityInterceptorPipeline`, which
is what application code reaches (R §1). This spec makes that pipeline the owner of every operation, and makes
the entity catalog the only place it reads from.

Three decisions shape the rest:

1. **One catalog, read by everything** (section 2). It replaces 30 per-type caches and 5 per-adapter entity plans.
2. **Ambient state is read once per operation**, at the pipeline's entry, into an immutable operation context
   (section 3). Nothing below the pipeline reads `EntityContext`, `ManagedFieldWriteScope`, `AppHost.Current`
   or a `Func<object?>` value provider.
3. **The mandatory contract shrinks to five primitives** (section 4). Everything else is a capability. A
   key-value store is then an adapter that implements the mandates and nothing more, so the key-value layer
   stops existing as a separate part. The document layer goes the same way: each part it would hold is also
   needed by another family, so it is a data tool (section 14). Data has two family layers beneath it,
   relational and vector.

## 2. The entity catalog

Today no single model exists (E §6). `EntityShape` holds identity, a few flags and lazy relationship edges; it
has no member list and no name of any kind. The member list is built independently in at least 17 places, type
attributes are read in 6, and two of those reads run on every operation (`AdapterResolver.cs:225`,
`EffectiveStoragePolicy.cs:48`). Eight `EntityShape` members have no reader.

| Level | Key | Holds | Replaces (E §2, §3) |
|---|---|---|---|
| **Descriptor** | dense entity number | Key and root types; **one member table** (name, CLR type, getter, setter, flags: identity, ignored, TTL, classified, searchable, version, parent reference, privileged, trim, lowercase, uppercase, timestamp, timestamp on save); JSON names; type attributes (adapter, source, storage binding, policy); index and lexical declarations; parent relationships with accessors (child edges are the host catalog's, inverted once from its descriptors' parents); lifecycle; validation plan; sealed contributor chains | `EntityShape` lazies, `AggregateMetadata`, `EntityRootDescriptor`, `IndexMetadata`, `ProjectionResolver`, `StorageOptimizationExtensions`, `IdentityEncoding`, `TtlPropertyBag`, the hygiene and timestamp bags, `SearchableMetadata`, `RoutedSource`, `RelationshipMetadataService`, `EntityLifecycleContext` getters, the `FieldPathResolver` cache, `MemberPathResolver`, `EffectiveStoragePolicy` reads |
| **Source binding** | descriptor, source | Route decision (adapter, source); typed capability references (section 5); the pipeline instance; the mapping plan; the family's plan slot; status on that source | `DataService` repository cache, `DataMappingPlans`, ~~`AggregateConfigs`~~ (deleted, T5), per-use `DataCaps.Describe`, `AdapterResolver` per-call resolution |
| **Variant** | binding, operation-context inputs (partition, container-grade scope values) | Issued names (container, indexes); the family's route plan (for relational: qualified table, statement text); status | `StorageNameCache`, `RelationalPlanCache`, Mongo/Couchbase/CouchDB/DynamoDB schema-ensure memos, vector "ready" sets |

Rules:

- **Built once, at composition.** The descriptor comes from the source-generated spec, extended to carry the
  member table and the declarations that are reflective lazies today. A reflective builder may exist for types
  the generator does not cover, but it runs at composition and produces the same descriptor. No reflection after
  composition; the 22 per-operation reflection sites (E §4) read the member table.
- **Declarations are their own parsers.** An attribute the descriptor folds carries the `IEntityDeclaration` marker
  (or derives from a base the Abstractions assembly names with `[EntityDeclarationBase]`). The generator re-emits each
  application as a construction without knowing its meaning, the reflective build reads it, and one fold in the
  descriptor turns the instances into indexes, projection, column names, storage name, TTL default, flags and the
  validation plan. A new descriptor-relevant attribute needs no generator change.
- **The generator knows the marker and the identity rule, nothing else.** The identity (`[Identifier]`, else `Id`) is
  structural: it shapes the generated code (the identity's setter accessor and its compile-time diagnostic), so the
  generator applies the rule and the descriptor's fold confirms the same member. Every member flag and type fact
  (storage, policy, adapters, data source, traits, JSON name, parent edge, prior names) folds from the declarations.
  The type's own declarations reach the descriptor apart from those its base types contribute, because the storage
  policy reads only its own. Koan.Data.AI's embedding attributes are matched by name until they carry the marker
  (ledger R47).
- **Per host.** Type facts may be static. Chains, bindings, variants and status belong to the host's catalog.
- **Reads.** Descriptor: array read by entity number. Default variant: a field on the binding. Other variants:
  the bounded single-flight memo, keyed by a struct. A status change swaps an immutable snapshot.
- **Typed slots.** A family attaches its plan to the binding and the variant through a typed slot. No family and
  no adapter keeps a per-entity cache, plan class or `JsonSerializerOptions` of its own.
- **It describes; it does not execute.**

## 3. The operation context

Today contributors receive only the entity `Type` and pull values through their own callbacks, and adapters read
managed values from an `AsyncLocal` themselves (R §4, §5). Storage-name lookup re-gathers particles, takes a
lock and does two DI lookups on every operation (E §5).

`DataOperationContext` (new), built once at pipeline entry: source, partition, each active scope dimension's
value (including "none"), the ambient unit of work when one is open, the clock, the cancellation token. From it the pipeline derives the variant key, the
managed values to stamp, the read-scope filter and the write guard. Contributors declare which inputs they read
and receive only those. Adapters receive finished values:

| The adapter receives | Not |
|---|---|
| A `StoredRecord<TEntity>` (new; today `KvRecord<TEntity>`): entity plus its managed values | `ManagedFieldWriteScope.Current` |
| A `ContainerName`, `IndexName`, `FieldName` (new; only the framework constructs them) | `INamingProvider.ResolveStorage`, `EntityContext.Current?.Partition`, its own truncation or hashing |
| A `QueryDefinition` whose filter already carries the scope | merging a scope predicate itself |
| A guard `Filter` on conditional and scoped writes | loading the stored row to compare scope |

## 4. Mandates

### Required members

An adapter implements `IDataStore<TEntity,TKey>` (new; the five primitives are `KeyValueStore`'s today, DK
"Layer today"):

```csharp
Task<StoredRecord<TEntity>?> Read(RecordKey<TKey> key, ContainerName container, CancellationToken ct);
Task Write(RecordKey<TKey> key, StoredRecord<TEntity> record, ContainerName container, CancellationToken ct);
Task<bool> Remove(RecordKey<TKey> key, ContainerName container, CancellationToken ct);
IAsyncEnumerable<StoredRecord<TEntity>> Scan(ScanRequest request, ContainerName container, CancellationToken ct);
Task<long?> Clear(ContainerName container, CancellationToken ct);   // the count, when the store knows it
```

`Scan` is lazy and promises no order; the pipeline stops enumerating at its bound and orders the result itself.
`StoredRecord` carries the expiry instant the pipeline computed from the entity's TTL member.
`ScanRequest` (new) carries a batch size hint and whether only keys and managed values are wanted; it carries
no filter and no order. `Clear` removes the whole container whatever its size, paging inside the adapter if
it must.

`RecordKey<TKey>` (new) carries the typed identity and its issued text form. The pipeline issues the text
within the store's largest key, hashing a longer identity to a stable form; an adapter never encodes or
hashes an identity (Couchbase and Redis each do today). Insert-only and conditional replacement receive the issued
key alongside the record. Bulk writes receive a key and record for each item.

On its factory the adapter declares one `StoreProfile` (new; a plain value): largest key, physical limits,
whether the store has one writer process, and for a document-shaped store its body layout (identity member,
where managed values sit, reserved prefix). The name grammar (longest identifier, allowed characters, case
rule) is in core's `AdapterProfile`, because every family that issues names needs it. It also supplies `Probe(source, ct)` and a failure map
from native code to `DataFailureKind` and retry disposition.

With only these, every Entity operation works: the pipeline filters, sorts, pages, counts, batches and streams
over `Scan`. `GetMany`, `UpsertMany`, `DeleteMany`, `DeleteAll`, `RemoveAll`, `CreateBatch` and `EnsureReady`
leave the mandatory contract (R §1): the first four become capabilities, the last three become pipeline code.

### Behaviours every adapter has

| Mandate | Decision | Changes | Proved by |
|---|---|---|---|
| Filter meaning | `InMemoryFilterEvaluator` and `DictionaryFilterEvaluator` are the reference. Equality with null matches missing or null. Not-equal is the negation. String match is ordinal and case-sensitive unless `IgnoreCase`. A store that cannot honour a leaf does not push it. | Chroma (throws on Eq null), Qdrant (first value of a set), SQL Server scalar `Contains`, document stores that throw on `IgnoreCase` instead of leaving it to the pipeline | `FilterConvergence`, on every adapter |
| Sort | The pipeline always appends identity as the last sort term. Nulls order first ascending. A store pushes the whole sort or none of it. | Mongo, scan stores (no tie-break today) | `SortPushdownConvergence`, on every adapter |
| Duplicate on insert-only | Returns a `Conflict` outcome; never throws, never overwrites silently. | CouchDB (throws), Redis, DynamoDB, Json (overwrite) | conformance base |
| Scope on every mutation | Write, remove, remove-many and clear all carry the scope. Clear with no scope values means this container. | Mongo deletes; Qdrant and SqliteVec clear | `ConformanceTenancy`, `ScopedDeleteRace`, on every adapter |
| Cross-scope write | Refused with `CrossScopeWriteException` (new). Nothing matches on message text. | all (the probe matches "cross-scope" today, R §5) | `ManagedFieldNoLeak` |
| Failure | Classified from the native code, for every kind including "retry the unit" (deadlock, serialization). No matching on message text. A unique conflict means a unique or primary-key violation only. | SQLite, DuckDB, Milvus, Mongo Atlas, Redis vector; SQL Server is the only store mapping deadlock today | new `FailureClassification` spec |
| Read your writes | A query after an acknowledged write sees it. Each store states how. | Couchbase (already uses RequestPlus); to verify on the rest | new `ReadYourWrites` spec |
| Names and text | Every name is a framework-issued type. Every value in query text is a parameter or a framework-issued literal. | all (DK D1, V D1, Rel D2, D4) | compiler; `DictionaryKeyConvergence` on every adapter |
| Receipts | An adapter reports what it handled (`RepositoryQueryResult`); the pipeline validates the receipt and completes the rest. The receipt gains two members, `Approximate` and `CandidatesConsidered`; otherwise unchanged (R §9). | none | `PushdownGuard` |

## 5. Capabilities

Dispatch is on the interface alone. The binding inspects the adapter once and stores a typed reference per
capability (`binding.Query`, `binding.BulkWrite`), so a hot-path check is a null test. `DataCaps`,
`IDescribesCapabilities` for data and the token-and-cast double gate go away (R §2: seven tokens have no reader;
four operations need both a token and a cast).

| Interface | Kind | Limit members | When absent | Has it today |
|---|---|---|---|---|
| `IQueryRepository` | mechanism | `FilterSupport` (operators, nested paths, largest set) | `Scan` plus pipeline | all but scan stores |
| `IBulkRead` (new) | mechanism | `MaxKeys` | chunked `Read` with bounded parallelism | relational, Mongo, CouchDB, Redis, DynamoDB |
| `IBulkWrite`, `IBulkRemove` (new; replace the empty `IBulkUpsert`, `IBulkDelete`) | mechanism | `MaxItems`, `ReportsItemOutcomes` | bounded loop of `Write` / `Remove` | SQLite, DuckDB, Mongo, CouchDB, Redis, DynamoDB, Json |
| `IAggregateRepository`, `IFastCount` (new) | mechanism | — | pipeline computes over the query | relational, Mongo |
| `IRawQueryRepository`, `ILexicalSearchRepository`, `ICounterpartQueryRepository` | native operation (core 4) | — | not offered: there is no equivalent to fall back to, so the call is a corrective error | as today |
| `INativeExpiry` (new): `WriteExpiring(record, container)` honours the record's expiry instant | mechanism | — | pipeline read filter plus the TTL sweep (exists: `TtlPurgeService`) | Mongo, Redis; Couchbase and DynamoDB could |
| `IPartialWrite` (new): set named members of one record | mechanism | — | read, merge, write | relational (`json_set`, `JSON_MODIFY`, `jsonb_set`), Mongo |
| `IRevisionedWrite` (new): read with an opaque revision; write or remove if the revision still holds | guarantee | — | read, compare, write under the in-process gate, with a warning "this process only" | CouchDB `_rev`, Couchbase CAS, DynamoDB `rev`, Redis value equality |
| `IFastClear` (new) | mechanism | — | `Clear` | Redis, relational `TRUNCATE` stores |
| `IStoreGeneratedIdentity` | mechanism | `CanGenerate(Type keyType)` | framework generates the key | relational |
| `IConditionalWriteRepository`, `IConditionalDeleteRepository` | guarantee | — | the revision retry tool where the store has a revision; otherwise read, compare, write, with a warning | relational, Mongo, Couchbase, Redis, DynamoDB, InMemory |
| `IInsertOnlyRepository` | guarantee | — | read then write, with a warning | relational, Mongo, InMemory |
| `IMutationOutcomeRepository` | guarantee | — | read before write; outcome is "as far as the path can tell" | SQLite, Npgsql |
| `IAtomicBatch` (new; replaces `BatchExecutionCapabilities.Atomic` and its token) | guarantee | — | sequential, with a warning; fails when the call marks it required | relational, SqliteVec |
| `IAtomicCommitProvider`, `IHeldTransactionProvider` | guarantee | — | proceed without, with a warning stating what cannot be undone | relational (held: not CockroachDB, DuckDB) |
| `IIndexStore` (new) | guarantee | `CanIndex(member)`, `SupportsUnique` | warn; unavailable when the index is marked required | relational, Mongo, Couchbase |

A store with a native guarded write (relational, Mongo) implements the conditional interfaces directly. A store
with a revision implements only `IRevisionedWrite`, and the revision retry tool supplies the conditional
operations over it.

**No capability interface is empty.** An interface carries the member that does the work, so it cannot be
claimed without being implemented. The table's limit column lists limits only; each interface also has its
operation: `IFastClear.ClearFast`, `IFastCount.Count`, `IAtomicBatch.WriteAtomic`, and the members the
existing interfaces already have. A property of a store that has no member to implement (a limit, a layout)
is data in `StoreProfile` and is owed a spec.

**Isolation needs no declaration.** Because the pipeline applies scope over the primitives, every store keeps
rows apart on read by construction; the `Isolation.*` tokens go. What a store must have is a write that cannot replace
another scope's row under concurrency. One of three things gives it: the scope value is part of the issued
key or container, so another scope's row cannot be addressed (every vector store, through `StorageId`); the
store has a conditional or revisioned write; or the store's profile declares one writer process, so the
in-process gate is a real guard (InMemory, Json). When a logical scope dimension is active and none of the
three holds, composition fails closed (ARCH-0151 §8).

## 6. Tools

| Tool | Replaces | The adapter still supplies |
|---|---|---|
| **Operations in the pipeline**: get-many, save-many, remove-many, clear, batch, count, stream, each choosing the native interface or the primitive loop | The same control flow in every repository; five own batch classes (DK "Offered and not used") | The primitive or the native call |
| **Query path**: `FilterPushdownCoordinator` plans and finalizes every query, including the scan case | `KeyValueStore.ExecuteQuery` and its two copies in Redis and DynamoDB | Translation of the pushable part |
| **Filter walk** (`FilterWalker`, new, over the existing `FilterSplitter`): decides which leaves push from `FilterSupport`, splits a set over null, folds empty groups, hands the residual to the pipeline, and calls the adapter's spelling per leaf and combinator. A residual is evaluated by the pipeline; where a result cannot then be exact (nearest-neighbour search), the receipt says approximate. | Three document compilers of about 100 lines, eight vector compilers of 140 to 320 lines, each throwing on what it cannot spell. Relational's `SqlFilterTranslator` becomes the SQL spelling when relational is rebuilt. | `IFilterSpelling<TNode>` (new): one member per operator it declares, plus and, or, not |
| **Stored body** (`StoredDocumentWriter`, new, over `EntityJsonSerialization`): builds the stored JSON body from the record and the profile's layout | Body building in Mongo, CouchDB and Couchbase; injector calls in Redis, DynamoDB and Json | Mapping to native types (BSON) |
| **Index plan** on the variant: issued names, members as `FieldName`s, unique, TTL, text weights, scope-leading members from the index-scope contribution point | Mongo and Couchbase index decisions and naming; relational index naming | DDL spelling, and reading back what exists |
| **Stream path**: keyset paging when the store pages, otherwise `Scan` | `QueryStreamRejectedException` on five stores (DK C6) | nothing |
| **Batching**: chunk by `MaxItems` or `MaxKeys`, identity-set slicing, bounded parallel fan-out with aligned results | Chunk arithmetic in SQLite, DuckDB, Mongo, DynamoDB, Couchbase; Redis throwing over 1,000 | The limit |
| **Revision retry**: read, evaluate guard, conditional write, at most five attempts | Four loops with 1, 2, 5 and 5 attempts (DK) | The revision-conditioned write |
| **Scope**: stamp, read-scope fold (exists: `ReadScopeFold`), write guard | `GuardAndSnapshot` and five adapter copies (DK); three relational variants (Rel 1) | A guarded statement where the store has one |
| **Names**: `StorageNameGenerator` issues `ContainerName` and `IndexName`, applying `StoreProfile` through `IdentifierComposer` | Post-processing in 5 document and key-value and 7 vector adapters; three index-name paths (Rel 3) | `StoreProfile` |
| **Field names**: stored member names computed once on the binding | `CamelCase.ConvertName` per query path in Mongo, CouchDB, Couchbase; `FieldPathResolver` cache overflow | A quote function over `FieldName` |
| **Serialization**: one options owner (`EntityJsonSerialization`), with contributed converters | 9 `JsonSerializerOptions` construction sites (E §6) | Converters for native types |
| **Failure**: `DataFailurePolicy` consumes the adapter's code map | Six classifiers of differing breadth | The code map |

## 7. Contribution points

Each is answered by every active scoping module, or declared not applicable with a reason; otherwise
composition fails (ARCH-0151 §8). A contributor receives the descriptor and its declared inputs from the
operation context.

| Point | Today | Receives |
|---|---|---|
| Container name particle | `IStorageNameParticleContributor` | descriptor, declared inputs |
| Stored managed value | `ManagedFieldDescriptor.ValueProvider` (`Func<object?>`) | declared inputs |
| Read scope | `IReadFilterContributor` | descriptor, declared inputs |
| Write guard | implicit in each adapter | descriptor, declared inputs |
| Index scope (unique per tenant) | the schema orchestrator, relational only | index declaration, declared inputs |
| Field transform | `IFieldTransformContributor` | member, declared inputs |
| Lifecycle | `IEntityLifecycleContributor` | descriptor |
| Initialization step | none | binding or variant |

Contributor order is explicit (an `Order`, then an id), as `IFieldTransformContributor` does today; DI
enumeration order is not an ordering rule (R "Not found").

## 8. Initialization steps

Run by the core pipeline, on a binding or a variant, with the triggers of ARCH-0151 §11.

| Tier | Step | Notes |
|---|---|---|
| Compose | Resolve route; bind capabilities; seal chains; issue default names and check them against `StoreProfile`; check declared guarantees against the capability references; check every contribution point is answered | No I/O. A required guarantee the adapter has no interface for is known here. |
| Reach | `Probe` | The one probe also serves health and discovery. |
| Validate | Family step | |
| Provision | Family step, behind the DDL gate (`RelationalDdlGate` generalizes) | |
| Verify | Declared indexes and other guarantees exist | Verdict per guarantee: fine, degraded, could not. |

`DataSourceReadinessCoordinator`, `IDataRepository.EnsureReady` and the per-adapter ensure memos are replaced.
Status lives on the binding and the variant.

## 9. Specs

- **One class.** Data's conformance class derives from core's (core 9) and holds every spec below as a test
  method. A store's test project derives it once, or derives its family's class, which derives it. Today the
  kit has several bases, and each needs its own derived class in every store's project.
- **Mandate specs, as methods of that class:** the conformance base, `FilterConvergence`,
  `SortPushdownConvergence`, `PushdownGuard`, `TemporalConvergence`, `OrdinaryValueConvergence`,
  `IdentityValueConvergence`, `DictionaryKeyConvergence`, `ManagedFieldNoLeak`, `ScopedDeleteRace`,
  `ConformanceTenancy`, and new `FailureClassification` and `NameLimits`. Today one of these runs on all 14
  stores (Rel and DK "Spec adoption").
- **Capability specs, also methods of that class, run on every store:** `LargeIdentitySets` (`IBulkRead`),
  `SetMembershipConvergence` and `CollectionSetConvergence` (`IQueryRepository` with those operators),
  `UniqueIndexTenancy` (`IIndexStore`), `IdentitySeekConvergence` (paging). Each compares the store's answer
  with one oracle. The binding decides which path produced the answer (the store's, or the framework's when the
  interface is absent), so the same method is the capability spec and the fallback spec.
- **Native path and framework path on one store:** where a store implements a mechanism, the method runs twice,
  once with the interface hidden from the binding, and the two answers must match.
- No spec is skipped for a missing capability, and nothing checks adoption separately (core 9).

## 10. Removed

`DataCaps` and data's use of `IDescribesCapabilities`; `IBulkUpsert`, `IBulkDelete`;
`BatchExecutionCapabilities`; `QueryStreamRejectedException` for a missing capability; `KeyValueStore` as a base
class (its logic becomes the pipeline's primitive path); `StorageNameCache`; `AdapterNaming`;
`ManagedFieldWriteScope` as something adapters read; `DataSourceReadinessCoordinator`; the per-type caches and
adapter entity plans listed in section 2; the eight unread `EntityShape` members as separate facts.

## 11. Order of work

1. Core adapter layer parts this spec assumes (section 13).
2. Descriptor with the member table, generated; fold the per-type caches into it one at a time, each with its
   readers moved.
3. Source binding and variant; move `DataService`'s cache, mapping plans and names onto them.
4. Operation context; contributors declare inputs; adapters stop reading ambient state.
5. `IDataStore` primitives and the pipeline's primitive path; prove on **InMemory** and **Json** (they are on
   `KeyValueStore` already).
6. Capability references on the binding; delete `DataCaps`.
7. Mandate specs on every adapter, before any family rebuild, to record the true conformance matrix.
8. Families, in this order: key-value (Redis, DynamoDB onto the primitives), relational, document, vector.

## 12. Open questions

The owner accepted this spec on 2026-12-02 as the basis for the family specs, with each recommendation below as
the decision. Nothing is implemented.

| # | Question | Options | Decision |
|---|---|---|---|
| 1 | Does the reflective descriptor builder survive? | Keep for uncovered types, at composition only; or make the generator mandatory | Keep at composition only until generator coverage is measured (E U8) |
| 2 | Is the default container naming style one rule or per store? | One (`FullNamespace` or `HashedNamespace`); or per store as today (Rel 13) | One rule, with `StoreProfile` forcing the hashed form only where the name does not fit |
| 3 | Does relational declare capabilities as a bag of optional parts or as interfaces on its provider type? | `RelationalProvider` with nullable part properties (the relational draft); or one provider type per adapter that implements the capability interfaces | Interfaces on the provider type: one way to read what an adapter can do, in every family. The Npgsql sub-layer offers its optional parts as helpers a provider delegates to. |
| 4 | Does index drift use a stamp table in each relational database? | A reserved table with one stamp per framework-owned index (the relational draft); or structural comparison of what the catalog reports | The stamp table: expression indexes over JSON paths cannot be compared structurally without per-store parsing (DuckDB carries about 370 lines of it today) |

## 13. Assumed from the core adapter layer

Needed by every family, not only data (the AI, storage, cache, messaging and auth inventories show the same
copies), so they are specified one level up, in [core](core.md), and consumed here:

- the bounded, single-flight, async memo (public; `BoundedSingleFlightCache` is internal, synchronous and
  throws at capacity, R §10);
- the dependency graph, node states and the initialization pipeline (ARCH-0151 §10, §11);
- capability binding by interface;
- connection resolution, discovery, one meaning of `auto` (discover, and fail if nothing is found), and a
  bounded route-to-client cache with eviction and disposal;
- one probe contract shared by health, factory and discovery;
- an HTTP client with a declared retry scope (reads only, unless the adapter states a call is idempotent), a
  timeout and bounded response capture with redaction;
- credential resolution;
- name composition (`IdentifierComposer`) with declared limits;
- failure classification from native codes.

## 14. Rulings on the family drafts

Questions the family specs addressed to this layer, decided here. The family drafts are revised to match in
one pass, together with the owner's review.

| From | Question | Ruling |
|---|---|---|
| key-value 1 | Expiry has no place on `Write` | The expiry instant is on `StoredRecord`; `INativeExpiry` has the member that honours it |
| key-value 2 | Scan bounds | The pipeline stops a lazy `Scan`; adapters keep only physical limits, in `StoreProfile` |
| key-value 3 | `Clear` returns nothing, `DeleteAll` returns a count | `Task<long?>` |
| key-value 4 | In-process gate | Json keeps its own per-file gate (one file is its unit of write). The shared gate serves only guarantees, with strength "this process only". |
| document | Is there a document layer? | No. Filter walk, stored body, index plan and revisioned write are needed outside the document family too, so they are data tools (sections 5 and 6). "Document" remains a chain label for spec adoption. |
| document 5 | Write visibility for query-capable stores | A mandate (section 4) |
| document 7 | Layout and limits as one record | `StoreProfile` |
| relational 2 | A "retry the unit" failure kind | In the failure map (section 4) |
| relational 3 | Partial write has no primitive | `IPartialWrite` (section 5) |
| relational 5 | Guard shape and the variant key | A bounded per-variant memo of translated guards, from the core memo |
| vector 3 | One filter walker for document and vector | One, in data (section 6) |
| vector 5 | A residual filter over a nearest-neighbour search cannot be exact | Bounded widening; the receipt reports approximate and the candidates considered |
| vector 6 | Paired stores reading a sibling's driver layer | The sibling's driver layer publishes its connection and quoting as a tool; no reference to the sibling's repository |
| vector | `IReadYourWrites` as an empty interface | Not an interface. Read-your-writes is the mandate, proved by `ReadYourWrites`; a store that needs an explicit step to make a write visible implements `IVisibilityBarrier`, which has the member that does it |
| data 2, 4, 5 (earlier drafts of this page) | Scan order, in-process gate, vector contract | Settled as above; vector keeps its own store contract |

## 15. Amendments from the family review

Gaps the family leads reported after this spec was accepted, and the ruling on each. The sections above already
read as amended.

| Raised by | Gap | Ruling |
|---|---|---|
| relational, document, vector | The name grammar was declared in both `StoreProfile` and core's `AdapterProfile` | Core's `AdapterProfile` owns it; `StoreProfile` holds data facts only (section 4) |
| relational | The operation context had no unit of work | It carries the ambient unit, read once at entry (section 3) |
| relational | Data's failure map and core's `FailureMap` were two things | One type, core's. A data adapter's map yields the core kind, or a kind data adds (unique conflict, cross scope) |
| relational, vector | New interfaces were listed without a member | Each has its operation member (section 5) |
| document | Part-pushed sorts; retry count; `Clear` bound | Whole sort or none; five attempts; no bound (sections 4 and 6) |
| document, vector | The isolation rule refused Json and every vector store | Three ways to satisfy it: scope in the issued key or container, a guarded write, or one writer process (section 5) |
| document | Over-long identity keys had no owner | The pipeline issues the key text in `RecordKey<TKey>` (section 4) |
| document | `ScanRequest` was undefined | Batch size hint and keys-only (section 4) |
| vector | Receipts were "unchanged" but must report accuracy | Two members added (section 4) |
| vector | `IVisibilityBarrier` had no home | It is a vector-layer capability with vector's signature; no record store needs it |
| storage (through core) | Raw query, lexical and counterpart are neither mechanism nor guarantee | They are native operations (core section 4) |
