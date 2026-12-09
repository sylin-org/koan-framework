---
type: GUIDE
domain: data
title: "Adapter convergence: phase 3 cards (vector)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the vector family (layer, InMemory, Qdrant, PgVector, then the other eight); paths and counts are as of authoring and must be verified
---

# Phase 3: vector

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md), [specs/data.md](../specs/data.md) and
[specs/vector.md](../specs/vector.md). Phase 2 (D1 to D8) is done, and vector is the last family of phase 3: the
key-value, relational and document cards it reads from have landed. The lane works on branch `adapter/vector` in
its own worktree, one commit per card ("(adapter convergence phase 3, vector N)"). Every card's proof also includes
the acceptance contract in [README.md](../README.md), `forge-verify -DockerFree`, docs-lint and skills-verify.

`V` = `src/Koan.Data.Vector`, `VA` = `src/Koan.Data.Vector.Abstractions`, `SE` = `src/Koan.Data.Vector.SearchEngine`,
`C/<Name>` = `src/Connectors/Data/Vector/<Name>`, `K` = `tests/Suites/Data/VectorAdapterSurface`.

**Tree against the spec (verified 2026-12-03, base `edebecde8`).** Adapter sizes match the spec within five lines
(Chroma 1,579, Milvus 1,503, Qdrant 1,564, Weaviate 1,522, MongoAtlasVector 2,032, PgVector 1,960, RedisVector 1,862,
SqliteVec 1,059, InMemory 590, ElasticSearch 325, OpenSearch 335, search engine 1,872 in 11 files). What changed since
the inventory:
- The HTTP stores and the search engine no longer build an `HttpClient`; they take one from `IHttpClientFactory`
  (`ChromaClient.cs:16`, `MilvusClient.cs:16`, `QdrantClient.cs:15`, `WeaviateClient.cs:15`, `SearchEngineClient.cs:26`).
  Each still runs its own retry loop over its own transient list (R13). The discovery adapters probe through
  `ProbeHttp` with `RetryScope.Never`.
- No vector folder uses `AdapterHttp`, `AdapterNode`, `FailureMap`, `AdapterFailureException`, `CredentialResolver`,
  `Secret`, `ProvisioningGate` or `LocalRoute`. Three declare a grammar: PgVector 63, MongoAtlasVector 120, the search
  engine 220 bytes (`INamingProvider.Names`, D3b1).
- Every name is issued by D3a2's one issuer; vector reaches it through `V/Naming/VectorAdapterNaming.cs` (125 lines)
  from nine repositories and the search engine. D3b2 moves vector names onto storage variants (in progress at
  authoring). By ruling, D3b2 widens R60 rather than adding a bridge: one ambient binding, two setters (the record
  pipeline's guard and `ScopedVectorRepository`), two readers. Its vector removers are V4 (rebuilt stores) and V16
  (the rest). Verify what D3b2 left before V2.

**Rulings (consultant, 2026-12-03, on the questions sent with `b28fb24be`).** (1) The legacy vector repository path
is a listed bridge, created by V4, deleted by V16. (2) R60 widened, as above. (3) D6 leaves the vector `Describe`
bodies and `VectorCaps`; V6 replaces their readers, V16 deletes them. (4) The vector binding is the same
`SourceBinding` type and memo, keyed by Entity plus vector route, with its own source node; the vector parts sit in
the family slot. (5) `VectorConformance` derives core's `AdapterConformance` directly and holds the applicable data
mandates as vector methods; a mandate body that would be written in both kits is lifted to one shared static in the
data kit and called from both, never copied. (6) A pinned failing spec follows D8's rule, unchanged; never a skip.
(7) V1 derives `AdapterConformance` before a store has its node; `ProbeContract` fails, pinned, until the store's
card. (8) Leases in V3; V16 removes them if nothing a vector binding holds is disposable by then, and keeps them only
for a named store that still needs them. (9) V2 reads the one election owner if key-value has landed it. (10) The
record legacy repository path is not V16's to delete.
- `ScopedVectorRepository` is 536 lines; `VectorService` 224. The descriptor folds `[SourceAdapter]` and
  `[DataAdapter]` into `EntityDescriptor.Adapter` (`EntityDescriptor.cs:432`), not `[VectorAdapter]`, which is not an
  `IEntityDeclaration` (`VA/VectorAdapterAttribute.cs:4`).
- Kit: five bases (`VectorAodbConformanceSpecsBase` 28 tests, `VectorAdapterSurfaceSpecsBase` 15,
  `VectorSemanticSpecsBase` 8, `VectorPartitionSpecsBase` 5, `VectorFilterConvergenceSpecsBase` 1). All eleven derive
  the first; InMemory derives three more, SqliteVec four. `IVectorAdapterTestFactory` has two implementers (InMemory,
  SqliteVec); the other nine fixtures are bare `IAsyncLifetime`. `IVectorAdapterCapabilities` has 12 flags (the suite
  README says 10). No vector project derives `AdapterConformance`; seven vector rows remain in
  `Koan.Core.Probe.Tests/DiscoveryProbeContractSpec.cs:34-40` (R21).
- `scripts/forge-verify.ps1:58-63` finds vector conformance by the file suffix `VectorAodbConformanceSpec.cs`. D8 changes
  the record side to "by base type"; V1 does the same for vector.

**Known failures on the base that are this family's.** None in the register: CouchDB's whole-corpus push-down is the
document cards', Postgres document filter convergence and Firebird R57 the relational cards'. One gap: Milvus did not
run at B1 or since (BASELINE); V1 runs it first, and V11 owns what it finds.

| Card | Title | Files (est.) | Needs from phase 2 | Merge point |
|---|---|---|---|---|
| V1 | The vector conformance class, pinned on all eleven | ~25 (split a/b) | D8 | |
| V2 | One election per vector binding | ~10 | D3b2, D4 | |
| V3 | The binding owns its repository, leased | ~6 | V2 | |
| V4 | Contract, values and the vector pipeline; InMemory rebuilt | ~25 | D4, D5, D6, D7 | |
| V5 | Provisioning and visibility | ~10 | V4 | |
| V6 | Filtering: `IFilteredNearest` over `FilterWalker`; widening | ~12 | D7 | |
| V7 | Qdrant | ~16 | V4 to V6 | |
| V8 | PgVector | ~14 | relational's Npgsql connector | after V8 |
| V9 | Search engine onto `AdapterHttp`; ElasticSearch, OpenSearch | ~25 | V8 | group A |
| V10 | Chroma | ~14 | V8 | group A |
| V11 | Milvus | ~15 | V8 | group A |
| V12 | Weaviate | ~15 | V8 | group A |
| V13 | SqliteVec | ~12 | relational's SQLite connector with `OnOpen` | group B |
| V14 | RedisVector | ~12 | key-value's Redis rebuild | group B |
| V15 | MongoAtlasVector | ~13 | document's Mongo client per route | group B |
| V16 | Close: section 10 removed, the vector bridge deleted | ~20 | V9 to V15 | after V16 |

V1 to V8 run one at a time. After V8, groups A and B run as parallel workers, one worktree each; a worker touches
only its adapter's project and test project (V9 also `SE`). The lead merges each after its proof and the
consultant's look.

## Every adapter card (V4, V7 to V15)

Each adapter card delivers the same parts; its own section lists only what differs.

- `IVectorStore<TKey>`, `IVectorSpaceShape` and one `VectorProfile` (vector 2); `ToCanonical` from V1's measured
  `SimilarityConvergence` result (vector 3.2, Open question 1).
- A node (core 5.2): the factory declares `AdapterProfile` (route inputs and discovery candidates, the grammar it
  already announces, timeouts, credential and secret header names), its `IAdapterProbe` and its `FailureMap` from
  native codes (core 5.8). The discovery adapter's probe becomes the node's probe (R21 row, R31). The health
  contributor is deleted in the same commit (R22, R26).
- No default endpoint: the localhost constant goes; an unconfigured store is `NotConfigured` with a correction
  (C4 ruling 1, "Seen, not done").
- The test project derives `VectorConformance` once (V1), which derives core's `AdapterConformance`, so
  `ProbeContract`, `SecretRedaction` and `HostClock` run on the adapter. Its row in `DiscoveryProbeContractSpec` goes.
- **Delete** in each: the `Describe` body and the `VectorCaps` use, the ready set, the tie loop, `Similarity`,
  `ValidateEmbedding`, key hashing, `PhysicalName`, the 1,024 throw, the factory's `Session`-only check, its
  `VectorAdapterNaming` call, any message-text match, the retry loop and transient list.
- **Proof.** `VectorConformance` on the adapter, all green, including the specs V1 pinned failing for it; the
  adapter's whole test project; its Docker suite where named; lines before and after against vector 2's estimate.

## V1 · The vector conformance class, pinned on all eleven

**Spec.** vector 9, 11 step 1; data 9; core 9. **Register.** R3 (vector), R30 (vector), R4 (vector kit).
**Start here.** `K/Koan.Data.VectorAdapterSurface.TestKit` (five bases, `IVectorAdapterTestFactory.cs:14`,
`IVectorAdapterCapabilities.cs:13`, `VectorAodbConformanceFixtures.cs`); `scripts/forge-verify.ps1:58-63`; D8's data class.
**Deliver.** `VectorConformance`, one class deriving core's `AdapterConformance` directly (ruling 5; not data's
class), holding every spec in vector 9 as a method: the five bases folded; new `SimilarityConvergence` (one corpus
per metric against InMemory, within a tolerance), `ScopedIdentity`, `EmbeddingValidation`; data's mandates as
vector methods: `FilterConvergence` over the vector corpus with `DictionaryFilterEvaluator` as oracle,
`ReadYourWrites`, `ConformanceTenancy`, `ManagedFieldNoLeak`, `FailureClassification`, `NameLimits`. Where a
method's body would repeat the data kit's, the body moves to one shared static in the data kit that both call; no
copy. Every store derives the class before it has a node: `ProbeContract` is pinned failing until its card (ruling 7). Every fixture implements `IVectorAdapterTestFactory`; each test project
derives the class once in place of what it derives today. No spec is skipped for a missing capability: the 12
`IVectorAdapterCapabilities` flags go, and a store that lacks an operation fails the spec until its card. The runner
finds the class by base type.
**Do not** fix a store that fails. Record each failure by store and spec in `BASELINE.md`, as the list V4 to V15 clear,
under D8's rule for a pinned failing spec, unchanged (ruling 6); never a skip. Record the measured native score per metric for the six stores of Open
question 1 and the write visibility of Chroma and RedisVector (Open question 2): these are inputs to their cards.
**Delete.** The five bases, `IVectorAdapterCapabilities`, the file-suffix discovery for vector in `forge-verify`.
**Split.** V1a: the kit, InMemory and SqliteVec (docker-free). V1b: the nine Docker projects.
**Proof.** `forge-verify -All -Plane vector -Output json` runs every store with the same method count; the matrix is
in `BASELINE.md`; Milvus runs for the first time since B1. The kit's docker-free stores keep `forge-verify -DockerFree`
at the state D8's rule defines.
**Needs.** D8 (data's class and its rule for pinned failures; `FailureClassification`, `NameLimits`, `ReadYourWrites`).

## V2 · One election per vector binding

**Spec.** vector 8; data 2, 3; core 12 decision 4. **Register.** D3b2 row (per-call election); R33 (the vector site).
**Start here.** `V/VectorService.cs:60-114` (`Resolve`), `:148-180` (`SelectFactory`: `[VectorAdapter]` reflected at
`:156`, `VectorDefaults:DefaultProvider` at `:158`, `Koan:Providers` at `:159`, the source's adapter at `:160`),
`:192-200` (`PreferredRecordProvider`: `[SourceAdapter]` and `[DataAdapter]` reflected again), `:53-54` (`TryGetRepository`
matches the message "No vector adapter"); `V/Composition/VectorSpaceDeclarationCatalog.cs`; D3b1's `SourceBindings`.
**Deliver.** `[VectorAdapter]` becomes an `IEntityDeclaration` folded into the descriptor (`EntityDescriptor.VectorAdapter`),
and the record-provider preference reads `EntityDescriptor.Adapter`. Election runs once per vector binding (ruling 4):
the same `SourceBinding` type and memo as the record plane, keyed by the Entity and its vector route, with the vector
store's own source node; its family slot (D3b1 deviation 6; vector is the slot's first reader) holds the elected
factory, the space plan and the source plan. `Resolve` per operation is one memo lookup: no attribute read, no configuration read, no route
resolution beyond the lookup's. "No vector adapter" is a typed answer, not an exception matched by text. The election
reads `Koan:Providers` through the one owner key-value lands for R33, when it exists; otherwise once per binding.
**Delete.** `SelectFactory`'s per-call reads, `PreferredRecordProvider`, the message match in `TryGetRepository`.
**Proof.** A counter spec, as `SourceBindingSpec`: a second vector operation on the same Entity and partition elects
nothing and reads no attribute; `VectorAdapterResolution.Spec` (6) and `VectorAdapterParticipationSpec` (4) in Data
core; InMemory and SqliteVec vector suites; Axes `VectorDatabaseRoutingSpec`; Tenancy `VectorTenantIsolationSpec`.
**Needs.** D3b2 (vector names on variants), D4 (the operation's binding replaces per-call `RoutedSource.Resolve`, R61).

## V3 · The binding owns its repository, leased

**Spec.** vector 8; core 5.1. **Register.** D3b2 row (throw-at-cap dictionary).
**Start here.** `V/VectorService.cs:21-23` (`Dictionary<CacheKey, Lazy<object>>` under a lock), `:88-91` (throws at
`VectorDefaults:RepositoryEntries`, default 256), `:116-134` (dispose only at host shutdown), `:214-223` (`CacheKey`).
**Deliver.** The vector binding holds its repository; bindings live in a `BoundedMemo` that evicts least recently
used and never throws at its bound. Each operation rents the binding (`BoundedMemo.Rent`), so an evicted repository
is disposed when its last lease ends, never under an operation in flight.
**Delete.** The dictionary, `CacheKey`, the throw, `VectorService`'s own dispose loops.
**Proof.** Spec: with a bound of 2, a third Entity evicts the least recently used; its repository is disposed after
the in-flight operation that holds it completes, not before; the next use binds again. Data core vector specs;
InMemory and SqliteVec suites. The leases serve the nine stores whose clients are disposable until rebuilt; V16
removes them when nothing a vector binding holds is disposable (ruling 8).
**Needs.** V2.

## V4 · Contract, values and the vector pipeline; InMemory rebuilt

**Spec.** vector 2, 3.1, 3.2, 3.4, 5 (search orchestration, similarity, canonical values, batch, storage id,
embedding validation), 6, 8, 11 step 2; data 3, 5, 7.
**Start here.** `V/ScopedVectorRepository.cs` (scope stamp `:357-391`, compile `:392`, guards `:349`, classified
metadata `:484`); `V/Vector.cs` (383); `V/Runtime/VectorMetadataMaterializer.cs`; `VA/IVectorSearchRepository.cs`,
`VectorSpacePlan.cs`, `VectorScope.cs`; `C/InMemory` (6 files, 590 lines).
**Deliver.** `IVectorStore<TKey>`, `IVectorSpaceShape`, `VectorProfile`, `VectorSpace` (the variant's finished value),
`StorageId` (issued in the profile's `IdForm`), `NearestRequest`, `NativeHit`, `StoredVector`. The vector pipeline:
one path from the Entity statics to the store, taking scope values, managed values, guards and the read scope from
D4's operation context and the store's references from the binding; it runs search orchestration, similarity,
canonical values, batch chunking and outcomes (pre-read when `Write` returns null), storage ids and embedding
validation. InMemory rebuilt on it as the reference.
**Bridge (ruling 1).** Creates the legacy vector repository path: the nine stores not yet rebuilt run on
`IVectorSearchRepository` through `ScopedVectorRepository`; it gets no new reader. Record its user count; each
adapter card lowers it, V16 deletes it.
**R60 (ruling 2).** The rebuilt path neither sets nor reads the ambient binding: a store receives `VectorSpace`. This
card removes R60's vector setter and reader for rebuilt stores; the legacy path keeps them until V16.
**Delete.** InMemory's `Describe`, similarity, tie loop and validation; `VectorConfigs` and `VectorConfig` if no reader
is left (spec 8).
**Proof.** `VectorConformance` on InMemory, all green; Data core vector and filtering specs; SqliteVec suite (legacy
path unchanged); Tenancy vector specs; Axes vector specs; InMemory lines 590 to about 150.
**Needs.** D4 (operation context, declared inputs; R60 gone), D5 (the primitive-path shape the vector pipeline
mirrors), D6 (capability references on the binding), D7 (failure wrap and classification, serializer owner).

## V5 · Provisioning and visibility

**Spec.** vector 3.4 (read your writes), 4 (`IVisibilityBarrier`), 5 (provisioning, visibility poll), 7; core 5.1,
5.3, 7; data 8.
**Start here.** The ensure paths: `MilvusRepository.cs:431` and `WeaviateRepository.cs:231` (visibility polls),
`MongoAtlasVectorRepository.cs:465`, `:654` (`AwaitVisible`); each repository's ready set.
**Deliver.** The provision step on the variant: single flight through the memo, `Describe`, `Create` behind
`ProvisioningGate.Allows(graph, ...)`, `Describe`, `Compare`, a verdict held on the variant (a failed verdict not
kept). The validate step (`Describe` and `Compare` when the space exists) and the verify step (the visibility path,
native or barrier, recorded as a fact). `IVisibilityBarrier` with `MakeVisible` and `MaxWait`; the visibility poll
tool. Compose checks the plan's metric against `VectorProfile.Metrics` and its dimensions against `MaxDimensions`.
The factory's `Session`-only check is replaced by the plan's visibility: `Eventual` skips the barrier.
**Proof.** On InMemory: a missing space is created in Development and refused in Production without consent; a
shape mismatch is a corrective verdict; a test store with a barrier passes `ReadYourWrites` with it and fails
without it; an undeclared metric is refused at compose. InMemory and SqliteVec suites.
**Needs.** V4.

## V6 · Filtering: `IFilteredNearest` over `FilterWalker`; widening

**Spec.** vector 3.3, 4; data 4 (filter meaning, receipt), 6 (filter walk), 15.
**Start here.** `V/Querying/VectorFilterCoordinator.cs` (64; residual is an error), `VectorQuery.cs`;
`ScopedVectorRepository.cs:212-238` (scope ANDed into the request filter); Data core `VectorFilterCoordinatorSpecs` (9),
`VectorFilterReaderSpecs` (18), `VectorReaderConvergenceSpecs` (1).
**Deliver.** `IFilteredNearest<TNode>` over data's `IFilterSpelling<TNode>`; the layer walks the filter, pushes what
`FilterSupport` allows, evaluates the residual with `DictionaryFilterEvaluator` on returned metadata and doubles the
candidate count until `Top` survive or `MaxSearchCandidates` is reached; the receipt reports `Approximate` and
`CandidatesConsidered`. Compose fails when a scope predicate beyond the identity is active and the store cannot push
it. `Clear` with a scope goes through the spelling.
The binding's `IFilteredNearest` reference replaces every `VectorCaps` filter read (`ScopedVectorRepository._canFilter`,
`VectorFilterCoordinator`, `Vector.cs`), so `Describe` and `VectorCaps` have no reader left on the rebuilt path
(ruling 3; D6 leaves them; V16 deletes them).
**Delete.** `VectorFilterCoordinator`'s residual-is-error, `VectorFilterUnsupportedException` if no reader is left.
**Proof.** `FilterConvergence` on InMemory with `IFilteredNearest` hidden and with a test spelling that declares
only equality; the receipt spec; Data core filtering specs; SqliteVec suite.
**Needs.** D7 (`FilterWalker`, receipt members).

## V7 · Qdrant

**Spec.** vector 5.1 (Qdrant row), 11 step 4. **Register.** R13 (`QdrantClient.cs:88`), R21 row, R22, R26, R31.
**Start here.** `C/Qdrant` (11 files): `Runtime/QdrantClient.cs` (retry `:68-70`, transient `:88-90`),
`Runtime/QdrantRepository.cs` (`Describe` `:52-58`, batch throw `:750-752`), `QdrantVectorAdapterFactory.cs`
(`Session` check `:50-52`, `"ApiKey"` literal `:65`), `Infrastructure/Constants.cs:33` (localhost), `:40-41` (3 x 50 ms),
`QdrantHealthContributor.cs`, `Discovery/QdrantDiscoveryAdapter.cs`; Data core `QdrantHealthContributorCancellationSpec`.
**Deliver.** The common parts, over the node's bound `AdapterNode.Http` with vector 5.1's `Safe`/`Never` table (collection
`PUT` never retried); the API key as a `Secret` through `CredentialResolver`, its header name in the profile;
`IdForm = Uuid`; `wait=true` as native read-your-writes; its JSON filter as `IFilteredNearest`, with set leaves
meaning any value (data 4; today the first value).
**Proof.** The common proof on the Qdrant Docker suite; `RetryScope` on its calls; `QdrantHealthContributorCancellationSpec`
moves to the node's probe or is deleted with the contributor; lines 1,564 to about 330.

## V8 · PgVector

**Spec.** vector 5.3 (PgVector row), 11 step 5; relational 5 (connection tools).
**Start here.** `C/PgVector` (10 files): the 168-line route and discovery URI build, two quote functions,
`PgVectorVectorAdapterFactory.cs:23` (localhost), `:34` (grammar 63), `:53-55` (`Session`), `PgVectorRepository.cs:50-56`
(`Describe`), `:952-954` (batch throw); `PgVectorHealthContributor.cs`, `Discovery/PgVectorDiscoveryAdapter.cs`.
**Deliver.** The common parts, reading the Npgsql sub-layer's `IRelationalConnector` (its data source per route)
and `Quote`; the missing extension is `MissingDependency`; `Write` returns outcomes from `ON CONFLICT` with the CTE;
its SQL with parameters as `IFilteredNearest`.
**Proof.** The common proof on the PgVector Docker suite; lines 1,960 to about 380. **Merge point** after this card: the
layer and both proof adapters are reviewed before groups A and B start.
**Needs.** The relational card that publishes Npgsql's connector and quoting.

## V9 · Search engine onto `AdapterHttp`; ElasticSearch, OpenSearch

**Spec.** vector 5.2. **Register.** R13 (`SearchEngineClient.cs:132`), R21 rows.
**Start here.** `SE` (11 files): `SearchEngineClient.cs` (143; loop `:97-115`, transient `:132-134`),
`SearchEngineVectorRepository.cs` (764), `SearchEngineFilter.cs` (500), `ISearchEngineVectorDialect.cs` (47),
`SearchEngineConstants.cs:8` (localhost), `:15-16`; `SearchEngineHealthContributorBase.cs`; `C/ElasticSearch`,
`C/OpenSearch` (8 files each; OpenSearch's 6 x 100 ms at `Infrastructure/Constants.cs:28-29`).
**Deliver.** The common parts once in the sub-layer, with the dialect keeping `MapMetricToken`, `WriteIndexDefinition`,
`ValidateEngineMapping`, `WriteKnnSearchBody`; the Lucene DSL as one `IFilteredNearest`; `refresh=true` as native
read-your-writes; `IdForm = Hex(n)`.
**Delete.** `SearchEngineClient`; the dialect's `HttpClientName`, `HealthPath`, `MaxAttempts`, `RetryDelayMilliseconds`;
`SearchEngineHealthContributorBase` and both health contributors and discovery adapters.
**Split.** One commit for the sub-layer with ElasticSearch, one for OpenSearch, if the file count needs it.
**Proof.** The common proof on both Docker suites; the dialect and filter unit specs (5 each); search engine 1,872 to
about 800, each dialect to about 120.

## V10 · Chroma

**Start here.** `C/Chroma` (11 files): `ChromaClient.cs:61-77`, `:94-96`; `ChromaRepository.cs:52-58`, `:808-810`;
`ChromaVectorAdapterFactory.cs:50-52`, `:65`; `Infrastructure/Constants.cs:35`, `:41`, `:44-45`.
**Deliver.** The common parts with vector 5.1's Chroma row; `where` as `IFilteredNearest`, with equality to null
pushed or left residual, never thrown (data 4); the visibility V1 measured: native, or an `IVisibilityBarrier`.
**Proof.** Common proof on the Chroma Docker suite; lines 1,579 to about 350.

## V11 · Milvus

**Start here.** `C/Milvus` (12 files): `MilvusClient.cs:61-64`, `:86-88`, the message-text match in `IsMissing` at `:90-96`;
`MilvusRepository.cs:50-56`, `:431` (load poll), `:788-790`; factory `:49-51`; `Infrastructure/Constants.cs:36`.
**Deliver.** The common parts with vector 5.1's Milvus row (collection, index create and `load` never retried); codes
mapped by `FailureMap`, not message text; the load state as its `IVisibilityBarrier`; JSON-path expression leaves.
Whatever V1 recorded for Milvus's first run is this card's list.
**Proof.** Common proof on the Milvus Docker suite; lines 1,503 to about 380.

## V12 · Weaviate

**Start here.** `C/Weaviate` (12 files): `WeaviateClient.cs:74-76`, `:94-96`; `WeaviateRepository.cs:51-55`, `:231`
(nodes poll), `:718-720`; factory `:60-62`, `:75`; `Infrastructure/Constants.cs:35`.
**Deliver.** The common parts with vector 5.1's Weaviate row (object `POST` and schema `POST` never retried); `v1/nodes`
as its `IVisibilityBarrier`; GraphQL `koanTerms` leaves; `ToCanonical` per vector 3.2.
**Proof.** Common proof on the Weaviate Docker suite; lines 1,522 to about 420.

## V13 · SqliteVec

**Spec.** vector 5.3 (SqliteVec row); core 5.4. **Register.** R18 (SqliteVec row).
**Start here.** `C/SqliteVec` (8 files): `IsMemory`, `Parse`, the memory keeper, the unescaped quote,
`Infrastructure/Constants.cs:18` (`.koan/data/Koan.sqlite` against the working directory); `SqliteVecRepository.cs:75-82`;
factory `:42-44`; Integration `SqliteVecPillarBootstrapSpec` (explicit).
**Deliver.** The common parts, reading the SQLite adapter's `IRelationalConnector` and `Quote` over `LocalRoute`, `vec0`
loaded through `OnOpen`; `BatchAtomic = true`; `Metrics` without DotProduct; filtering through the layer (no
`IFilteredNearest`).
**Proof.** Common proof (docker-free); `SqliteVecReferenceSpecs` (7); lines 1,059 to about 260.
**Needs.** The relational card that publishes SQLite's connector with `OnOpen`.

## V14 · RedisVector

**Spec.** vector 5.3 (RedisVector row). **Register.** R33 (shared Redis node).
**Start here.** `C/RedisVector` (8 files): message-text matches at `RedisVectorRepository.cs:562`, `:617`, `:678-679`,
`:801` and `RedisVectorHealthContributor.cs:27-32`; the delay at `:589`; own route, database lookup, key encoding and
digest; `:1050-1052` (batch throw).
**Deliver.** The common parts, reading `Koan.Redis` `IRedisConnectionProvider` and the shared Redis node (C8); error
replies mapped by `FailureMap`; `StorageId` in place of its own key encoding; the visibility V1 measured.
**Proof.** Common proof on the Redis Docker suite; lines 1,862 to about 480.
**Needs.** The key-value card that rebuilds Redis.

## V15 · MongoAtlasVector

**Spec.** vector 5.3 (MongoAtlasVector row); document 5 (client per route).
**Start here.** `C/MongoAtlasVector` (9 files): `MongoAtlasVectorClientManager.cs` (the copy of `MongoClientManager`),
`MongoAtlasVectorRepository.cs:359` (message match "already exists"), `:465`, `:654` (`AwaitVisible`), `:920-922`; factory
`:26`, `:45-47`, `:66`.
**Deliver.** The common parts, reading the Mongo adapter's client per route; command codes by `FailureMap`; its
barrier delegating to the visibility poll tool; compound and range leaves.
**Proof.** Common proof on the MongoAtlasVector Docker suite; lines 2,032 to about 450.
**Needs.** The document card that publishes Mongo's client per route.

## V16 · Close: section 10 removed, the vector bridge deleted

**Spec.** vector 10, 11 step 7. **Register.** R21 (last vector rows), R22 (vector), R3, R30.
**Deliver and delete.** The legacy vector repository path bridge (ruling 1): `IVectorSearchRepository` as the
adapter contract, `ScopedVectorRepository`, `IDecoratedVectorRepository`; with it R60's last vector setter and
reader (ruling 2). `VectorCaps` and every vector `Describe` (ruling 3), `IOverlayNamingAware`,
`VectorAdapterHealthContributorBase`, `VectorAdapterNaming`, `VectorDefaults:RepositoryEntries` if V3 folded it, the
kit's leftovers; the suite README rewritten. V3's leases go when nothing a vector binding holds is disposable; they
stay only for a store that still needs them, named in the ledger (ruling 8). The record legacy repository path is
not this card's (ruling 10).
**Proof.** No reference to a deleted type in `src` or `tests`; `forge-verify -All -Plane vector` green on every store;
`VectorConformance` method count equal on all eleven; a spec that nothing a vector binding holds is disposable (as
`SourceBindingSpec` for records);
Data core, Tenancy, Axes, both samples' golden paths (GardenCoop C02, SnapVault); the docker-free set.
