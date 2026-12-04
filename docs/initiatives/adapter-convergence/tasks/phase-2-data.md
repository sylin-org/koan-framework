---
type: GUIDE
domain: data
title: "Adapter convergence: phase 2 cards (data root)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: task cards for the root data layer; paths and counts are as of authoring and must be verified
---

# Phase 2: data root

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/data.md](../specs/data.md) and the two inventory files it
cites most: [data-root](../inventory/data-root.md) and
[entity model](../inventory/data-root-entity-model.md). Phase 1 must be done. Run the tasks in order; each is
one commit unless it says otherwise.

Every card's proof also includes the acceptance contract in [README.md](../README.md), including
`pwsh scripts/forge-verify.ps1 -DockerFree`.

No adapter is rebuilt in this phase. Stores keep running on today's repository contract; from D5 on, that is
the legacy repository path, the one bridge this phase creates.

## D1 · Entity descriptor with the member table

**Spec.** data 2 (the Descriptor row and the rules).
**Start here.** `src/Koan.Data.Core/Model/EntityShape.cs`,
`src/Koan.Core.Registry.Generators/RegistrySourceGenerator.cs`, entity-model inventory §2 and §6.
**Deliver.** The descriptor, built once at composition from the generated spec: a dense entity number, key and
root types, one member table (name, CLR type, getter, setter, flags), JSON names, type attributes. The generator
emits the member table. A reflective builder covers types the generator does not, at composition only, and
produces the same descriptor. A per-host catalog holds descriptors in an array.
**Move.** Readers of `EntityShape` onto the descriptor.
**Delete.** `EntityShape`, including its eight unread members.
**Proof.** A spec that the generated and the reflective builders produce equal descriptors for the fixture
entities in `Koan.Tests.Data.Core.EntityFamilyFixtures`. NativeAOT lint: `pwsh scripts/aot-lint.ps1`.

## D2 · Per-type caches folded into the descriptor

**Spec.** data 2 (the "Replaces" column of the Descriptor row).
**Start here.** Entity-model inventory §2 and §3 (about 30 per-type caches) and §4 (22 per-operation reflection
sites, two on every operation: `AdapterResolver.cs:225`, `EffectiveStoragePolicy.cs:48`).
**Deliver.** Each cache in the Descriptor row's "Replaces" list becomes a field of the descriptor, read by
array index, with its readers moved. One commit per cache is allowed, each leaving the tree green.
**Delete.** Each cache type, in the commit that moves its last reader.
**Proof.** After the last commit: no `typeof(...).GetCustomAttribute`, `GetProperties` or `GetMethod` call
remains on a per-operation path in `Koan.Data.Core` and `Koan.Data.Abstractions` (list the ones that remain at
composition, with the reason). `Koan.Tests.Data.Core` passes.

## D3 · Source binding and variant; issued names

**Spec.** data 2 (Source binding and Variant rows), data 3 (the name types), data 6 (Names, Field names).
**Start here.** `src/Koan.Data.Core/DataService.cs`, `AdapterResolver.cs`,
`Mapping/Runtime/DataMappingPlans.cs`, `Configuration/AdapterNaming.cs`;
`src/Koan.Data.Abstractions/Naming/StorageNameCache.cs`, `StorageNameGenerator.cs`.
**Deliver.** The binding (route decision, pipeline instance, mapping plan, family slot, status as a node under
the source node) and the variant (issued names, family slot, status). The default variant is a field on the
binding; others come from a `BoundedMemo`. `ContainerName`, `IndexName` and `FieldName`, constructible only by
the framework. `StorageNameGenerator` issues names under the grammar in core's `AdapterProfile`, through
`IdentifierComposer`.
Stores not yet rebuilt receive the issued name's text through their existing naming call.
**Delete.** `StorageNameCache`, `AdapterNaming`, `DataService`'s repository cache, per-call route resolution.
**Grammar (D3b, consultant ruling on D3a2).** The binding declares its source node with `AdapterProfile.Names` set
to the store's grammar, the issuer reads the grammar from the binding, and `StorageNamingCapability.Grammar` is
deleted (register R59). Until then the capability is the grammar's one data home.
**Split (consultant ruling on the D3b design, 2026-12-03).** D3b1 is the record plane: bindings, variants, the
grammar on the source node, `AdapterNaming` and the repository memo deleted, one route resolution per repository
lookup. D3b2 moves vector names onto variants and deletes `StorageNameCache`. D3 closes with D3b2.
**Proof.** A `NameLimits` spec: a name longer than a profile's limit is issued in the hashed form, stable across
runs, and two different long names do not collide. A spec that a second operation on the same entity and
partition performs no name composition (a counter on the generator). The docker-free set passes.

## D4 · Operation context; contributors declare inputs

**Spec.** data 3 and 7.
**Start here.** `src/Koan.Data.Core/Pipeline/` (`EntityInterceptorPipeline`, `ReadScopeFold`,
`IReadFilterContributor`); `src/Koan.Data.Abstractions/Pipeline/ManagedFieldDescriptor.cs` (`ValueProvider`),
`ManagedFieldWriteScope.cs`; `Naming/IStorageNameParticleContributor.cs`.
**Deliver.** `DataOperationContext`, built once at pipeline entry. Each contribution point in data 7 receives
the descriptor and the inputs its contributor declared. Explicit contributor order. Composition fails when an
active scoping module leaves a contribution point unanswered. The variant key derives from the declared inputs.
**Move.** Every contributor in the tree onto the declared-input form.
**Delete.** `ManagedFieldDescriptor.ValueProvider` and every `Func<object?>` value provider. Core and the
pipeline no longer read `EntityContext.Current`, `ManagedFieldWriteScope.Current` or `AppHost.Current` below
the pipeline's entry.
**Bridge.** `ManagedFieldWriteScope` is still set by the pipeline for stores not yet rebuilt. It has no reader
in core after this task.
**Proof.** `ManagedFieldNoLeak`, `ConformanceTenancy` and `ScopedDeleteRace` pass on the docker-free set. A
composition spec: a scoping module that does not answer the write-guard point fails `AddKoan()` with a message
naming the module and the point.

## D5 · Five primitives and the pipeline's primitive path

**Spec.** data 4 (required members), data 6 (Operations, Query path, Stream path, Scope), data 14 (key-value
rulings); [specs/key-value.md](../specs/key-value.md) §5.
**Start here.** `src/Koan.Data.Core/KeyValue/KeyValueStore.cs`, `Querying/FilterPushdownCoordinator.cs`,
`Querying/QueryStreamCoordinator.cs`; `src/Connectors/Data/InMemory/`, `src/Connectors/Data/Json/`.
**Deliver.** `IDataStore<TEntity,TKey>`, `RecordKey<TKey>` (typed identity and issued text),
`StoredRecord<TEntity>` (with the expiry instant), `ScanRequest`,
`StoreProfile`, `CrossScopeWriteException`. The pipeline's primitive path: every Entity operation over the
five members, with the pipeline filtering, sorting (identity as the last term), paging, counting, batching,
streaming, stamping and guarding. InMemory and Json rebuilt as `IDataStore` implementations.
**Delete.** `KeyValueStore`, `KvRecord`, `KvFilterEvaluator` as a family type, `KvBatch`, `InMemoryFeatures`,
`JsonFeatures`; `QueryStreamRejectedException` for a missing capability.
**Bridge.** Creates the legacy repository path for every other store. Record its user count.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter InMemory -Plane record` and `-Adapter Json -Plane record` exit
`0`, with the stream specs now passing on both. InMemory and Json line counts, before and after, in the ledger
against the estimates in key-value.md (393 to about 150; 1,679 to about 850).

**Open design questions (D5c, the primitive path; raised 2026-12-03, no code written).** The accepted D5 plan is in
the ledger only as one line per ruling (Q1 to Q8), and D5c has no card text. Each point below needs a ruling
before the path is built.

1. *`IDataStoreFactory` (Q3) does not exist.* D5a's commit (`cd1e4176f`) added no factory type. Its members are
   undecided: `StoreProfile Profile` and `CreateStore<TEntity,TKey>(services, source)` is the smallest shape. Also
   undecided: what `IDataAdapterFactory.Create` returns on a factory that makes primitive stores (the interface still
   requires it; `DataService.cs:86`, `:173` and `DataApplicationManifest.cs:212`, `:220`, `:225` call it).
2. *What the pipeline discovers from.* The pipeline reads capabilities from `_inner`, an `IDataRepository`, through
   `DataCaps.Describe` and interface tests at about 45 sites (the constructor, `InspectScopeAdapter`, `RequireQuery`,
   and the Batch, Mutations, Reads and Facets partials). A primitive store is not an `IDataRepository` and announces
   no `DataCaps`. Either `IStorePath` gains the discovery face and the sites move now (D6's work, early), or the
   primitive path also presents the repository interfaces as the discovery object (`KeyValueStore` under a new
   name, a second repository shape), or the path hands the pipeline a fixed capability set until D6.
3. *Decorators.* `DataService.ApplyDecorators` wraps an `IDataRepository` (`CachedRepository`); Q4 moves it onto the
   path in D5f. From D5d to D5f a primitive store has nothing to decorate: is caching refused over InMemory and Json
   for those slices, or does the decorator's rewrite come before D5d?
4. *Store-level conditionals and bulk (Q5, Q8).* `IBulkWrite`, `IBulkRemove` and `IInsertOnly` do not exist, and
   today's `IInsertOnlyRepository`, `IConditionalWriteRepository` and `IConditionalDeleteRepository` take no
   `RecordKey` or `ContainerName`, so a primitive store cannot implement them. Their signatures, and whether D5c
   (the dispatch) or D5d and D5e (the first implementers) declares them, are undecided.
5. *Expiry.* `StoredRecord.ExpiresAt` is "the instant the framework computed"; `KeyValueStore` computes none today.
   Does the path compute it in D5c (descriptor TTL member, the operation's clock), or stay null until `INativeExpiry`?
6. *The write gate.* `KeyValueStore.WriteGate` is static per closed type. On the path: one gate per path when the
   profile declares one writer process; and for a profile that does not, with no revisioned write, refuse at
   composition (data 5) in D5c or in D6?
7. *A pipeline built alone.* `DataOperationContext.Variants` is null when a pipeline has no source binding (about 45
   test constructions over a bare repository). The path needs the operation's variant for its `ContainerName`: a
   primitive store without a binding is refused, or the test host gets a binding.
8. *Proof.* No production store is on the path until D5d, so D5c's proof is a test store in `Koan.Tests.Data.Core`
   run through a real `AddKoan()` host: confirm, or fold D5c into D5d.

**Rulings (consultant, 2026-12-03).** The slices are re-cut: **D5c1** the cache decorator onto the path (R72, moved
up from D5f); **D5c2** the primitive path proven by InMemory (D5c and D5d folded); D5e Json and the deletions; D5f the
default node (R73) and RS8.
1. `IDataStoreFactory` (Abstractions.Stores) declares `StoreProfile Profile` and
   `IDataStore<TEntity,TKey> Create<TEntity,TKey>(IServiceProvider services, SourceBinding binding)`. A factory implements
   it or `IDataAdapterFactory`, never both. The choice is made once, where the binding builds its `IStorePath`: an
   `IDataStoreFactory` gives `PrimitivePath`, the other `LegacyPath`. The `DataService` and manifest sites that call
   `IDataAdapterFactory.Create` take the path from the binding, so none of them tests the factory type.
2. The pipeline discovers from the path, never from `_inner`. `IStorePath` gains one member, the capability value the
   sites read today (`DataCaps`): `LegacyPath` answers `DataCaps.Describe(inner)` and the interface tests it makes;
   `PrimitivePath` answers the fixed set "the pipeline does it" (no pushdown, no native batch, no native stream). Every
   site that reads `DataCaps.Describe(_inner)` or tests `_inner is I…` reads the path's value. Where a site has no
   pipeline fallback for a missing capability, D5c2 writes that fallback over the five primitives; that is the card's
   "the pipeline filtering, sorting, paging, counting, batching, streaming". No repository facade over a primitive
   store (option b is a shim). D6 replaces the value with capability binding, at one site.
3. Decorators wrap the path. D5c1 rewrites `CachedRepository` as an `IStorePath` decorator, applied where the binding
   builds the path, and proves it over today's `LegacyPath` stores (Cache suites unchanged). `ApplyDecorators` over
   `IDataRepository` is deleted. D5c2 then gets caching over InMemory for free.
4. Declare only what InMemory and Json implement, in the slice that first implements it (D5c2): `IInsertOnly`, `IBulkWrite`,
   `IBulkRemove`, and the conditionals they use, each in primitive form `(ContainerName, StoredRecord | RecordKey, ct)`.
   The path tests the type once, when it is built (Q8). The repository-shaped interfaces stay with `LegacyPath`.
5. Expiry: `ExpiresAt` stays null. D5 adds no expiry; `INativeExpiry` is a later card.
6. Gate: one gate per `PrimitivePath` instance, present only when `StoreProfile` declares one writer process. The data §5
   composition refusal for other profiles is D6.
7. A pipeline built over a bare repository stays on `LegacyPath`; the tests keep their shape. `PrimitivePath` requires a
   binding and refuses at construction without one. Primitive-path specs run through a real `AddKoan()` host.
8. Folded: InMemory is the proof (forge record plane for InMemory exits 0, the stream specs pass). No throwaway test
   store.

**Open questions on ruling 3 (D5c1, raised 2026-12-03, no code written).** Ruling 3 deletes `ApplyDecorators` over
`IDataRepository`. The cache is its only production user, but not its only user.

1. *Six test seams ride `IDataRepositoryDecorator`.* `NoConditionalDeleteDecorator`
   (`tests/Koan.Web.Auth.Atproto.Tests/TestStore.cs`), `ConditionalObserver` (Cache.Topology
   `ConditionalPublicationCacheSpec`, which must sit inside the cache decorator), `InterleavingDecorator`
   (`Koan.Data.AdapterSurface.TestKit/ScopedDeleteRace.cs`, run by every adapter's conformance suite),
   `QuerySpyDecorator` (Data core `EntityCoreEnhancementsSpec`), `CountingDecorator` (SoftDelete
   `SoftDeleteMassWriteSpec`) and `DossierRace` (`Koan.Web.Extensions.Tests`). Each wraps the repository to count,
   interleave or fail a store call; the first also hides a capability. Deleting the seam needs a replacement, and
   three points of it are undecided:
   - *Visibility.* `IStorePath`, `StoreCall` and `DataOperationContext` are internal to `Koan.Data.Core`. Only
     `Koan.Tests.Data.Core` of the six is a friend. A path-shaped seam means either five more `InternalsVisibleTo`
     (one a shared TestKit, two outside Data), or a public path contract. `Koan.Cache` itself needs one or the other
     too; a friend entry for `Koan.Cache` (as `Koan.Identity` and `Koan.Data.Vector` have) is the small answer for
     the cache alone.
   - *Shape.* A path decorator implements 28 members. Six hand-written wrappers, or one forwarding base
     (`DelegatingStorePath`) in `Koan.Data.Core` that the cache and the tests derive from.
   - *Capability masking.* Until ruling 2 lands (D5c2) the pipeline discovers from `_inner`, so a path decorator cannot
     hide a capability. Atproto's `NoConditionalDelete` store has no seam in D5c1: it moves to D5c2 (the decorator
     overrides the path's capability value), or it becomes a wrapping `IDataAdapterFactory` in the test, or the
     repository seam survives D5c1 for tests only and is deleted in D5c2.
   Options seen: (a) path seam now, friends added, a forwarding base, Atproto's spec re-seamed through a wrapping
   factory; (b) D5c1 moves the cache only, `ApplyDecorators` stays for the six tests and is deleted with ruling 2 in
   D5c2, when a path decorator can also mask a capability; (c) fold D5c1 into D5c2.
2. *The cache stops hiding capabilities.* `CachedRepository` implements neither `IBoundedQueryRepository`,
   `IAggregateRepository`, `ILexicalSearchRepository` nor `IAnalyticsQueryComposer`, and the pipeline tests `_inner`
   for each. Today a `[Cacheable]` Entity therefore loses bounded candidates, native aggregates, lexical search and
   analytics on any store that has them. With the cache on the path the pipeline discovers from the raw repository
   and all four come back. That is app-visible, so "caching unchanged" holds for cache entries only: confirm it is
   wanted (it reads as a fix), and it goes in the ledger as app-visible.
3. *Where the path is built in D5c1.* No binding builds a path yet: the pipeline constructor does
   (`_path = new LegacyPath(inner)`). Proposed for D5c1: `DataService.CreateRepository` builds the `LegacyPath`,
   applies the path decorators once (route namespace from the binding, as today), and passes the result to the
   pipeline through one optional constructor parameter; a pipeline built alone keeps building its own `LegacyPath`
   (ruling 7). D5c2 moves the construction into the binding. Confirm.
4. *R72.* The decorator would read `operation.Ambient?.CacheBehavior` and `operation.Uncommitted` in place of
   `EntityContext.Current` and `EntityContext.UncommittedScope`. `Uncommitted` is captured at entry, so a commit that
   completes mid-operation is still seen as uncommitted by that operation's cache writes (retired after commit,
   not seeded). Confirm that is the intended reading of R72.

**Rulings on ruling 3 questions (consultant, 2026-12-03).** (1) Option b: D5c1 moves only the cache onto the path;
`ApplyDecorators` and `IDataRepositoryDecorator` stay for the six test seams and are deleted with ruling 2 in D5c2,
which gives the tests a forwarding path base and friend access, or a wrapping factory. (2) Confirmed as a fix and
recorded app-visible. (3) Accepted. (4) Accepted: one operation, one context; a commit completing mid-operation is seen
by the next operation.

**D5c1 review correction.** A caller using `await Note.Get(id)` or `await note.Save()` on a cacheable
entity expects the cache to honor the same request predicate, partition and source as that data
operation. The decorator already receives its captured operation. Its cache plan still captured a fresh
`ReadScopeInput` and read the current data context while formatting the base key. Pass the existing
operation inputs to the plan. Explicit eviction passes its already captured data context to the same
formatter. No new public expression, configuration or type. Exercise an intervening context change in
Cache.Topology. Cache transport and hard segmentation remain owned by CacheIdentityPlan.

**D5c2 exploration and follow-up rulings.** The application intent is to read a stable Entity page or enumerate
an Entity stream on an explicitly referenced InMemory store. Use `await Todo.Page(1, 20)` or
`await foreach (var todo in Todo.AllStream(ct))` with the InMemory connector reference and an `AddKoan()` host.
Existing provider election rules apply. There is no new application option, decoration, or API. Exact pages use the
entire eligible set in a total order ending in identity. Explicit bounded-candidate reads report budget overflow
without a partial page. Streams retain their declared order and scope and observe cancellation. An unordered scan
cannot supply a sorted prefix as an exact answer.

- **Evidence.** The engineering index defines the focused proof workflow. The architecture principles and README
  define the Entity-first syntax and one composition owner. The documentation TOC identifies the Data references.
  ARCH-0151 supersedes DATA-0107 for primitive scan-backed streams. DATA-0119 establishes the total-order receipt
  rule. The Data spec defines the operation inputs and the five store primitives. The core spec supplies naming
  and serialization rules.
- **Closest pattern.** `KeyValueStore` handles the existing scan-backed query and managed-sidecar guard.
  `EntityInterceptorPipeline` owns operation inputs and lifecycle. `LegacyPath` owns legacy invocation and its
  ambient frame. `SourceBinding` owns route lifetime and already memoizes the Entity facade. The new primitive
  path absorbs framework scan and guard policy, using the existing filter and sort implementation. Legacy paths
  keep their ambient bridge until their adapters migrate. The cache and test interception move to the same path.
- **Existing pieces.** `IDataStore`, `StoreProfile`, `StoredRecord`, `RecordKey`, `ScanRequest`, scoped variants,
  receipt validation, explicit candidate limits, sort and filter evaluators already exist. No global scan cap is added.
- **Factory ruling.** `Koan.Data.Abstractions/IRecordStoreFactory.cs` owns the shared record factory identity, store
  marker and physical identity operations. `Koan.Data.Abstractions/Stores/IDataStoreFactory.cs` takes the source name
  directly because the InMemory factory needs only that existing value. The Core binding stays private. Data's
  catalog composes legacy and primitive registrations. `Koan.Data.Core/Routing/SourceBinding.cs` chooses and builds
  one store path. The cutover manifest uses the binding's raw path and still requires provider-bounded keyset pages.
- **Issued key ruling.** Every addressed write takes a framework-issued `RecordKey<TKey>`. Write, insert and
  conditional replacement take the key alongside the record, and bulk writes take the pair for every item.
- **Shared write ruling.** A one-writer-process profile provides a path-local gate. Explicit and default bindings
  can both reach one physical container, so the gate alone does not qualify atomic writes or shared-row write
  isolation. InMemory fences cross-binding writes with insert and conditional replacement. D5e must make all aliases
  of a Json file share the same physical write boundary and prove that its check and persist run under that
  boundary, or supply native addressed conditionals. D6 owns the temporary `DataCaps` projection and its replacement.
  InMemory conditional deletion preserves query equality. Conditional replacement compares the exact observed scalar.
- **Execution placement.** `Koan.Data.Core/Stores/` owns path capability discovery, decoration and primitive
  operations. The pipeline queries that one discovery boundary. The primitive capability contracts live next to
  `IDataStore`. InMemory's runtime owns detached snapshots and dictionary operations. The existing conformance
  and InMemory host suites prove scope, paging, writes and streaming through the Entity API.
- **Ergonomics and constraints.** Entity stays the application discovery surface. No controller, environment gate,
  extra configuration or application service is needed. The primitive store receives issued names, explicit managed
  values, and cancellation. Risks are receipt honesty and precedence, route generation overlap, and sorted stream
  materialization. Preserve provider-qualified rejection where the legacy path has no bounded implementation.

**Review amendments (consultant, 2026-12-04, after D5c2 and D5e).**
1. *D5f, R73: no selector in core.* The draft `codex/d5f-default-node` `8b3f55d7c` adds a `Func<string>` dependency
   target read at run time, swallows the selector's exceptions in a bare `catch`, and drops a dependency that would
   close a cycle instead of refusing it. Do not merge it. Keep the stable `data:default` node; cutover calls one
   explicit graph method, `AdapterGraph.Rebind(AdapterNode dependent, NodeDependency next)`, under the graph's gate:
   it refuses an undeclared target or a cycle by throwing (with the path), replaces the dependency, recomputes
   requiredness, and runs the dependent once if the graph has started. The current target has one home, the
   declaration; nothing is evaluated lazily and nothing fails silently. Core-only commit (§0.5 of HANDOFF.md), with
   specs for rebind, cycle refusal and requiredness.
2. *D5f, RS8: bounded means bounded.* The draft `codex/catalogue-stream` `ed8925410` still keeps every identity it
   has seen during a rebuild in memory. Replace that set with mark and sweep: a rebuild writes its stamp on every
   catalogue row it touches, then removes the container's rows that do not carry it. The catalogue rows stay the
   only state and memory stays flat. Prove early yield and disposal, Json and InMemory, and a write racing the sweep.
3. *Capability state has two homes until D6 (R77).* D6 removes it in one step.
4. *Size targets missed (R78).* A short slice, **D5g**, after D5f and before D9.

**Open design questions (D5g / R78, 2026-12-04).** The card calls for factories with only `Profile`
and `Create`. Today `IDataStoreFactory` extends `IRecordStoreFactory` and inherits required provider
and naming members through `IAdapterFactory` / `INamingProvider`. Data also discovers setup and probing
on the factory and asks it for physical identity, distinctness proof and markers used by cutover.
These responsibilities have no independent binding that D5g can use. Should D5g keep those contract
members and simplify their implementation, or should it move their ownership into a provider or
source declaration first? D9 currently comes after D5g and still refers to the factory declaring the
source node. D5g is blocked before production edits until that ownership is settled. The baseline
is 350 C# lines for InMemory and 1,283 for JSON, with factories of 111 and 194 lines respectively
and a 215-line JSON locator.

**Ruling (consultant, 2026-12-04).** Ownership moves once, in D9, not twice. Naming, setup, probing, physical
identity, distinctness and cutover markers are the source's responsibilities, and D9 makes the source a full node;
D9 therefore moves them off the factory into the source node's declaration and cuts `IDataStoreFactory` to
`Profile` plus `Create` (it stops extending `IRecordStoreFactory`). D5g shrinks to what does not depend on that
move: rename `JsonRepository` and `JsonIndividualFilesRepository` to `…Store`; fold `JsonIndividualFileLocator`
into the store that uses it; simplify the factory bodies without changing the contract members. Record line counts.
R78 stays open until D9 closes the factory half.

**D5g exploration and intent.** The application intent is unchanged: an application references InMemory or JSON,
calls `AddKoan()`, and uses the Entity operations it already has. There is no new application API, configuration,
decoration, context, or runtime prerequisite. The guarantee is that both primitive stores keep their contracts,
validation, provider behavior and corrective failures while their implementation names and ownership become clearer.

The closest pattern is each store owning its own physical-layout mechanics. `JsonIndividualFileLocator` has one
consumer, `JsonIndividualFilesRepository`; it becomes a private nested `FileLocator` in `JsonIndividualFilesStore`.
The aggregate and individual-file store types and files use `JsonStore` and `JsonIndividualFilesStore`. The
factories remain the current decision owners through D5g and only consolidate repeated source/route resolution;
D9 owns moving those responsibilities to the source node. No new public concept is introduced. This keeps
Entity-facing discovery stable and makes the code's names and ownership legible without adding cognitive branches.

**Docs and code read.** `CLAUDE.md` sets the framework law and `docs/MEMORY.md` the working conventions;
`HANDOFF.md` §0 sets the scope, commit, proof, ledger and stop rules; `BOOTSTRAP.md` sets initiative authority;
`specs/core.md` and `specs/data.md` define adapter and store ownership; this card and `LEDGER.md` contain the D5g
ruling and R78 evidence. Source read: `JsonAdapterFactory`, `InMemoryAdapterFactory`, both JSON store files,
`JsonIndividualFileLocator`, `JsonRoute`, and the JSON file registries. Current JSON README, TECHNICAL and guides
contain no references to the private type names being changed; historical evidence remains as authored.

**Placement and constraints.** No new public type, option or contract is needed. The only type moved is private
`FileLocator`, nested in the partial `JsonIndividualFilesStore` across its store-owned source files. Factory
helpers remain local to their respective factories. The slice leaves routing, store state, DI, application APIs,
and contract ownership where they are; D9 moves the wider source responsibilities once.

## D6 · Capability binding for data; `DataCaps` deleted

**Spec.** data 5.
**Start here.** `src/Koan.Data.Abstractions/Capabilities/DataCaps.cs` (70 files reference it); data-root
inventory §2 (seven tokens with no reader; four operations gated by a token and a cast).
**Deliver.** The capability interfaces of data 5 that do not exist yet, each with its limit members; typed
references on the binding; every pipeline decision reads the binding. On the legacy path the binding reads the
interfaces a repository already implements.
**Delete.** `DataCaps`, data's use of `IDescribesCapabilities`, `IBulkUpsert`, `IBulkDelete`,
`BatchExecutionCapabilities`, and every `Describe` body in the data connectors (a mechanical sweep; a scout
lists them first).
**Not here (vector).** The vector connectors' `Describe` bodies and `VectorCaps` stay: `ScopedVectorRepository`'s
`_canFilter`, `VectorFilterCoordinator` and `Vector.cs` still read them. Vector's V6 replaces those readers and V16
deletes them ([phase-3-vector.md](phase-3-vector.md)).
**Proof.** For each mechanism in data 5, a fallback spec on InMemory with the interface hidden, compared with
the native answer. The docker-free set passes. No `DataCaps` reference remains in `src` or `tests`.
**Watch.** Atproto reads `DataCaps.Write.*` by value (auth brief): it moves to a node dependency on the
binding's conditional write.

## D7 · Data tools

**Spec.** data 6 (Filter walk, Stored body, Index plan, Batching, Revision retry, Serialization, Failure),
data 5 (`IRevisionedWrite`, `IPartialWrite`, `INativeExpiry`).
**Start here.** `src/Koan.Data.Abstractions/Filtering/FilterSplitter.cs`;
`src/Koan.Data.Core/Polymorphism/EntityJsonSerialization.cs`, `Pipeline/TtlPurgeService.cs`.
**Deliver.** `FilterWalker` with `IFilterSpelling<TNode>`; the walker passes each leaf's operand as a typed
value, never as text (Couchbase collects its bound parameters from them); `StoredDocumentWriter`; the index plan on the
variant; the batching tool; the revision retry tool; one serializer options owner with contributed converters.
Failure: the pipeline wraps each store call and classifies through the store's `FailureMap` (C2); commit outcome,
retry and replay dispositions and the public Problem word are derived from the kind in one place, so a
classifier no longer restates them (register R8, R9). Stores on the legacy path keep their classifier until
their rebuild.
Each is proved on InMemory or Json where it can be, and otherwise by a spelling written for the test.
**Delete.** The serializer option construction sites in `Koan.Data.Core` and `Koan.Data.Abstractions`
(connector sites go with their rebuild).
**Proof.** `FilterConvergence` passes through `FilterWalker` with a test spelling that declares only equality:
every other leaf arrives as a residual and the result still matches the reference evaluator. Revision retry
spec: two concurrent conditional writes over a revisioned test store, one wins, the other reports the outcome.
**Split.** One commit per tool is allowed.

## D8 · Mandate specs on every store

**Spec.** data 9.
**Start here.** `tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit`; the "Spec adoption"
sections of the three data inventories; `BASELINE.md`.
**Deliver.** Data's one conformance class, deriving from core's (C7), holding every mandate and capability
spec in data 9 as a test method, with the new `FailureClassification`, `NameLimits` and `ReadYourWrites`. The
kit's separate bases fold into it. Every record store's test project derives it once, in place of the classes
it derives today. `scripts/forge-verify.ps1` runs that one class per store, found by its base type and not by a
file-name suffix.
**Do not** fix a store that fails. The result is the true conformance matrix: record every failure by store and
spec in `BASELINE.md`, as the list phase 3 must clear.
**Proof.** `pwsh scripts/forge-verify.ps1 -All -Plane record -Output json` runs every store; the matrix is in
`BASELINE.md`; every store runs the same method count. A store's failures here are expected and are not a
failure of this task.
**Then.** The consultant reviews phase 2 as a whole against data.md, and the family leads write the phase 3
cards from the revised family pages.

## D9 · The data source as a full node

Data-layer work every family needs before phase 3 fans out (consultant ruling, 2026-12-03; scope lifted from the
appendix of [phase-3-key-value.md](phase-3-key-value.md)). It runs after D5 and before D8 (see **Order**).
**Spec.** data §8; core §3, §5.2, §5.3, §5.4; core §12 decision 4.
**Start here.** `src/Koan.Data.Core/Readiness/DataSourceNodes.cs` (since D3b1 it declares each source node with
`AdapterProfile.Names` from the store's grammar, and a source binding holds that node), `DataSourceRegistry.cs:110`
and `:191`, `src/Koan.Data.Abstractions/Sources/DataSourcePlan.cs:73`, `src/Koan.Core/Nodes/` (`AdapterNode`,
`InitializationTier`, `IInitializationStep`, `ProvisioningGate.cs`: `Allows(graph, consent)` since `966764baf`).
**Deliver.** A store's factory declares its source node with a route, its `IAdapterProbe` and its profile; the
source binding and its storage variants are children of that node, with the status node and family slots register
R68 holds (R26). Data §8's tiers as core initialization steps on the binding and the variant: Validate, Provision,
Verify, each family supplying only its step. The Provision tier asks `ProvisioningGate.Allows(graph, consent)` once,
before any family step runs, so no store can provision around it (R25, by shape). On the primitive path the pipeline
reads the binding's status; stores on the legacy path keep `EnsureReady` inside the bridge.
**Core commit.** Election marks elected nodes required: `Koan:Providers` read once per host; a node shared by pillars
is required when any pillar elects it (R33, the owner). Data's reads at `DataSourceRegistry.cs:110` and `:191` are
deleted. The vector plane's election reads (R63) move with phase 3 vector, not here.
**Delete.** The two `Koan:Providers` reads above.
**Proof.** Through a real `AddKoan()` host on InMemory: a source elected by `Koan:Providers` is required and one not
elected is not; a node shared by two pillars is required when one elects it; a test store's Provision step does not
run when the gate refuses, and the node reports the refusal. `Koan.Core.Tests`, `Koan.Tests.Data.Core` and the
docker-free set pass.
**Order.** After D5, because the pipeline reads the binding's status on the primitive path; before D8, so data's
conformance class proves the tiers and the probe on every store and phase 2's review sees the node. It folds into
no existing task: D4 is operation inputs, D6 capabilities, and neither owns lifecycle.

**Open design questions (D9, 2026-12-04).** The card puts the provisioning gate before the family
step. The existing `ProvisioningGate` contract allows an already-provisioned Production source
to serve without creation consent, with the existence check inside the step.
`IInitializationStep` and `StepVerdict` currently give the graph no way to distinguish "already
present" from "missing, provision if allowed" before the Provision step. Today `AdapterGraph`
runs the declared steps in tier order and stops on Unavailable. JSON also creates the configured
root in `JsonHealthContributor.ProbeSource`, while the individual-file store creates parent
directories from individual record addresses during writes. D9's incidentally mutating probe
cannot become the source-node Reach probe unchanged.

Should D9 introduce a read-only validation result that requests provisioning only for missing
resources, or retain the existence check inside the provision step and gate just the creation
action? For JSON, does the provisioning decision cover the configured source root only, or
also the per-record parent directories? D9 is blocked on this ruling, before Core or Data edits.
