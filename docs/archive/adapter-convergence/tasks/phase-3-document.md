---
type: GUIDE
domain: data
title: "Adapter convergence: phase 3 cards (document)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the document family (CouchDB, Couchbase, Mongo); paths and counts are as of authoring and must be verified
---

# Phase 3: document

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md), [specs/data.md](../specs/data.md) and
[specs/document.md](../specs/document.md). Phase 2 (D1 to D9) must be done, and of phase 3 the key-value cards
([phase-3-key-value.md](phase-3-key-value.md)) and the relational cards: document is third (README). One commit
per card ("(adapter convergence phase 3, document N)"), with its entry in [LEDGER.md](../LEDGER.md). X1 and X2 are
the family's two proof adapters and run one after the other; X3 and X4 then rebuild Mongo, in order. X3 may run in
a worker's worktree beside X2 (it touches no store code). Every card's proof also includes the acceptance contract
in [README.md](../README.md), `pwsh scripts/forge-verify.ps1 -DockerFree` and `pwsh scripts/docs-lint.ps1`.

There is no document layer (data §1, §14). Filter walk, stored body, index plan, batching, revision retry and the
failure wrapping are D7's tools; capability binding is D6's; the conformance class is D8's; the source node, the
gated Provision tier and the Verify tier are D9's. A card here writes only an adapter.

**Tree against the spec (verified 2026-12-03, before D4).** C# lines: Mongo 3,969 in 25 files, CouchDB 1,873 in
15, Couchbase 2,265 in 19 (spec: 3,966, 1,878, 2,257). Every removal document §8 names is present. Each adapter
has a health contributor (`MongoHealthContributor.cs:9`, `CouchDbHealthContributor.cs:9`,
`CouchbaseHealthContributor.cs:8`) and a discovery adapter on `ServiceDiscoveryAdapterBase`. CouchDB and Couchbase
configurators call `Discover()` and compare `"auto"` (`CouchDbOptionsConfigurator.cs:27, :48-76`,
`CouchbaseOptionsConfigurator.cs:28, :37-56`); Mongo discovers inside `MongoClientManager.cs:117`. CouchDB builds
its own `HttpClient` (`CouchDbClient.cs:25, :30, :45`). Default credentials: `CouchDb/Infrastructure/Constants.cs:19-20`,
`CouchbaseAdapterFactory.cs:136-138`, `CouchbaseDiscoveryAdapter.cs:57-58`. Only Mongo has a failure classifier
(`MongoFailureClassifier.cs`). No adapter asks `ProvisioningGate`: CouchDB creates its database
(`CouchDbRepository.cs:386-394`), Mongo its collection (`MongoSchema.cs:88`), Couchbase its scope and collection
(`CouchbaseSchema.cs:67, :71`). Ambient reads: 12 `EntityContext.Current` and 7 `ManagedFieldWriteScope.Current`
across the three. Six `new JsonSerializerOptions` sites (one Mongo, one CouchDB, four Couchbase).
`Koan.Core.Probe.Tests` still lists all three (`DiscoveryProbeContractSpec.cs:27, :28, :30`). MongoAtlasVector
holds its own copy of the Mongo client cache (`MongoAtlasVectorClientManager.cs`, 187 lines).

**Known failures on the base.** `CouchDbFilterConvergenceSpec.The_whole_corpus_pushes_down` is X1's. The Postgres
document-layout filter-convergence spec (it shares one table name with `PostgresColumnsFilterConvergenceSpec`) and
Firebird R57 belong to the relational cards; nothing here touches them.

| Card | Title | Files (est.) | Merge point |
|---|---|---|---|
| X1 | CouchDB rebuilt | ~20 | |
| X2 | Couchbase rebuilt | ~24 | after X2 |
| X3 | `Koan.Mongo`: the Mongo client published per route; Mongo as a node | ~16 | |
| X4 | Mongo store rebuilt | ~24 | after X4 |

## X1 · CouchDB rebuilt

**Spec.** document §2, §3.1, §3.2, §5, §6, §8; data §4, §5, §6; core §5.5, §5.6, §5.8.
**Start here.** `src/Connectors/Data/CouchDb/` (15 files): `CouchDbRepository.cs` (677 lines; write at `:289-316`,
`Clear` at `:157-172`, provision at `:386-394`, naming at `:409-460`, batch at `:495`), `Runtime/CouchDbClient.cs`,
`CouchDbQueryCompiler.cs`, `CouchDbEntityPlan.cs`, `CouchDbFeatures.cs`, `CouchDbClientManager.cs`,
`CouchDbOptionsConfigurator.cs`, `Discovery/CouchDbDiscoveryAdapter.cs`.
**Deliver.** `CouchDbStore<TEntity,TKey>`: the five primitives (document §2.1); `IBulkRead` (`_all_docs`, no
limit), `IBulkWrite` and `IBulkRemove` (`_bulk_docs`, outcomes true), `IInsertOnlyRepository` (PUT without
`_rev`), `IRevisionedWrite` (`_rev`), the conditional interfaces through D7's revision retry. Its
`IFilterSpelling<JsonNode>` with the operators of document §3.1 (no `HasContains`, no collection `Exists`). Its
`StoreProfile`: managed values under `koan`, `_` reserved. The node: route from discovery folded into its probe
(GET `_up`, R31), every call through `AdapterHttp` (`_find` and `_all_docs` `Safe`, writes `Never`; R20),
credentials through `CredentialResolver` with no default (`COUCHDB_USER`, `COUCHDB_PASSWORD`). Provision is PUT
database (412 accepted) as D9's gated step (R25). A `FailureMap` over status and `error` (409, 412, 404; R8). Sorts:
the whole sort pushes when it is `_id`, otherwise none (document §10 question 1).
**Known failure.** `The_whole_corpus_pushes_down` fails today because the outbox sweeper's unbounded
`KoanOutboxEntry` read is finished in memory. Measure it after the rebuild and record which read falls back and
why. If the only fallback is a non-`_id` sort, CouchDB implements `IIndexStore` with Mango `_index` for declared
indexes and the sort pushes. The spec is not loosened and the kit is not changed; if neither closes it, BLOCKED.
**Delete.** `CouchDbRepository`, its nested `Batch`, `CouchDbQueryCompiler` as a walker, `CouchDbEntityPlan` (and
its `JsonSerializerOptions`), `CouchDbFeatures`, `CouchDbClientManager`, `CouchDbClient`'s handler and clients,
`CouchDbDiscoveryAdapter`, the configurator's `Discover()` and `"auto"` checks (R17), `CouchDbHealthContributor`
(R22), the default credentials, the ambient reads, `Describe`; the CouchDB row and project reference in
`Koan.Core.Probe.Tests` (R21).
**Closes.** R8, R17, R20, R21, R22, R25, R26, R31 (CouchDB rows).
**Needs.** D9 (node, gated Provision tier); D5, D6, D7 (`FilterWalker`, `StoredDocumentWriter`, batching, revision
retry, serializer owner, `FailureMap` wrapping), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter CouchDb -Plane record` exits `0` (Docker,
`Koan.Data.Connector.CouchDb.Tests`, today 28 of 29): every CouchDB failure in D8's `BASELINE.md` matrix cleared,
the whole-corpus spec included. The project derives data's conformance class once, so `AdapterConformance`'s probe
rule runs there. `Koan.Core.Probe.Tests` passes without the row. Lines before and after (1,873 to about 550). The
legacy path's user count drops by one.

## X2 · Couchbase rebuilt

**Spec.** document §2, §3, §5, §6, §8; data §4, §5, §6; core §5.6, §5.7, §5.8.
**Start here.** `src/Connectors/Data/Couchbase/` (19 files): `Runtime/CouchbaseRepository.cs` (439 lines; batch at
`:402`), `CouchbaseDocumentPlan.cs` (long-key hash at `:124-127`, expiry filtered at `:159, :168`),
`CouchbaseQueryCompiler.cs`, `CouchbaseResourcePool.cs`, `CouchbaseSchema.cs`, `CouchbaseFeatures.cs`,
`CouchbaseAdapterFactory.cs` (credentials `:136-138`, sanitizing `:188`), `Discovery/CouchbaseDiscoveryAdapter.cs`.
**Deliver.** `CouchbaseStore<TEntity,TKey>`: KV primitives, `Scan` as `SELECT RAW`; `IInsertOnlyRepository`
(`InsertAsync`), `IRevisionedWrite` (CAS), the conditional interfaces through the revision retry,
`INativeExpiry.WriteExpiring` (document expiry), `IIndexStore` (GSI, unique), `IFastCount` (`COUNT(1)`). No
`IBulkRead` or bulk write: the pipeline fans out. Its `IFilterSpelling` over N1QL text with values bound as
parameters from the typed leaf values D7's walker passes (no layer change), `ORDER BY` ending on
`META(doc).id`, RequestPlus. `StoreProfile`: largest key 250 bytes (the pipeline
issues longer keys). Collection and scope names issued under the node's grammar, allowed characters included, so
the adapter's own sanitizing goes (R58). The node: cluster connect and WaitUntilReady from core's per-route memo,
probe `PingAsync` with discovery folded in (R31), credentials through `CredentialResolver`, no default (R20).
Provision: scope, collection and primary index as D9's gated step; Verify: GSI definitions against the index plan.
A `FailureMap` over the SDK exception types (R8).
**Delete.** `CouchbaseRepository`, `CouchbaseBatch`, `CouchbaseQueryCompiler` as a walker, `CouchbaseDocumentPlan`
(its `koan:` key hash and expiry filter), `CouchbaseResourcePool` as a cache, `CouchbaseFeatures`,
`CouchbaseDiscoveryAdapter`, the configurator's `Discover()` and `"auto"` checks (R17), `CouchbaseHealthContributor`
(R22), both copies of the default credentials, the four `JsonSerializerOptions` sites, the ambient reads (9 and 3),
`Describe`; the Couchbase row in `Koan.Core.Probe.Tests` (R21).
**Closes.** R8, R17, R20, R21, R22, R26, R31, R58 (Couchbase rows).
**Needs.** X1 merged; D9; D5, D6 (`INativeExpiry`, `IIndexStore`, `IFastCount`), D7 (walker, index plan, revision
retry), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter Couchbase -Plane record` exits `0` (Docker,
`Koan.Data.Connector.Couchbase.Tests`, `CouchbaseFixture`), the D8 matrix's Couchbase failures cleared,
`CouchbaseFilterConvergenceSpec` and `CouchbaseSortPushdownSpec` green, the `INativeExpiry` fallback spec on both
paths, `NameLimits` over a 251-byte collection name. `Koan.Core.Probe.Tests` passes. Lines before and after (2,265
to about 885). The legacy path's user count drops by one.

## X3 · `Koan.Mongo`: the Mongo client published per route; Mongo as a node

**Spec.** document §5 (client per route, published for a paired store); data §14 (vector 6); core §5.1, §5.4.
**Start here.** `src/Connectors/Data/Mongo/Runtime/MongoClientManager.cs` (151 lines, discovery at `:117`),
`MongoOptionsConfigurator.cs:34`, `Discovery/MongoDiscoveryAdapter.cs`, `MongoHealthContributor.cs`,
`Initialization/MongoModule.cs`; `src/Koan.Redis/` as the shape to follow.
**Deliver.** `src/Koan.Mongo`, a driver package shaped like `Koan.Redis` (a new packable project; its version is never
hand-edited): the Mongo node, its route (`mongodb://`
parsing for store identity), `MongoClient` construction held per route in core's `BoundedMemo` with leases, the
probe (`ping`) with discovery folded in (R31). The connector reads its client from it; the repository stays on the
legacy path until X4. MongoAtlasVector is not moved here: its vector card reads this package and deletes
`MongoAtlasVectorClientManager`.
**Delete.** `MongoClientManager`, `MongoDiscoveryAdapter`, the configurator's `auto` handling (R17),
`MongoHealthContributor` (R22); the Mongo row in `Koan.Core.Probe.Tests` (R21), with the node's probe proved by
`AdapterConformance` in the Mongo test project.
**Closes.** R17, R21, R22, R26, R31 (Mongo rows).
**Needs.** D9; D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter Mongo -Plane record` exits with the D8 matrix's Mongo result
unchanged (Docker, `Koan.Data.Connector.Mongo.Tests`, `MongoFixture`; `MongoDatabaseRoutingSpec` green).
`Koan.Core.Probe.Tests` passes. The vector Mongo Atlas suite still passes.

## X4 · Mongo store rebuilt

**Spec.** document §2, §3, §6, §8, §10; data §4, §5, §6; core §5.8.
**Start here.** `src/Connectors/Data/Mongo/`: `MongoRepository.cs` (603 lines; write at `:500-536`, bulk read at
`:122-134`), `MongoRepository.Lexical.cs`, `MongoRepository.Aggregates.cs`, `Runtime/MongoEntityPlan.cs`,
`MongoQueryCompiler.cs`, `MongoSchema.cs` (index read-back at `:186-215, :321`), `MongoBatch.cs`, `MongoFeatures.cs`,
`MongoFailureClassifier.cs`, `MongoAdapterFactory.cs:211-223`.
**Deliver.** `MongoStore<TEntity,TKey>`: the five primitives; `IBulkRead` (1,000), `IBulkWrite` and `IBulkRemove`
(one ordered `BulkWrite`, outcomes false), the conditional interfaces natively (one guarded call),
`IInsertOnlyRepository` (`$setOnInsert`), `IPartialWrite` (`$set`), `INativeExpiry` (TTL index), `IIndexStore`
(single, compound, unique, TTL, text), `IFastCount`, and the native operations `$group`, `$text`, `$lookup`. Its
`IFilterSpelling<BsonDocument>` (document §3.1) and BSON value mapping after the stored body. Index DDL from D7's
plan; Verify compares `listIndexes` with it. Provision creates the collection as D9's gated step. A `FailureMap`
(server category and 11000; R8). `IgnoreCase` stays residual; transactions stay out (document §10).
**Delete.** `MongoRepository` and its partials as a repository, `MongoEntityPlan` (and its `JsonSerializerOptions`),
`MongoQueryCompiler` as a walker, `MongoBatch`, `MongoFeatures`, `MongoFailureClassifier`, the schema memos, the
unused `IClientSessionHandle` parameters, the ambient reads (2 and 2), `Describe`.
**Closes.** R8 (Mongo).
**Needs.** X3; D5, D6 (`IPartialWrite`, `INativeExpiry`, `IIndexStore`), D7 (walker, stored body, index plan,
serializer owner, `FailureMap` wrapping), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter Mongo -Plane record` exits `0` (159 specs today, all mandate and
capability methods now), `MongoFilterConvergenceSpec`, `MongoSortPushdownSpec` and `MongoUniqueIndexTenancySpec`
(as a method of data's class) green, every native mechanism equal to its framework path with the interface hidden.
Lines before and after (3,969 to about 1,850). The legacy path's user count drops by one.
