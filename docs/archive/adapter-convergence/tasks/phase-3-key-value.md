---
type: GUIDE
domain: data
title: "Adapter convergence: phase 3 cards (key-value)"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-03
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-03
  status: draft
  scope: task cards for the key-value family (the source node, Redis, DynamoDB); paths and counts are as of authoring and must be verified
---

# Phase 3: key-value

Read [BOOTSTRAP.md](../BOOTSTRAP.md), then [specs/core.md](../specs/core.md), [specs/data.md](../specs/data.md) and
[specs/key-value.md](../specs/key-value.md). Phase 2 (D1 to D9) must be done: these cards plan none of its work.
Key-value is the first family of phase 3 (README: key-value, relational, document, vector). One commit per card
("(adapter convergence phase 3, key-value N)"), with its entry in [LEDGER.md](../LEDGER.md). KV1 runs first, in the
main checkout. KV2 and KV3a can then run as parallel workers, one worktree each (BOOTSTRAP "Parallel work"); KV3b
follows KV3a. (K1 to K6 are the cache lane's cards.) Every card's proof also includes the acceptance contract in [README.md](../README.md),
`pwsh scripts/forge-verify.ps1 -DockerFree` and `pwsh scripts/docs-lint.ps1`.

There is no key-value layer (data §1, §14). InMemory and Json, the family's two proof adapters, are rebuilt as
`IDataStore` by D5; the primitive path, capability binding, data tools and the conformance class are D5 to D8;
the source as a full node is D9 (consultant ruling, 2026-12-03; its scope is the appendix below). What remains is
putting InMemory and Json on that node, and the two stores that re-implement `KeyValueStore`.

**Tree against the spec (verified 2026-12-03, before D4).** Redis is 1,244 lines in 11 files, DynamoDB 2,213 in 22,
Json 1,680 in 14, InMemory 393 in 6 (spec: 1,249, 2,238, 1,679, 393). Data source readiness is
`src/Koan.Data.Core/Readiness/DataSourceNodes.cs` (110 lines; the readiness coordinator is gone): the source node
has no route and no probe (R26), and 14 files derive `DataAdapterHealthContributorBase`. `IDataRepository.EnsureReady`
is the legacy provisioning readiness, behind `DataSourcePlan.UsesLegacyProvisioningReadiness`: six stores implement
it (Couchbase, CouchDb, DynamoDb, Mongo, Redis, `RelationalRepositoryBase`), and eleven files in data core, cache and
cutover pass it through or call it (`EntityInterceptorPipeline` and its mutations, `EntityVariantRepository`,
`CachedRepository`, `DataApplicationManifest`, `KoanDataCoreModule`, `EntityOperations`, `TrackedOperations`,
`TransactionCoordinator`, `DefaultRouteTransitionService`). It is part of the legacy repository path bridge: each
rebuild removes one implementation, and the last phase 3 task deletes the member and its callers. No store asks `ProvisioningGate` (R25). Election is read per pillar
(`DataSourceRegistry.cs:110`, `:191`; R33). Redis's connection already comes from `Koan.Redis`
(`IRedisConnectionProvider`, `RedisAdapterFactory.cs:85`); its probe opens a throwaway connection
(`RedisAdapterFactory.cs:42`). Json has no `LocalRoute` (its route is `JsonRoute`); Json and DynamoDB keep
health contributors; Redis and DynamoDB have no failure classifier.

| Card | Title | Files (est.) | Merge point |
|---|---|---|---|
| KV1 | InMemory and Json on the D9 node | ~12 | after KV1 |
| KV2 | Redis rebuilt | ~18 | |
| KV3a | DynamoDB as a node: client, route, provision | ~16 | |
| KV3b | DynamoDB store rebuilt | ~18 | after KV3b |

## KV1 · InMemory and Json on the D9 node

**Spec.** key-value §5, §7, §8; data §8; core §5.4 (`LocalRoute`).
**Start here.** `src/Connectors/Data/Json/Runtime/JsonRoute.cs`, `JsonHealthContributor.cs`,
`JsonAdapterFactory.cs:156`, `Runtime/JsonRepository.cs:348, :355`, `JsonIndividualFilesRepository.cs:203, :315,
:322`; `src/Connectors/Data/InMemory/InMemoryAdapterFactory.cs`.
**Deliver.** InMemory and Json declare their source nodes on D9's seam. InMemory: always reachable, no steps. Json:
its route is `LocalRoute.Of` its default directory (R18); its probe is the directory check; its Provision step,
D9's gated tier, creates the directory and writes `[]`; Validate checks the Aggregate file (array root, unique
ids). Both file commits (`JsonRepository.cs:355`, `JsonIndividualFilesRepository.cs:322`, each a temporary file
then `File.Move`) go through `LocalRoute.Replace`.
**Delete.** `JsonRoute` resolution, `JsonHealthContributor` (R22), Json's other directory-creation sites
(`JsonAdapterFactory.cs:156`, `JsonIndividualFilesRepository.cs:203`, `:315`, `JsonRepository.cs:348`), the two
`File.Move` commits.
**Closes.** R18 (Json), R22 (Json), R26 (InMemory, Json).
**Needs.** D9 (the node seam, the tiers, the gated Provision, core's election owner); D5 (InMemory and Json on
`IDataStore`), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter InMemory -Plane record` and `-Adapter Json -Plane record` exit
`0`. A Json spec through a real `AddKoan()` host: provisioning refused leaves no directory and the node reports the
refusal. Json lines before and after against key-value §2 (about 780).

## KV2 · Redis rebuilt

**Spec.** key-value §2, §5, §6, §8, §10; data §4, §5; core §5.4 (a published driver tool), §5.8.
**Start here.** `src/Connectors/Data/Redis/` (11 files): `Runtime/RedisRepository.cs` (489 lines),
`RedisEntityPlan.cs:189-204` (`RedisKeyLayout`, the prefix hash), `RedisFilter.cs`, `RedisFeatures.cs`,
`RedisAdapterFactory.cs:38-42` (the probe), `RedisHealthContributor.cs`; `src/Koan.Redis/RedisAdapter.cs`,
`Options/RedisOptionsConfigurator.cs:13, :56, :75` (`auto` and `Discover()`).
**Deliver.** `RedisStore<TEntity,TKey>` as in key-value §2: the five primitives over String and Set commands, the
members set inside `Write`, `Remove`, `Scan` and `Clear`; keys-only `Scan` from `SMEMBERS` alone. Capabilities with
their limit members: `IBulkRead` (1,000), `IBulkWrite` and `IBulkRemove` (1,000, outcomes false),
`IInsertOnlyRepository` (`KeyNotExists`), `IRevisionedWrite` (`StringEqual`), `INativeExpiry.WriteExpiring`,
`IFastClear` (`UNLINK`). Key composition `prefix:record:` over the issued key text, the prefix issued under the
node's grammar in hash-tag form (`AdapterProfile.Names`). The connection is `Koan.Redis`'s, held per route; the
store's probe is `RedisAdapter`'s `PING` on it. The Redis node is required when any pillar elects it (core's election owner, from D9).
`Koan.Redis`'s configurator stops discovering: `auto` is resolved by the node at reach (R17). A `FailureMap` over
the StackExchange exception types (R8).
**Delete.** `RedisRepository`, `RedisFilter`, `RedisBatch`, `RedisFeatures`, `RedisEntityPlan` and
`RedisKeyLayout` as naming, the throwaway probe connection, `RedisHealthContributor` (R22), the ambient reads
(11 `EntityContext.Current`, 4 `ManagedFieldWriteScope.Current`), `Describe`.
**Closes.** R17 (Redis), R22 (Redis), R26 (Redis), R33 (Redis, using D9's owner), R8 (Redis map).
**Needs.** D9 (node seam, election owner); D5 (primitives), D6 (`IBulk*`, `INativeExpiry`, `IFastClear` and their limit members), D7 (batching,
revision retry, `FailureMap` wrapping), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter Redis -Plane record` exits `0` (Docker,
`Koan.Data.Connector.Redis.Tests`): every Redis failure in `BASELINE.md`'s D8 matrix cleared, `LargeIdentitySets`
and the `IBulkWrite` and `INativeExpiry` fallback specs passing on both paths. `RedisConformance` derives data's
class once (it derives core's `AdapterConformance` today). The cache lane's Redis suite (merged by then) and the RedisVector
suite still pass (they share `Koan.Redis`). Lines before and after (1,244 to about 400). The legacy path's user
count drops by one.
**Watch.** `Koan.Redis` is shared with `Koan.Cache.Adapter.Redis` (phase 4) and RedisVector (phase 3 vector);
change only its configurator's discovery.

## KV3a · DynamoDB as a node: client, route, provision

**Spec.** key-value §5, §7; core §5.1, §5.3, §5.4, §5.6; data §8.
**Start here.** `src/Connectors/Data/DynamoDb/Runtime/DynamoDbClientManager.cs` (a locked dictionary,
`:5-10`, client at `:63-64`), `DynamoDbConnection.cs:41`, `DynamoDbOptionsConfigurator.cs:31`,
`Runtime/DynamoDbEmulatorAdoption.cs`, `DynamoDbHttpClientFactory.cs`, `DynamoDbTables.cs:16-72`,
`DynamoDbRepository.cs:502-506`, `DynamoDbHealthContributor.cs`, `Initialization/DynamoDbModule.cs:50`;
`src/Connectors/Shared/Aws/`.
**Deliver.** The DynamoDB node: `AmazonDynamoDBClient` from core's per-route `BoundedMemo`, with `Shared/Aws` as its
driver tool and the adapter supplying only `AmazonDynamoDBConfig`. With `auto`, the AWS SDK's own resolution
chain is discovery and is reported as the source (core §5.4); emulator adoption is a route and credential source,
its environment read through the node, not the module. Probe: `ListTables` limit 1. Validate: the key schema is one
HASH `id` of type S. Provision: `CreateTable` PAY_PER_REQUEST and the wait for ACTIVE, as D9's gated step (R25). A wait past the
node's timeout reports "could not" with the reason, and the node rechecks on its schedule; the timeout is not
raised (consultant ruling, 2026-12-03).
The repository stays on the legacy path, reading its client from the memo.
**Delete.** `DynamoDbClientManager`, `DynamoDbConnection` parsing, `DynamoDbHttpClientFactory` (onto `AdapterHttp`
where the SDK accepts a factory; record it if not), `DynamoDbHealthContributor` (R22), the module's environment read.
**Closes.** R22 (DynamoDB), R25 (DynamoDB), R26 (DynamoDB).
**Needs.** D9.
**Proof.** `Koan.Data.Connector.Dynamo.Hermetic.Tests` (46 today; `DynamoDbConnectionSpec` and
`DynamoDbEmulatorAdoptionSpec` move onto the node); `pwsh scripts/forge-verify.ps1 -Adapter DynamoDb -Plane record`
on the emulator (Docker, `AwsEmulatorFixture`). A spec that a refused provision leaves no table.

## KV3b · DynamoDB store rebuilt

**Spec.** key-value §2, §6, §8, §10; data §4, §5, §6.
**Start here.** `src/Connectors/Data/DynamoDb/DynamoDbRepository.cs` (649 lines; keys-only projection at `:346`,
batch at `:559`), `Runtime/DynamoDbBatching.cs`, `DynamoDbFilter.cs`, `DynamoDbFeatures.cs`,
`DynamoDbTableNaming.cs`, `DynamoDbEntityPlan.cs:38`, `DynamoDbItems.cs`, `DynamoDbRecord.cs`.
**Deliver.** `DynamoDbStore<TEntity,TKey>`: the five primitives (`GetItem` consistent, `PutItem`, `DeleteItem`, a
lazy `Scan` with `ExclusiveStartKey` and the identity projection for keys-only, `Clear` counting its batch
deletes). Capabilities: `IBulkRead` (100), `IBulkWrite` and `IBulkRemove` (25, outcomes true),
`IInsertOnlyRepository` (`attribute_not_exists`), `IRevisionedWrite` (the `rev` attribute). The unprocessed-item
retry stays; chunk arithmetic goes to the batching tool. Table names issued under the node's grammar (255
characters of `[A-Za-z0-9_.-]`). A `FailureMap`: `ConditionalCheckFailed`, `ResourceNotFound`, `ResourceInUse`
(R8). Native TTL stays unused (key-value §12).
**Delete.** `DynamoDbRepository`, its nested `Batch`, `DynamoDbFilter`, `DynamoDbFeatures`, `DynamoDbTableNaming`,
the chunking in `DynamoDbBatching`, the `JsonSerializerOptions` at `DynamoDbEntityPlan.cs:38` (the serializer
owner's), the ambient reads (1 `EntityContext.Current`, 6 `ManagedFieldWriteScope.Current`), `Describe`.
**Closes.** R8 (DynamoDB map).
**Needs.** KV3a; D5, D6 (`IBulk*` limits), D7 (batching, revision retry, serializer owner, `FailureMap`), D8.
**Proof.** `pwsh scripts/forge-verify.ps1 -Adapter DynamoDb -Plane record` exits `0` on the emulator: the D8
matrix's DynamoDB failures cleared, `LargeIdentitySets` and the `IBulkWrite` fallback spec passing;
`DynamoDbFilterConvergenceSpec` through `FilterWalker`'s residual path; the hermetic suite (its batch and naming
unit spec rewritten against the issuer and the batching tool, never loosened). Lines before and after (2,213 to
about 650). The legacy path's user count drops by one.

## Appendix · D9 scope, for the data lane

The data source as a full node; data-layer work every family needs before it fans out (consultant ruling,
2026-12-03). Phase 2 closes with it.

**Spec.** data §8; core §3, §5.2, §5.3, §5.4; core §12 decision 4.
**Start here.** `src/Koan.Data.Core/Readiness/DataSourceNodes.cs`, `DataSourceRegistry.cs:110-192`,
`src/Koan.Data.Abstractions/Sources/DataSourcePlan.cs:73`, `src/Koan.Core/Nodes/` (`AdapterNode`,
`InitializationTier`, `IInitializationStep`, `ProvisioningGate.cs:36`).
**Deliver.** A store's factory declares its source node with a route, its `IAdapterProbe` and its profile; the
binding and the variant are children (R26). Data §8's tiers as core initialization steps on the binding and the
variant: Validate, Provision, Verify, with each family supplying only its step. The Provision tier asks
`ProvisioningGate.Allows(graph, consent)` once, before any family step runs, so no store can provision around it
(R25, by shape). On the primitive path the pipeline reads the binding's status; stores on the legacy path keep
`EnsureReady` inside the bridge. **Core commit:** election marks elected nodes required, `Koan:Providers` read once
per host, a node shared by pillars required when any pillar elects it (R33, the owner); data's reads at
`DataSourceRegistry.cs:110`, `:191` are deleted.
**Proof.** Through a real `AddKoan()` host on InMemory: a source elected by `Koan:Providers` is required and one
not elected is not; a node shared by two pillars is required when one elects it; a test store's Provision step does
not run when the gate refuses, and the node reports the refusal. `Koan.Core.Tests`, `Koan.Tests.Data.Core` and the
docker-free set pass.
