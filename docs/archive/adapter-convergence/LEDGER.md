---
type: GUIDE
domain: architecture
title: "Adapter convergence: ledger"
audience: [ai-agents, maintainers]
status: archived
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: progress record; phase 5 implemented, whole-tree proof of the rebuilt read path owed to C2
---

# Ledger

The one authoritative record of progress. If this file and your recollection disagree, this file is right.
Update it in the same commit as the work it describes, or immediately after recording BLOCKED.

## RESUME HERE

> **Status: Closed (2026-12-09).** Nothing to resume. The closing entry is "Phase 5 (C2): certification and close" at the end of this file; what stays deferred is in [deferred capabilities](../../engineering/deferred-capabilities.md) sections 9 and 10. Nothing was pushed: owner decision `O1` is open.

## Status

| # | Task | State | Commit | Proof |
|---|---|---|---|---|
| B1 | Baseline results and adapter sizes | Done | child of `84db11d36` | [BASELINE.md](BASELINE.md): 24 of 25 targets green, Milvus not run |
| C1 | `BoundedMemo` | Done | `84db11d36` | build, 14 memo specs, Data core, forge docker-free, docs, skills |
| C2 | Failure kinds, `Secret`, `CredentialResolver` | Done | child of `d4e2f5fb6` | build, 37 new core specs (428/428), Data core, AI unit, web and connectors, InMemory, Json, Sqlite, forge docker-free, docs, skills |
| C3 | `AdapterHttp` | Done | child of `ca894ee68` | build, 462/462 core (34 new), AI unit 404, AI web, connectors Anthropic, Gemini, OpenAI, docs, skills |
| C4 | Probe, `auto`, `LocalRoute`, clients per route | Done | child of `d93c3631a` | build, 490/490 core (28 new), probe contract on 21 adapters, Data core, Local storage, Sqlite cache, AI unit, LlamaCpp, Redis/RabbitMQ/Firebird on Docker, forge docker-free and Redis, docs, skills |
| C5 | Node graph and initialization pipeline | Done | C5a: `b9fa1f7c0`; C5b: its child | C5a, C5b: see the entries |
| C6 | `CapabilityBinding`, `AdapterWorker`, `RetrySchedule` | Done | child of `3bfa60014` | build, 507/507 core (11 new), Data core, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Web, AI unit, LlamaCpp, forge docker-free, docs, skills |
| C7 | Core conformance class | Done | child of `fe3cec6a3` | build, kit meta-suite 21 (5 new), core 507, probe list 22, Data core, InMemory, Json, Sqlite, SqliteVec, AI unit, forge docker-free, docs, skills |
| C8 | Core proved on Redis and the OpenAI-compatible sub-layer | Done | child of `55ea2444e` | build, core conformance on Redis and llama.cpp (3 + 3), core 508, kit 21, probe list 20, Data core, AI unit, LlamaCpp, Redis on Docker, forge Redis and docker-free, docs, skills |
| D1 | Entity descriptor with the member table | Done | D1a: child of `c70e6d139`; D1b: child of `bbb40f90c` | D1a: build, aot-lint, equality 6/6, core 508, Data core 1007, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, forge docker-free, docs, skills. D1b: build, aot-lint, core 508, Data core 1012 (boot spec, equality 10), same connectors, Web Sqlite, forge docker-free, docs, skills |
| D2 | Per-type caches folded into the descriptor | Done | D2a: `b8c42d487`; D2b1: `0c4099771`; D2b2a: `0d452d3ec`; D2b2b: `4cbec7320`; D2b3: `e7137b5c7`; D2c1: `e6467a98b`; D2c2: child of `e6467a98b` | D2b2b: build, aot-lint, core 508, AI unit 404, Data core 1016 (equality 18), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, Web.Admin 37, Classification 72, Identity 170, Identity Sqlite 29, Vector InMemory 50, Mongo 159, Couchbase 26, Redis 21, CouchDb (the C4 failure, same at HEAD), forge docker-free, docs, skills. D2a: build, aot-lint, core 508, Data core 1011 (equality 13), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Mongo, Couchbase, CouchDb (one failure, same at HEAD), forge docker-free, docs, skills. D2b1: build, aot-lint, core 508, Data core 1013 (equality 15), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, forge docker-free, docs, skills. D2b2a: build, aot-lint, core 508, Data core 1014 (equality 16), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, Web.Admin 37, Classification 72, Identity 170, Identity Sqlite 29, Vector InMemory 50, Mongo 159, Couchbase 26, Redis 21, CouchDb (the C4 failure, same at HEAD), forge docker-free, docs, skills. D2b3: build, aot-lint, core 508, AI unit 404, Data core 1017 (equality 19), SoftDelete 16, Tenancy 107, Web.Extensions 186, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, Web.Admin 37, Classification 72, Identity 170, Identity Sqlite 29, Vector InMemory 50, Mongo 159, Couchbase 26, Redis 21, CouchDb (the C4 failure, same at HEAD), forge docker-free, docs, skills. D2c1: build, aot-lint, core 508, Cache.Topology 149, Data core 1017, SoftDelete 16, Tenancy 107, Web.Extensions 186, AI unit 404, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, Web.Admin 37, Classification 72, Identity 170, Identity Sqlite 29, Vector InMemory 50, Mongo 159, Couchbase 26, Redis 21, CouchDb (the C4 failure, known), forge docker-free, docs, skills. D2c2: build, aot-lint, core 508, Cache.Topology 149, Data core 1021, SoftDelete 16, Tenancy 107, Web.Extensions 186, Web.WellKnown 377, AI unit 404, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational, Web Sqlite, Canon 56, MCP 180, Web.Admin 37, Classification 74, Identity 170, Identity Sqlite 29, Vector InMemory 50, Mongo 159, Couchbase 26, Redis 21, CouchDb (the C4 failure, known), forge docker-free, docs, skills |
| D3 | Source binding and variant; issued names | Done | D3c: `12fe04bce`, D3a1: `1d92b9cb6`, D3a2: `4c0fcd171`, D3b1: `edebecde8`, D3b2: `a444c5759` (all reviewed) | D3b2: build, aot-lint, core 537, Data core 1039 (10 new), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational 386, Web Sqlite, Cutover, DuckDb, Axes, Mongo, Couchbase, Redis, Postgres, Cockroach, MySql, SqlServer, nine vector suites (Milvus skipped), CouchDb and Firebird (known), forge docker-free, docs, skills. D3b1: build, aot-lint, core 537, Data core 1032 (6 new), InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational 386, Web Sqlite, Cutover, DuckDb, Axes, Mongo, Couchbase, Redis, Cockroach, MySql, SqlServer, four vector Docker suites, CouchDb, Postgres and Firebird (known), forge docker-free, docs, skills. D3a2: build, aot-lint, core 530, Data core 1029, the hermetic set, Web.Admin, Cutover, Cache.Topology, Classification, Mongo, Couchbase, Redis, Cockroach, MySql, SqlServer, Axes, six vector Docker suites, CouchDb, Postgres and Firebird (known), forge docker-free, docs, skills. D3a1: build, aot-lint, core 530 (Async guard: known, fixed by `579d71da5`), Data core 1024, the hermetic set, Storage.Core, Mongo, Couchbase, Redis, Cockroach, MySql, SqlServer, Axes, five vector Docker suites, CouchDb and Postgres (known), Firebird (predates D3c), forge docker-free, docs, skills. D3c: build, aot-lint, core 520, Data core 1022, InMemory, Json, Sqlite, SqliteVec, Dynamo hermetic, Relational 386, Web Sqlite, Vector InMemory, Web.Admin, Cutover, Cache.Topology, Classification, DuckDb, Mongo, Couchbase, Redis, CouchDb and Postgres (known), forge docker-free, docs, skills |
| D4 | Operation context; contributors declare inputs | Done | D4e: child of `35e232849`; D4a: child of `16137b789`; D4d: child of `2b67e627b`; D4b: child of `d572b0d8c` | D4e: build, aot-lint, core 567, Data core 1018, SoftDelete 17 (+1 spec), Media core 625 and web 15, Storage core 77 and Local 148, Web.Admin 37, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, WellKnown 377, Tenancy 107, Cutover 18, DuckDb 92, Mongo 158, Redis 21, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28, Postgres 77/78 (R74), CouchDb 28/29 and Firebird 23/27 known, forge docker-free 5/5, docs (0 errors), skills; D4d: build, aot-lint, core 567, Data core 1018, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, WellKnown 377, Tenancy 107, Cutover 18, Storage core 77 and Local 148, DuckDb 92, Mongo 158, Redis 21, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28, Postgres 77/78 (the known filter flake: a table a past run left in the shared container, R70 rerun alike), CouchDb 28/29 and Firebird 23/27 known, forge docker-free 5/5, docs (0 errors), skills; D4b: build, aot-lint, core 559, Data core 1016, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, Cutover 18, DuckDb 92, Axes 22, Vector InMemory 50, Tenancy 107, Tenancy web 16, Analytics 47, SoftDelete 16, Cache Topology 162, Cache web 22, Classification 74, Media core 625 and web 15, Storage core 77 and Local 148, Mcp conformance 180, Web WellKnown 377, Web Extensions 186; Docker: Mongo 158, Redis 21, Postgres 78, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28 (the record connectors rerun on the kit's shard fix), CouchDb and Firebird (known), nine vector suites (Milvus skipped); forge docker-free, docs, skills; D4a: build, aot-lint, core 549, Data core 1042 (3 new), InMemory, Json, Sqlite 340, SqliteVec, Dynamo hermetic, Relational 386, Web Sqlite, Cutover, DuckDb, Axes, Vector InMemory, Tenancy 107, Analytics 47, Mongo 159 and Couchbase 26 (rerun alone, R70), Redis, Cockroach, MySql, SqlServer, nine vector suites (PgVector and MongoAtlasVector rerun alone, R70; Milvus skipped), CouchDb, Postgres and Firebird (known), forge docker-free, docs, skills |
| D5 | Five primitives and the pipeline's primitive path | Done | D5a: `cd1e4176f`; D5b: child of `dc18bb953`; D5c1: child of `10a6c6bbc`; D5c2: child of `2251a5468`; D5e: `e3f144520`; D5g: `244ccc34f` | D5g: build 0 warnings/errors; Json 48, InMemory 62, Cutover 18; physical tracked C# lines InMemory 350→353, Json 1,283→1,278 (factories 111→114 and 194→184; folded locator 215→220). D5e: build, Data core 1023, InMemory 62, Json 48, SQLite 340, Relational 386, Forge Json record 6/6; all Json connector C# source is 1507 to 1283 lines, including the two repositories' 777 to 378. Data Core is one test lower because the deleted test exercised the removed KeyValueStore implementation; cross-scope rejection is now exercised through real bindings by Json and InMemory managed-field isolation specs, and alias write exclusion by Json canonical-file specs. D5c2: build, Data core 1024, InMemory 62, Forge InMemory record 6/6, Json 45, SQLite 340, Relational 386, plus the affected consumer suites below. D5c1: build 0 errors, Cache Topology 162, Data core 1023, SoftDelete 17, InMemory 59, Json 45; D5b: build, Data core 1023, InMemory 59, Json 45 (light proof under the quota freeze); D5a: build, aot-lint, core 567, Data core 1023 (+5), Tenancy 107, Axes 22, SoftDelete 17, WellKnown 377, Cutover 18, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, DuckDb 92, Mongo 158, Redis 21, Postgres 78 (the rest of the Docker matrix stopped under the new proof policy) |
| D6 | Capability binding for data; `DataCaps` deleted | Done | Core: `b8e682b`; Testing: `455c39634`; Data: child of `455c39634` | `dotnet build Koan.sln` (0 warnings/errors), Core 591, Data core 1,036 (+3 in `CapabilityFallbackParitySpec`), InMemory 62, Json 51, DuckDb 92, Relational 386, Sqlite 339/340 (`SqliteSequenceHeadSpec` rerun 10/10), Cutover 18, SoftDelete 17, Cache Topology 163, Tenancy 107, Web.WellKnown 377/378 (1 Unix skip), Web.Extensions 186, Web.Auth.Atproto 179/180 (1 live skip), MCP Conformance 180, Jobs 177/185 (sequential, 8 skipped), Identity 170, Storage Catalogue 59, Vector InMemory 50, Dynamo Hermetic 46, EntityLanguage 28, Testing 25/28 (3 skipped), Integration.Bootstrap 25, Web.OpenApi 23/25 (2 skipped), Web.{InMemory 140/148, Json 68/71, Sqlite 118}, `docs-lint.ps1` 0 errors, `rg "\bDataCaps\b" src tests` 0 matches |
| D7 | Data tools | Done | child of `e9767e52c` | `dotnet build Koan.sln` (0 warnings/errors), Data core 1,043 (+7 in `DataToolsSpec`), Core 591, Relational 386, Sqlite 340, Web.WellKnown 377/378 (1 Unix skip), Web.Extensions 186, MCP Conformance 180, Cache Topology 163, Web.InMemory 140/148 (8 skipped), Tenancy 107, Web.Json 68/71 (3 skipped), InMemory 62, Json 51, Cutover 18, SoftDelete 17, `docs-lint.ps1` 0 errors, `rg "new JsonSerializerOptions"` matches only `EntityJsonSerialization.cs` |
| D8 | Mandate specs on every store | Done | Testing: `c0818594f`; D8 code: `3d9c46b1d`; 14-store matrix: child of `3d9c46b1d` | build (0 errors); Testing 28/31; Data core filtered 151/151 + Sqlite unique migration 1/1; all 14 record stores discover 27 methods; full live 14-store run (0 skips): Sqlite 27/27, InMemory/Mongo/Postgres 25/27, Cockroach/DynamoDb 24/27, DuckDb/Redis/SqlServer 23/27, Json 22/27, Couchbase/CouchDb/MySql 20/27, Firebird 14/5/8 unexecuted (`HostClock` hung > 420s) ([BASELINE.md §4](BASELINE.md#4-phase-2-conformance-matrix-d8)) |
| D9 | The data source as a full node (route, probe, the data §8 tiers; election's "required", core commit) | Done | Core: `e2c972891`; Data: child of `e2c972891` | build (0 errors), core 591, Data core 1033 (+8), InMemory 62, Json 51, Cutover 18, Relational 386, Sqlite 340, Cache Topology 163, Storage Catalogue 59, docs-lint 0 errors |
| KV1 | InMemory and Json on the D9 node | Done | Testing: `7e4224210`; KV1: `6e8a60a95` | build (0 errors); `forge-verify -Adapter InMemory -Plane record` **27/27 GREEN** (`2.40s`); `forge-verify -Adapter Json -Plane record` **27/27 GREEN** (`4.20s`); `forge-verify -DockerFree -Plane record` (`InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27); `InMemory.Tests` 86/86; `Json.Tests` 75/75; `Web.AdapterSurface.Json.Tests` 68/71 (3 skipped); `Data.Core` 1,043/1,043; `docs-lint.ps1` 0 errors; tracked C# LOC: InMemory 5 files / 423 lines, Json 13 files / 1,485 lines |
| KV2 | Redis rebuilt onto `IDataStore` and D9 node | Done | `92529fd8e` | build (0 errors); `forge-verify -Adapter Redis -Plane record -Tier verify` **27/27 GREEN** (`14.10s`); `forge-verify -Adapter Redis -Plane record -Tier scale` **3/3 GREEN** (`173.00s`); `Connector.Redis.Tests` non-scale 39/39 (`RedisTtlSpec` 2/2); `Cache.Adapter.Redis.Tests` 23/24 (1 skipped, `HostClock` passing); `Communication.Connector.Redis.Tests` 7/53 (46 skipped); `RedisVector.Tests` 28/28; `Web.AdapterSurface.Redis.Tests` 53/71 (18 skipped); `Data.Core` filtered (`CapabilityFallbackParity\|ParentCascadesAndTtl`) 6/6; `forge-verify -DockerFree -Plane record` (`InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27); `docs-lint.ps1` 0 errors; tracked C# LOC in `src/Connectors/Data/Redis`: 11 files / 1,235 lines → 8 files / 1,179 lines |
| KV3a | DynamoDB as a node (client, route, provision) | Done | `31b7c3c58` | build (0 errors); `Dynamo.Hermetic.Tests` **50/50**; `S3.Tests` (`S3EmulatorAdoption\|PrivateRootTrust`) **23/23**; `DynamoDbTableReadinessSpec` **3/3** (incl. Production refused provision); `forge-verify -Adapter DynamoDb -Plane record -Tier verify` **25/27** (`ProbeContract`/`HostClock`/`SecretRedaction` pass; 2 KV3b store failures remain); `forge-verify -DockerFree -Plane record` (`InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27); `docs-lint.ps1` 0 errors; tracked C# LOC: `DynamoDb` 22 files / 2,210 lines → 20 files / 2,270 lines, `Shared/Aws` 2 files / 195 lines → 3 files / 342 lines |
| KV3b | DynamoDB store rebuilt onto `IDataStore` and `FailureMap` | Done | child of `31b7c3c58` | build (0 errors); `Dynamo.Hermetic.Tests` **50/50**; `forge-verify -Adapter DynamoDb -Plane record -Tier verify` **27/27 GREEN** (`228.30s`); `Connector.DynamoDb.Tests` non-scale **54/58** (4 conditional AI/Cache skips, 0 failed); `forge-verify -Adapter DynamoDb -Plane record -Tier scale` **3/3 GREEN** (`524.50s`); `forge-verify -DockerFree -Plane record` (`InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27); `docs-lint.ps1` 0 errors; tracked C# LOC in `src/Connectors/Data/DynamoDb`: 22 files / 2,210 lines → 15 files / 1,879 lines |

| RL0 | Relational conformance class; every relational project derives it | Done | `8ae1800a6` | build (0 errors); `Koan.Data.Relational.Tests` **386/386**; all 7 relational suites discover **36** conformance methods (`33` verify + `3` scale); `forge-verify -DockerFree -Plane record -Tier verify`: `InMemory` 27/27 (`2.6s`), `Json` 27/27 (`5.1s`), `Sqlite` 29/33 (`9.2s`), `DuckDb` 27/33 (`118.9s`); sequential Docker verify (`33` methods each): `Cockroach` 27/33 (`16s`), `Postgres` 25/33 (`81s`), `SqlServer` 25/33 (`33s`), `MySql` 21/33 (`83s`), `Firebird` 20/33 (`96s`) ([BASELINE.md §5](BASELINE.md#5-phase-3-relational-conformance-baseline-rl0)); `docs-lint.ps1` 0 errors |
| RL1 | Provider type and one dialect (`IRelationalDialect` + capabilities) | Done | `74df3d8ed` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 RL1 hits (1 pre-existing D6 hit `DataCapabilities.cs:148`); `Relational.Tests` **383/383** (-3 deleted obsolete `MaximumInListMembers`/`PrefersSetParameters` tests); `Data.Core` `Naming\|Setup` 69/69; `forge-verify -DockerFree -Plane record -Tier verify`: `InMemory` **27/27** (`2.7s`), `Json` **27/27** (`5.3s`), `Sqlite` 29/33 (`10.0s`), `DuckDb` 27/33 (`118.8s`); connector Docker-free unit specs (`SqlitePrefixRange\|SqliteReplacementArchitecture` 15/15, `SqliteLargeIdentitySet` 2/2, `DuckDb` 20/20, `Cockroach` 2/2, `Postgres` 1/1, `SqlServer` 11/11, `MySql` 5/5, `Firebird` 4/4); sequential Docker verify (`33` methods each, 0 new failures vs RL0): `Postgres` 25/33 (`81s`), `Cockroach` 27/33 (`15s`), `SqlServer` 25/33 (`32s`), `MySql` 21/33 (`82s`), `Firebird` 20/33 (`90s`); `docs-lint.ps1` 0 errors |
| RL2 | `SqlFilterSpelling` on data's walker | Done | child of `74df3d8ed` | `Koan.sln` build 0w/0e; `Relational.Tests` **383/383**; `Data.Core` `DataToolsSpec` **7/7**; `Sqlite.Tests` (`DictionaryPathFilterAndColumnsInvestigate\|SqliteLexical`) **20/20**; `forge-verify -DockerFree -Plane record -Tier verify`: `InMemory` **27/27** (`2.7s`), `Json` **27/27** (`5.1s`), `Sqlite` 29/33 (`8.7s`), `DuckDb` 27/33 (`114.9s`); sequential Docker verify (`33` methods each, 0 new failures vs RL1): `Postgres` 25/33 (`81s`), `Cockroach` 27/33 (`15s`), `SqlServer` **26/33** (`31s`, `FilterConvergence` **GREEN**), `MySql` 21/33 (`82s`), `Firebird` 20/33 (`91s`); `docs-lint.ps1` 0 errors |
| RL3 | Schema at one depth (`IRelationalDdl.Describe`, `SchemaValidation`) | Done | child of `2fe0e00b0` | `Koan.sln` build 0w/0e; `Relational.Tests` **384/384**; `forge-verify -DockerFree -Plane record -Tier verify`: `InMemory` **27/27** (`4.3s`), `Json` **27/27** (`6.9s`), `Sqlite` **30/33** (`12.1s`), `DuckDb` **28/33** (`136.7s`); connector specs (`Sqlite` 49/49, `DuckDb` 7/7, `MySql` 9/9 + unit 5/5, `Postgres` 7/7, `Cockroach` 7/7, `SqlServer` 7/7 + unit 11/11, `Firebird` unit 4/4 + 4/7 w/ known [BASELINE.md §4](BASELINE.md#4-phase-2-conformance-matrix-d8) R57); sequential Docker verify (`33` methods each, `SchemaValidation` **GREEN** on all 7 relational stores): `Postgres` **26/33** (`84s`), `Cockroach` **28/33** (`15s`), `SqlServer` **27/33** (`30s`), `MySql` **21/33** (`82s`), `Firebird` **21/33** (`95s`); `docs-lint.ps1` 0 errors |
| RL4 | Indexes from variant's plan; `RelationalStampStore` drift stamps & lexical DDL | Done | child of `955795230` | `Koan.sln` build 0w/0e; `Relational.Tests` **377/377**; `Data.Core` `NameLimits\|DataToolsSpec` **10/10**; `forge-verify -DockerFree` (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **31/33** `IndexDrift` GREEN, `DuckDb` **29/33** `IndexDrift` GREEN); sequential Docker verify (`IndexDrift` GREEN on 6/7, MySQL Host 1/2a/2b/3 GREEN & final dup-save waits on RL6 upsert): `Postgres` **27/33**, `Cockroach` **30/33** (`UniqueIndexTenancy` GREEN), `SqlServer` **28/33**, `MySql` **21/33**, `Firebird` **22/33** (**188/231** vs RL3 **181/231**); targeted connector specs (`Sqlite` 28/28, `DuckDb` 5/5, `Postgres` 18/18, `Cockroach` 1/1, `SqlServer` 3/3, `MySql` 2/2 + unit 5/5, `Firebird` unit 4/4); `Cutover` 4/4; `docs-lint.ps1` 0 errors |
| RL5 | Inspector paging and `SqlLiteral` | Done | `55d806fe8` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `Relational.Tests` **387/387** (+10 in `SqlLiteralSpec`/`RelationalInspectorSpec`); `Data.Core` `SourceIntegrationSpec` **24/24**; `Sqlite.Tests` non-conformance **332/332** (incl. `SqliteSourceIntegrationSpec`, `SqliteStoreMarkerSpec`, `SqliteLexical` 16/16); `DuckDb.Tests` **14/14** (`SourceIntegration\|InsertOnly\|Reboot\|Legacy\|ProjectionSink`); Docker `*SourceIntegrationSpec` + targeted (`Postgres` **4/4** + lexical/dict **12/12**, `Cockroach` **1/1**, `SqlServer` **12/12**, `MySql` projection drift **2/2** + unit **5/5**, `Firebird` unit **4/4**); `forge-verify -DockerFree -Plane record -NoBuild`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **31/33**, `DuckDb` **29/33**; `forge-verify -DockerFree -Plane vector -NoBuild`: `InMemory` **28/28**, `SqliteVec` **28/28**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| RL6 | `RelationalStore`, statement compiler and slots, on SQLite (R51, R52) | Done | Core: `01b766cc2`; Data/Relational/SQLite: `3a2032ade` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `Core.Tests` **597/597**; `Relational.Tests` **391/391**; `Sqlite.Tests` non-scale **365/365**; `forge-verify -Adapter Sqlite -Plane record`: **33/33 GREEN** verify (`10.5s`) + **3/3 GREEN** scale (`17.4s`); `forge-verify -DockerFree`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` 29/33; `Web.AdapterSurface.Sqlite` **118/118**; `Identity.Sqlite` **29/29**; `Jobs.Adapter.Sqlite` **142/142**; `Axes` **22/22**; `Cutover` **18/18**; `Tenancy` **107/107**; `SoftDelete` **17/17**; `Analytics` **47/47**; `Cache.Topology` **163/163**; `Data.Core` **1,046/1,047** + **13/13** targeted after binding-slot fix; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; SQLite tracked C# LOC: 3,018 → **2,270** (RL7 removes `SqliteConnections`/`SqliteRoute`/`SqliteHealthContributor`) |
| RL7 | Connection, units of work and the source node, on SQLite | Done | `91db5d492` | `Koan.sln` build 0e; `aot-lint.ps1` 0 hazards; `Relational.Tests` **395/395**; `Sqlite.Tests` non-scale **363/364** + `SqliteSequenceHeadSpec` rerun **10/10** (targeted **55/55** incl. all 36 `SqliteConformance`, `SqliteSourceNodeSpec` 8/8, `SqlitePostureSpec` 8/8); `forge-verify -Adapter Sqlite`: **33/33 GREEN** (`18.6s`); `forge-verify -DockerFree`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` 29/33; `MultiNodeContention` **7/7**; `Identity.Sqlite` **29/29**; `SqliteVec` **64/64**; `Data.Core` targeted **25/25** (`DataSourceNodeLifecycle` 8/8, `SchemaInvestigation` 7/7, `DataToolsSpec` 7/7, `CapabilityFallbackParitySpec` 3/3); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; SQLite tracked C# LOC: 2,270 → **1,974** (14 files) |
| RL8 | Npgsql sub-layer and PostgreSQL | Done | `9ae8fe6c9` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `forge-verify -Adapter Postgres` **33/33 GREEN** (`93.4s` verify) + **3/3 GREEN** (`147.0s` scale); `Connector.Postgres.Tests` non-scale **104/104**; `Web.AdapterSurface.Postgres` **71/71**; `Jobs.Adapter.Postgres` **114/114**; `PgVector` **28/28**; `Cutover` **18/18**; `Relational.Tests` **395/395**; `Core.Probe.Tests` **14/14**; `TablesAtBootSpec` **1/1**; `forge-verify -DockerFree`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` 29/33; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC: `Npgsql` 10 files / 1,362 lines + `Postgres` 10 files / 808 lines |
| RL9 | CockroachDB | Done | `ce6cf988f` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `forge-verify -Adapter Cockroach` **33/33 GREEN** (`37.4s` verify) + **3/3 GREEN** (`479.0s` scale); `Connector.Cockroach.Tests` non-scale **47/47**; `Relational.Tests` **395/395**; `Core.Probe.Tests` **13/13**; `forge-verify -DockerFree`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` 29/33; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `Cockroach`: 12 files / 634 lines → 11 files / 680 lines |
| RL10 | DuckDB | Done | `d523f1c79` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `forge-verify -Adapter DuckDb` **33/33 GREEN** (`100.2s` verify) + **3/3 GREEN** (`54.8s` scale); `Connector.DuckDb.Tests` non-scale **106/106**; `Analytics.Tests` **47/47**; `Relational.Tests` **395/395**; `forge-verify -DockerFree`: **ALL 4 GREEN** (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` **33/33**); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `DuckDb`: 19 files / 2,615 lines → **13 files / 2,548 lines** (non-analytics: 17 / 1,954 → **11 / 1,837**) |
| RL11 | SQL Server | Done | `159705e22` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `Relational.Tests` **396/396**; `Core.Probe.Tests` **12/12**; `forge-verify -Adapter SqlServer` **33/33 GREEN** (`217.1s` verify) + **3/3 GREEN** (`455.8s` scale) before final `OnConflict`-scope edit, then `SqlServerFilterConvergenceSpec\|SqlServerLegacyMappingSpec` **8/8** (pre-edit full non-scale **101/103**); `Web.AdapterSurface.SqlServer` **68/71** (3 RawQuery skips, 0 failed); `Jobs.Adapter.SqlServer` **114/114**; `forge-verify -DockerFree`: **ALL 4 GREEN** (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` **33/33**); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `SqlServer`: 18 files / 1,880 lines → **14 files / 1,730 lines** |
| RL12 | MySQL | Done | `cf05ffdac` | `Koan.sln` build 0w/0e; `aot-lint.ps1` 0 hazards; `Relational.Tests` **397/397**; `Core.Probe.Tests` **11/11**; `forge-verify -Adapter MySql` **33/33 GREEN** (`58.8s` verify) + **3/3 GREEN** (`473.7s` scale); `Connector.MySql.Tests` non-scale **57/57**; `forge-verify -DockerFree`: **ALL 4 GREEN** (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` **33/33**); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `MySql`: 20 files / 2,167 lines → **15 files / 1,973 lines** |
| RL13 | Firebird | Done | `5daccdb93` | `Koan.sln` build 0e; `aot-lint.ps1` 0 hazards (`2,840` files); `Relational.Tests` **398/398**; `Data.Core` **1,048/1,048**; `Core.Probe.Tests` **10/10**; `forge-verify -Adapter Firebird` **33/33 GREEN** (`88.0s` verify) + **3/3 GREEN** (`94.0s` scale); `Connector.Firebird.Tests` non-scale **56/56** (R57 closed); `forge-verify -DockerFree`: **ALL 4 GREEN** (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` **33/33**); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `Firebird`: 20 files / 1,795 lines → **14 files / 1,920 lines** |
| RL14 | Close: old base & contracts deleted | Done | `c032a6b65` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,824` files); `Relational.Tests` **398/398**; `Analytics.Tests` **47/47**; `forge-verify -DockerFree` **ALL 4 GREEN** (`DuckDb` **33/33**, `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**); container-backed relational **ALL 5 33/33 GREEN** (`Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; 17 legacy files deleted (`RelationalRepositoryBase*`, `RelationalEntityPlan`, `IRelationalTransactionDriver`, `RelationalTransactionHub`, `IRelationalDdlExecutor`, 6 `*DdlExecutor`); relational C# totals: `Relational` **58 / 12,712**, `Abstractions` **25 / 832**, `Npgsql` **9 / 1,112** |
| RL15 | Measure & trim `RelationalColumnsMapping` / `RelationalStoredCodecs` | Done | `784b2a927` | `Koan.sln` build 0e; `aot-lint.ps1` **0 hazards** (`2,824` files); `AotRelational` **0w/0e**; `Relational.Tests` **398/398**; `Data.Core` **1,048/1,048**; Columns/Legacy/StoredEncoding specs: Sqlite **65/65**, Postgres **9/9**, Firebird **8/8**; `forge-verify`: Sqlite **33/33**, Postgres **33/33**, Firebird **33/33**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; lines: `RelationalStoredCodecs` `1,137` → **1,120**, `RelationalBindingPlan` `1,034` → **1,019**, `RelationalColumnsMapping` `1,283` → **1,298** (`TryExplicitColumnName` over `EntityDescriptor`), `RelationalColumnCodecs` **374**, `RelationalColumnNames` **270** |
| X1 | CouchDB rebuilt onto `IDataStore` and `AdapterHttp` | Done | `7eaa5e995` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,819` files); `Core.Probe.Tests` **9/9**; `Connector.CouchDb.Tests` non-scale **51/51** (incl. `The_whole_corpus_pushes_down`); `forge-verify -Adapter CouchDb -Plane record -Tier verify` **27/27 GREEN** (`19.20s`); `forge-verify -Adapter CouchDb -Plane record -Tier scale` **3/3 GREEN** (`175.60s`); `forge-verify -DockerFree` **ALL 4 GREEN**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; tracked C# LOC in `src/Connectors/Data/CouchDb`: 15 files / 1,872 lines → **10 files / 2,177 lines** |
| X2 | Couchbase rebuilt onto `IDataStore` and `CouchbaseClusters` | Done | `0a57562b1` (Core R58: `458cf897a`) | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,814` files); `Core.Probe.Tests` **8/8**; `Connector.Couchbase.Tests` non-scale **47/47**; `forge-verify -Adapter Couchbase -Plane record -Tier verify` **27/27 GREEN** (`173.80s`); `forge-verify -Adapter Couchbase -Plane record -Tier scale` **3/3 GREEN** (`309.50s`); `forge-verify -DockerFree` **ALL 4 GREEN** (`DuckDb` 33/33 `113.20s`, `InMemory` 27/27 `4.00s`, `Json` 27/27 `6.40s`, `Sqlite` 33/33 `22.60s`); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; C# LOC in `src/Connectors/Data/Couchbase`: 19 files / 2,265 lines → **14 files / 2,239 lines** |
| X3 | `Koan.Mongo`: shared client pool & Mongo source node | Done | `284294728` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,821` files); `Core.Probe.Tests` **7/7**; `MongoZenGardenInitializationSpec \| MongoDatabaseRoutingSpec` **7/7**; `MongoAtlasVector.Tests` **28/28**; `forge-verify -Adapter Mongo -Plane record -Tier verify` **26/27** (`21.20s`, up from 25/27 D8 baseline; `ProbeContract`/`HostClock`/`SecretRedaction` green; only expected X4 `FailureClassification` remaining while on `LegacyPath`); `forge-verify -DockerFree` **ALL 4 GREEN**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| X4 | Mongo store rebuilt onto `IDataStore`, `MongoBsonSpelling`, and `FailureMap` | Done | `9ea1b56eb` | `Koan.sln` build **0e** (Mongo **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,816` files); `Data.Core` (`EntityStreamingSpec \| CapabilityFallbackParitySpec \| DataToolsSpec`) **66/66**; `Connector.Mongo.Tests` non-scale **178/178**; `forge-verify -Adapter Mongo -Plane record -Tier verify -NoBuild` **27/27 GREEN** (`23.70s`); `forge-verify -Adapter Mongo -Plane record -Tier scale -NoBuild` **3/3 GREEN** (`107.20s`); `forge-verify -DockerFree` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `src/Connectors/Data/Mongo` C# LOC: 25 files / 3,969 lines → **17 files / 3,534 lines** (excl. `src/Koan.Mongo`: 10 files / 510 lines) |
| V1a | `VectorConformance<TFactory>` class & Docker-free vector migration | Done | `393cd9101` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,816` files); `--list-tests` parity **46** methods on `InMemoryVectorConformance` and `SqliteVecConformance`; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **41/46** (`5` pinned, `0` skips, `2.9s`), `SqliteVec` **37/46** (`9` pinned, `0` skips, `7.4s`); `InMemoryVectorFloorSpec` **1/1**; `SqliteVecReferenceSpecs` **7/7**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed ([BASELINE.md §6](BASELINE.md#6-phase-3-vector-conformance-baseline-v1)) |
| V1b | 9 Docker vector projects migrated onto `VectorConformance<TFactory>`; `VectorAodbConformanceSpecsBase` deleted; 11/11 V1 baseline pinned | Done | `3a24b68c0` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,816` files); `--list-tests` parity **46** methods across all 11 vector suites; `SearchEngineDialectAndFilterUnitSpec` **5/5** & `OpenSearchDialectAndFilterUnitSpec` **5/5**; `forge-verify -DockerFree -Plane vector`: `InMemory` **41/46**, `SqliteVec` **37/46**; sequential Docker vector baseline (**0** skips): `Qdrant`/`RedisVector`/`PgVector`/`Weaviate`/`ElasticSearch`/`OpenSearch`/`Milvus` **40/46**, `MongoAtlasVector` **39/46**, `Chroma` **37/46** (`434/506` total passed across all 11 stores; Open Questions 1 & 2 measured); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed ([BASELINE.md §6](BASELINE.md#6-phase-3-vector-conformance-baseline-v1)) |
| V2 | One election per vector binding (`EntityDescriptor.VectorAdapter`, `SourceBindings`, `ProviderElections`) | Done | `066995315` | `Koan.sln` build **0e** (touched **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,816` files); `Data.Core` targeted **43/43** (incl. `VectorBindingSpec` 4/4, `VectorAdapterResolutionSpec` 6/6, `VectorAdapterParticipationSpec` 4/4, `EntityDescriptorEqualitySpec` 20/20, `SourceBindingSpec` 6/6); `VectorDatabaseRoutingSpec` **2/2**; `VectorTenantIsolationSpec` **5/5**; `forge-verify -DockerFree -Plane record` **ALL 4 GREEN**; `forge-verify -DockerFree -Plane vector` unchanged (`InMemory` **41/46**, `SqliteVec` **37/46**, `0` skips); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| V3 | Vector binding owns its repository, leased via `BoundedMemo.Rent` (`R64`) | Done | `0794e1965` | `Koan.sln` build **0e** (touched **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,816` files); `Data.Core` targeted **46/46** (`SourceBindingSpec` \| `VectorBindingSpec` \| `VectorStorageVariantsSpec` \| `VectorAdapterResolutionSpec` \| `VectorAdapterParticipationSpec` \| `EntityDescriptorEqualitySpec`); `Axes` **4/4** (`VectorDatabaseRoutingSpec` \| `HeldVectorSpec`); `Tenancy` `VectorTenantIsolationSpec` **5/5**; `forge-verify -DockerFree -Plane record` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `forge-verify -DockerFree -Plane vector` unchanged (`InMemory` **41/46**, `SqliteVec` **37/46**, `0` skips); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| V4 | Contract (`IVectorStore`, `IVectorSpaceShape`, `VectorProfile`, `StorageId`), six tools, `VectorPipeline`, `InMemory` rebuilt | Done | `f4957d2db` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,833` files); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`0` failed, `0` skips, `3.7s`), `SqliteVec` unchanged **37/46** (`9` pinned, `0` skips, `7.7s`); `InMemory.Tests` **47/47**; `Data.Core` targeted **106/106** (`Vector*` incl. `VectorPipelineSpec` 6/6 \| `SourceBindingSpec` \| `EntityDescriptorEqualitySpec`); `Axes` **4/4** (`VectorDatabaseRoutingSpec` \| `HeldVectorSpec`); `Tenancy` `VectorTenantIsolationSpec` **5/5**; `forge-verify -DockerFree -Plane record` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `InMemory` C# LOC: `6` files / `590` lines → **`5` files / `415` lines** |
| V5 | Variant single-flight lifecycle (`Validate`/`Provision`/`Verify`), compose checks, `IVisibilityBarrier` & `VectorVisibilityPoll` | Done | `9deb6d927` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,836` files); `Data.Core` targeted **98/98** (`Vector\|SourceBindingSpec\|DataSourceNodeLifecycleSpec`); `InMemory.Tests` **50/50** (incl. `InMemoryVectorProvisioningSpec` 3/3); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`2.5s`), `SqliteVec` unchanged **37/46** (`8.0s`); `Bootstrap.Pillars` (`VectorInMemoryPillarBootstrapSpec`) **1/1**; `Axes` **4/4** (`VectorDatabaseRoutingSpec\|HeldVectorSpec`); `Tenancy` (`VectorTenantIsolationSpec`) **5/5**; `forge-verify -DockerFree -Plane record` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| V6 | Filtering: `IFilteredNearest<TNode>` over `FilterWalker`, residual widening, receipt accuracy & scoped `Clear` | Done | `e3d062c3d` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,838` files); `Data.Core` targeted **106/106** (`Vector\|SourceBindingSpec\|DataSourceNodeLifecycleSpec`, incl. `VectorFilteringSpec` 7/7); `InMemory.Tests` **50/50**; `SqliteVecReferenceSpecs` **7/7**; `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`2.4s`), `SqliteVec` unchanged **37/46** (`5.8s`); `Tenancy` (`VectorTenantIsolationSpec`) **5/5**; `Axes` **4/4** (`VectorDatabaseRoutingSpec\|HeldVectorSpec`); `forge-verify -DockerFree -Plane record` **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed |
| V7 | Qdrant rebuilt onto `IVectorStore<TKey>`, `AdapterNode.Http`, `CredentialResolver`, `IdForm = Uuid`, native `wait=true`, and JSON `IFilteredNearest` | Done | `567177152` | `Koan.sln` build **0e** (`Qdrant` **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,835` files); `forge-verify -Adapter Qdrant -Plane vector -Tier verify`: **`Qdrant` 46/46 GREEN** (`0` failed, `0` skips); `Core.Probe.Tests` **6/6** (Qdrant row removed, R21); `Data.Core` (`Qdrant\|Vector\|SourceBindingSpec\|DataSourceNodeLifecycleSpec`) **107/107** (incl. `QdrantProbeAndRetrySpec` **2/2**); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN**, `SqliteVec` **37/46**; `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `Qdrant` C# LOC: 11 files / 1,564 lines → **8 files / 1,512 lines** |
| V8 | PgVector rebuilt onto `IVectorStore<TKey>`, `NpgsqlConnector`/`Quote`, `ON CONFLICT` CTE `WriteOutcome`s, and SQL `IFilteredNearest` (merge/review point) | Done | `03fee0f4a` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,833` files); `forge-verify -Adapter PgVector -Plane vector -Tier verify`: **`PgVector` 46/46 GREEN** (`0` failed, `0` skips, `154.2s`); `PgVectorUnitSpec` **3/3**; `Core.Probe.Tests` **5/5** (PgVector row removed, R21); `Data.Core` targeted **22/22** (`QdrantProbeAndRetrySpec\|VectorBindingSpec\|VectorPipelineSpec\|VectorFilteringSpec`); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN**, `SqliteVec` **37/46**; `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `PgVector` C# LOC: 10 files / 1,960 lines → **8 files / 1,896 lines** |
| V9 | SearchEngine (`Koan.Data.Vector.SearchEngine`), ElasticSearch & OpenSearch rebuilt onto `AdapterNode.Http`, `IVectorStore<TKey>`, `IVectorSpaceShape`, Lucene `IFilteredNearest`, native `refresh`, and `Hex(64)` identity | Done | `374af0272` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,827` files); `forge-verify -Adapter ElasticSearch -Plane vector -Tier verify`: **`ElasticSearch` 46/46 GREEN** (`51.1s`); `forge-verify -Adapter OpenSearch -Plane vector -Tier verify`: **`OpenSearch` 46/46 GREEN** (`50.6s`); `SearchEngineDialectAndFilterUnitSpec` **6/6**; `OpenSearchDialectAndFilterUnitSpec` **5/5**; `Core.Probe.Tests` **3/3** (ElasticSearch & OpenSearch rows removed, R21); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` **37/46** (`7.2s`); `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; C# LOC: `SearchEngine` 11 files / 1,872 lines → **9 files / 1,660 lines**, `ElasticSearch` 8 → **6 files / 232 lines**, `OpenSearch` 8 → **6 files / 241 lines** |
| V10 | Chroma rebuilt onto `IVectorStore<TKey>`, `AdapterNode.Http`, `IVectorSpaceShape`, `ChromaFilterSpelling`, and exact Euclidean `sqrt` mapping | Done | `7b11d1e72` | `Koan.sln` build **0w/0e**; `aot-lint.ps1` **0 hazards** (`2,823` files); `forge-verify -Adapter Chroma -Plane vector -Tier verify`: **`Chroma` 46/46 GREEN** (`17.2s`); `ChromaUnitSpec` **3/3**; `Data.Core` filtering **16/16**; `Core.Probe.Tests` **2/2** (Chroma row removed, R21); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` **37/46** (`7.6s`); `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `Chroma` C# LOC: 11 files / 1,579 lines → **7 files / 1,369 lines** |
| V11 | Milvus rebuilt onto `IVectorStore<TKey>`, `AdapterNode.Http`, `IVectorSpaceShape`, `IVisibilityBarrier`, wire-code `FailureMap`, `MilvusFilterSpelling`, and `MilvusSourceProbe` | Done | `6b190a7dd` | `Koan.sln` build **0e** (`Milvus` **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,819` files); `forge-verify -Adapter Milvus -Plane vector -Tier verify`: **`Milvus` 46/46 GREEN** (`169.4s`); `MilvusUnitSpec` **4/4**; `Core.Probe.Tests` **1/1** (Milvus row removed, R21); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` **37/46** (`7.4s`); `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `Milvus` C# LOC: 12 files / 1,503 lines → **8 files / 1,821 lines** |
| V12 | Weaviate rebuilt onto `IVectorStore<TKey>`, `AdapterNode.Http`, `IVectorSpaceShape`, `IVisibilityBarrier` (`v1/nodes`), `WeaviateFilterSpelling`, and `WeaviateSourceProbe` | Done | this commit | `Koan.sln` build **0e** (`Weaviate` **0w/0e**); `aot-lint.ps1` **0 hazards** (`2,815` files); `forge-verify -Adapter Weaviate -Plane vector -Tier verify`: **`Weaviate` 46/46 GREEN** (`40.2s`); `WeaviateUnitSpec` **4/4**; `Core.Probe.Tests` **1/1** (`0` rows left, R21); `forge-verify -DockerFree -Plane vector`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` **37/46** (`7.1s`); `forge-verify -DockerFree -Plane record`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `Weaviate` C# LOC: 12 files / 1,522 lines → **8 files / 1,460 lines** |
| V13 | SqliteVec rebuilt onto `IVectorStore<TKey>` and `IVectorSpaceShape` over SQLite's `IRelationalConnector`/`Quote` (`LocalRoute`), with `vec0` loaded through `OnOpen` | Done | this commit | `Koan.sln` build **0e** (`SqliteVec` **0w/0e**; 3 pre-existing warnings outside touched projects); `aot-lint.ps1` **0 hazards** (`2,813` files); `forge-verify -DockerFree`: record **4/4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33), vector `InMemory` **46/46** / `SqliteVec` **46/46** GREEN; `SqliteVec` whole project **53/53** (46 conformance + 7 reference); `InMemory` vector whole project **50/50**; Bootstrap Infrastructure explicit `SqliteVecPillarBootstrapSpec` **1/1** (the lane's 4 remaining failures are environment: Docker for Redis, ONNX model path); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `SqliteVec` C# LOC: 1,059 → **638** |
| V14 | RedisVector rebuilt onto `IVectorStore<TKey>`, `IVectorSpaceShape`, and `IFilteredNearest<string>` over the shared Redis connection, with fixed TAG projection fields | Done | this commit | `Koan.sln` build **0e** (`RedisVector` **0w/0e**; 3 pre-existing warnings outside touched projects); `aot-lint.ps1` **0 hazards** (`2,811` files); `forge-verify -DockerFree`: record **4/4 GREEN**, vector `InMemory` **46/46** / `SqliteVec` **46/46** GREEN; `RedisVector` Docker suite **46/46 GREEN** (`32s`, Redis Stack pinned image); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `RedisVector` C# LOC: 1,867 → **1,261** |
| V15 | MongoAtlasVector rebuilt onto `IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<MongoAtlasFilter>`, and `IVisibilityBarrier` over Mongo's route and client provider | Done | this commit | `Koan.sln` build **0e** (`MongoAtlasVector` **0w/0e**; 3 pre-existing warnings outside touched projects); `aot-lint.ps1` **0 hazards** (`2,808` files); `forge-verify -DockerFree`: record **4/4 GREEN**, vector `InMemory` **46/46** / `SqliteVec` **46/46** GREEN; `MongoAtlasVector` Atlas Local suite **46/46 GREEN** (`2m19s`, pinned image); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `MongoAtlasVector` C# LOC: 2,032 → **1,228** |
| V16a | Legacy vector adapter bridge deleted: `IVectorAdapterFactory.Create`, `ScopedVectorRepository`, `IDecoratedVectorRepository`, `IOverlayNamingAware`, and `VectorAdapterHealthContributorBase` | Done | this commit | `Koan.sln` build **0e**; Data core vector **90/90**; Tenancy `VectorTenantIsolationSpec` **5/5**; Axes **4/4**; `forge-verify -DockerFree -NoBuild` **ALL GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33; vector `InMemory` 46/46, `SqliteVec` 46/46); `RedisVector` **46/46 GREEN**; `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; 1,013 deletions / 180 insertions |
| V16b | Vector capability vocabulary and naming bridge deleted: `VectorCaps`/`Describe`, `VectorAdapterNaming`, `VectorConfigs`/`VectorConfig`, `VectorDefaults:RepositoryEntries`; the kit's capability branches are behavioral | Done | this commit (Core comments: `dcecfc8c4`) | `Koan.sln` build **0e**; `aot-lint.ps1` **0 hazards** (`2,800` files); `forge-verify -All -Plane vector -NoBuild` **ALL 11 GREEN** (`45/45` each: Chroma, ElasticSearch, InMemory, Milvus, MongoAtlasVector, OpenSearch, PgVector, Qdrant, RedisVector, SqliteVec, Weaviate; `0` skips); `Koan.Tests.Data.Core` **1,063/1,063**; `Koan.Tenancy.Tests` **107/107**; Axes **22/22**; GardenCoop C02 **1/1**; SnapVault **31/32** (the image-AI 503 spec elects this machine's signed-in codex CLI; unrelated to vector); `forge-verify -DockerFree` **GREEN** (record 4/4; vector InMemory 45/45, SqliteVec 45/45); `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure` passed; `R69` stays open |
| AI14 | Embedding declarations fold into `EntityDescriptor` (R47) | Done | Data/AI: `d3e5d7cde`; Core: `2b6d22cb7` | `Koan.sln` build 0e; `aot-lint.ps1` 0 hazards; `Core.Tests` **597/597**; `Data.Core` (`EntityDescriptor`) **29/29**; `Data.AI.Tests` **117/117**; `AI.Unit` **456/456** |
| A9 | Atproto data capability as node dependency | Done | `ce18fc2f1` | `Koan.sln` build 0e; `Web.Auth.Tests` **256/256**; `Web.Auth.Integration.Tests` **71/71**; `Identity.Logins.Tests` **14/14**; `Web.Auth.Atproto.Tests` **180/181** (1 opt-in live skip, incl. `StoreDependency`) |
| Z0 | Clean start | Done | `d437cce49` | no stray test process; tree clean (planning docs already committed); `Koan.sln` build 0 errors |
| S1 | One stream algorithm; the streaming fake becomes a store (R80) | Done, reviewed 2026-12-08: not clean, findings fixed in `S1R` | `76cd3e5ed` | build 0 errors; `Koan.Tests.Data.Core` 1066/1066 (8m50s); `EntityStreamingSpec` 56/56 after review fixes; ignored-seek case timed out at 30 s before the guard; `forge-verify -DockerFree -Plane record` GREEN (DuckDb 33, InMemory 27, Json 27, Sqlite 33) |
| S2 | The last legacy fakes | Done | this commit | build 0 errors; `Koan.Tests.Data.Core` 1066/1066 (10m37s); `Koan.Cache.Adapter.Redis.Tests` 23 passed, 1 skipped (Docker); no `IDataAdapterFactory`/`IRecordStoreFactory` in tests, samples, tools, templates |
| Z1 | Delete the bridges | Done | `7485ef750` (core), `37c7db196` (naming), this commit (data) | build 0 errors; `Koan.Core.Tests` 599/599; `Koan.Tests.Data.Core` 1069/1069 (four bounded runs); `aot-lint` OK; `forge-verify -DockerFree -NoBuild` record GREEN (DuckDb 33, InMemory 27, Json 27, Sqlite 33), vector GREEN (InMemory 45, SqliteVec 45); exit grep empty |
| M3 | No ambient read below the entry (ARCH-0152 M3, reduced) | Done | this commit | `Koan.sln` builds with 0 errors; the 96 Docker-free suites on 6 lanes, longest-first: 95/96 in 5 m 16 s (the Couchbase case-partition spec goes to `C1`); `Koan.Data.Connector.Mongo.Tests` on Docker 181/181 (3 m 47 s); read census 67 reads in 29 files, all entries |
| T1 | Test hosts: measure one boot | Done | this commit | TEST-HOSTS.md §1: start 9.1-11.4 s on the shared SQLite file (2,858 tables), 2.0 s on a fresh file, 65-105 ms on InMemory; discovery under 0.1 s; per-class TRX moved to `T2` |
| T2 | Test hosts: the test host shape, tables at boot per host | Done (reduced: per-host Entity set is `R92`; workers moved to `T5`) | `ea7a97053`, `649cee91c`, `128cfebfa`, `e6b006308` | Data.Core 1,073/1,073 in one run (was about 34 min); SQLite connector 3 m 47 s (was 7 m 23 s) |
| T3 | Test hosts: discovery once per process | Done | `bb90cc612` | `AddKoan()` 47-55 ms per boot (was 65-80); Data.Core 1,073/1,073 in 1 m 13 s |
| T4 | Test hosts: the host owns its scope | Done | `aa216f64e`, `54fa60404`, `1dc9aea4d`, `b42a61b8b`, `6b65dfa4b` | 96 Docker-free suites in 6 lanes, 5-minute bound each: 95/96 in 7 m 24 s (the Couchbase case-partition failure predates T4); DuckDb 7 m 21 s to 1 m 34 s |
| T5 | Test hosts: the remaining process state moves into the host | Done | `9ad04aa70`, `8914b4b71`, `593e36eee`, `f61774a7a`, `aa9126613` (core); `71130bffb` (generator); `eb32f4972`, `fc13c7f14` (testing); pillar commits in the entry | `Koan.sln` 0 errors; 96 Docker-free suites in 6 lanes, 5-minute bound: 95/96 in 7 m 23 s (the Couchbase case-partition failure predates T4); `aot-lint` OK |
| T6 | Test hosts: one host per shape, parallel runs on | Done | `59da00bde` | build, aot-lint, 96 Docker-free suites twice (95/96, 5 m 30 s longest-first), lane suites x3, docs, skills |
| S1R | The S1 review's findings: seek and order judged by one side, paged residual batches, the scheduler fallback, the decimal identity, the missing specs and stale docs, the streaming reboots outside the per-test timeout | Done | `fb1cd48c2` | build, 96 Docker-free suites (5 m 19 s; Couchbase to C1, two flakes fixed and rerun), Data.Core 1085/1085 x3, Jobs, docs |
| C1 | Certification of the converged tree | Done (4 regressions fixed, 2 register rows open) | `eade783e7` run; fixes `9b834405b`, `8a67eed84`, `6b8f44b55`, `e4009c6f8`, `2ca00e166`, `dab4e2fa4` | 126 projects, 10,689 specs, 89 red in the run, all explained on rerun; build, lockfile, docs-lint, public-docs, doc-code, skills, aot-lint, aot-verify (Sqlite) passed; see the C1 entry |
| RW1 | Read window: acceptance specs, red | Done | `24f1c1fff`, `6f457e74f` | specs written red and `Explicit`; un-flagged in `RW4` and `RW5` |
| RW2 | Read window: the window as a contract axis | Done (proof deferred to the clustered pass) | `f5df1957f`, `651b979e5`; review `5d4c928d4`, `f3b67144f`, `3737b16c8`, `f59bde355`, `28b6da45d`, `5562c8331` | batch mode: builds of every touched project and user; page-order and receipt specs green |
| RW3 | Read window: the plan (closes R76) | Done (proof deferred to the clustered pass) | `5937a0b17`, `696f4451e`, `bf36586e3`; review `91524fb33` | build; `ReadPlanSpec` 22/22 filtered |
| RW4 | Read window: one executor, the continuation machine (closes S1-Q1, R80, R82, R83, R84, R86) | Done (proof deferred to the clustered pass) | `5ebe27c0f`, `ee66be765`; review `713a0e65d` | build; filtered: `ReadWindow` namespace 36/36, `EntityStreamingSpec` 62/62, `EntityPolymorphismRuntime` 22/22; 46 green after review |
| RW5 | Read window: consumers off their own planners (closes R85) | Done (proof deferred to the clustered pass) | `8de5fde52`, `e22e84273`, `6d0091d07`, `bc8e2c07b`, `ecae2beff`, `e60a05f89`; review `8829a896e` | build; filtered: 12 specs (relationship executor, purge, full-text widen) green |
| RW6 | Read window: deletions | Done (proof deferred to the clustered pass) | `de7539aec`; review `d5ff7190b` | builds 0 errors; `ConvergenceSpecs` and `QueryCoordinationReceiptSpec` 32 passed; deleted names absent from `src`, `tests`, `samples` |
| RW7 | Read window: sorted streams seek (R79, owner decision O4) | Done (proof deferred to the clustered pass) | `327266ab9`, `0af3ec27f`, `f8ed9ccc4`; review `f6cd33b2e`, `8a0de4e79`, `370374e58` | build; `SortedStreamsSeekSpec` and the read-window specs 49/49 filtered |
| F1 | The HTTP source tool, proved on Qdrant and Weaviate (R81) | Done (proof deferred to the clustered pass) | `36887125a`, `bdb3ea1ae`, `cb27227aa` | Qdrant factory 305 to 113 lines, Weaviate 325 to 130; `HttpSourceToolSpec` |
| F2 | Port Chroma, Milvus, the search-engine base, CouchDB (R81) | Done (proof deferred to the clustered pass) | `0a312e53f`, `26ef09507`, `9591ae0a5`, `764b2645b`, `a672aa0f6` | Chroma 330 to 162, Milvus 351 to 275, search base 229 to 194; CouchDB reads the route and consent from the tool |
| ZG | An explicit `zen-garden://` intent is resolved by the node graph at reach (the second C1 packaging regression) | Done (proof deferred to the clustered pass) | `2fa7dfb9e` (core), `bad3d0d29`, `17e17c0d9`, `cf2d33bbd`, `ed81ad046`, `a6581fb56`, `7dc9ff6d0`; review `bc32672b5`, `43d070cdb`, `2d0cdc8e8`, `cb2e86792` | `ServiceIntentReachSpec` 3/3 and the Weaviate packaging probe 1/1 filtered; review specs filtered, green |
| F3 | Non-HTTP factories: measure and propose (R81) | Done (no code) | none | proposal `F4` in the entry; register `R97` to `R99` |
| F4 | Non-HTTP factories: one owner for the misconfigured descriptor, consent, the `auto` test, readiness classification, probe results and the route (R97 to R99) | Backlog (decision `O18`, 2026-12-09) | | a row in [deferred capabilities](../../engineering/deferred-capabilities.md) section 10; not built |
| E8 | Failure by code in RedisVector and MongoAtlasVector (ARCH-0153 item 8) | Done (proof deferred to the clustered pass) | `86cee0437`, `051049cbc` | both connectors build with 0 errors; no `Message.Contains` left in the connectors |
| Z2 | Measure against the baseline | Done | this commit | sizes and file counts measured on `89453105d`; 33 of 51 adapters above twice their estimate; owner decision `O5` applied (revised estimates; eight rows in `deferred-capabilities.md` section 9) |
| Z3 | Documents, skills and records | Done | this commit | docs-lint 0 errors; skills-verify -Structure; the entry lists what is done and what is not |
| C2 | Final certification and close | Register closure done (2026-12-09); certification run, branch cleanup and archive pending | the commits of the entry "C2 register closure" | the entry |

Order (consultant, 2026-12-03): D4, D5, D9, D6, D7, D8, unless a dependency says otherwise.
States: `Not started` · `In progress` · `Done` · `BLOCKED`. Phase 3 to 5 rows are added when their cards are
written.

## Bridges

| Bridge | Users remaining |
|---|---|
| Legacy repository path (`LegacyPath`, D5b; with `LegacyStoreAmbient`, the one ambient frame) | **Deleted** (`Z1`): `LegacyPath`, `IDataAdapterFactory` and `IRecordStoreFactory` are gone; the pipeline is built on an `IStorePath` only, and `SourceBinding` opens a `PrimitivePath` only (`LegacyStoreAmbient` went in ARCH-0152 M4) |
| Legacy vector repository path (`IVectorSearchRepository` + `ScopedVectorRepository`, V4) | **Deleted** (`V16a` removed the wrapper, `V16b` the naming bridge): all `11/11` vector stores are converged onto `IVectorStore<TKey>` / `VectorPipeline<TEntity, TKey>`, and `IVectorSearchRepository` remains only as the pipeline's facade contract |
| `IDescribesCapabilities` for non-data families | **Deleted** (`Z1`, `7485ef750`): the interface and `CapabilityResolver`, its only reader, are gone |
| Ambient current data operation (`CurrentDataOperation`; D3b1 as `CurrentStorageVariants`, widened to the vector plane in D3b2, carrying the whole `DataOperationContext` since D4a) | **Deleted** (ARCH-0152 M4, `74a2c9553`; its last setter, `LegacyPath`, went in `Z1`) |

## Consolidation register

Where the same standard is stated twice, a rule is held in several places, or complexity sits with consumers
that one owner could hold. Leads add rows from their entry's "Consolidation seen"; the consultant sets the
disposition: a card, a spec change, or a reasoned "no". A row closes when its card lands. The remedy is always a
shape (ground rule 11), never a new check.

| # | Seen in | What repeats, and where | Owning seam | Disposition |
|---|---|---|---|---|
| R1 | spec review | Source-scanning guard and adoption check planned in core 9 and data 9, on top of the mandates they restate | The layer's shape; one conformance class per layer | Done in the specs (core 13, "Design in place of guards") and in ARCH-0151 as amended; built by C7 and D8 |
| R2 | B1 | Conformance is found twice by name: `scripts/forge-verify.ps1:58` (file suffix `AodbConformanceSpec.cs`) and `:117` (filter `~Aodb`), so it runs 6 of a record store's specs and misses the rest | The kit's one class per layer; the runner finds it by base type | Done in D8 (`scripts/forge-verify.ps1` discovers `DataAdapterConformance<` and `VectorAodbConformanceSpecsBase` by base type and filters by exact type name) |
| R3 | B1 | Record kit has separate bases (`AodbConformanceSpecsBase`, `UniqueIndexTenancySpecsBase`), vector kit has five, each needing its own derived class per store | One class per layer, specs as methods | Done (record Done in D8: folded into `DataAdapterConformance<TFixture>`, 14 stores migrated; relational family Done in RL0: `RelationalConformance<TFixture>` in `Koan.Data.Relational.TestKit`, 7 relational stores migrated; vector Done in V1 [`V1a`+`V1b`]: `VectorConformance<TFactory>` derives `AdapterConformance`, all 5 old vector bases deleted, all 11 vector stores migrated) |
| R4 | spec review | Four `*.AdapterSurface.TestKit` projects (cache, data, vector, web) each build their own host and fixture pattern | Core conformance class in the shared testing project | C7 sets the base; Data Done in D8; Vector Done in V1 (`V1a`+`V1b`: `VectorConformance<TFactory>` derives `AdapterConformance` across all 11 vector projects and shares Data's mandate helpers); Cache/Web/Messaging/Storage folded in Phase 4 |
| R5 | C1 | Three dated records still name `BoundedSingleFlightCache` (`docs/MEMORY.md:653`, `FINDINGS.md` D6, data-root inventory) | none: dated records | No. They are evidence of the state at their date |
| R6 | C2 | Two redactors with their own key lists: `src/Koan.AI/Resilience/AiSecretRedactor.cs:12`, `src/Koan.Core/Redaction.cs:16` | Core's `Redactor` | Done in C3 |
| R7 | C2 | One connector finds its key three ways, two with a raw environment read: `OpenAiWireDialect.cs:147`, `OpenAiModule.cs:94`, `OpenAiAdapterContributor.cs:129` | `CredentialResolver` | Phase 4 AI. C8 resolved the OpenAI-compatible base's key through `CredentialResolver` (`OpenAiCompatibleAdapterBase.Credential`); the three sites are the OpenAI connector, which is not one of C8's two adapters |
| R8 | C2 | Seven data classifiers each restate unique conflict with the same commit outcome and dispositions, and each sets the failure code | Data's layer derives outcome, dispositions and the Problem word from the kind; the store supplies a `FailureMap` | Done for all 14 record stores: layer side in D7 (`DataFailure.FromMeaning`, `StoreProfile.Failures`, `PrimitivePath` wrapping); Redis KV2, DynamoDB KV3b, SQLite RL6, Npgsql/PostgreSQL RL8, CockroachDB RL9, DuckDB RL10, SQL Server RL11, MySQL RL12, Firebird RL13, CouchDB X1, Couchbase X2, Mongo X4 |
| R9 | C2 | `UniqueValueConflictException.FailureCode` is set in seven classifiers and read as a Problem word in three places (`CommandExtensions.cs:83`, `EntityEndpointService.cs:2106`, `McpRpcHandler.cs:252`) | The word follows from `DataFailureKind.UniqueConflict` in one place | Done in D7 (`DataFailure.ProblemWord` in `CommandExtensions`, `EntityEndpointService`, `McpRpcHandler`, `EndpointToolExecutor`) |
| R10 | C2 | `AiTransientRetryHandler.cs:120` restates 429, 503 and 529 beside the status map | `AdapterHttp` retries on the kind | Done in C3 |
| R11 | C2 | Fixed-time comparison written by hand with its own length guard: `OAuthProtocolEndpoints.cs:554` | `Secret` | phase 4, auth **Done (checked at `C2`):** `OAuthProtocolEndpoints` is gone; no hand-written fixed-time compare remains outside `Secret` and the signature and continuation codecs. |
| R12 | C3 | Atproto carries the same user-directed address guard as `AdapterHttp`: `AtprotoHttp.cs:26`, `:38` | `HttpProfile.UserDirected` | phase 4, auth **Done (checked at `C2`):** `AtprotoHttp` reads `HttpProfile.UserDirected`. |
| R13 | C3 | Five vector clients restate a transient status list with their own retry loop: `ChromaClient.cs:94`, `MilvusClient.cs:86`, `QdrantClient.cs:88`, `WeaviateClient.cs:94`, `SearchEngineClient.cs:132` | `AdapterHttp` | Done (`QdrantClient` closed in V7; `SearchEngineClient` deleted in V9; `ChromaClient` deleted in V10; `MilvusClient` deleted in V11; `WeaviateClient` deleted in V12 onto `AdapterNode.Http` / `WeaviateHttp`) |
| R14 | C3 | `sp.GetService<TimeProvider>() ?? TimeProvider.System` in 7 places in `src`, 4 of them AI modules | Core registers the host clock once | Done in C5a |
| R15 | C3 | Each AI adapter has its own `WireJsonOptions` and serializes by reflection (`AnthropicAdapter.cs:23`, `GeminiAdapter.cs:29`, `OpenAiAdapter.cs:35`) | Source-generated wire contexts through `AdapterHttp.Send<T>` | phase 4, AI **Done (checked at `C2`):** each AI adapter has a source-generated wire context (`AnthropicJson`, `GeminiJson`, `OllamaJson`, `ComfyUiJson`). |
| R16 | C3 | Gemini states its retry wait in the body; the retry reads only `Retry-After` | A profile member that reads a wait from the body | phase 4, AI **Done (checked at `C2`):** `HttpProfile` reads a wait stated in the body when the response has no `Retry-After`. |
| R17 | C4 | The `auto` sentinel and a synchronous `Discover()` over the coordinator are written in eight option configurators (Postgres, MySql, Cockroach, Couchbase, CouchDb, Firebird, SqlServer, Redis) | The node graph resolves a route once; options stop discovering | Done in C5a + family rebuilds (Redis KV2; Postgres RL8; Cockroach RL9; SqlServer RL11; MySql RL12; Firebird RL13; CouchDb X1; Couchbase X2; Mongo options pure & discovery folded into `Koan.Mongo` node X3) |
| R18 | C4 | `.koan` default paths stated per adapter (DuckDb, SqliteVec, local storage, classification key provider; `.Koan` in `ReplicatedStorageProvider.cs:56-57`) | `LocalRoute.Of` with the family's default | In progress (Json closed in KV1 onto `LocalRoute.Of(..., "data")`; Sqlite closed in RL7 onto `LocalRoute.Of(..., "data/Koan.sqlite")`; DuckDb closed in RL10 onto `LocalRoute.Of(..., "data/Koan.duckdb")`; SqliteVec closed in V13 onto SQLite's published route; local storage and classification remain in each family rebuild) |
| R19 | C4 | The OpenAI-compatible base lists `/v1/models` twice, to probe and to admit a required model (`OpenAiCompatibleDiscoveryAdapterBase.cs:40`, `:64`) | AI's validate step | phase 4, AI **Done (checked at `C2`):** the OpenAI-compatible discovery base is deleted; the models list runs inside the node's validate step. |
| R20 | C4 | `CouchDbClient.cs:30`, `:45` build their own `HttpClient`; Couchbase development credentials written twice (`CouchbaseDiscoveryAdapter.cs:57`, `CouchbaseAdapterFactory.cs:135`) | `AdapterHttp`; `CredentialResolver` | Done (CouchDb closed in X1 via `AdapterHttp` + `CredentialResolver.Optional`; Couchbase closed in X2 via `CredentialResolver.Optional` with zero hardcoded `Administrator`/`password` defaults) |
| R21 | C4 | `Koan.Core.Probe.Tests` references 20 connectors to run `ProbeContract` on each: adoption by a central list, not by inheritance | The core conformance class, derived in each adapter's own test project | C7 lifted the rule into `AdapterConformance` (the list calls `AdapterConformance.ProbeHolds`; `ProbeContract` the type is deleted). C8: the Redis row left; `RedisAutoDiscoverySpec` moved. RL8–RL13: all 5 Docker relational rows left. X1: CouchDB left (`CouchDbSourceProbe` + `CouchDbDiscoveryHealthSpec`). X2: Couchbase left (`CouchbaseSourceProbe` + `CouchbaseParticipationSpec`). X3: Mongo left (`Koan.Mongo.MongoAdapter` + `MongoZenGardenInitializationSpec`). V7: Qdrant left (`QdrantSourceProbe` + `QdrantConformance` + `QdrantProbeAndRetrySpec`). V8: PgVector left (`PgVectorSourceProbe` + `PgVectorConformance` + `PgVectorUnitSpec`). V9: ElasticSearch & OpenSearch left (`SearchEngineSourceProbe` + `ElasticSearchConformance`/`OpenSearchConformance`). V10: Chroma left (`ChromaSourceProbe` + `ChromaConformance` + `ChromaUnitSpec`). V11: Milvus left (`MilvusSourceProbe` + `MilvusConformance` + `MilvusUnitSpec`). V12: Weaviate left (`WeaviateSourceProbe` + `WeaviateConformance` + `WeaviateUnitSpec`); **`0` adapter rows remain** (`DiscoveryProbeContractSpec` asserts empty). Deletion of `Koan.Core.Probe.Tests` and `ProbeHolds`/`ClosedPort` completes in phase 5 (`Z1`) |
| R22 | C5a | Adapters report health through their own contributors (`DataAdapterHealthContributorBase.cs:16`, 22 contributor files) beside the graph's one projection | The graph's projection (`node:<id>` sample and `koan.node.status` fact) | `JsonHealthContributor` removed in D9 (verified in KV1); `RedisHealthContributor` removed in KV2; `DynamoDbHealthContributor` removed in KV3a; `SqliteHealthContributor` removed in RL7; `PostgresHealthContributor` removed in RL8; `CockroachHealthContributor` removed in RL9; `DuckDbHealthContributor` removed in RL10; `SqlServerHealthContributor` removed in RL11; `MySqlHealthContributor` removed in RL12; `FirebirdHealthContributor` removed in RL13; `CouchDbHealthContributor` removed in X1; `CouchbaseHealthContributor` removed in X2; `MongoHealthContributor` removed in X3; `QdrantHealthContributor` removed in V7; `PgVectorHealthContributor` removed in V8; `SearchEngineHealthContributorBase`, `ElasticSearchHealthContributor`, and `OpenSearchHealthContributor` removed in V9; `ChromaHealthContributor` removed in V10; `MilvusHealthContributor` removed in V11; `WeaviateHealthContributor` removed in V12; each remaining family's rebuild removes its adapters' contributors as they become nodes, in the same commit (consultant ruling d1); `IHealthContributor` stays the general contract. `VectorAdapterHealthContributorBase` itself was deleted in V16a |
| R23 | C5a | Constructors default an optional clock to `TimeProvider.System` now that the host registers one: `LexicalIndexHealthContributor.cs:33`, `KoanOutboxProcessor.cs:43`, `KoanOutboxSweeper.cs:22`, `KoanOutboxWriter.cs:32`, `TtlPurgeService.cs:23`, `CommandIdempotencyStore.cs:72`, `KoanWebOrigins.cs:60`, `AiSourceHealthMonitor.cs:43` | The host clock, required | No. The host now supplies the clock to every one of these, so the default never applies there; it stays for use without a host, as on `BoundedMemo` |
| R24 | C5a | `AdapterGraph.ScheduleRetry` is a minimal retry loop (2 s doubling to 1 min) | `AdapterWorker` and `RetrySchedule` | Done in C6 |
| R25 | C5b | CouchDB and DynamoDB create a missing database or table on a managed read-write source without asking `ProvisioningGate` (`CouchDbRepository.Provision`, `DynamoDbTables.Provision`); the relational orchestrator asks it (`RelationalSchemaOrchestrator.EnsureDdlAllowed`) | The provision step asks the gate before it creates | Data's `DataLifecyclePipeline` enforces `ProvisioningGate` before family provision by shape (D9); DynamoDB adopted it in KV3a; CouchDB adopted it in X1 |
| R26 | C5b | A data source node has no route or probe: each adapter still reaches its store through its own health contributor and opens its own connections | The source as a full node (route, probe, elected requirement), with its targets as children | Done for all 14 record stores: data source node seam + InMemory and Json delivered in D9 and proven 27/27 GREEN in KV1; Redis KV2; DynamoDB KV3a; SQLite RL7; PostgreSQL RL8; CockroachDB RL9; DuckDB RL10; SQL Server RL11; MySQL RL12; Firebird RL13; CouchDB X1; Couchbase X2; Mongo X3 (all 14 record stores converged with X4); Vector: `InMemory` (V4), `Qdrant` (V7), `PgVector` (V8), `ElasticSearch` & `OpenSearch` (V9), `Chroma` (V10), `Milvus` (V11), `Weaviate` (V12) |
| R27 | C6 | `AdapterHttp.cs:675` computes its own doubling backoff from `HttpProfile.BaseDelay` and `MaxDelay`, the rule `RetrySchedule.Delay` states | `HttpProfile` carries a `RetrySchedule` | Done in C8: `HttpProfile.Retry` replaces `BaseDelay`, `MaxDelay` and `MaxAttempts`; `RetrySchedule.None` turns retry off |
| R29 | C7 | A node's probe is stated twice: `NodeDeclaration.Probe` (`NodeDeclaration.cs:29`) beside `Owner` (`:33`), whose binding already answers `IAdapterProbe`; the one source node sets both to `this` (`OpenAiCompatibleAdapterBase.cs:306`, `:307`) | Compose reads the probe from the owner's `CapabilityBinding`; `NodeDeclaration.Probe` is deleted | Done in C8 |
| R30 | C7 | Test kits state capabilities by fixture flags beside the runtime's binding: `IVectorAdapterCapabilities.cs:13` (`SupportsGetEmbedding`, ...), web `IAdapterCapabilities.cs:12` (`SupportsJsonPatch`, ...), and `EntityConformanceSpecs.cs:166` skips on the `query.filter` string | Each family class reads `AdapterNode.Capabilities` (core 9); no skip for a missing capability | In progress (record & entity kit Done in D8: `DataAdapterConformance<TFixture>` reads `DataCapabilities` with zero skips; vector Done in V1 [`V1a`+`V1b`]: `IVectorAdapterCapabilities` and `VectorAodbConformanceSpecsBase` deleted, zero skips across all 11 vector suites; web remains) |
| R28 | C6 | Background loops with their own delay and stop handling: `AiSourceHealthMonitor.cs:81`, `:100`; `HealthProbeScheduler.cs:74`; `KoanOutboxSweeper.cs:82`; `AnalyticsProjectionRefreshLoop.cs:36` and `EmbeddingWorker.cs:61`, `:78` (both on the wall clock) | `AdapterWorker` and `RetrySchedule`; the AI health loop folds into the graph's recheck with R22 | each owning family rebuild (AI and health loops with R22; outbox and projection loops in phase 2 and 3); wall-clock loops first |
| R31 | C8 | `ServiceDiscoveryAdapterBase.ProbeHttp` binds its client to `TimeProvider.System` (`ServiceDiscoveryAdapterBase.cs:122`), so a discovery probe's 30 s ceiling runs on the wall clock; its wait is otherwise bounded by the caller's token | Each family folds discovery into its node's probe, which runs on the host clock (as Redis's and the OpenAI-compatible node's do) | Consultant ruling (C8): no constructor sweep; closes as each family's rebuild folds its discovery adapter into its node (PostgreSQL delegated to `NpgsqlConnector.ProbeMaintenance` in RL8; CockroachDB delegated in RL9; SQL Server delegated in RL11; MySQL delegated in RL12; Firebird delegated in RL13; CouchDB replaced with `CouchDbSourceProbe` in X1; Couchbase replaced with `CouchbaseSourceProbe` in X2; Mongo delegated to `Koan.Mongo.MongoAdapter.Ask` in X3; Qdrant delegated to `QdrantSourceProbe` in V7; PgVector delegated to `PgVectorSourceProbe.ProbeRoute` in V8; ElasticSearch & OpenSearch replaced with `SearchEngineSourceProbe` in V9; Chroma replaced with `ChromaSourceProbe` in V10; Milvus replaced with `MilvusSourceProbe` in V11; Weaviate replaced with `WeaviateSourceProbe` in V12) |
| R32 | C8 | The OpenAI-compatible key travels to discovery as a plain string parameter (`OpenAiCompatibleProviderContributor.cs:177`) and is attached by hand (`OpenAiCompatibleDiscoveryAdapterBase.cs:65-69`), beside the node's `CredentialResolver` and the client's bound `Secret` | The node's credential; the model filter becomes AI's validate step on the node's client (R19) | phase 4 AI, with R19 **Done (checked at `C2`):** the files that carried the plain-string key are deleted with R19. |
| R33 | C8 | Whether a provider is elected is answered per pillar: `DataSourceRegistry.cs:110`, `:191`; `CacheServices.cs:154-168`; `VectorService.cs:159`; the AI modules compare `KoanProviderPreferences.Get(..., "Ai")` themselves (`LlamaCppAiModule.cs`, `LMStudioAiModule.cs`). A node shared by pillars (Redis) has no one place to ask whether any pillar elected it, so C8 leaves the Redis node not required | Election (`Koan:Providers`) marks the elected nodes required, one owner (core 12 decision 4) | Core `ProviderElections`, `AdapterGraph` elected/shared requiredness, Data (`DataSourceRegistry` / `DataSourceNodes`), and `RedisAdapter` done in D9 (`e2c972891` + child), verified on Redis data/cache/vector/communication in KV2; Vector (`VectorService`) reads `ProviderElections.Get("Vector")` once per vector binding in V2 (closes R33 for Vector); remaining pillars move in their phases |
| R34 | C8 | Default timeouts restated by consumers beside their owner: `OpenAiCompatibleAdapterBase.cs:333` repeats `AdapterProfile.Timeout`'s 30 s; `:102` repeats a 120 s request timeout the OpenAI connector states again (`Constants.Defaults.RequestTimeoutSeconds`) | The options' own defaults; a non-positive value is a `Misconfigured` verdict, not a silent fallback | phase 4 AI **Done (checked at `C2`):** the file that repeated the defaults is deleted; the timeouts live in each connector's `Constants`. |
| R35 | C8 review | The OpenAI-compatible base builds its own `AdapterHttp` (`OpenAiCompatibleAdapterBase.CreateHttp`), binds it to a loopback anchor when no endpoint is configured, and resolves the key twice (client and node profile) | The node hands its owner a client already bound to the route and credential compose resolved (core 9) | phase 4, AI |
| R36 | D1a | Per-type property bags walk an Entity's public properties again and read attributes the member table holds: `HygienePropertyBag.cs:29`, `TimestampPropertyBag.cs:38`, `TtlPropertyBag.cs:37`, `IdentityEncoding.cs:50`, `MirrorTransferBuilder.cs:308` | The descriptor's member table (data 2) | Done in D2b1 (`IdentityEncoding` deleted in D2a) |
| R37 | D1a | Soft delete is decided twice: the type's trait, or a host's `OperationOverrideRegistry` (`EntityDescriptor.cs:249`), so a static type fact reads host state | The type fact stays on the descriptor; the host's override joins the operation context | Done in D4e: the remove's lifecycle context carries `RowKept`, set from the override it applied |
| R38 | D1a | `StorageBlobGcContributor.cs:193` and `MediaDerivationGcContributor.cs:146` each define the same private `IsSoftDelete(Type)` over the descriptor | Read the descriptor's `IsSoftDelete` directly, once R37 settles what it means | Done in D4e: both helpers deleted; the hooks read `ctx.RowKept` |
| R39 | D1a | `KoanStudioController.cs:280` lists properties by reflection and `:286` resolves `FieldPolicy` per property, beside the member table's `Privileged`/`Classified` flags | The descriptor's members | Done in D2b2a |
| R40 | D2a | `StorageNameResolver.cs:25,29,51` (Abstractions) reads `[Storage]`, `[StorageName]` and `[StorageNaming]` again, beside the descriptor's `Storage` binding | Issued names read the binding | Done in D3a2: the issuer's anchor reads `EntityDescriptor.Storage`; `StorageNameResolver` deleted; `[Storage(Name)]` wins, two different names warn once |
| R41 | D2a | `StorageOptimizationInfo.IdPropertyName` restates the descriptor's `Identity.Name` for the document and relational plans | The plans read the identity member | Done in D3c: the document plans read `Identity.Name`; `IdPropertyName` deleted |
| R42 | D2b1 | `ClassifiedPropertyBag.cs` (Abstractions) walks an Entity's properties for `[Classified]` and compiles its own accessors, beside the member table's `Classified` flag | The member table, once Q2 settles where Abstractions readers find it | Done in D2c1: the bag moved to Koan.Data.Core and reads the member table |
| R43 | D2b1 | `IndexMetadata.EnsureTtlIndexable` restates the descriptor's `[Ttl]` validation | The descriptor's `Ttl` | Done in D2b2a |
| R44 | D2b2a | The generator still interprets attributes by name, and the reflective build mirrors each: the member flags' `MemberAttributes` list (`[NotMapped]`, `[IgnoreStorage]`, `[Classified]`, `[Searchable]`, `[Version]`, `[ConcurrencyToken]`, `[ConcurrencyCheck]`, `[Privileged]`, the hygiene and timestamp attributes, `[Parent]`, `[JsonPropertyName]`, `[RenamedFrom]`) and the type's `[Storage]`, `[StorageNaming]`, `[DataSource]`, adapters, `[FrameworkEntity]`, `[OptimizeStorage]` and traits (`RegistrySourceGenerator.cs` `ResolveEntityDescriptorInfo`, `EntityDescriptor.Reflect`) | Mark each `IEntityDeclaration` and fold it in the descriptor | Done in D2b3 (`[Searchable]` in D2b2b); the generator knows the marker and the identity rule, nothing else |
| R45 | D2b2a | Entity member declarations re-read from bare properties: `ScopedVectorRepository.cs:88-95` (`[Privileged]` with `ColumnNameOf`), `RelationalSchemaOrchestrator.cs:466-471` (`GetProperty`, `ColumnNameOf`, `[Classified]`), `RelationalColumnsMapping.cs:676-679` (`[ExpiresAfter]`, `[Ttl]`) | The member's `ColumnName` and flags, and the descriptor's `Ttl` | Done in D3c: member `ColumnName`, flags and `DeclaresExpiry`; the Columns key and persisted members read the descriptor |
| R46 | D2b2a | `Koan.Data.Core/AssemblyInfo.cs:9` grants `Koan.Tests.Canon.Integration` internals, because the duplicate Canon slug fixture (`CanonWebCompositionSpec` `First.Customer`/`Second.Customer`) breaks `AddKoanDataCore()` composition in that project | Fix the fixture and drop the row | Done (Phase 2 closeout, child of `c4330dbb4`: `CanonRelationshipMetadataSpec` resolves `IRelationshipMetadata` via `AddKoanDataCore()` and `InternalsVisibleTo("Koan.Tests.Canon.Integration")` deleted) |
| R47 | D2b2b | `[Embedding]`, `[Embed]` and `[EmbeddingIgnore]` (Koan.Data.AI) are matched by name for the `Embedded` trait and the `EmbeddingIgnored` flag: as symbols in the generator, by full name in `EntityDescriptor.Reflect` | Mark them `IEntityDeclaration` and fold them in the descriptor | Done in AI14 (`d3e5d7cde` + Core `2b6d22cb7`): `EmbeddingAttribute` implements `IEntityTraitAttribute` (`Embedded`), `EmbeddingIgnoreAttribute` implements `IEmbeddingIgnoreAttribute : IEntityDeclaration`, name-based matching deleted from `EntityDescriptor.Reflect` and `RegistrySourceGenerator` |
| R48 | D2b2b | `MappingIndexCompiler.cs:22,83,124-136,162-167` reads `[Index]`, `[Unique]` and `[Ttl]` from the properties again, beside the descriptor's `Indexes`; it also resolves nested mapping paths | The descriptor's indexes for root members, keeping the nested-path resolution | Done in D3c: the compiler takes `EntityDescriptor.Indexes` (with `Required` folded) and resolves each path through the plan |
| R49 | D2c2 | `FieldPolicy.Resolve(MemberInfo)` re-reads `[Privileged]` for Entity members outside the data layer, beside `EntityMember.Policy`: `Koan.Web` `FieldAccess.cs:61,94,129,187,344,474,544,554,580`, `KoanClientSurfaceBuilder.cs:1173,1205,1246,1299`, `EntityOperationOpenApiTransformer.cs:652`, `EntitySchemaTransformer.cs:67,100`, `EmbeddingMetadata.cs:500,529`, `EntityUnderstandingExtensions.cs:201` | An Entity member's reader reads `EntityMember.Policy` (via `EntityDescriptor.MemberOf`); `Resolve` stays for a member that is not an Entity's | **Deferred (C2, 2026-12-09):** 24 readers outside the data layer. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R50 | D2c2 | `EntityTypeCatalog.cs:14-15` keeps two static per-type CWTs (stored type id, root family catalog), derived Entity-family facts beside the descriptor's root and variant types | The descriptor holds the type id; the root descriptor holds its family | Done in D3c: `EntityDescriptor.TypeId`; the root descriptor holds its `EntityFamily`; both CWTs deleted |
| R51 | D3c | `[RowConverter]` is read by reflection three times and is not a declaration the descriptor folds: `DataService.cs:138` (on every repository construction), `RelationalRepositoryBase.Schema.cs:232`, `RelationalColumnsMapping.cs:944` | Mark it `IEntityDeclaration` and fold it into the descriptor's storage policy | Done in RL6: `RowConverterAttribute` implements `IEntityDeclaration`, folded into `EntityPolicy.RowConverter` (generator + reflective build); all 3 reflective readers moved |
| R52 | D3c | `[Stored]` and enum codes are read per property at relational plan compilation (`RelationalStoredCodecs.cs:726`, through `RelationalColumnsMapping.cs:175`) | A member declaration on the member table | Done in RL6: `StoredAttribute` implements `IEntityDeclaration`, enum `[StoredValue]` codes emitted by `RegistrySourceGenerator` (`01b766cc2`) and folded into `EntityMember.Stored`; `RelationalStoredCodecs` reads the descriptor |
| R53 | D3a1 | Storage restates the case rule as its own `StorageNameCasing` (`src/Koan.Storage/Abstractions/Contracts/StorageNames.cs:110`, read at `:68` and `:85`) | Core `NameCasing` under the profile's `NameGrammar` (phase 4, storage lane) | **Deferred (C2, 2026-12-09):** A Storage contract change. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R54 | D3a1 | `NamingUtils.ShortHash`, `ByteLength` and `TrimToBytes` (`NamingUtils.cs:9-24`) restate `IdentifierComposer`'s hash and clamp (`IdentifierComposer.cs:96-112`); readers `CouchbaseAdapterFactory.cs:197-199` and `StorageNameResolver.cs:68` | One issuer under the node's grammar (D3a2) | Done in D3a2: `NamingUtils` deleted; the issuer and Couchbase use `IdentifierComposer.Hash` and `TrimToBytes` |
| R55 | D3a1 | MySQL states its 64-byte identifier limit three times: the factory grammar, `MySqlDdlExecutor.cs:22`, `MySqlLexical.cs:21` | The DDL composer reads the node's grammar once names are issued (D3b) | Done in RL4: removed duplicated limits in `MySqlDdlExecutor` and `MySqlLexical`; `MySqlProvider.Names` is the sole 64-byte issuer input |
| R56 | D3a1 (consultant) | `EntityDescriptor.Family` holds admitted variants as process-wide state on a static type fact | Moves to `EntityCatalog` if two hosts in one process must see different variant sets (owner D8; no action unless a spec needs it) | **Deferred (C2, 2026-12-09):** No action unless two hosts in one process need different variant sets. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R57 | D3a1 (consultant) | Firebird's F2 collection refusal and the compact legacy-map test fail at `2f3a1b451`, and a table-in-use lock conflict leaks into the next tests | Phase 3, relational; fixed in RL13 | Closed in RL13: `RelationalStore.FilterSupport` & `SqlFilterSpelling` expose `CollectionOperators` under `StorageLayout.Columns` so F2 collection refusal triggers (`koan.data.columns.collection-filter-unsupported`), `FirebirdConnector` & `FirebirdDdlExecutor` clear pools on route disposal/drops (`ClearPool`), and `FirebirdLegacyMappingSpec` asserts compact JSON; non-scale `Connector.Firebird.Tests` **56/56** |
| R58 | D3a2 | Couchbase sanitizes its own characters before its clamp (`CouchbaseAdapterFactory.cs:188`, `FormatIdentifier`) | The grammar's allowed characters, when Couchbase receives issued names | Done (`458cf897a` adds `AllowedCharacters` to `NameGrammar`/`CompositionPolicy`/`IdentifierComposer`; `X2` wires `StorageNameGenerator` and `CouchbaseAdapterFactory.FormatScope`/`FormatCollection` through `IdentifierComposer.Sanitize`) |
| R59 | D3a2 (consultant ruling A) | `StorageNamingCapability.Grammar` is the grammar's one data home; `AdapterProfile.Names` is undeclared on data nodes | D3b: the binding declares its source node with `Names` from the store's grammar, the issuer reads the binding, `StorageNamingCapability.Grammar` is deleted | Done in D3b1: the store announces `INamingProvider.Names`; `DataSourceNodes` declares the source node with `AdapterProfile.Names`; the binding issues under it; `Grammar` deleted |
| R60 | D3b1 (consultant ruling Q1); amended D3b2 (ruling Q2) and D4a | The ambient current data operation (`CurrentDataOperation`, the bridge; `CurrentStorageVariants` until D4a, which made it carry the whole `DataOperationContext`; the conditional writes' routing drift check stays with it, since the store reads the ambient route until D5) let a store's existing naming call answer from its operation's variants: set by the pipeline's guard and the vector facade, read by `ResolveStorage` and `VectorAdapterNaming`; `ExportAll`'s lazy enumeration runs outside it and composes | D4 absorbs it into `DataOperationContext`; D5 hands record stores their binding in `Create`; V4 does the same for rebuilt vector stores and V16 for the rest, deleting it | Record (`14/14` converged): InMemory (D5c2), Json (D5e), Redis (KV2), DynamoDB (KV3b), SQLite (RL6), PostgreSQL (RL8), CockroachDB (RL9), DuckDB (RL10), SQL Server (RL11), MySQL (RL12), Firebird (RL13), CouchDB (X1), Couchbase (X2), Mongo (X4). Vector rebuilt (`8/11`): **`InMemory` (V4)**, **`Qdrant` (V7)**, **`PgVector` (V8)**, **`ElasticSearch` (V9)**, **`OpenSearch` (V9)**, **`Chroma` (V10)**, **`Milvus` (V11)** and **`Weaviate` (V12)** receive `VectorSpace` directly from `VectorPipeline` with zero `CurrentDataOperation` reads/writes; V16a deleted `ScopedVectorRepository` and V16b deleted `VectorAdapterNaming`, so the vector plane has zero ambient reads/writes. |
| R61 | D3b1 | Route resolutions outside a repository lookup, each per call: `Data.cs:350`, `:1292`, `:1317`; `EntityStoragePolicies.cs:34`; `TrackedOperations.cs:100`; `LexicalRoutes.cs:43`; `AggregateConfig.cs:13`; `DataService.DemandForEntity`; `TransferPlace.cs:30`; `EntityContext.cs:145`; `KoanOutboxProcessor.cs:178`; `KoanOutboxWriter.cs:131`; `TransactionCoordinator.cs:145`; `EntityInterceptorPipeline.Mutations.cs:1312` (D4a: reads the pipeline's host services, no longer `AppHost.Current`; it still resolves each child's route per call, since the operation's binding holds no child bindings) | D4, which owns the operation inputs: each reads the operation's binding; the OnDelete site's reader is D5 | Done in D5b: the OnDelete site captures each child's route and storage policy once per delete; the other sites run outside any operation (route descriptions, the default route, the outbox), and reading a `SourceBinding` there would declare a source node, which DATA-0183 forbids, so they stay route reads |
| R62 | D3b1 | `DataService.GetScopeDiagnostics` builds a second, undecorated pipeline facade by hand beside the binding's, with its own argument list | D5's pipeline primitive path: one construction | Done in D5c2. Scope diagnostics and application operations use the binding’s one decorated facade. Only application use marks adapter participation. |
| R63 | D3b2 (consultant) | `VectorService` elects per operation: the routed source and the space are resolved each call, then `SelectFactory` reads `[VectorAdapter]` (`VectorService.cs:163`) and, through `PreferredRecordProvider`, `[SourceAdapter]` and `[DataAdapter]` (`:201`, `:204`) by reflection, and reads the vector defaults (`:165`) and the provider preference (`:166`) from configuration. The descriptor already folds the declared adapter, so the reflection half should disappear, not be re-cached | Phase 3, vector: the vector binding owns its repository and its election | Done in V2: `[VectorAdapter]` folds into `EntityDescriptor.VectorAdapter` via `IVectorAdapterAttribute`; `PreferredRecordProvider` replaced by `EntityDescriptor.Adapter`; `VectorService` elects once per vector `SourceBinding` via `SourceBindings` and `ProviderElections.Get("Vector")` |
| R64 | D3b2 (consultant) | `VectorService`'s repository dictionary throws at its cap (`VectorService.cs:93`) instead of aging repositories out | Phase 3, vector: the vector binding owns its repository, with disposal on eviction | Done in V3: `VectorService._repositories` and `CacheKey` deleted; `SourceBindings.RentFamily` leases vector bindings via `BoundedMemo.Rent` (`DataRuntimeOptions.RepositoryEntries`), and `VectorBindingSlot` owns/disposes its repository once the last active operation lease ends |
| R65 | D3b1 review (storage lane) | `JsonRepository.cs:355` and `JsonIndividualFilesRepository.cs:322` commit with a temporary file and `File.Move(overwrite)`, which Windows refuses while a reader holds the target | Core's `LocalRoute.Replace` (`104b9abdc`); owner phase 3, key-value and document | Done in KV1 (`6e8a60a95`): `JsonStore` and `JsonIndividualFilesStore` commit via `LocalRoute.Replace` |
| R66 | D3b1 review (storage lane) | `LocalFileClassificationKeyProvider.cs:158`: the same temporary-file move | Core's `LocalRoute.Replace`; owner whoever rebuilds classification; phase 5 checks it is not left behind | **Deferred (C2, 2026-12-09):** Needs a synchronous `LocalRoute` replace in Core. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R67 | D3b2 (D3 close) | `IndexName` and `FieldName` have no issuer (D3a2 ruling 6) | Their first readers: the relational and Mongo index-name paths and the field-name paths (data 6); R55 closes with the relational reader. Owner phase 3, relational and document | Relational index-name & R55 half closed in RL4 (`StorageNameGenerator.IssueIndexName` / `IssueLexicalIndexName`); Mongo remains for phase 3 document |
| R68 | D3b2 (D3 close) | The binding has no status node, and neither the binding nor the variant has a family slot (D3b1 deviation 6) | Their first readers: status, D8's mandate specs; slots, the first family that needs per-binding state | Closed in D9: `SourceBinding.BindingNode`, `StorageVariant.Node`, and typed `Slot<T>` on both delivered |
| R69 | D3b2 deviation 3 (consultant) | Koan.Data.Core grants `InternalsVisibleTo` to Koan.Data.Vector so the vector facade can hold `StorageVariants` and set the bridge | V4: the vector plane holds its binding through the shared type instead of reaching internals, and the grant is deleted | **Done (2026-12-07, ARCH-0152 M1c).** `SourceBindings` is the only creator of `SourceBinding`; pillars consume `IBindingSource` / `IBindingLease` / `IBindingContext` / `IDataOperationContext` implemented by internal Core types; the `Koan.Data.Vector` grant is deleted and `NoPillarInternalsSpec` guards it. Proved by the 11-store vector matrix, Data core 1,064, Tenancy 107, Axes 22. |
| R70 | D3b2 proof (consultant) | Docker suites fail with connection and handshake timeouts when several lanes run Docker at once (Couchbase, Postgres, Cockroach, SqlServer, Qdrant, ElasticSearch on 2026-12-03); each passes alone. Until it closes, a failed Docker suite is rerun alone before it is reported | Koan.Testing: one startup and handshake bound in the shared fixtures, stated once | **Deferred (C2, 2026-12-09):** Closes with `R103`. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R71 | D4b (consultant ruling Q-d) | `ManagedFieldWriteScope` is an ambient the pipeline sets around each store call and four framework readers read: `KeyValueStore.cs:291` and `:428`, `ManagedFieldJsonInjector.cs:62`, `RelationalStructuredValueCodec.cs:53`, `RelationalRepositoryBase.cs:892` (the connectors read it too: Couchbase, CouchDb, DuckDb, DynamoDb, Firebird, Mongo, MySql, Redis, Sqlite, Npgsql) | D5: the store receives the operation's stamped values with its binding | InMemory (D5c2), Json (D5e), Redis (KV2), DynamoDB (KV3b), SQLite (RL6), PostgreSQL/Npgsql (RL8), CockroachDB (RL9), DuckDB (RL10), SQL Server (RL11), MySQL (RL12), and Firebird (RL13) receive explicit `RecordWrite.Managed` values at every write. The 3 remaining legacy record connectors retain the one ambient frame while they migrate. |
| R72 | D4b (consultant ruling Q-e) | `CachedRepository.cs:189` reads `EntityContext.Current?.CacheBehavior` per call, beside the operation that captured the context | D5: the cache decorator reads the operation's captured context; the bridge is not widened | Closed, D5c1 |
| R73 | D4d (consultant, accepting the ST9 shape) | `IDataDefaultSource` is carried by the elected default's base-route node only, declared at boot (`KoanDataCoreModule.Start`). A route a Physical scope dimension creates is declared lazily with no Owner, and a default-route cutover (`DefaultDataRouteAuthority`) binds a new route whose node is declared lazily, while the old route's node keeps the capability | Whoever moves source nodes into the binding (D5): the authority declares the capability with each route it elects | Done in D5f. One `data:default` node owns `IDataDefaultSource`. The route authority rebinds its physical dependency at cutover using Core `6baf4da47`. |
| R74 | D4d proof (consultant) | The shared Postgres container keeps every table a run creates (`PostgresFixture`, `src/Koan.Testing.Containers/Fixtures/PostgresFixture.cs:11`), so a table an earlier run left under another layout fails `PostgresFilterConvergenceSpec` with a schema mismatch (the Postgres 77/78 of D4b and D4d). The same accumulation class as messaging's RM8 | The fixture: drop its tables per run, or give each run its own schema | Closed in RL8: `PostgresColumnsFilterConvergenceSpec` and `PostgresFilterConvergenceSpec` isolate each test in a unique PostgreSQL schema (`DROP SCHEMA ... CASCADE` in `finally`). |
| R75 | consultant (2026-12-03) | `KoanProviderPreferences` (`src/Koan.Core/Configuration/KoanProviderPreferences.cs:18-89`) reads four aliases per pillar (`Koan:Providers:{P}:{s}` nested, `Koan:{P}:Providers:{s}`, `Koan:{P}:{s}:Provider`, `Koan:{P}:Provider`) beside the two spec forms (`Koan:Providers:{P}` and `Koan:Providers:{P}.{s}`) | Core (the consultant), at phase 2's close: only the two spec forms, with every pillar's docs and samples moved | Done in Core `c4330dbb4` (`KoanProviderPreferences` & `ProviderElections` restricted to `Koan:Providers:{P}` and `Koan:Providers:{P}.{s}`, proved by `ProviderElectionNodeSpec.Removed_legacy_provider_preference_aliases_are_ignored`) |
| R76 | D5c2 | `FilterPushdownCoordinator.EnsureOrderForPage` and `QueryStreamCoordinator.EnsureTotalOrder` each derive the identity tie-breaker, with different member matching. The primitive path reuses stream ordering. | Data query shaping owns total order. First prove the same member identity on numbered, stream and keyset reads. | Card `RW3` (one total-order stage), read-window sketch accepted 2026-12-08. S1R found one symptom: a caller's explicit `OrderBy(record => record.Id)` was not matched as the identity by the stream's `PropertyInfo` matching (the caller's member reflects through the Entity type), so the stream read once, recorded a non-identity correction pointing at `RW7`, and sent `ORDER BY Id, Id`, which SQL Server refuses (error 169). Fixed in the S1R review pass: the stream matches the identity by member name, as `FilterPushdownCoordinator.IsIdentity` and `Keyset.IsIdentity` do, so the caller's order is the identity order and seeks in batches (`Caller_requested_entity_id_order_is_the_identity_order_and_streams_in_batches`). Open: `RW3` keeps one total-order stage for all three reads **Done (2026-12-09, `RW3`, `5937a0b17`):** one `TotalOrder` stage; the identity follows the last member named. |
| R77 | D5c2 review (2026-12-04) | Capability state has two homes: `StorePathCapabilities` (13 flags plus the D5 token set) on the path, and `DataCaps.Describe` still called 25 times in 11 files outside the pipeline (`Data.cs`, `Data.Schema.cs`, `Data.Search.cs`, `EntityOperations.KeyErased.cs`, `EntityVariantRepository.cs`, `QueryStreamCoordinator.cs`, `RelationshipQueryExecutor.cs`, `LegacyPath.cs`, Web `WellKnownController.cs`, `EntityEndpointService.cs`, `EntityRequestContext.cs`). Those sites do not read the path's value, so for InMemory and Json they may describe the store wrongly. | D6: one capability binding read by every site; the token set and `DataCaps` deleted together. | Done in D6 |
| R78 | D5c2 and D5e review (2026-12-04) | At D5g start, tracked C# was InMemory 350 lines and Json 1,283 (review targets about 150 and 850); factories were 111 and 194 lines, and `JsonIndividualFileLocator` was 215. | D5g kept factory contracts intact; D9 added `IDataSourceNodeFactory`, read-only `JsonSourceProbe`, and gated Data §8 lifecycle on source nodes while retaining `IRecordStoreFactory` identity, distinctness, and marker members for legacy connectors and `JsonStoreMarkerSpec`. | D5g done; D9 added source-node declaration/probing/lifecycle; `IRecordStoreFactory` slimming waits on phase 3 connector rebuilds. |
| R79 | 2026-12-08 review | A stream with a non-identity sort materialises the whole eligible set on every store, including the ones whose `IStoreQuery` reports `SupportsBoundedPaging` (relational, Mongo, Couchbase): `QueryStreamCoordinator.cs:87-104`. Before the convergence those stores paged by number. D5 named "sorted stream materialization" as a risk. | `QueryStreamCoordinator` | Card `RW7`; owner decision `O4` reframed as null segmentation **Done (2026-12-09, `RW7`, `0af3ec27f`):** a sorted stream seeks by the declared null placement; `O4` decided. |
| R80 | 2026-12-08 review | `QueryStreamCoordinator.Execute` holds two algorithms. The guards against a faulty store (ignored seek `:204`, page that does not advance `:249`, oversized page `:179`) sit on the legacy branch, which no production store reaches; the primitive seek loop (`:53-84`) has none and does not end on a store that ignores the seek. `EntityStreamingSpec` proves the legacy branch only. | `QueryStreamCoordinator`, one algorithm | Card `S1` (guards on the surviving loop, done `76cd3e5ed`); the legacy branch outlived `Z1` for variants (`R86`) and was deleted in `S1R`; `RW4` replaces the coordinator **Done (2026-12-09, `RW4`):** `QueryStreamCoordinator` is deleted; one read executor. |
| R81 | 2026-12-08 review | Thirteen non-relational data factories carry the same members (`IsAuto`, `NormalizeEndpoint`, `ResolveRoute`, `ResolveHttp`, `ParseConsent`, the misconfigured descriptor, a source probe class): about 4.3k lines. Qdrant and Weaviate differ in 48 of about 630 lines with names normalised; the Elasticsearch and OpenSearch factories on their sub-layer are 32 lines. | A source tool in `Koan.Data.Core` that the factory calls | Cards `F1`, `F2` (HTTP-routed), `F3` (the rest: proposal first) **HTTP-routed part done (2026-12-09, `F1`, `F2`).** `F3` measured the nine others and proposed card `F4`; rows `R97` to `R99`. |
| R82 | S1 (2026-12-08) | `RecordProviderDefinedOrder` writes a `StreamExecution` fact on subject `stream:{entity}`, the id the strategy fact (`Selected`/`ProviderBoundedPaging` or `MaterializedBulkRead`) also uses, so it is always overwritten (`KoanFact.Id = code:subject`); it never surfaced on either branch, and only the legacy branch calls it. `Orders_the_store_defines_are_streamed` no longer claims the explanation. | `QueryStreamCoordinator` | `RecordProviderDefinedOrder` was deleted in `S1R` with the legacy branch; the explanation it meant to give (which sort keys the store's collation defines) is still not recorded. Open: card `RW3` (one fact per read) **Done (2026-12-09, `RW3`, `RW4`):** one fact per read shape, `koan.data.read.plan`, subject `read:{Entity}:{verb}:{order}`; the old vocabularies went in `RW4` and `RW6`. |
| R83 | read-window sweep (2026-12-08) | A stream, keyset page or numbered page ends early or comes back short when the TTL scope is a residual: `QueryCandidates` filters the non-isolation scope in memory after the store took a full page (`EntityInterceptorPipeline.Reads.cs:177-196`), so the stream sees a short batch and stops (`QueryStreamCoordinator.cs:115,273`), a keyset page returns `Next = null` early (`Data.cs:1474`), and the page's total is copied stale. Only on a store that cannot push the TTL predicate. Verified by reading, not yet by a spec. | `EntityInterceptorPipeline` reads | Card `RW1` (red spec), green in `RW4`; not patched in place (owner, 2026-12-08) **Done in code (2026-12-09, `RW4`);** spec green at the clustered pass. |
| R84 | read-window sweep (2026-12-08) | Counterpart reads fold only the isolation scope (`EntityInterceptorPipeline.Reads.cs:611-620`), so the TTL scope is dropped and they can return expired rows. Reported by the sweep; not yet verified by a spec. | `EntityInterceptorPipeline` counterpart reads | Card `RW1` (red spec), green in `RW4` **Done in code (2026-12-09, `RW4`);** spec green at the clustered pass. |
| R85 | read-window sweep (2026-12-08) | `CascadeByParentIds` re-reads numbered page 1 while deleting and stops when page 1 holds no admitted row (`EntityOperations.KeyErased.cs:108-134`), leaving admitted rows behind. Reported by the sweep; not yet verified by a spec. | `EntityOperations.KeyErased` | Card `RW1` (red spec), green in `RW5` **Done in code (2026-12-09, `RW5`, `bc8e2c07b`):** a cascade is a stream continued by seek; `MutationFeedContinuationSpec` un-flagged. |
| R86 | Z1 (2026-12-08); amended S1R | `QueryStreamCoordinator.Execute` kept its repository branch for `Data<TVariant>.Stream`, which hands it an `EntityVariantRepository` (the exact-variant view over the root's pipeline). That branch failed every variant stream: on a store without bounded paging it refused with `missing-provider-bounded-paging` and a routing correction; on a bounded store it recorded a false `stream-order-is-provider-defined` fact, then `EntityVariantRepository.Query` threw `NotSupportedException` (a variant serves no set read). A variant stream is the root's stream with a variant filter | The read executor (`RW4`) | `S1R`: refused before it reads, with one reason (`unsupported-variant-stream`: stream the root and keep the variant's rows); the repository branch, its numbered pager, its bounded-paging refusal and `RecordProviderDefinedOrder` are deleted. Open: card `RW4` serves a variant read through the root pipeline **Done (2026-12-09, `RW4`):** a variant reads through the root; `VariantReadsSpec`. |
| R87 | Z1 (2026-12-08) | `IDataRepositoryTraits` / `DataRepositoryTraits` have no implementer and no reader: the deleted reflective `DataCapabilities.FromRepository` was the only one. Its doc still calls it transitional for legacy repositories | `Koan.Data.Abstractions` | Delete in `Z3` (dead public type) `Z3` (docs only) did not delete it: the deletion is a `src` change and stays open for the code card that follows `C2` triage. **Done (C2, 2026-12-09):** `IDataRepositoryTraits` and `DataRepositoryTraits` deleted. |
| R88 | Z1 (2026-12-08) | `IMutationOutcomeRepository<,>` has no implementer in `src`; its readers (`LegacyPath`, the reflective reader) are deleted. The store path serves `UpsertWithOutcome` for every store (`PrimitivePath` sets `MutationOutcomes`). Text that named it as a seam is corrected in `Z1` | `Koan.Data.Abstractions` | Delete in `Z3` (dead public type) `Z3` (docs only) did not delete it: the deletion is a `src` change and stays open for the code card that follows `C2` triage. **Done (C2, 2026-12-09):** `IMutationOutcomeRepository<,>` deleted; the spec's raw repository no longer lists it. |
| R89 | Z1 (2026-12-08) | `DataCapabilities.Primitive` and `StorePathCapabilities.Primitive` are true on every bound path now that `PrimitivePath` is the only path; the flag distinguishes nothing | `Koan.Data.Abstractions` capability model | Delete in `Z3`, with the `Primitive` capability id if one is published `Z3` (docs only) did not delete it: the deletion is a `src` change and stays open for the code card that follows `C2` triage. **Done (C2, 2026-12-09):** `DataCapabilities.Primitive` and `StorePathCapabilities.Primitive` deleted (no capability id was published); the conformance kit's dead non-primitive branches collapse to the one path they took. |
| R90 | M3 (2026-12-08) | Lifecycle hooks carry no `DataOperationContext`. A hook that writes an outbox entry (Jobs, Events, Transport) gets its route and carriers from the ambient through `KoanOutboxWriter` (`ShouldUseOutbox` through `ResolveRouteBinding`; `Enqueue` for the route and the carriers). The Jobs hook captures carriers again (`EntityLifecycleJobExtensions`). Passing the operation needs a hook context that carries it, which is design work outside the reduced card | Data lifecycle (`EntityLifecycleContext`) | Unscheduled; candidate for the next data-spine plan **Deferred (C2, 2026-12-09):** Lifecycle hook context is design work for the next data-spine plan. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R91 | M3 (2026-12-08) | Entries that read the ambient a second time in one call: the two conditional members of `EntityInterceptorPipeline.Mutations` before the Guard, the on-delete cascade capture (through `SourceBindings.For` and `AdapterResolver`), the Guard in `EntityInterceptorPipeline`, `TtlPurgeService`, `Data`, `Sequence`, `TransactionCoordinator`, `DataJobLedger`, and `KoanOutboxWriter` on the Events and Transport routes. All are entries, so ARCH-0152 §3 holds; each is a second capture a plan at the entry would fold | `Koan.Data.Core` facade and commands | Unscheduled; candidate for the next data-spine plan **Deferred (C2, 2026-12-09):** Folds into the same data-spine plan as `R90`. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R92 | T2b (2026-12-08) | `TablesAtBoot` readies every Entity the process discovered, not the Entities the host composed (`O8`): no per-host Entity set exists (`EntityCatalog`, `DataApplicationManifest` and `KoanRegistry` are process-wide in membership). On SQLite the boot now costs under 0.5 s and on the InMemory test default nothing | Data composition | A host-scoped Entity set, compiled at composition; then `TablesAtBoot`, `TtlPurgeService` and `LexicalIndexHealthContributor` read it **Deferred (C2, 2026-12-09):** Needs a host-scoped Entity set. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R93 | RW2 review (2026-12-09) | On a fresh relational host, `RelationalStore.JudgesOrder` answers from the mapping before a binding exists and from the bound traits once bound, so the window declaration is not yet per host shape. Execution re-checks the bound traits: when the bound column's stored form does not keep order, `QueryCore` refuses the window before issuing SQL, and the receipt refuses it on the Window axis (the bounded read throws `NotSupportedException`). Before `RW2` that first read was served Koan-sorted and correct. `SqliteStoredEncodingsSpec` covers it | `Koan.Data.Relational` (`RelationalStore`, `RelationalBindingPlan`) and the read executor | `RW3` moved it to `RW4` (the executor binds before it compiles the plan, because binding is I/O and the compile is pure). `RW4` did not record that it did; the `C2` run settles it with `SqliteStoredEncodingsSpec` (a served result closes the row, the refusal keeps it open) **Deferred (C2, 2026-12-09):** Checked at `C2`: `ReadExecutor` does not bind the store before `ReadPlan.Compile`, so `RW4` did not deliver it. Needs a store prepare step. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R94 | RW3 review (2026-12-09) | The scope's Compose-provenance classification of filters (pinned, movable, Koan-only) and the removal of `ReadScopeFilter`'s single merged filter were not delivered in `RW3`. `ReadScopeFold.Classes` exists and is specified; Koan-only comes from the caller-supplied `TransformedMembers` set. `RW4` does not record that it delivered the classification | `Koan.Data.Core` read plan and scope | Check at `C2` whether `ReadScopeFilter` still merges; if it does, a card in the next data-spine plan **Deferred (C2, 2026-12-09):** Checked at `C2`: `ReadScopeFilter` still merges isolation and non-isolation scopes (`EntityInterceptorPipeline.cs:321`); `ReadScopeFold.Classes` has no read consumer. A card in the next data-spine plan. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R95 | RW6 review (2026-12-09) | Lexical `Search` refuses a caller scope that leaves a residual after `FilterSplitter.Split` (`EntityInterceptorPipeline.Facets.cs:32`): a missing-mechanism refusal that is not `Required`-gated. A `LexicalMatch` carries keys and scores only, so a residual needs candidate loading and widening, a new read path. The analytics no-instructions refusal is ruled a mandate and stays | `Koan.Data.Core` lexical search | Convert it to the vector residual treatment (residual over widening candidates) once lexical matches can be loaded and judged; unscheduled **Deferred (C2, 2026-12-09):** A new read path (candidate loading for lexical matches). See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R96 | RW7 review (2026-12-09) | Couchbase declares no null placement: a nullable order term is not spelled `IFMISSING(expr, NULL)`, so inside a null block the store orders by (missing-ness, id) while a seek continues by id, and Koan judges every seek that crosses a nullable member there | `Koan.Data.Connector.Couchbase` (`CouchbaseN1qlSpelling.BuildOrder` and the seek) | Spell the term, then declare `NullPlacement.Low`; proof is a Couchbase container test with a document that lacks the member beside one that holds null, streamed and keyset-paged **Deferred (C2, 2026-12-09):** Needs a live Couchbase. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R97 | ZG (2026-12-09) | The node graph resolves an explicit `zen-garden://` intent at reach for every node, and the HTTP source tool, CouchDb, SearchEngine, Mongo and MongoAtlasVector read the resolved node route. The other non-HTTP factories (Postgres, MySql, SqlServer, Cockroach, Firebird, Couchbase, Redis, SQLite and the rest) still treat only `auto` as unresolved, so a store that parses its configured connection string directly gets `zen-garden://` and fails with a driver parse error | each factory's route read (one predicate, then `binding.SourceNode.Route`) | Card `F4` (c) and (a): `ServiceIntent.IsUnresolved` and the binding's `Route(configured)` **Deferred (C2, 2026-12-09):** Card `F4` is backlog (decision `O18`). See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R98 | F3 (2026-12-09) | The `NodeNotReadyException` entry of a `FailureMap` is copied 20 times across `src` and disagrees: `MissingDependency` maps to `NotFound` (not transient) in PgVector, RedisVector, MySql, SqlServer and Firebird, to `Unreachable` (transient) in 11 maps including the shared Mongo one, and is absent from 4. Only RedisVector maps `NotConfigured`. One readiness state retries on some stores and fails on others | `Koan.Core` (`FailureMap`, `NodeNotReadyException`) | Card `F4` (a): Core classifies `NodeNotReadyException` once and the 20 blocks go **Deferred (C2, 2026-12-09):** Card `F4` is backlog (decision `O18`); the classification of `MissingDependency` needs a ruling and `forge-verify` on nine adapters. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R99 | F3 (2026-12-09) | Provisioning consent is read from `DataSourcePlan.Settings` in 10 places: `ParseConsent` in 5 factories and 3 stores, `HttpSource.Consents`, and an inline read in SqliteVec that accepts only `AllowProductionProvisioning`, so `AllowProductionDdl` does not consent there | `Koan.Data.Abstractions` (`DataSourcePlan`) | Card `F4` (b): `DataSourcePlan.ProvisionConsent` is the one read **Deferred (C2, 2026-12-09):** Card `F4` is backlog (decision `O18`). See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R100 | RW5 review (2026-12-09) | Six `RW5` changes have no spec that fails without them: the raw provider `q` window when `WindowApplied` is false, removal of the `Koan-InMemory-Paging` header and `RepositoryHandledPagination`, the `DeleteWhere` non-pipeline feed, mass delete over the seek stream, the MCP domain-verb single read, the Jobs lane-head seek walk with the claim predicate per chunk | the Web, Mcp, Jobs and Data.Core suites | The `C2` run covers them through existing assertions; a spec for each that fails on the old code, where the run shows none does **Deferred (C2, 2026-12-09):** The `C2` clustered rerun covers the six changes through existing assertions; a spec per change follows only where the rerun shows none fails on old code. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R101 | RW7 review (2026-12-09) | A descending string seek on a nulls-low store gains an `OR IS NULL` disjunct that may weaken index range use on large relational tables | relational spelling of the seek | Measure on a large table at `C2`; no change before a measure **Deferred (C2, 2026-12-09):** Needs a measure on a large relational table. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R102 | C1 (2026-12-09) | Six test fixtures still probe a container and then bind it: `Auth.Integration`, `Auth.Server`, Chroma, ElasticSearch, `AiSeveralServersSpec`, `RootTrustSpec` | `Koan.Testing` fixtures | Bind first and let the host's node probe it, or take the endpoint from the fixture's own readiness; at `C2` **Deferred (C2, 2026-12-09):** Each fixture change is proved only in a Docker run. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R103 | C1 (2026-12-09) | The 29 Docker suites keep `DisableTestParallelization` for a reason `T4` and `T6` made false (the shared host and the shared state are gone) | the Docker suites' assembly attributes | Remove the attribute per suite and rerun; a suite stays serial only for a named external, singular resource **Deferred (C2, 2026-12-09):** Removal is proved only by a Docker rerun. See [deferred capabilities](../../engineering/deferred-capabilities.md) section 10. |
| R104 | C1 (2026-12-09) | Four convergence regressions found by the whole run: the `DataProviderSelection` probe on the old factory contract, the Weaviate explicit intent (no owner after `V12`), the Couchbase partition hashed case-sensitively (`X2`), and the production provisioning gate reading the process environment (`966764baf`) | various | **Done** (`9b834405b`; `ZG`; `8a67eed84` and `6b8f44b55`; `e4009c6f8`). The cutover `Unspecified` `DateTime` failure predates the convergence and is fixed in `dab4e2fa4` |
| R105 | Z3 (2026-12-09) | Four [FINDINGS](FINDINGS.md) rows still show their symptom in the current source, and one residual of `R7`. `R4`: Firebird, SQLite and DuckDB `IsMissingStoreError` treats any driver exception as "table absent". `V1`: `VectorMetadataMaterializer` writes an enum as its number while `VectorFilterReader.NormalizeClrScalar` formats the enum name, so an enum metadata filter cannot match a stored value. `D7`: the Mongo, Redis, Sqlite and DuckDB configurators implement `IConfigureOptions<T>` directly, not `AdapterOptionsConfigurator<TOptions>`. `C1`: the payload-limit check is repeated in `EventCoordinator`, `TransportCoordinator` and `FrameworkSignalRuntime` (about five sites). `R7` residual: DuckDB maps every `Constraint` error type to `UniqueConflict` | `Koan.Data.Connector.Firebird`, `Sqlite`, `DuckDb`; `Koan.Data.Vector` (`Runtime`); `Koan.Data.Core` (`Filtering`); the Mongo, Redis, Sqlite and DuckDB option configurators; `Koan.Communication` | **Done** (`04ef1418b`, `56477fd92`, `1112e0eb3`, `28e893f69`, `c436cf9c0`; FINDINGS rows marked) |

## Owner decisions

Nine are waiting (2026-12-08). None blocks the phase 5 queue before the card named in its last column. The
recommendation is the consultant's; the decision is the owner's.

| # | Question | Recommendation | Blocks |
|---|---|---|---|
| O1 | Local `dev` is far ahead of every remote and the work since 2026-12-02 exists on one disk. Push to a remote branch, or keep it local? | Push `dev` to a remote branch now; it releases nothing | nothing |
| O2 | Amend ARCH-0152 §2 from "pillar facets" to "facets by concern, pillars as consumers", as [PLAN.md](../../initiatives/data-spine/PLAN.md) M2b and M2c found? | Yes: three of the four facets live in `Koan.Data.Core` | **Decided 2026-12-08: the owner accepted the recommendation (amend).** No longer blocks `Z3` |
| O3 | ARCH-0153 items 2 to 7 (scope identity, variant state machine, vector pipeline split, composed conformance, options schema, naming service): do now, or hold? | Hold as a backlog pulled by a defect or an application need. `F1` and `F2` answer the duplication behind items 6 and 7; item 5 reverses ARCH-0151's inheritance and should be reconsidered | **Decided 2026-12-08: the owner accepted the recommendation (hold as backlog).** Blocks nothing |
| O4 | `R79`, reframed by the read window: a sorted stream seeks through `Keyset`; how are null sort values segmented, given provider-defined null placement? | Options and costs to be written by `RW7` | **Decided 2026-12-08: declared placement.** The store declares where it puts nulls; the seek key carries a null-segment flag and continues within or past the null block; a store that declares nothing has Koan judge that order. `RW7` builds it |
| O5 | The size gap `Z2` will report: accept with revised estimates, or ask for cards? | Decide after `Z2` and `F3`, on the per-adapter explanations | **Decided 2026-12-08 in advance: accept with revised estimates.** An adapter above twice its estimate with an unexplained part gets a row in `deferred-capabilities.md`, not a card. No longer blocks `C2` **Applied in `Z2` (2026-12-09):** revised estimates recorded; eight deferred rows. |
| O6 | What `dev` becomes on release (2.x or a new major), and whether `CLAUDE.md`'s compatibility text or the "no consumers, break and rebuild" rule governs | Decide before the release, after `C2` | release |
| O7 | The test host's default store (card `T2`): InMemory, or SQLite in memory per host so the SQL paths stay tested in Data.Core | Consultant: InMemory as the default, with SQLite in memory a one-verb choice for the specs that test SQL paths; the relational suites keep their own stores | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T2` |
| O8 | Which Entities boot readies a table for (card `T2`): every Entity the host composed, or only those on its default route | Consultant: every Entity the host composed that routes to a source holding transactions; the per-host set is compiled once per shape | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T2` |
| O9 | A hostless Entity call, with no host scope in the flow (card `T4`): throw `MissingHost`, or have every entry point enter the scope so it cannot happen | Consultant: both. Entry points (`RunAsync`, `StartKoan`, the test host) enter the scope, and a read that still finds none throws `MissingHost` naming the entry point | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T4` |
| O10 | When a catalog may be declared into (events, roles, analytics questions, job schedules and observers, entity schedules, Canon rules, managed fields, operation overrides) (card `T5`) | Consultant: Only while a host composes (`AddKoan(...)`, `IConfiguredEntity.Configure`, a module `Register`); after `Build()` a declaration throws. One Core owner (`KoanCompositionScope.Declare`/`Attach`/`Find`) replaces the fallback catalogs, their seeding and every `Reset`; Canon's gateway becomes a stateless facade | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O11 | `KoanEnv` with no process snapshot (card `T5`) | Consultant: A per-host `KoanEnvironment` singleton; a hostless read uses immutable process facts (container, CI, real process start, one session id per process); `KoanEnv.Gate` takes consent from the host's posture; the public `KoanEnv.Provenance` static is deleted | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O12 | Configuration precedence (card `T5`) | Consultant: Koan reads deployment input only from the host's `IConfiguration`; the raw environment read before it goes, so standard last-source-wins applies; `KOAN_BOOT_LENIENT` becomes the host key `Koan:Boot:Lenient`; specs stop writing process variables | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O13 | Background workers (card `T5`) | Consultant: Keep `Koan:BackgroundServices:Enabled` (on for applications, off in test hosts); every periodic worker registers through `AddKoanWorker<T>()`, which honours it by construction; delivery and serving services stay ungated; a spec that needs a worker asks for it | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O14 | A transition declares `[Access]` but the host has no access evaluator (card `T5`) | Consultant: Warn once per host and allow | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O15 | `AggregateConfigs` and `TestHooks` (card `T5`) | Consultant: Delete outright | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O16 | Embedding and media-analysis registries (card `T5`) | Consultant: Per-host plans derived from the host-filtered generated entity discovery; the process registries and the reflection scan go; an assembly without the generator declares through a composition-only verb | **Decided 2026-12-08: the owner accepted the recommendation.** No longer blocks `T5` |
| O17 | `Entity.Transition(user)` gates through the host's access evaluator, which ignores `AgentGrants` and row predicates that HTTP and MCP apply (card `T5`, access item 7) | Consultant: the Web evaluator delegates to the same gate HTTP and MCP use, so one transition has one answer on every surface | Accepted 2026-12-08 (owner): use the same gate as HTTP and MCP. Delivered in card `T6` |
| O18 | Card `F4` (the `F3` proposal): one owner for the misconfigured descriptor, provisioning consent, the `auto` test, `NodeNotReadyException` classification, probe results and the store route, closing `R97` to `R99` | Consultant (`F3`): after `Z2` and before `Z3`; `Z3` has passed, so after `C2` triage, because it changes the classification of five failure maps and needs `forge-verify` on nine adapters; the drift in `R98` and `R99` is live | **Decided 2026-12-09 (consultant ruling): backlog.** Card `F4` is a row in [deferred capabilities](../../engineering/deferred-capabilities.md) section 10; `R97` to `R99` are deferred with it. Blocks nothing |

Stated by the owner on 2026-12-08: "I'm completely fine with architecture realignment regardless of splash damage or
break-and-rebuild needs." A defect found in a structure the [read-window sketch](../../initiatives/data-spine/READ-WINDOW.md) removes is
therefore carried into the rebuild as a red acceptance spec, not patched in place (sketch §7).

Decided on 2026-12-02: the core and data specs are accepted, and the owner decided the five family questions;
each page's section 12 (auth: section 7) holds the full text.

| Page | Question | Decision |
|---|---|---|
| [ai](specs/ai.md) | Restricting a vendor to cloud or CLI | Cloud and CLI are separate adapters, named in `Koan:Providers`. With nothing configured, election probes locally and prefers a usable CLI |
| [messaging](specs/messaging.md) | Mesh signing key | A configured `Secret` resolved by core; a fixed development key outside Production with a boot warning; no key in Production means no authenticated lane, degraded, still running |
| [messaging](specs/messaging.md) | Redis pub/sub transport | Its own package, `Koan.Communication.Connector.Redis`; connectors grouped by technology, a sub-layer when a group's second adapter arrives |
| [cache](specs/cache.md) | Store failure on a cache call | Never fails the call: reads miss, writes and removes are dropped, the node degrades and warns. Lost removes are replayed on recovery, or the generation is bumped |
| [auth](specs/auth.md) | Test provider outside Development | The standard `KoanMagic` gate: on in Development, on by `Enabled=true` elsewhere, and in Production only when also unlocked |

One rule runs through three of them: a missing or failing part degrades its node with a reason and warns at
boot; it does not stop the host.

Questions that are a store's own (DuckDB constraint codes, CouchDB pushed sorts, Mongo transactions,
`IgnoreCase` pushdown, DynamoDB native TTL, native score meaning per vector store, write visibility on Chroma
and Redis vector) are settled by measurement inside their phase 3 task, not by the owner.

## Entries

### B1 · Baseline — Done

**Commit:** the child of `84db11d36`. **Lead:** Sonnet session, 2026-12-02, in the main checkout (the app could not
create a worktree).

`forge-verify -All` at `84db11d36`: record 14 of 14 adapters green; vector 10 of 11 green, Milvus not run (its
fixture's `minio/minio` image cannot be pulled). Adapter sizes and the guard counts are in
[BASELINE.md](BASELINE.md).

**What the baseline does not cover.** `forge-verify` runs only the `Aodb` conformance specs: 6 per record adapter
(11 for Mongo) and 28 per vector adapter. It is not a connector's whole test project, and the three known
Firebird failures sit outside it. D8 records the whole matrix before any family is rebuilt. Until then a task
that touches the data pipeline also runs the whole test projects of the docker-free connectors (acceptance
contract, item 3).

### C1 · `BoundedMemo` — Done

**Commit:** `84db11d36`. **Reviewed:** consultant, 2026-12-02. **Lead:** Opus session, 2026-12-02.

**Explore summary.** Task: one public bounded, single-flight memo in `Koan.Core`, replacing Data's internal
`BoundedSingleFlightCache`. Intent and expression: a layer or adapter holds per-key values or resources with
`new BoundedMemo<TKey,TValue>(capacity, ...)` and `Get` / `Rent`; no registration, no option type. Guarantee: one
creation per key however many callers ask at once, a bound that evicts the least recently used instead of refusing,
failures not kept unless declared, and a rented resource never disposed while leased. Corrections: a creation that
asks for its own key throws instead of waiting for itself; a key used through both `Get` and `Rent` throws. Code
read: `BoundedSingleFlightCache` (with its trimming note), its two readers `DataService` and `DataSourceRegistry`,
`KeyedLeaseGate` (the separate primitive core 5.1 keeps), and the Data specs that pinned the old at-capacity throw.
Owner: `Koan.Core.Concurrency`, beside `IKeyedLeaseGate`. Disposition: old type rebuilt as the core tool and deleted.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13`, which this task does not touch (not new) |
| `BoundedMemoSpec` (14 specs) in `Koan.Core.Tests` | 14/14 passed, three runs; the whole project 391/391 (including `AsyncSuffixConformanceSpec`) |
| `Koan.Tests.Data.Core` | 1001/1001 passed, exit 0 (run before the review change; the two spec classes below re-ran after it) |
| `Koan.Data.Cutover.Tests`, `DefaultRouteTransitionSpec` (NK-170) | 7/7 passed |
| `AggregateConfigHostOwnershipSpec`, `SourcePolicySpec` after the review change | 55/55 passed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Public surface.** `BoundedMemo<TKey,TValue> : IAsyncDisposable`: constructor `(capacity, expireAfter?,
keepFailuresFor?, comparer?, time?)`; `Get(key, Func<TKey,TValue>)`; `Get(key, Func<TKey,CancellationToken,
ValueTask<TValue>>, ct)`; `Rent(key, same factory, ct)` returning the nested `Lease : IAsyncDisposable` with
`Value`; `TryGet(key, out value)`; `DisposeAsync()`.

**Deviations from the card.**

1. *Two Data specs changed their expectation*, because core 5.1 changes the property they pinned (at capacity:
   throws → evicts the least recently used). `AggregateConfigHostOwnershipSpec.Repository_capacity_rejects_before_
   constructing_an_unadmitted_provider_resource` became `Repository_capacity_evicts_the_least_recently_used_route`;
   it counts creations per Entity because the host's outbox worker also takes a repository and shares a bound of 1.
   `SourcePolicySpec.Source_catalog_rejects_duplicates_capacity_and_every_change_after_freeze` now checks that a
   full plan cache admits a new plan; the source-catalog capacity check in it is unchanged.
2. *The `supersedes` admission hook (NK-170) is gone*, with `DataService.CacheKey.Supersedes`. A repository whose
   binding has moved on is never asked for again, so least-recently-used eviction removes it; the NK-170 cutover
   spec still passes.
3. *Expiry and failure retention are declared per memo* (constructor) and measured per entry from its creation.
   No caller in the spec needs a lifetime chosen by the factory.
4. *Two `Get` overloads*, synchronous and async. Data's readers are synchronous, and the other way would put
   sync-over-async at every synchronous caller. `Rent` is async only.
5. *One top-level type with a nested `Lease`*; `Rent` cannot return a lease without one.
6. *`TryGet` keeps the old type's semantics* (waits for a creation in another flow, reads absent for one in this
   flow) through an `AsyncLocal` record of the creations in progress instead of a re-entrant monitor. The same
   record turns a creation that asks for its own key into a correction; the old type recursed into the factory.
7. *Ownership follows the verb*: `Get` values are never disposed, `Rent` values are, and mixing them on one key
   throws. The memo is `IAsyncDisposable` so that C4's client holder can release connections at shutdown.
8. *Review change (consultant, 2026-12-02).* Eviction at capacity prefers the least recently used entry whose
   creation has finished, and drops one still being created only when every entry is; otherwise a full memo
   admitted a second creator for a key in flight. Spec:
   `At_capacity_a_finished_entry_is_evicted_before_one_still_being_created`. The consultant accepted the surface,
   `TryGet`'s semantics, dropping `Supersedes`, and memo-wide `expireAfter` (deviation 3).
9. The old constructor's `name` parameter is gone: it named the cache in the at-capacity error, which no longer
   exists. `Koan.Core.Tests` gained a `Microsoft.Extensions.TimeProvider.Testing` reference (already centrally
   versioned) for the expiry specs.

**Renames.** `GetOrAdd` → `Get`; `TryGetCompleted` → `TryGet`. The type keeps the spec's name.
**Types deleted.** `Koan.Data.Core.Runtime.BoundedSingleFlightCache` (the namespace had no other type).
**Bridge users remaining.** Legacy repository path: not yet created. `IDescribesCapabilities`: 31 files in `src`.
**Adapter lines.** No adapter changed.

**Seen, not done.**

- CS0419 (ambiguous `cref` to `Verify`) in `src/Koan.Identity/Audit/AuditChain.cs:13`.
- `docs/MEMORY.md:653`, `FINDINGS.md` D6 and the data-root inventory still name `BoundedSingleFlightCache`. They are
  dated records and evidence, so this task leaves them as they are.

### C2 · Failure kinds, `Secret`, `CredentialResolver` — Done

**Commit:** the child of `d4e2f5fb6`. **Reviewed:** consultant, 2026-12-02, no change asked. **Lead:** Opus
session, 2026-12-02, in the main checkout.

**Explore summary.** Task: give every adapter family one failure vocabulary, one map from native failures to it,
and one way to hold and find a credential, in `Koan.Core`; re-express data's and AI's kinds over it. Intent and
expression: an adapter declares `new FailureMap(...).For<TException>(readCodes, (code, kind), ...)` and resolves
`new CredentialResolver().FromOptions(key, value).FromEnvironment(names)` and calls `TryResolve`; no registration, no option
type. Guarantee: a failure means the same thing in every family and is never read from message text; a credential
never prints and compares in fixed time. Corrections: a code mapped twice or to `Unknown`, a type declared twice,
a family kind that refines nothing, and a resolver that declares sources after "none expected" are refused where
they are written. Code read: `DataFailureKind`, `DataFailure`, `DataFailureCorrections`, `DataFailurePolicy`,
`UniqueValueConflicts`, `DataJobLedger.ClaimNext`, the seven data classifiers, `AiProviderFailure`,
`AiProviderFailureKind`, `AiProviderException`, `AiSecretRedactor`, `AiProviderProblem`, `OpenAiWireDialect.
ResolveApiKey`, `Koan.Core.Configuration`, `KoanEnv`, `Redaction`, `EnvironmentGateConformanceSpec`. Owners:
`Koan.Core.Failures` (new folder; `Koan.Core.Adapters` is deleted by C5) and `Koan.Core.Security`. Disposition:
`AiProviderFailureKind` deleted; `DataFailureKind` rebuilt as the two kinds data adds; AI's classification rebuilt
on two maps; data classifiers kept, their kind names moved.

**Public surface.** `Koan.Core.Failures`: `AdapterFailureKind` (`Unknown`, `Unreachable`, `Timeout`, `Unauthenticated`,
`Forbidden`, `RateLimited`, `Overloaded`, `InvalidRequest`, `NotFound`, `Conflict`, `Transient`); `FailureMeaning`
(`Kind`, `FamilyKind`, implicit from a core kind); `FailureMap` (constructor from codes that arrive without an
exception; `For<TException>(readCodes, codes)` and `For<TException>(meaning)`; `Classify(string?)`,
`Classify(int)`, `Classify(Exception, out string?)`); `AdapterFailureException` (`Kind`, `NativeCode`, `RetrySafe`,
`RetryAfter`). `Koan.Core.Security`: `Secret` (`Reveal()`, `Marker`, fixed-time `Equals`, `==`, `!=`);
`CredentialResolver` (`NoneExpected`, `Expected`, `Sources`, `FromOptions`, `FromEnvironment`, `FromFile`,
`FromDiscovery`, `TryResolve(configuration, out secret, out source)`). Data: `DataFailureKind` (`UniqueConflict`,
`CrossScope`); `DataFailure` takes a `FailureMeaning` or a `DataFailureKind` and exposes `Kind` (core) and
`DataKind`; `DataFailure.CoreKindOf(DataFailureKind)`.

**How a family adds kinds.** It declares an enum of only the kinds it adds and states, in one switch, the core kind
each refines (`DataFailure.CoreKindOf`). A map entry carries `new FailureMeaning(coreKind, familyKind)`; the family
matches `meaning.FamilyKind is DataFailureKind.UniqueConflict`, everyone else reads `meaning.Kind`. Core stays
non-generic and knows no family: `FamilyKind` is typed `Enum?`, a boxed value of the family's enum, chosen over a
string (a string set is what the Capabilities mandate forbids), an `int` (untyped, collides across families) and a
class-per-kind (cannot be a constant pattern or an attribute argument, which the AI specs use).

**`Secret` is a sealed class.** Logging, formatting and serializers take arguments as `object`: a class arrives as
itself, so `ToString` (`[secret]`) is its only text however it is passed, and it has no public property for a
structured logger or serializer to read (JSON writes `{}`). A struct would add a `default` that looks like a
credential and holds none; an absent credential is a null `Secret`. Equality compares SHA-256 digests taken at
construction with `FixedTimeEquals`, so neither content nor length shows in its timing.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 428/428 passed; 37 new: `FailureMapSpec` 21, `SecretSpec` 8, `CredentialResolverSpec` 8 |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Tests.AI.Unit` (covers `AiProviderFailure`) | 422/422 passed |
| `Koan.AI.Web.Tests`; AI connector tests OpenAI, Anthropic, Gemini (readers moved) | 29/29; 68 passed, 4 skipped; 58 passed, 3 skipped; 54 passed, 2 skipped (the skips are the live-provider specs, which need keys) |
| Whole projects InMemory, Json, Sqlite | 59/59, 45/45, 340/340 |
| Classifier unit specs Firebird, MySql, SQL Server (readers moved; the rest of those projects need Docker) | 4/4, 5/5, 5/5 |
| `Koan.Tenancy.Tests` `TenantUniqueIndexSpec` (reader moved) | 1/1 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Deviations from the card.**

1. *`DataFailurePolicy` does not consume a `FailureMap` yet.* The data classifiers stay (the brief: their logic
   moves with the family rebuild), and they state per exception what a kind cannot: Mongo's bulk duplicate is
   `CommitOutcome.Unknown` while a single one is `NotCommitted`. Turning them into maps would change behaviour.
   `DataFailure` already takes a `FailureMeaning`, so the rebuild builds it from the map's answer. *Ruling:* D7 owns
   the layer side (outcome, dispositions and the Problem word derived from the kind; register R8, R9); each
   family rebuild turns its own classifier into a map.
2. *`FailureMap` keys are an exception type and a native code*, as amended core 9 (`127596f21`) says, not native
   codes alone: `For<TException>(readCodes, codes)`, `For<TException>(meaning)` for a type that decides alone, and
   `Classify(Exception, out nativeCode)` walking inner exceptions. Codes that arrive without an exception (stream
   events, exit codes, statuses) keep the constructor and `Classify(string)` / `Classify(int)`.
3. *`DataFailureKind` keeps only what data adds:* `UniqueConflict` (over `Conflict`) and `CrossScope` (over
   `Forbidden`). Moved to core: `Unknown`, `Authentication` → `Unauthenticated`, `Authorization` → `Forbidden`,
   `Unavailable` → `Unreachable`, `Timeout`, `Conflict`, `MissingTarget` → `NotFound`. Deleted, no producer anywhere:
   `Configuration`, `PolicyDenied`, `InvalidShape`, `Constraint`, `Conversion`, `Cancelled`. `CrossScope` has no
   producer until `CrossScopeWriteException` (data spec, D phase). `DataFailureCorrections` is keyed by
   `(AdapterFailureKind, DataFailureKind?)`.
4. *`AiProviderFailureKind` is deleted:* AI adds no kind today (a refused answer comes with the AI rebuild).
   `Upstream` became `Unknown`. `AiProviderException` keeps `HttpRequestException` as its base; rebasing on
   `AdapterFailureException` belongs to C3 or the AI rebuild, where `AdapterHttp` throws.
5. *AI's classification reads two `FailureMap`s* (`AiResilienceConstants.Failures.VendorCodes` and `.Statuses`),
   replacing four code arrays and a status switch; same precedence, same results. It is the map's first production
   reader.
6. *`UniqueValueConflicts` matches `DataKind == UniqueConflict`* instead of the code string `"unique-value"`. The
   code stays: it is also the public Problem word.
7. *SQL Server's deadlock keeps `Conflict`* (same behaviour, new name). Core says `Transient`; see below.
8. *New type not named by the spec:* `FailureMeaning` (the map's answer: core kind plus family kind). Without it the
   map could not yield a data kind and still give every reader a core kind.
9. *The sweep* touched 39 existing code files (18 production, 21 tests) and deleted one, at the brief's limit of about 40, plus 6
   documentation pages.

**Renames.** `AiProviderFailureKind.*` → `AdapterFailureKind.*` (`Upstream` → `Unknown`); `DataFailureKind` values
as in deviation 3; `AiResilienceConstants.VendorCodes` → `AiResilienceConstants.Failures`.
**Types deleted.** `Koan.AI.Resilience.AiProviderFailureKind`.
**Bridge users remaining.** Legacy repository path: not yet created. `IDescribesCapabilities`: unchanged by this task.
**Adapter lines.** Seven data classifiers: one kind name each (SQL Server two lines and a using); net zero. Gemini:
one kind name and a using. No adapter adopts `Secret` or `CredentialResolver` (C8).

**Consolidation seen.**

- `src/Koan.AI/Resilience/AiSecretRedactor.cs:12` and `src/Koan.Core/Redaction.cs:16`: two redactors with their own
  key lists. Seam: core's `Redactor` (C3).
- `src/Connectors/AI/OpenAI/Infrastructure/OpenAiWireDialect.cs:147`, `OpenAiModule.cs:94` and
  `OpenAiAdapterContributor.cs:129`: one connector finds its key three ways, two with a raw environment read. Seam:
  `CredentialResolver` (C8).
- `DuckDbFailureClassifier.cs:19`, `FirebirdFailureClassifier.cs:35`, `MongoFailureClassifier.cs:26`,
  `MySqlFailureClassifier.cs:30`, `SqlServerFailureClassifier.cs:82`, `SqliteFailureClassifier.cs:17`,
  `PostgresFailureClassifier.cs:18`: each restates the unique-conflict code with `NotCommitted`, `Never`, `Never`, and
  each sets `FailureCode`. Seam: data's layer derives commit outcome and dispositions from the kind (deviation 1).
- `UniqueValueConflictException.cs:16` (`FailureCode`) is set by the seven classifiers above and read as a Problem word by
  `CommandExtensions.cs:83`, `EntityEndpointService.cs:2106` and `McpRpcHandler.cs:252`. Seam: the word follows from
  `DataFailureKind.UniqueConflict` in one place.
- `AiTransientRetryHandler.cs:120` restates 429, 503 and 529 beside `AiResilienceConstants.Failures.Statuses`. Seam:
  `AdapterHttp`'s retry reads the kind (C3).
- Fixed-time comparison is written by hand in `OAuthProtocolEndpoints.cs:554` (with its own length guard) for a
  client secret. Seam: `Secret` (auth rebuild).

**Seen, not done.**

- SQL Server error 1205 (deadlock victim) is `Conflict`; core 5.8 calls it `Transient`. With the relational rebuild.
- `Koan.Core.Configuration.Normalize` turns `_` into `:` in a key with no colon, so `FromEnvironment("OPENAI_API_KEY")`
  also accepts `OPENAI__API__KEY` and the configuration key `OPENAI:API:KEY`. Harmless, but wider than the name.
- CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13`.

### C3 · `AdapterHttp` — Done

**Commit:** the child of `ca894ee68`. **Reviewed:** consultant, 2026-12-02; three changes asked and made (the
failed-body read under the deadline, one transient predicate, one public status meaning). **Lead:** Opus session, 2026-12-02, in the main
checkout.

**Explore summary.** Task: one HTTP client an adapter is handed, already bound to its route, credential, timeouts and
redaction, with retry decided per call by a scope and the failure's kind, and one redactor (core 5.5, 5.6, the Retry
mandate in 3, the table in 9, decision 3 in 12). Intent and expression: an adapter declares an `HttpProfile`, the
module calls `AdapterHttp.Create(profile, route, secret, time)`, and each call is
`http.Send(request, RetryScope.Safe, ct: ct)` or `http.Send(method, path, value, typeInfo)`. Guarantee: a timeout on
every call; a retry only for a `Safe` call with a replayable body whose failure kind is transient; a stream never
resent after its headers; a failed answer reaches the family as at most 8 KiB with every secret the call carried
removed; the credential only reaches the bound route's origin. Corrections: a profile without a finite timeout, an
attempt count outside 1 to 10, or a credential with no header to carry it is refused at `Create`. Code read:
`AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter`, `AiSecretRedactor`, `AiProviderFailure`,
`AiProviderException`, `AiResilienceConstants`, `AiRetryOptions`, `Koan.Core.Redaction` and its 25 readers, the
four adapters and their modules, `AtprotoHttp` (the private-address guard), `FailureMap`, `BoundedMemo`. Owners:
`Koan.Core.Http` (new folder) and `Koan.Core.Redactor`. Disposition: four AI types deleted, two rebuilt on core
(`AiProviderFailure`, `AiProviderException`), `Redaction` renamed and widened.

**Public surface.** `Koan.Core.Http`: `AdapterHttp` (`Create(HttpProfile, Uri route, Secret?, TimeProvider)`,
`Handler(HttpProfile, TimeProvider)`, `At(Uri)`, `Send(HttpRequestMessage, RetryScope?, stream, neverCapture, ct)`,
`Send<T>(HttpMethod, path, T, JsonTypeInfo<T>, RetryScope?, stream, neverCapture, ct)`, `Route`, `Profile`,
`HasCredential`, `Dispose`, and the static `MeaningOf(HttpStatusCode)`: what a status means when a map does not
say); `HttpProfile` (`Timeout` required, `MaxAttempts` 3, `BaseDelay` 1 s, `MaxDelay` 30 s,
`CredentialHeader`, `CredentialScheme`, `SecretHeaders`, `SecretQueryKeys`, `Failures`, `ReadCodes`, `Fail`,
`UserDirected`); `RetryScope` (`Safe`, `Never`); `HttpFailure` (`Meaning`, `Kind`, `Status`, `NativeCode`,
`RetrySafe`, `RetryAfter`, `Attempts`, `Capture`). `Koan.Core.Failures`: `AdapterFailureKinds.IsTransient(this
AdapterFailureKind)`, the one answer to which kinds waiting can clear. `Koan.Core`: `Redactor` (`DeIdentify` as before, `Redact(text,
knownSecrets, maxLength)`, `CaptureLimit` 8192, `Replacement`). `Koan.AI.Resilience`: `AiProviderFailure.Profile(provider,
setupHint, retry, timeout)`, `AiProviderFailure.Create(HttpFailure, provider, setupHint)`,
`AiRetryOptions.Resolve(IServiceProvider)`; `AiProviderException` now derives from `AdapterFailureException`.
Connectors: each adapter's constructor takes an `AdapterHttp`; `AnthropicAdapter.CreateHttp`, `GeminiAdapter.CreateHttp`,
`OpenAiAdapter.CreateHttp`, `GlmAdapter.CreateHttp` are internal.

**How the parts sit.** One `Pipeline` (a `DelegatingHandler`) over the sockets handler does retry, the deadline and
the attempt count; `AdapterHttp` attaches the credential, resolves a relative path against the route, classifies a
failure and builds the family's exception through `HttpProfile.Fail`. `At(route)` shares the binding (profile,
credential, clock, client) and holds nothing per route, so no `BoundedMemo` was needed and C4's route holder has
nothing to replace (ruling 3). Classification is profile codes read from the body, then the status through the
profile's map, then core's status meanings (`AdapterHttp.MeaningOf`; a 5xx with none is `Transient`); retry reads only
whether the resulting kind `IsTransient()` (`Unreachable`, `Timeout`, `RateLimited`, `Overloaded`, `Transient`),
closing R10. One deadline bounds the whole call: the send, every retry wait, and the read of a failed body, so a
failed stream whose body stalls surfaces as `Timeout`. The adapter never holds the route
and the revealed key together: the key is revealed only inside `AttachCredential`, per request.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 462/462 passed; 34 new: `RetryScopeSpec` 11, `AdapterHttpSpec` 15 (one for the failed-body deadline), `RedactorSpec` 8 more |
| `Koan.Tests.AI.Unit` | 404/404 passed (was 422: `AiTransientRetryHandlerSpec` deleted, its generic cases now in `RetryScopeSpec`; `AiProviderFailureSpec` and `AiRetryClassificationSpec` drive a real `AdapterHttp`; stream status cases now pin `Transient`, `Unreachable`, `Timeout`) |
| `Koan.AI.Web.Tests` | 29/29 passed |
| AI connector tests Anthropic, Gemini, OpenAI | 58 passed, 3 skipped; 54 passed, 2 skipped; 68 passed, 4 skipped (the skips are the live-provider specs, which need keys) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0 |

**Deviations from the card.**

1. *The sweep is larger than the ruling's count.* The ruling (consultant, 2026-12-02: "proceed with (a), all ~51
   files in one task", the 25 `DeIdentify` readers strictly renamed, the `AiProviderException` rebase approved, one
   shared handler with `At(route)`) estimated about 51 files. The task touched 68 existing code files (5 deleted,
   26 production rewrites or renames beyond the 25 readers counted below, the rest tests), added 9 (5 core types, 3
   core spec files, 1 AI test helper), and changed 11 documentation pages. The excess is test code: the connector
   suites build their adapters in 12 support and spec files, and the AI unit suite in 3 more, which the estimate did
   not count. The 25 `Redaction.DeIdentify` changes are the rename alone; no reader needed more.
2. *Behaviour changes in the four AI adapters,* all following from deciding on the kind: a connection failure, 408,
   500, 502 and 504 are now retried for `Safe` calls (before: 429, 503 and 529 only); an overload status whose body
   carries a final vendor code (`insufficient_quota` on 503) is no longer retried; a connection failure or the timeout
   surfaces as `AiProviderException` with kind `Unreachable` or `Timeout` instead of a raw `HttpRequestException` or
   `TaskCanceledException`; a 500 is `Transient` and a 502 `Unreachable` (before: `Unknown`);
   `AiProviderException.IsTransient` covers the five retried kinds (before: `RateLimited` and `Overloaded`); a status
   inside a stream error event that the AI map does not list now means what `AdapterHttp.MeaningOf` says (500
   `Transient`, 502 `Unreachable`, 408 `Timeout`; before: `Unknown`), so the same status has one kind from either
   path (consultant review); the key
   is resolved once when the client is bound instead of per request; the credential is sent only to the configured
   base's origin, so the OpenAI image download (another origin) carries none and is sent `neverCapture`.
3. *`AiProviderException` derives from `AdapterFailureException`,* no longer `HttpRequestException`, and keeps
   `StatusCode` as its own property; four assertions changed (ruling 2). `Kind` and `RetryAfter` are inherited.
4. *The four adapters still serialize their payloads themselves* (anonymous types and dictionaries through their own
   `WireJsonOptions`) and send `StringContent`. `Send<T>` with `JsonTypeInfo<T>` exists, is NativeAOT-clean and is
   proved by `RetryScopeSpec`, but has no production reader yet: moving the wire types to source-generated contexts
   is the AI rebuild's, outside "only what the four moved adapters need".
5. *`UserDirected` has no production reader.* Atproto keeps its own copy (not moved, per the brief); the guard is
   proved by `AdapterHttpSpec` against loopback, private, link-local and IPv6 loopback addresses.
6. *Test seam:* `AdapterHttp.Create(..., HttpMessageHandler transport)` is internal, opened to `Koan.Core.Tests` and,
   with a new `InternalsVisibleTo`, to `Koan.Tests.AI.Unit` (the AI retry classification specs and the connector
   specs there). The connector test projects drive a real socket server and need no seam. `Koan.AI.Web.Tests` builds
   its `HttpFailure` by hand through the public API.
7. *Leak fixed on the way:* the pipeline did not dispose a 429 whose body read was cancelled; it now does (found by
   the ported `AiRetryClassificationSpec`).
8. *New types not named by the spec:* `HttpFailure` (what the family's factory receives: kind, status, code,
   attempts, wait, redacted capture) and `AdapterFailureKinds` (the one `IsTransient` predicate, consultant review). New member: `AiRetryOptions.Resolve`, replacing
   `AiHttpClientFactory.ResolveRetryOptions`.

**Renames.** `Koan.Core.Redaction` → `Koan.Core.Redactor`; `RedactionSpec` → `RedactorSpec`;
`AiTransientRetryClassificationSpec` → `AiRetryClassificationSpec`; `AiResilienceConstants.Failures.VendorCodes` and
`.Statuses` → one `AiResilienceConstants.Failures.Map`; `OpenAiAdapter.AttachHeaders` → `AttachAccountHeaders`,
`AnthropicAdapter.AttachHeaders` → `AttachVersion`, `GeminiAdapter.AttachApiKey` → `RequireApiKey`.
**Types deleted.** `AiHttpClientFactory`, `AiTransientRetryHandler`, `AiRetryAfter`, `AiSecretRedactor`; the spec
`AiTransientRetryHandlerSpec` (its generic cases are now `RetryScopeSpec`). Removed members:
`AiProviderFailure.EnsureSuccess`, `AiProviderFailure.Create(HttpResponseMessage, ...)` (both overloads).
**Bridge users remaining.** Unchanged by this task.
**Adapter lines.** The four adapters lose their client construction, per-endpoint client cache, key attachment and
`EnsureSuccess` calls; each gains a `CreateHttp` and a private `Send` that logs and rethrows.

**Consolidation seen.**

- `src/Connectors/Web/Auth/Atproto/Protocol/AtprotoHttp.cs:26` (`NonPublicV4`, `NonPublicV6`, the
  `ConnectCallback` at `:38`) is the same user-directed guard as `AdapterHttp`. Seam: `HttpProfile.UserDirected`
  (auth rebuild).
- Five vector clients restate a transient status list with their own retry loop: `ChromaClient.cs:94`,
  `MilvusClient.cs:86`, `QdrantClient.cs:88`, `WeaviateClient.cs:94`, `SearchEngineClient.cs:132`. Seam:
  `AdapterHttp` (vector rebuild).
- `sp.GetService<TimeProvider>() ?? TimeProvider.System` is written in 7 places in `src`, 4 of them the AI modules
  (`AnthropicAiModule.cs:32`, `GeminiAiModule.cs:31`, `OpenAiModule.cs:35`, `:46`). Seam: core registers the host
  clock once (C5).
- Each AI adapter carries its own `WireJsonOptions` (`AnthropicAdapter.cs:23`, `GeminiAdapter.cs:29`,
  `OpenAiAdapter.cs:35`) and serializes by reflection. Seam: source-generated wire contexts through `Send<T>` (AI
  rebuild).

**Seen, not done.**

- The OpenAI image download goes to an address the provider returns: a candidate for `UserDirected` (with the AI
  rebuild).
- Gemini reports its wait in the body (`RetryInfo.retryDelay`); the retry reads only `Retry-After`, so it backs off
  instead. The final exception carries the body's delay. A profile hook for a body wait would close it.

### C4 · Probe, `auto`, `LocalRoute`, clients per route — Done

**Commit:** the child of `d93c3631a`. **Reviewed:** consultant, 2026-12-02, no change asked. **Lead:** Opus session, 2026-12-02, in the main
checkout; nothing committed by the lead.

**Explore summary.** Task: one way to learn whether a route can serve (the Probe mandate in 3, core 5.4), `auto` as
"discover, or fail with a correction" (core 5.4, section 9), a local route type, and one holder per route (core 5.4,
13). Intent and expression: an adapter writes `Probe(route, ct)`, the discovery base resolves candidates and accepts
the first that answers, a local adapter writes `LocalRoute.Of(configured, "storage")`, and a driver that holds a
client per route supplies only how to open one to a `RouteHolder<TClient>`. Guarantee: a probe never throws and is
bounded by the deadline it is given, on `TimeProvider`; `auto` never yields an address nothing answered at; a local
path never leaves its route; a route's client is opened once and disposed with its holder. Corrections: discovery
that finds nothing names every candidate it tried with its reason; Redis and CouchDB refuse a remaining `auto` with
where discovery looked; a path that leaves its route names both. Code read: `ServiceDiscoveryAdapterBase`,
`ServiceDiscoveryCoordinator`, `DiscoveryContext`, `AdapterDiscoveryResult`, the 20 discovery adapters and
`OpenAiCompatibleDiscoveryAdapterBase`, the eight `*OptionsConfigurator` `Discover` methods, `RedisConnectionProvider`,
`RedisOptionsConfigurator`, `RedisModule`, `CouchDbClient`, `LocalStorageProvider`, `SqliteCacheStore`,
`ReplicatedStorageProvider`, `BoundedMemo`, `AdapterHttp`, `FailureMap`. Owners: `Koan.Core.Routes` (new folder),
`Koan.Core.Failures` (`AdapterReason`), `Koan.Core.Orchestration` (the resolver), `Koan.Testing` (`ProbeContract`).
Disposition: `ValidateServiceHealth` deleted, its 20 bodies became `Probe` bodies; three `auto` fallbacks deleted.

**Public surface.**

- `Koan.Core.Failures`: `AdapterReason` (`Unreachable`, `Unauthenticated`, `NotInstalled`, `MissingDependency`,
  `Misconfigured`, `NotConfigured`, `Disabled`, `Stopping`) and the one bridge `AdapterReason.From(AdapterFailureKind)`
  (a C# 14 static extension on `AdapterFailureKinds`).
- `Koan.Core.Routes`: `IAdapterProbe` (`ValueTask<ProbeResult> Probe(string route, CancellationToken ct)`, one
  member); `ProbeResult` (`Reachable`, `Reason`, `Message` de-identified, `Correction`; `Reached`, `Failed`,
  `From(Exception, correction)`, and `Within(probe, route, timeout, TimeProvider, ct)`, the bound every caller uses);
  `LocalRoute` (`Of(configured, defaultPath, baseDirectory?)`, `InMemory(name)`, `Path`, `IsInMemory`,
  `Combine(params ReadOnlySpan<string?>)`, `EnsureDirectory(isFile)`, `DefaultRoot` `.koan`, value equality);
  `RouteHolder<TClient>` (`Rent(route, ct)` and a synchronous `Rent(route)` lending a `BoundedMemo` lease,
  `Hold(route)` for a consumer that lives as long as the host, `DisposeAsync`/`Dispose`).
- `Koan.Core.Orchestration`: `ServiceDiscoveryAdapterBase` implements `IAdapterProbe` and `IDisposable`; abstract
  `Probe`, virtual `Admits(route, DiscoveryContext, ct)` (a filter after the probe), protected `ProbeHttp(Uri)` (one
  `AdapterHttp` per adapter, reached with `At`) and `Unanswered(Exception)`. `DiscoveryContext.Time`
  (`TimeProvider`). `AdapterDiscoveryResult.Correction` and `.Probe`; `Success(..., ProbeResult? probe)`,
  `Failed(..., string? correction)`.
- `Koan.Testing`: `ProbeContract` (`Holds(probe, unreachableRoute)`, `ClosedPort()`, `Timeout` 3 s), behavioural, for
  C7 to lift.

**How the parts sit.** Discovery is the resolver (ruling 3 of the brief): candidates as before (configuration,
environment, container, Aspire, the well-known local address), each probed through `ProbeResult.Within` under
`context.HealthCheckTimeout` on `context.Time`; `Reachable` and `Unauthenticated` are accepted (a 401 or 403 proves
the server is there; consultant ruling 2), then `Admits` runs under its own deadline. Nothing accepted fails with
every candidate tried, its method and its probe result, and a correction; the coordinator's fact carries that
correction. A driver's own resolution chain is a candidate source like any other. `RouteHolder` is `BoundedMemo`
under one adapter-facing name: `Rent` for scoped use, `Hold` pins one lease per route until the holder is disposed.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln --no-incremental` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 490/490 passed (28 new: `ProbeResultSpec` 11, `LocalRouteSpec` 10, `RouteHolderSpec` 4, `ServiceDiscoveryPlanSpec` 3) |
| `Koan.Core.Probe.Tests` (new) | 22/22 passed: `ProbeContract` on all 21 discovery adapters (each against a closed loopback port, Unreachable within 3 s, no throw), and `RedisAutoDiscoverySpec` |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Storage.Connector.Local.Tests` | 31/31 passed |
| `Koan.Cache.Adapter.Sqlite.Tests` | 5/5 passed |
| `Koan.Tests.AI.Unit` | 404/404 passed |
| `Koan.AI.Connector.LlamaCpp.Tests` | 13/13 passed |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 17/17 passed |
| `Koan.Cache.Adapter.Redis.Tests` (Docker) | 6/6 passed |
| `Koan.Communication.Connector.RabbitMq.Tests` (Docker) | 14/14 passed |
| `FirebirdDiscoveryHealthSpec` (Docker) | 2/2 passed (the existing and the absent database both probe `Reachable`) |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28 passed, 1 failed: `CouchDbFilterConvergenceSpec.The_whole_corpus_pushes_down` (an unbounded `KoanOutboxEntry` read). Not new: the same failure on `d93c3631a` in a detached worktree |
| Other changed adapters' Docker suites (Postgres, MySQL, SQL Server, Cockroach, Couchbase, Mongo, the vector seven, Ollama, ComfyUi) | not run; their discovery change is the `Probe` body, proved Docker-free by `ProbeContract` |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/forge-verify.ps1 -Adapter Redis -Plane record` | exit 0, FORGE GREEN, Redis record 6/6 (Docker available) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0, structure passed |

**Deviations from the card.**

1. *Scope ruling* (consultant, 2026-12-02: "approved as you propose (about 40 files): move the 20 discovery adapters,
   the Redis holder, and delete the `auto` fallbacks in Redis, RabbitMQ and CouchDb", with the vector five,
   SearchEngine's option defaults and Mongo listed for phase 3). Final count: 64 files. 41 production code files (35
   changed, 6 new: `AdapterReason`, the four `Routes` types, `ProbeContract`); 10 test files (4 changed, 6 new
   including the new project); `Koan.sln`; 12 documentation pages (10 package READMEs and TECHNICAL pages, one guide, and
   this ledger). The excess over 40 is the two `LocalRoute` moves (6 files), the docs, and the new test project.
2. *Local address kept as a probed candidate* (same ruling's condition): where a fallback to a localhost address was
   deleted, `BuildRuntimeCandidates` still adds `KoanService.LocalHost:LocalPort`, and it is probed.
   `RedisAutoDiscoverySpec` proves it on Redis: `auto` resolves to an address that answered, or fails naming
   `localhost:6379` with `Unreachable` and a correction (run here with nothing on 6379: the failing branch). The core
   specs `Auto_resolves_the_probed_local_address` and `Auto_with_nothing_answering_fails_with_a_correction` prove both
   branches deterministically.
3. *Probe stays one member; Unauthenticated is accepted by discovery* (consultant ruling 2). The result carries the
   reason and the accepted route is reported with it (`AdapterDiscoveryResult.Probe`).
4. *`requiredModel` kept as a filter after the probe* (ruling 2): `OpenAiCompatibleDiscoveryAdapterBase.Admits`
   selects exactly as before. **It needs the API key:** it lists `/v1/models` with the Bearer key from
   `context.Parameters["apiKey"]`, as the old health check did; no workaround was added. The probe itself sends no
   key.
5. *`AdapterReason` with all eight values in `Koan.Core.Failures`, one `From` bridge* (ruling 3). Relational
   "database does not exist yet" stays `Reachable` (ruling 3): Postgres 3D000, MySQL 1049, SQL Server 4060 and
   18456 state 38, Firebird `IsDatabaseAbsent`, Cockroach 3D000; PgVector's missing extension is `MissingDependency`.
6. *Couchbase behaviour fix:* `PingAsync` reports each service's state instead of throwing, so the old check called
   an unanswered cluster healthy. The probe now requires one endpoint in state `Ok` (found by `ProbeContract`).
7. *Redis lifetime:* the provider no longer distinguishes a container-owned default multiplexer
   (`GetDefaultForContainer`, `_defaultOwnedByContainer` removed); the container's alias and the holder may both
   dispose the default. StackExchange.Redis 3.0.17 disposal was checked idempotent (dispose, dispose, `DisposeAsync`,
   dispose on one multiplexer).
8. *Probe clocks:* `ProbeHttp` binds its `AdapterHttp` to `TimeProvider.System`; the deadline that matters is the
   caller's, from `DiscoveryContext.Time`. Mongo's probe no longer sets `ServerSelectionTimeout`; the deadline bounds it.
   Drivers without a token (Couchbase, Redis connect) run under `WaitAsync(ct)` and dispose a late connection.
9. *New test project* `tests/Suites/Core/Koan.Core.Probe.Tests` (Docker-free): it references the 20 connectors and
   `Koan.Redis` so `ProbeContract` runs on each adapter's own route form; C7 lifts the contract into the core
   conformance class.
10. *`LocalRoute` moves:* both small ones made. `LocalStorageProvider` holds a `LocalRoute` and places every path with
    `Combine` (an explicitly empty `BasePath` still fails options validation; the container-traversal spec now expects
    "leaves the local route", key traversal keeps its own "Path traversal" message from `SanitizeKey`). The SQLite
    cache resolves `DatabasePath` through `LocalRoute.Of(..., "cache/cache.db")`; its option default is now `auto`,
    and the default directory is `.koan/cache` (was `.Koan/cache`, a different directory on a case-sensitive file
    system). `ReplicatedStorageProvider` is listed, not moved.

**Renames.** `ValidateServiceHealth(url, context, ct)` → `Probe(route, ct)` on every discovery adapter;
`SqliteCacheOptions.DatabasePath` default `.Koan/cache/cache.db` → `auto`; `Constants.Configuration.DefaultDatabasePath`
now names the path under `.koan` (`cache/cache.db`).
**Types and members deleted.** `ServiceDiscoveryAdapterBase.ValidateServiceHealth`; the `LogOutcomes.Timeout`
constant; Redis `Constants.Discovery.DefaultLocal` and `DefaultContainer`, `RedisOptionsConfigurator.DiscoverOrDefault`
and `DefaultEndpoint`, `RedisConnectionProvider.GetDefaultForContainer`; RabbitMQ's `Concrete` (`auto` → null);
CouchDB's substitution of `localhost:5984` for `auto` in `CouchDbClient.NormalizeEndpoint` (now a correction);
`SqliteCacheStore.EnsureDirectoryExists`; the two hand-written containment checks in `LocalStorageProvider`.
**Bridge users remaining.** Unchanged by this task.
**Adapter lines.** Each discovery adapter's health check became a `Probe` body of the same size or smaller; the
OpenAI-compatible base gains an `Admits`. `RedisConnectionProvider` drops from its own dictionary, lock and dispose
logic to an open delegate.

**Consolidation seen.**

- The `auto` sentinel and a synchronous `Discover()` over the coordinator are written in eight option configurators:
  `PostgresOptionsConfigurator.cs:38`, `MySqlOptionsConfigurator.cs:34`, `CockroachOptionsConfigurator.cs:38`,
  `CouchbaseOptionsConfigurator.cs:39`, `CouchDbOptionsConfigurator.cs:50`, `FirebirdOptionsConfigurator.cs:34`,
  `SqlServerOptionsConfigurator.cs`, `RedisOptionsConfigurator.cs` (`Discover`). Seam: the node graph resolves a
  route once (C5), so the options stop discovering.
- `.koan` default paths are stated per adapter: `DuckDb/Infrastructure/Constants.cs:7`,
  `Sqlite/Infrastructure/Constants.cs:7`, `SqliteVec/Infrastructure/Constants.cs:18`,
  `LocalStorageConstants.cs:13`, `LocalFileClassificationKeyProvider.cs:23`, and `.Koan` in
  `ReplicatedStorageProvider.cs:56-57`. Seam: `LocalRoute.Of` with each family's default (each family's rebuild).
- The OpenAI-compatible base lists `/v1/models` twice, once to probe (`OpenAiCompatibleDiscoveryAdapterBase.cs:40`) and
  once to admit a required model (`:64`). Seam: the AI validate step (AI rebuild).
- `CouchDbClient.cs:30` and `:45` build their own `HttpClient` with a fixed 30 s timeout. Seam: `AdapterHttp` (CouchDB
  rebuild).
- Couchbase's development credentials are written twice: `CouchbaseDiscoveryAdapter.cs:57` and
  `CouchbaseAdapterFactory.cs:135`. Seam: `CredentialResolver` (Couchbase rebuild).

**Seen, not done.**

- Phase 3 (consultant ruling 1): the vector five still default to a localhost endpoint without a probe
  (`Chroma/Infrastructure/Constants.cs:35`, `Milvus/...:36`, `Qdrant/...:33`, `Weaviate/...:35`, and SearchEngine's
  option defaults); Mongo falls back to `mongodb://localhost:27017` (`MongoClientManager.cs:116`, `:124`).
- `requiredModel` becomes the AI family's validate step (AI rebuild), and needs the key only there.
- The AI contributors' own discovery returns null when nothing answers instead of a correction (AI rebuild).
- `ReplicatedStorageProvider.cs:56-57` writes its manifest and journal under `.Koan` relative to the working
  directory, unchecked; it moves to `LocalRoute` with the storage family.
- `CouchDbFilterConvergenceSpec.The_whole_corpus_pushes_down` fails on HEAD and here: an outbox read on CouchDB is
  finished in memory (CouchDB pushed sorts, a phase 3 measurement).

### C5a · Node graph, pipeline and readiness projection — Done

**Commit:** the child of `255372275`. **Reviewed:** consultant, 2026-12-02, no change asked. **Lead:** Opus session, 2026-12-02, in the main checkout; nothing committed by the lead. C5 is
split (consultant ruling): C5a here, C5b (the coordinator's per-variant stages onto child nodes) after C5a is
committed.

**Explore summary.** Task: one graph of provider sources, each node in one of five states with a reason, a message
and a correction (core 5.2, ARCH-0151 §10), and one initialization pipeline over it: tiers, triggers, single flight,
required-only readiness, child nodes (core 5.3, 8, §11). Intent and expression: a module declares a
`NodeDeclaration` (id, family, required, route, credential, probe, dependencies, steps); a caller writes
`await node.Ready(ct)`; an operator reads `/health/ready`, the facts and the startup report. Guarantee: the host
never waits on a backend to start; one run per node at a time, shared by every caller in its window; a required node
that cannot serve makes the host unready, an optional one never does; a state reaches facts and health through one
mapper. Corrections: every non-serving state carries an `AdapterReason` and a correction, in the exception a first
use throws, in the fact, in the startup summary block and (outside Development, the reason kind only) in
`/health/ready`. Code read: `Koan.Core.Adapters` (13 files, the old lifecycle), `AppRuntimeHostedService`,
`KoanStartupFactView`, `KoanConsoleBlocks`, `HealthAggregator`, `HealthController`, `KoanRuntimeFactStore`,
`ProbeResult`, `CredentialResolver`, `BoundedMemo`, `RelationalDdlGate`, `RelationalSchemaOrchestrator`,
`DataSourceReadinessCoordinator`, `OpenAiCompatibleAdapterBase`, the data option classes and configurators, the AI
modules, and every `TimeProvider` resolution site. Owners: `Koan.Core.Nodes` (new folder), `Koan.Web` (the readiness
payload), `Koan.Data.Relational` (its DDL gate reads core's), `Koan.AI` (the OpenAI-compatible node). Disposition:
`Koan.Core.Adapters` deleted whole; nothing read its readiness, activity or retry types outside the
OpenAI-compatible base.

**Public surface.** All in `Koan.Core.Nodes`.

- `NodeState` (`Inactive`, `Pending`, `Ready`, `Degraded`, `Unavailable`); `NodeStatus(State, Reason, Message,
  Correction, At)` with `Serves` (ready or degraded); `InitializationTier` (`Compose`, `Reach`, `Validate`,
  `Provision`, `Verify`).
- `IInitializationStep` (`Tier`, `Order`, `Id`, `Run(AdapterNode, ct)` → `StepVerdict`); `StepVerdict` (`Fine`,
  `Degraded(reason, message, correction)`, `CouldNot(reason, message, correction, untilChanged)`; the message is
  de-identified, the correction is required).
- `NodeDeclaration(Id, Family)` with `Required`, `Route` (a value, `auto`, or null), `DiscoveryService`,
  `Credential` (`CredentialResolver`), `Probe` (`IAdapterProbe`), `Owner`, `Dependencies`, `Steps`, `Timeout`
  (30 s), `ProvisionConsent`, `ChildCapacity` (256). `NodeDependency.On(id)` and `OnCapability<T>()`.
- `AdapterGraph` (one per host, a DI singleton): `Declare`, `Node`, `TryGetNode`, `Nodes`, `IsReady`, `Time`,
  `HealthComponentPrefix` (`node:`). `AdapterNode`: `Id`, `Family`, `Declaration`, `Parent`, `Required`, `Status`,
  `Route`, `Credential` (`Secret`), `CredentialSource`, `Slot<T>`, `Child(key, declare)`, `Ready(ct)`,
  `Recheck(ct)`.
- `NodeNotReadyException` (`NodeId`, `State`, `Reason`, `Correction`); `ProvisioningGate` (`Allows(consent)`,
  `Magic(consent)`, `Refusal`).
- Web: `/health/ready` carries `nodes` (`id`, `state`, `reason`) in every environment. AI: the OpenAI-compatible
  base exposes `Node`, implements `IAdapterProbe`, and its options gain `ReadyTimeout` in place of `Readiness`.
- Fact code `koan.node.status` (`Constants.Diagnostics.Codes.NodeStatus`); the startup report gains a Nodes section.

**How the parts sit.** The graph composes a node when it is declared (route present when a probe is declared,
credential resolved; no I/O), refuses a dependency cycle with its path, and marks every node a required node needs
as required. The host's starting phase runs every node in the background (`AdapterGraphStartup`, registered before
the runtime's hosted service, so the startup report shows each node's composed state); when that run ends the graph
writes one warning block naming each degraded or unavailable node with reason and correction. A run is: compose,
dependencies (a required one not serving gives `MissingDependency`; an optional one degrades), reach (`auto` through
discovery, otherwise `ProbeResult.Within`; `Unauthenticated` with a credential in hand passes to the steps), then
the steps by tier, order and id under the node's timeout on the host clock. A provision step runs only where
`ProvisioningGate` allows. A "for now" verdict schedules a retry (2 s doubling to 1 min; the seam C6 replaces); a
change to serving reruns the dependents that waited on it. `Project` is the only mapper: fact state Ready→Healthy,
Degraded→Degraded, Unavailable→Rejected, else Observed; health Ready and Inactive→Healthy, Degraded→Degraded,
Pending and Unavailable→Unhealthy when required, else Unknown and Degraded. Child nodes live on the parent's
`BoundedMemo` and are not projected.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; 1 warning, CS0419 in `src/Koan.Identity/Audit/AuditChain.cs:13` (not new) |
| `Koan.Core.Tests` (whole project) | 493/493 passed (3 new in `Specs/Nodes/AdapterGraphSpec`, each through a real `AddKoan()` host: an unreachable route makes the node unavailable with `Unreachable` in the health sample and the `koan.node.status` fact, its required dependent is unavailable with `MissingDependency` and `Ready()` throws `NodeNotReadyException`, a recheck after the route answers makes both ready; the startup run and two concurrent first uses run the step once; a degraded optional node leaves the host ready and is in the startup report's Nodes section) |
| `Koan.Web.Extensions.Tests` (whole project) | 186/186 passed (1 new, `NodeReadinessSpec`: `/health/ready` answers 503 with `nodes[]` naming the required node `unavailable` and `Unreachable`, then 200 and `ready` after a recheck) |
| `Koan.Core.Probe.Tests` | 22/22 passed |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Tests.AI.Unit` | 404/404 passed |
| `Koan.AI.Connector.OpenAI.Tests` | 68 passed, 4 skipped (live keys), 0 failed |
| `Koan.AI.Connector.LlamaCpp.Tests` | 13/13 passed |
| `Koan.Data.Connector.InMemory.Tests`, `.Json.Tests`, `.Sqlite.Tests` | 59/59, 45/45, 340/340 passed (Sqlite after `SqliteCommandClockSpec` was updated: the host now has the system clock registered) |
| `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` | 64/64 passed |
| Changed connector specs, Docker-free | DynamoDb hermetic 46/46; `CouchDbDefaultsSpec` 3/3; `CouchbaseParticipationSpec` 2/2; `CockroachParticipationSpec` 2/2; Mongo `ZenGarden` 4/4; `SemanticActivationManifestBuildTests` 6/6 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0, structure passed |
| Docker suites of the 20 swept data connectors | not run: each change removes an unread property or constructor parameter |

**Deviations from the card.** Final count: 112 files. 92 production files: 12 new (`Koan.Core.Nodes`), 14 deleted
(13 in `Koan.Core.Adapters`, `IAdapterOptions`), 66 changed. 12 test files (2 new specs, 10 changed, among them `SqliteCommandClockSpec`, which asserted that no clock is registered). 8 documentation
pages (two READMEs, five TECHNICAL pages and guides, one skill reference) and this ledger.

1. *Split* (consultant ruling): C5a is the graph, the pipeline, the projection and the first node; C5b moves the
   data coordinator's stages onto child nodes.
2. *No `Permanent` on `NodeStatus`* (ruling ii): "for now or until changed" is `StepVerdict.RetryLater` and stays on
   the node internally; the status does not state it twice.
3. *`AdapterActivity` and the unenforced readiness configuration deleted* (ruling): the `Readiness` property and
   `IAdapterOptions` came off 20 data option classes, and the readiness parameter off 16 configurators (36 files by
   one script), plus `AdapterOptionsConfigurator`, `AdapterBootReporting` (three uncalled members) and
   `ConfigurationConstants.Readiness`. Three container fixtures stop setting `EnableReadinessGating`, which nothing
   read. `CouchbaseParticipationSpec.Module_does_not_register_the_cluster_as_an_eager_host_initializer` is deleted:
   the two types it asserted against no longer exist.
4. *No double reporting* (ruling d1): `IHealthContributor` stays the general contract. The OpenAI-compatible base,
   the one adapter that got a node, had no contributor of its own (LMStudio and LlamaCpp have none), so nothing was
   removed; register row R22 carries the removal to each family's rebuild.
5. *Boot does not wait on reach* (ruling d2): compose runs before the startup report; reach and later tiers run in
   the background; one summary block at the end of the startup run; `/health/ready` is unready while a required node
   is pending or unavailable; first use awaits up to the node's timeout.
6. *Required is set by the declaring module* (ruling d3): the OpenAI-compatible node is required only when
   `Koan:Providers:Ai` names its type (read through `KoanProviderPreferences`). Election marks it in the AI rebuild.
7. *No empty steps* (ruling d4): compose is the graph's own work; C6 adds "bind capabilities" and "check profile".
8. *Readiness payload* (ruling d5): `nodes` with id, state and reason kind in every environment; message,
   correction and full components stay behind the controller's existing Development branch. Logs and facts carry
   the de-identified text everywhere. No environment read added.
9. *LlamaCpp and LMStudio specs assert `NodeState`* (ruling d6): `Node_is_ready_with_default_model_listed`,
   `Node_is_degraded_when_default_model_absent`, `First_use_fails_with_the_reason_while_the_model_is_loading`,
   `First_use_marks_the_node_degraded_when_the_default_model_is_missing`.
10. *The AI node is declared by its owner*: the adapter calls `AdapterGraph.Declare` once its endpoint is known
    (configured, or set by election through `SetDefaultEndpoint`), because the adapter is its own probe and the
    graph is built before it. Nodes known at composition are registered as `NodeDeclaration` services. A node
    declared after start runs at once.
11. *One provisioning refusal text*: `ProvisioningGate.Refusal` is generic (names `AllowProductionDdl` and
    `Koan:AllowMagicInProduction`); `RelationalDdlGate` keeps only `MayCreate`, which reads the gate.
12. *`AdapterGraph` is `IDisposable`*, not `IAsyncDisposable`: stopping is synchronous, and a container disposed
    synchronously (several existing specs) refuses an async-only singleton.
13. *The HTTP readiness spec shares the Web extensions host*: a second host in that assembly would race the static
    `AppHost.Current` (ARCH-0091), so `RestEntityWebFactory` declares one required node, `spec:gated-store`, whose
    probe the spec opens. Until that spec runs, the shared host reports unready; no other spec there reads health.

**Renames.** `OpenAiCompatibleOptions.Readiness` → `ReadyTimeout`; `RelationalDdlGate.Allows`/`Refusal` →
`ProvisioningGate.Allows`/`Refusal`; LMStudio and LlamaCpp adapter constructors take `AdapterGraph` and `required` in
place of `AdaptersReadinessOptions`.
**Types and members deleted.** `Koan.Core.Adapters` whole: `AdapterActivity`, `IAdapterReadiness`,
`IAdapterReadinessConfiguration`, `AdapterReadinessConfiguration`, `IAsyncAdapterInitializer`,
`AdapterReadinessState`, `ReadinessPolicy`, `ReadinessStateManager`, `ReadinessStateChangedEventArgs`,
`AdapterNotReadyException`, `AdaptersReadinessOptions`, `AdapterInitializationService`, `AdapterReadinessMonitor`,
`AdapterReadinessForwardingBase`, `AdapterReadinessExtensions`, the provenance items, `AdapterLifecycleModule`.
`IAdapterOptions`; `AdapterOptionsConfigurator.ConfigureReadiness` and `ReadinessDefaults`;
`AdapterBootReporting.ReportAdapterConfiguration`, `ConfigureForBootReport`,
`ConfigureForBootReportWithConfigurator`; `ConfigurationConstants.Readiness`; the OpenAI-compatible base's
`WaitForReadiness`, `ReadinessState`, `ReadinessStateChanged` and initializer; three `TimeProvider`
self-registrations (Atproto, Jobs, MCP).
**Bridge users remaining.** Unchanged by this task.
**Adapter lines.** The OpenAI-compatible base loses its readiness state machine to a node declaration, a probe and
one validate step (161 lines out, 72 in); 36 data files lose a property or a parameter each.

**Clock (R14).** Core registers `TimeProvider.System` once. The seven `GetService<TimeProvider>() ??
TimeProvider.System` sites now resolve it (`AnthropicAiModule.cs:32`, `GeminiAiModule.cs:31`, `OpenAiModule.cs:35`
and `:46`, `TransactionCoordinatorFactory.cs:41`, `SignInTime.cs:28`, `WebModule.cs:49`); `EntityContext.cs:132`
and `OAuthGrants.cs:88` keep the system clock only when there is no host.

**Route seam (R17).** A node owns its route: a value, or `auto` resolved by discovery at reach and held by the node.
The eight option configurators still discover; each family's rebuild moves its configurator onto the node.

**Consolidation seen.**

- Health contributors parallel the node projection: `DataAdapterHealthContributorBase.cs:16` and 22 contributor
  files in `src`. Seam: the graph's projection; each family's rebuild removes its contributors as its adapters
  become nodes (R22).
- Constructors default an optional clock to `TimeProvider.System` now that the host registers one:
  `LexicalIndexHealthContributor.cs:33`, `KoanOutboxProcessor.cs:43`, `KoanOutboxSweeper.cs:22`,
  `KoanOutboxWriter.cs:32`, `TtlPurgeService.cs:23`, `CommandIdempotencyStore.cs:72`, `KoanWebOrigins.cs:60`,
  `AiSourceHealthMonitor.cs:43`. Seam: the host clock, required (R23).
- The OpenAI-compatible base keeps an unbounded client per request endpoint (`OpenAiCompatibleAdapterBase.cs:56`,
  `:379`). Seam: `RouteHolder` or child nodes (AI rebuild).

**Seen, not done.**

- C5b: `DataSourceReadinessCoordinator`'s reach, validate and provision stages become child-node steps; `BoundedMemo`
  has no public remove, so a child node cannot yet be forgotten.
- `ScheduleRetry` is the minimal retry loop; C6 replaces it with `AdapterWorker` and `RetrySchedule`.
- R19 (`/v1/models` listed twice) still stands: the probe and the default-model step both list it on LMStudio
  (LlamaCpp probes `/health`). The AI rebuild folds them.
- No data connector is a node yet; their health stays with their contributors until each family's rebuild.


### C5b · Data targets as child nodes; the coordinator deleted — Done

**Commit:** the child of `b9fa1f7c0`. **Reviewed:** consultant, 2026-12-03; deviation 1 kept (first use rethrows the failing step's own exception, which carries the correction in the family's terms). **Lead:** Opus session, 2026-12-02 to 2026-12-03, in the main checkout; nothing committed by the lead.

**Explore summary.** Task (consultant, after C5a): the readiness coordinator's three callers move onto child nodes
under a node per source, capacity from `ReadinessCacheEntries`; a rollback forgets the child; a child whose last
verdict was "could not, for now" runs again on its next use; `DataSourceReadinessCoordinator` is deleted. Intent and
expression: a repository writes `await Readiness.Ready(plan, target, validate, provision?, ct)` and, on rollback,
`Readiness.Forget(plan, target)`. Guarantee (kept from the coordinator): one run per target however many callers ask;
success answered without a run; a failure never kept, so the next use runs again; caller cancellation ends only that
wait; host shutdown cancels the run; at most `ReadinessCacheEntries` targets per source, least recently used first
(DATA-0162); the source policy refuses provisioning before any work. Corrections: the step's own exception (a
`SchemaMismatchException` with its findings, a DynamoDB key-shape refusal) reaches the caller unchanged, and the
source node names the failing target with its reason and correction. Code read: `DataSourceReadinessCoordinator` and
its spec, `RelationalRepositoryBase.Ready`, `RelationalSchemaOrchestrator.EnsureDdlAllowed`, `CouchDbRepository`,
`DynamoDbRepository`, `DynamoDbTables`, `BoundedMemo`, `AdapterGraph`, `AdapterNode`. Owners: `Koan.Data.Core`
(`DataSourceNodes`), `Koan.Core.Nodes` (children reflected in their parent, `Forget`), `Koan.Core.Concurrency`
(`BoundedMemo.Forget`). Disposition: the coordinator and its spec deleted; the stage that only reached a target
(`EnsureReachable`) had no production caller and is not carried over.

**Public surface.**

- `Koan.Data.Core.Readiness.DataSourceNodes` (DI singleton): `Source(plan)` (the node
  `data:{adapter}:{source}:{route}`, the route being the first 12 characters of the plan's route identity),
  `Ready(plan, target, validate, provision?, ct)`, `Forget(plan, target)`. A target's child has one Validate-tier step
  (`data.validate`), or, on a managed read-write source, a Provision-tier step (`data.provision`) and a Verify-tier
  step (`data.validate`).
- `Koan.Core.Nodes.AdapterNode.Forget(key)`; `Koan.Core.Concurrency.BoundedMemo.Forget(key)`.
- `AdapterNode.Ready` throws the failing step's own exception when the last run failed by one, otherwise
  `NodeNotReadyException`.
- Removed: `NodeDeclaration.ProvisionConsent` and the graph's refusal of a node with a Provision-tier step.

**The source rule (consultant point 1).** Children are still not projected one by one. One rule carries them: while
one or more of a node's children are unavailable, a node that is itself ready shows as degraded, with the first
failing child by id for reason, message ("N of its targets cannot serve; '{child}': {message}") and correction. A
child that serves again, or is forgotten, leaves the record; a node whose own state is not ready shows its own state.
The record is bounded by the child capacity. Degraded, not unavailable: the source's other targets still serve, so a
required source does not make the host unready over one table, and `/health/ready`, facts and the startup report show
the degradation. `AdapterGraph.Show` is the one place this is computed.

**Timeouts (consultant point 2).** Every step shares the node's 30 s timeout, and first use waits 30 s for the whole
run. DynamoDB's provision step waits up to `TableActiveTimeout` (2 minutes) for a new table to become `ACTIVE`, so it
can legitimately exceed it on real AWS: the step is then cancelled with `Unreachable`, the caller gets
`NodeNotReadyException`, and the next use runs again (create finds the table already there and waits again). Relational
DDL and CouchDB database creation finish well inside it. The default is not raised.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0, 0 errors; the one warning is CS0419 in `AuditChain.cs` (not new) |
| `Koan.Core.Tests` (whole project) | 496/496 passed (3 new: `BoundedMemoSpec.Forget_removes_an_entry_so_its_next_use_creates_it_again`; `AdapterGraphSpec.First_use_throws_what_the_failing_step_threw_and_runs_again_next_time`; `AdapterGraphSpec.Stopping_the_host_waits_for_a_step_still_running_even_one_that_ignores_its_token`, which fails without the step tracking) |
| `Koan.Tests.Data.Core` | 1001/1001 passed (`DataSourceNodesSpec`, 10 specs, replaces `SourceReadinessCoordinatorSpec`) |
| `Koan.Data.Connector.InMemory.Tests`, `.Json.Tests` | 59/59, 45/45 passed |
| `Koan.Data.Connector.Sqlite.Tests` | 340/340 passed; the Columns specs (54) also 8 runs of 8 after the stop fix (before it, `SqliteColumnsReadOnlySpec` failed about half the runs; HEAD passed 4 of 4) |
| `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` | 64/64 passed |
| `Koan.Data.Connector.Dynamo.Hermetic.Tests` | 46/46 passed |
| `Koan.Data.Relational.Tests` | 386/386 passed |
| `Koan.Web.AdapterSurface.Sqlite.Tests`, `Koan.Web.Extensions.Tests` | 118/118, 186/186 passed |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; the one failure, `CouchDbFilterConvergenceSpec` ("the whole shared corpus is answered by the store"), fails on HEAD too (recorded under C4: an outbox read finished in memory) |
| `Koan.Data.Connector.Postgres.Tests` (Docker) | 77/78 on the final run, 78/78 on an earlier C5b run; the failure, "Postgres: every filter converges with the in-memory oracle", fails on HEAD the same way (HEAD: passed, then failed, on two runs against the same container). The Columns convergence spec recreates `ConvergenceWidget_*` with no document column and leaves it; the document spec then refuses it with `SchemaMismatchException`. Order and container state, not readiness |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 |
| `pwsh scripts/docs-lint.ps1` | exit 0, `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | exit 0, structure passed |

**Deviations from the card.** Final count: 28 files. 15 production files: 1 new (`DataSourceNodes`), 1 deleted (`DataSourceReadinessCoordinator`), 13 changed. 5 test files: 1 new (`DataSourceNodesSpec`), 1 deleted (`SourceReadinessCoordinatorSpec`), 3 changed. 7 documentation pages (Core and Data Core TECHNICAL, CouchDb and DynamoDb TECHNICAL, the auto-provisioning guide, the data adapter responsibility map, the adapter skill's data reference) and this ledger.

1. *First use throws the step's own exception* when the run failed by one (`ExceptionDispatchInfo`, kept on the node
   with the status). The data layer's corrective exceptions (`SchemaMismatchException` with findings, read by Web and
   MCP problem mapping, and by 18 test files) reach callers unchanged; `NodeNotReadyException` stays for a probe
   verdict, a dependency, a timeout or shutdown. The spec text says first use "fails with the node's reason and
   correction"; the step's exception is that correction in the step's own terms. Question for the consultant below.
2. *The graph no longer refuses a Provision-tier step* (a C5a behaviour; `ProvisionConsent` deleted). Only the step
   knows whether anything is missing: refusing before the run would refuse a Production source whose tables already
   exist. The relational orchestrator already asks `ProvisioningGate` when it would create (`EnsureDdlAllowed`);
   `ProvisioningGate` and `InitializationTier.Provision` now say a provision step asks before creating.
3. *Stopping waits for the steps still running* (two C5a gaps, found here). (a) The step wait observed the stopping
   token directly, so on shutdown it could end and dispose the step's linked token before that token was cancelled;
   it now waits on the linked token (found by the shutdown spec). (b) Ending a wait abandoned the step:
   `SqliteColumnsReadOnlySpec` failed in about half the runs of the Columns specs because the database file was
   still open after both hosts were disposed. Traced with an open-connection log: a validate step that background
   startup work had started (other entities' targets on the same file) was still inside SQLite's synchronous open,
   waiting on the spec's write lock, when the host stopped. Under the coordinator the caller ran validate inline, so
   stopping waited for it. Now every step is registered before it is called and removed when it returns; `Stop` (the
   host's `StoppingAsync`, or disposing the graph) starts no step, cancels the runs in flight and awaits the steps
   still registered, up to the longest of their nodes' timeouts. Registering before the call matters: a step that
   blocks before it first yields has no task to track yet.
   `AdapterGraphSpec.Stopping_the_host_waits_for_a_step_still_running_even_one_that_ignores_its_token` fails without
   the tracking; the Columns specs then passed 8 runs of 8.
4. *Host shutdown reaches a waiter as `NodeNotReadyException` with reason `Stopping`*, where the coordinator threw
   `OperationCanceledException`.
5. *The three stages are one child per target.* Its steps are fixed when the child is created, from the source's
   policy; a target is never asked for both shapes on one source. The per-repository unbounded sets in
   `CouchDbRepository` (`_validatedContainers`) and `DynamoDbRepository` (`_readyTables`) are deleted: the child's
   fast path is the memo.
6. *A hit now takes one short lock* (`BoundedMemo.Get`), where the coordinator's hit was lock-free (DATA-0162 said
   so; Data Core's TECHNICAL page is updated). The source node is found lock-free, cached by route identity. Not
   measured.
7. *Source nodes are visible*: each data route used by an operation appears as an optional node in `/health/ready`,
   the facts and the startup report.
8. *`SourceReadinessCoordinatorSpec` is replaced by `DataSourceNodesSpec`* (10 specs). The coordinator's "distinct
   stage state" spec has no counterpart (the stages are gone); shutdown, policy rejection, LRU, single flight, caller
   detachment, failure retry and host isolation are carried; the source rule, forget and provision order are new.

**Renames.** `DataSourceReadinessCoordinator` → `DataSourceNodes`; `Provision(plan, target, provision, validate)` and
`ValidateShape(plan, target, validate)` → `Ready(plan, target, validate, provision?)`; `InvalidateShape` → `Forget`.
**Types and members deleted.** `DataSourceReadinessCoordinator` (with `EnsureReachable` and its three stage memos);
`NodeDeclaration.ProvisionConsent`; `CouchDbRepository._validatedContainers`, `DynamoDbRepository._readyTables`.
**Bridge users remaining.** Unchanged by this task.
**Adapter lines.** `CouchDbRepository.Ready` and `DynamoDbRepository.ReadyTable` drop from about 25 lines each to one
call; `RelationalRepositoryBase.Ready` from 15 to 7.

**Consolidation seen.**

- R25 and R26 in the register.

**Seen, not done.**

- The source node has no probe or route yet; a data source becomes a full node (route, probe, required by election)
  in the data family rebuild, which then also retires its health contributor (R22).
- DynamoDB's `ACTIVE` wait can exceed the node timeout on real AWS (above).
- `PostgresColumnsFilterConvergenceSpec` and the document-layout convergence spec share one table name in one
  database, so their result depends on order and on what the container holds (fails on HEAD too).
- `CouchDbFilterConvergenceSpec` still fails as recorded under C4.

### C6 · `CapabilityBinding`, `AdapterWorker`, `RetrySchedule` — Done

**Commit:** the child of `3bfa60014`. **Reviewed:** consultant, 2026-12-03, no change asked; the graph retry keeps no attempt limit (a store that returns later must recover, and the delay is capped at one minute). **Lead:** Opus session, 2026-12-03, in the
main checkout; nothing committed by the lead. Consultant ruling before code: `AdapterProfile` is added narrow
(`Timeout`, `Credential`), no `Http` member.

**Explore summary.** Task: the three remaining core tools of 5.9 and 4, and the two compose steps C5a left out.
Intent and expression: a layer writes `node.Capabilities.Get<IConditionalWrite>()` and keeps the reference (no cast of
an adapter); an owner declares `Owner = this` and `Profile = new AdapterProfile { Timeout = ... }`; a loop is
`sealed class Sync : AdapterWorker` with `Work(stopping)` and `Own(resource)`; delays are
`new RetrySchedule { FirstDelay, MaxDelay, MaxAttempts }.Delay(attempt)`. Guarantee: an adapter is inspected once,
at compose; a capability dependency is answered by the binding, so it cannot disagree with what a layer asks; a worker
starts once, a stop never waits longer than its drain bound, and what it owns is disposed last taken first; the
graph's background retry is one loop on the host clock with a schedule that has a limit when one is declared.
Corrections: a profile whose timeout is not positive and finite makes the node unavailable with `Misconfigured` and a
correction naming `Timeout`, held until a recheck; a failing worker leaves its node unavailable with the failure's
reason and correction; a capability nothing provides is `MissingDependency` (unchanged). Code read: `AdapterGraph`,
`AdapterNode`, `NodeDeclaration`, `NodeDependency`, `StepVerdict`, `AdapterGraphStartup`, `Koan.Core.Capabilities`
(the bridge: `IDescribesCapabilities`, `CapabilityResolver`, `CapabilitySet`), `HttpProfile` and `AdapterHttp`'s
backoff, `OpenAiCompatibleAdapterBase.Node`, `DataSourceNodes`, `AdapterGraphSpec`, `NodeReadinessSpec`, and the
`BackgroundService` loops in `src`. Owners: `Koan.Core.Nodes` (profile, worker, schedule, the graph's retry),
`Koan.Core.Capabilities` (the binding). Disposition: `ScheduleRetry` and its `Retry` loop deleted;
`NodeDeclaration.Timeout` and `.Credential` moved into the profile; `Owner` is the adapter instance.

**Public surface.**

- `Koan.Core.Capabilities.CapabilityBinding`: `Of(adapter)`, `None`, `Interfaces`, `Get<T>()` (null when absent),
  `Has(Type)`. One frozen map of interface to the adapter, read once.
- `Koan.Core.Nodes.AdapterProfile` (record): `Timeout` (30 s), `Credential` (`CredentialResolver.NoneExpected`).
- `Koan.Core.Nodes.AdapterWorker` (abstract, over `BackgroundService`): constructor `(TimeProvider time, TimeSpan drain,
  AdapterNode? node = null)`; `Node`, `Drain`, protected `Time`, `Work(stopping)` (abstract), `Own<T>(resource)`;
  `StartAsync` and `StopAsync` overridden (`ExecuteAsync` sealed). The `Async` names are `BackgroundService`'s.
- `Koan.Core.Nodes.RetrySchedule` (record): `FirstDelay`, `MaxDelay`, `Factor` (2), `MaxAttempts` (null: no limit),
  `Delay(attempt)`.
- `NodeDeclaration.Profile` (new) replaces `Timeout` and `Credential`; `NodeDeclaration.Owner` is `object?` (the
  adapter) where it was `Type?`. `AdapterNode.Capabilities` (new).

**How the parts sit.** Compose is route, credential, bind capabilities (once: `Owner` into `AdapterNode.Capabilities`),
check profile. `NodeDependency.OnCapability<T>()` and required-marking ask `node.Capabilities.Has(typeof(T))`, in place
of `typeof(T).IsAssignableFrom(Owner)`. A "could not, for now" verdict on a graph node marks it due at
`now + RetrySchedule.Delay(attempts)` (2 s doubling to 1 minute, no limit) and wakes the graph's one retry worker, a
private `AdapterWorker` started on the first retry and stopped first by `AdapterGraph.Stop`. The worker runs each due
node and sleeps on the host clock until the next one is due or a node becomes due. A worker's state reaches its node
through `AdapterGraph.Moved`, the same path a run's verdict takes (`Swap` now records the verdict's bookkeeping and
calls it), so projection, logging and propagation stay in one place.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0, 0 errors; the one warning is CS0419 in `AuditChain.cs` (not new) |
| `Koan.Core.Tests` (whole project) | 507/507 passed (11 new: `CapabilityBindingSpec` 2, among them "a binding over a type implementing two of three interfaces exposes exactly two"; `AdapterWorkerSpec` 3, among them "a worker asked to stop drains within its bound and reports stopped", on a `FakeTimeProvider`, with owned resources disposed last taken first; `RetryScheduleSpec` 2, among them "a schedule backs off to its ceiling and stops at its limit"; `AdapterGraphSpec` 4 through a real `AddKoan()` host: a capability dependency answered by the binding, a capability nothing has, a profile with no finite timeout `Misconfigured` before any step, and a background retry on the host clock) |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Data.Connector.InMemory.Tests`, `.Json.Tests`, `.Sqlite.Tests` | 59/59, 45/45, 340/340 passed |
| `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` | 64/64 passed |
| `Koan.Data.Connector.Dynamo.Hermetic.Tests` | 46/46 passed |
| `Koan.Web.Extensions.Tests`, `Koan.Web.AdapterSurface.Sqlite.Tests` | 186/186, 118/118 passed |
| `Koan.Tests.AI.Unit`, `Koan.AI.Connector.LlamaCpp.Tests` | 404/404, 13/13 passed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 |
| `pwsh scripts/docs-lint.ps1` | `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | structure passed |
| Docker suites | not run: no Docker-backed adapter changed |

**Deviations from the card.** Final count: 16 files. 8 production files: 4 new (`CapabilityBinding`, `AdapterProfile`, `AdapterWorker`, `RetrySchedule`), 4 changed (`AdapterGraph`, `AdapterNode`, `NodeDeclaration`, the OpenAI-compatible base). 5 test files: 3 new specs, 2 changed (`AdapterGraphSpec`, `NodeReadinessSpec`). 2 documentation pages (Core README and TECHNICAL) and this ledger.

1. *`AdapterProfile` added* (consultant ruling (a), narrowed): `Timeout` and `Credential` only, moved off
   `NodeDeclaration` so each has one owner. What the profile does not hold yet, and who adds it: the name grammar
   (D3, the first issued names), limits (the family whose limit member first reads one), route inputs (the family
   rebuild that first declares one), an `HttpProfile` member (C8, only if Redis or the OpenAI proof has a consumer;
   `HttpProfile`'s bound checks stay in `AdapterHttp`).
2. *The worker and the schedule live in `Koan.Core.Nodes`*, beside the node they report on; the binding in
   `Koan.Core.Capabilities`, beside the bridge it will replace.
3. *The graph's retry worker starts on the first retry*, not at host start: a graph without a host (a spec, a tool)
   still retries, as the C5a loop did, and a graph whose nodes never need a retry runs no loop.
4. *A worker that serves no node rethrows a failure of `Work`* (the host's `BackgroundService` behaviour); one with a
   node reports it on the node instead. A worker stopped before it started never starts.
5. *Worker state on the node is inactive with reason `Stopping`* from the stop on ("Draining.", then "Stopped."),
   as core 5.2 states; no worker state type is added.
6. *`CapabilityBinding.Interfaces` lists every interface the adapter implements*, `IDisposable` included: the core
   layer defines no capability marker (core 4), so the binding does not filter.
7. *The background retry spec runs on a controlled clock*: the host registers a `FakeTimeProvider` before
   `AddKoan()`, and the node becomes ready only after the clock passes its 2 s delay.

**Renames.** `NodeDeclaration.Timeout` → `NodeDeclaration.Profile.Timeout`; `NodeDeclaration.Credential` →
`NodeDeclaration.Profile.Credential`.
**Types and members deleted.** `AdapterGraph.ScheduleRetry`, `AdapterGraph.Retry`, `FirstRetry`, `LastRetry` (R24);
`NodeDeclaration.Timeout`, `NodeDeclaration.Credential`.
**Bridge users remaining.** `IDescribesCapabilities`: 47 files reference it in `src` and `tests` (the card's 31 was
as of authoring); C6 adds no reader. The binding does not read it.
**Adapter lines.** The OpenAI-compatible base: `Owner = this`, its timeout inside a profile (+4 lines).

**Consolidation seen.**

- `AdapterHttp.cs:675` computes its own doubling backoff from `HttpProfile.BaseDelay` and `MaxDelay`, the rule
  `RetrySchedule.Delay` now states. Seam: `HttpProfile` carries a `RetrySchedule` (R27).
- Background loops each with their own delay and stop handling, beside `AdapterWorker`: `AiSourceHealthMonitor.cs:81`,
  `:100`; `HealthProbeScheduler.cs:74`; `KoanOutboxSweeper.cs:82`; `AnalyticsProjectionRefreshLoop.cs:36` (wall
  clock); `EmbeddingWorker.cs:61`, `:78` (wall clock). Seam: `AdapterWorker` and `RetrySchedule` for an adapter's loop;
  the AI health loop goes with the node graph's recheck (R22) (R28).
- `CapabilitySet` and `CapabilityResolver.TryDescribe` state capabilities a second way beside the binding while the
  bridge stands. Seam: `CapabilityBinding`; already the bridge's deletion by the last phase 4 task (no new row).

**Seen, not done.**

- No adapter outside the OpenAI-compatible base sets `Owner`, so the binding answers capability dependencies only for
  that node until each family's rebuild declares its nodes.
- The graph's retry schedule has no attempt limit: an unreachable route is retried every minute for the host's life,
  as before. A limit is a consultant decision (an unreachable optional node may come up later).
- `HealthProbeScheduler` and `AiSourceHealthMonitor` probe on their own timers beside the graph's retry (R22, R28).

### C7 · Core conformance class — Done

**Commit:** the child of `fe3cec6a3`. **Reviewed:** consultant, 2026-12-03, no change asked. **Lead:** Opus session, 2026-12-03, in the
main checkout. Consultant GO with seven constraints (one abstract class in `Koan.Testing` on a real host with a controlled
clock, `ProbeContract` and secret redaction as its methods, adoption by inheritance; assertions chosen from
`AdapterNode.Capabilities`; proof with test adapters including a wall-clock one; R21 as far as C7 owns; lean; focused
suites only; ask past about 40 files).

**Explore summary.** Task: the base every layer's conformance class derives from (core 9, 11 step 7), holding the
core specs as test methods on a real `AddKoan()` host with a controlled `TimeProvider`. Intent and expression: an
adapter's test project writes `class XConformance : AdapterConformance` with `Node` (its node id) and
`Configure(host, port, credential)` (point it at a loopback port with a credential) and inherits every core spec;
nothing to opt into. Guarantee: each spec runs on every adapter and decides what it asserts from the node, the same
reading the runtime uses: the probe is `node.Capabilities.Get<IAdapterProbe>()` (none: nothing to reach, passes), the
credential expectation is `Profile.Credential.Expected`, the wait is `Profile.Timeout`. Corrections: each failure
names the rule and what to change (a missing node lists the declared ones; a leak names where the marker appeared; a
wall-clock wait says to take the deadline from the token). Code read: `Koan.Testing` (`EntityConformanceSpecs`,
`ProbeContract`, README, TECHNICAL), `Koan.Testing.Hosting` (`KoanIntegrationHost`), `Koan.Testing.Containers/KoanDataSpec.cs`,
the four `*.AdapterSurface.TestKit` projects, `Koan.Core.Nodes` (`AdapterGraph` compose and reach, `AdapterNode`,
`NodeDeclaration`, `AdapterProfile`, `NodeStatus`, `StepVerdict`), `ProbeResult`, `Secret`, `CredentialResolver`,
`Redactor`, `KoanFactJson`, `HealthSnapshot`, `Koan.Core.Probe.Tests`, `AdapterGraphSpec`. Owner: `Koan.Testing`
(`AdapterConformance`); proof in the kit's own meta-suite `Koan.Testing.Tests`. Disposition: `ProbeContract` deleted, its
rule a method of the class.

**Public surface.** `Koan.Testing.AdapterConformance` (abstract):

- fixture: `protected abstract string Node { get; }`; `protected abstract void Configure(KoanIntegrationHost.Builder host,
  int port, string credential)`.
- specs (`[Fact]`, inherited): `ProbeContract()`, `SecretRedaction()`, `HostClock()`.
- for probes not yet a node's (R21 only): `public static Task ProbeHolds(IAdapterProbe, string unreachableRoute)`,
  `public static int ClosedPort()`.

**How the parts sit.** Each spec boots its own `KoanIntegrationHost` with `Koan:Environment` `Test`, a
`FakeTimeProvider` standing at 2001-01-01 registered as the host clock before `AddKoan()`, and the fixture's settings
and services, then finds the node in `AdapterGraph`. `ProbeContract` probes the node's route on a closed loopback port
through the binding's probe (the C4 rule unchanged: `Unreachable`, a correction, within 3 s plus 2 s, no throw).
`SecretRedaction` boots with a marker credential on a closed port, requires the node to hold it when the profile
expects one (fixed-time `Secret` equality), uses the node once, and searches every captured log line (message,
structured values, scopes, exception), the facts envelope (`KoanFactJson`), every health sample, every node's message
and correction, and what first use threw. `HostClock` points the adapter at a listener that accepts and never answers,
hands the probe a token on the host clock, checks it has not given up after 1 s of real time with the clock still
(an immediate `Reachable` passes: it did not wait), advances the clock past the profile timeout, and requires
`Unreachable` within 2 s without a throw.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0; the one warning is CS0419 in `AuditChain.cs` (not new) |
| `Koan.Testing.Tests` (whole project) | 21 passed, 3 skipped (the existing trait skips); 5 new: `ProofAdapterConformance` passes `ProbeContract`, `SecretRedaction`, `HostClock`; `AdapterConformanceHasTeeth` shows the wall-clock adapter failing `HostClock` and an adapter logging its route failing `SecretRedaction` |
| Wall-clock failure, shown once | `ProofAdapter.Probe gave up on an address that accepts and never answers while the host clock stood still (Unreachable: Nothing answers at proof://***@127.0.0.1:56891: The operation was canceled. ...): it bounded its wait by the wall clock. Take the deadline from the token it is given, and any instant from the host's TimeProvider.` |
| `Koan.Core.Tests` (whole project) | 507/507 passed |
| `Koan.Core.Probe.Tests` | 22/22 passed (21 discovery adapters through `AdapterConformance.ProbeHolds`, and `RedisAutoDiscoverySpec`) |
| `Koan.Tests.Data.Core` | 1001/1001 passed |
| `Koan.Data.Connector.InMemory.Tests`, `.Json.Tests`, `.Sqlite.Tests` | 59/59, 45/45, 340/340 passed |
| `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` | 64/64 passed |
| `Koan.Tests.AI.Unit` (references `Koan.Testing`) | 404/404 passed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | exit 0, FORGE GREEN 5/5 |
| `pwsh scripts/docs-lint.ps1` | `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | structure passed |
| Docker suites | not run: no adapter changed |

**Deviations from the card.**

Final count: 10 files. 1 production file new (`AdapterConformance.cs`), 1 deleted (`ProbeContract.cs`); 1 test file new
(`AdapterConformanceSpec.cs`), 2 changed (`DiscoveryProbeContractSpec.cs`, `Koan.Core.Probe.Tests.csproj` comment);
`Koan.Testing` README and TECHNICAL; this ledger.

1. *Proof lives in `Koan.Testing.Tests`, not `Koan.Core.Tests`.* `Koan.Core.Tests` does not reference `Koan.Testing`, and
   referencing it would bring Data and AI modules into every `AddKoan()` host of that suite. The kit's own meta-suite
   already holds the entity kit's positive and teeth proofs in the same shape.
2. *The clock method is named `HostClock` and proves the probe's wait*, the one instant-bearing behaviour core can see
   on every adapter. It catches a wall-clock bound shorter than its 1 s window; a longer one is left to the family
   specs that read time (expiry). It is not a closed shape: core 9's row says the expiry specs carry it, and they do
   not exist yet (D8, cache).
3. *`ProbeContract` keeps C4's bound* (3 s real time plus 2 s), not the profile's timeout on the host clock: a closed
   port must be answered by the adapter itself, and a frozen host clock would never end the wait.
4. *`ProbeHolds` and `ClosedPort` are public statics* so the central list (R21) runs the same rule with one owner until
   its rows become nodes; they go with the list.
5. *SecretRedaction's forced failure is an unreachable route with the credential resolved*, the failure every adapter
   can be put in without a server. "Capture" at core level is the node's state and first use's exception;
   `AdapterHttp`'s capture is proved by its own specs (C3).
6. *A second teeth adapter* (logs its route, which carries the credential) shows `SecretRedaction` is not vacuous; the
   card asked only for the wall-clock one.
7. *The 20 connectors are not migrated*: the class needs a node, and none of them declares one until its family
   rebuild (constraint 4).

**Renames.** `ProbeContract.Holds(probe, route)` → `AdapterConformance.ProbeHolds(probe, route)`;
`ProbeContract.ClosedPort()` → `AdapterConformance.ClosedPort()`; the `ProbeContract` spec is the class's `ProbeContract()`.
**Types and members deleted.** `Koan.Testing.ProbeContract` (with `Timeout`).
**Bridge users remaining.** Unchanged: `IDescribesCapabilities` 47 files; C7 adds no reader.
**Adapter lines.** No adapter changed.

**Consolidation seen.**

- A node's probe is stated twice: `NodeDeclaration.cs:29` (`Probe`) beside `:33` (`Owner`, whose binding answers
  `IAdapterProbe`); the only source node sets both to `this` (`OpenAiCompatibleAdapterBase.cs:306`, `:307`). Seam:
  compose reads the probe from the binding (R29). The class already reads the binding only.
- Test kits state capabilities by fixture flags beside the binding: `IVectorAdapterCapabilities.cs:13`, web
  `IAdapterCapabilities.cs:12`; `EntityConformanceSpecs.cs:166` skips on the `query.filter` string. Seam: each family
  class reads `AdapterNode.Capabilities` (R30).
- Host boot for conformance is written in four places: `EntityConformanceSpecs.cs:68-76`, `KoanDataSpec.cs:87`, `:125`,
  `VectorAodbConformanceSpecsBase.cs:61` (abstract boot), web `AdapterTestFactoryBase.cs:77`, now beside `AdapterConformance.Boot`. Seam:
  the core class (R4, already the row).

**Seen, not done.**

- C8: `ServiceDiscoveryAdapterBase.ProbeHttp` binds its `AdapterHttp` to `TimeProvider.System` (C4 deviation 8). An HTTP
  probe whose own timeout is under 1 s would fail `HostClock`; Redis and the OpenAI-compatible base should be checked
  against it when they derive the class.
- C8: Redis's connect timeout (StackExchange, 5 s on the wall clock) is longer than the `HostClock` window, so it passes
  only because the window is short; the profile timeout should bound it.
- `HostClock` covers only an adapter with a probe; an adapter's wall-clock reads elsewhere wait for the family time
  specs.

### C8 · Core proved on Redis and the OpenAI-compatible sub-layer — Done

**Commit:** the child of `55ea2444e`. **Reviewed:** consultant, 2026-12-03, no change asked; one register row added (R35). **Lead:** Opus session, 2026-12-03, in the
main checkout. Consultant GO with nine constraints (two adapters derive `AdapterConformance` in their own test projects;
R29; R27; both probes on the host clock and the token; R21; `AdapterProfile` grows only for a real consumer; lean;
focused suites only; ask past about 40 files). Three rulings before code: (1) no constructor sweep to put
`ProbeHttp` on the host clock, a register row instead (R31); (2) `CredentialResolver.Optional`, with one "what a
missing credential means" value, and `SecretRedaction` asserting the marker whenever a source is declared; (3) the
OpenAI-compatible discovery rows stay in `Koan.Core.Probe.Tests`, Redis gets one probe and its rows leave.

**Explore summary.** Task: make Redis and the OpenAI-compatible sub-layer nodes the core layer can see (core 2), with a
profile, a probe, a failure map and a credential through `CredentialResolver`, and prove each by deriving the core
conformance class (core 9, 11 last paragraph); close R27 and R29. Intent and expression: an adapter's test project
writes `class RedisConformance : AdapterConformance` with `Node => RedisAdapter.NodeId` and
`Configure(host, port, credential) => host.WithSetting("ConnectionStrings:Redis", $"127.0.0.1:{port},password={credential}")`,
and inherits every core spec; nothing about data, cache, vector or AI usage changes. Guarantee: the node's probe is the
one its owner's binding holds (R29); both probes wait only on the token they are given, so the host clock bounds them by
construction; the credential is a `Secret` from compose on, never on the route; a failed OpenAI-compatible call is the
AI family's `AiProviderException`, classified through its `FailureMap`; HTTP backoff is one rule, `RetrySchedule.Delay`
(R27). Corrections: a Redis connection string that does not parse or names no endpoint is `Misconfigured` with the
syntax; `NOAUTH` is `Unauthenticated` with "configure the password"; an OpenAI-compatible call with no endpoint names
`Endpoints`, `ConnectionStrings` and discovery; a profile with no stated retry count is refused with
`RetrySchedule.None` as the way to turn retry off. Code read: `AdapterGraph` (compose, reach), `NodeDeclaration`,
`AdapterNode`, `AdapterProfile`, `RetrySchedule`, `CredentialResolver`, `FailureMap`, `ProbeResult`, `AdapterHttp`,
`HttpProfile`, `ServiceDiscoveryAdapterBase`, `AdapterConformance`, `OpenAiCompatibleAdapterBase`, its discovery base,
contributor, profile and options, `LlamaCppAdapter`/`LMStudioAdapter` and their modules, `AiProviderFailure`,
`AiRetryOptions`, `OpenAiAdapter.CreateHttp` (the C3 pattern followed), `Koan.Redis` (connections, discovery, module,
options), `Koan.Core.Probe.Tests`, the LlamaCpp wire suite and the LM Studio unit spec. Owners: `Koan.Core.Nodes`
(R29), `Koan.Core.Http` (R27), `Koan.Core.Security` (`CredentialNeed`), `Koan.Redis` (`RedisAdapter`), `Koan.AI`
(the OpenAI-compatible base). Disposition: `NodeDeclaration.Probe`, `HttpProfile.BaseDelay`/`MaxDelay`/`MaxAttempts`,
`CredentialResolver.Expected`, the base's per-endpoint client cache and `AttachAuth`, and Redis's throwaway-multiplexer
probe are deleted.

**Public surface.**

- `Koan.Core.Security.CredentialNeed` (enum: `Required`, `Optional`, `None`); `CredentialResolver.Need` replaces
  `Expected`; `CredentialResolver.Optional` (static, beside `NoneExpected`; `new CredentialResolver()` is required).
- `HttpProfile.Retry` (`RetrySchedule`; default 1 s doubling to 30 s, 2 retries) replaces `MaxAttempts`, `BaseDelay`,
  `MaxDelay`. `RetrySchedule.None` (static) is the one way to turn retry off; `Retry.MaxAttempts` must be stated, 0 to 9.
- `NodeDeclaration.Probe` removed: the probe is `Owner`'s `IAdapterProbe` through `AdapterNode.Capabilities`.
- `Koan.Redis.RedisAdapter` (sealed, `IAdapterProbe`): `NodeId` (`redis`), `Failures` (static `FailureMap` of RESP codes),
  `Declare(connectionString)`, `Probe(route, ct)`.
- `OpenAiCompatibleAdapterBase`: constructor takes `AdapterHttp` in place of `HttpClient`; `CreateHttp(profile, options,
  retry, time)` and `Credential(profile, options)` (static).
- `AdapterConformance.SecretRedaction` asserts the marker when the profile declares any credential source.

**How the parts sit.** Compose binds the owner first, then requires a route only when the binding has a probe, then
resolves the credential by its need (required and missing: `NotConfigured`; optional and missing: nothing), then checks
the profile; reach asks `node.Capabilities.Get<IAdapterProbe>()`. Redis: `RedisModule` registers `RedisAdapter` and the
`NodeDeclaration` it declares from `RedisOptions.ConnectionString` (route without password, or `auto`; the password as an
optional `FromOptions` source; 5 s profile timeout). `RedisAdapter.Ask` is the one RESP probe: socket, optional TLS,
`PING`, one reply line, every step on the token; `RedisDiscoveryAdapter.Probe` calls it. The OpenAI-compatible base is
handed one `AdapterHttp` built by `CreateHttp` (AI's profile, bearer credential, host clock), bound to the first
configured endpoint or to a loopback anchor nothing is sent to; the elected and per-request endpoints are `At(endpoint)`
over the same handler. Its key is one `CredentialResolver` read by both `CreateHttp` and the node's profile. Inference is
`Safe`, the probe `Never`.

**Proof.**

| Command | Result |
|---|---|
| `dotnet build Koan.sln` | exit 0, 0 errors; the one warning is CS0419 in `AuditChain.cs` (not new) |
| `Koan.Data.Connector.Redis.Tests` `RedisConformance` (derives `AdapterConformance`) | 3/3 passed: `ProbeContract`, `SecretRedaction` (node holds the marker; it appears nowhere), `HostClock` |
| `Koan.AI.Connector.LlamaCpp.Tests` `LlamaCppConformance` (derives `AdapterConformance`) | 3/3 passed, same three |
| `Koan.AI.Connector.LlamaCpp.Tests` (whole project) | 16/16 passed (13 wire specs and the 3 inherited) |
| `Koan.Tests.AI.Unit` (the AI suite for the OpenAI-compatible adapters; LM Studio's spec runs here) | 404/404 passed |
| `Koan.Core.Tests` (whole project) | 508/508 passed (1 new: `CredentialResolverSpec` optional need) |
| `Koan.Testing.Tests` (whole project) | 21 passed, 3 skipped (the existing trait skips) |
| `Koan.Core.Probe.Tests` | 20/20 passed (20 discovery adapters; the Redis row and `RedisAutoDiscoverySpec` left) |
| `Koan.Tests.Data.Core` | 1001 passed |
| `Koan.Web.Extensions.Tests` (`NodeReadinessSpec` declares by `Owner`) | 186 passed |
| `Koan.Data.Connector.InMemory.Tests`, `.Json.Tests`, `.Sqlite.Tests` | 59/59, 45/45, 340/340 passed |
| `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` | 64 passed |
| Redis suites on Docker | data 21, cache 6, vector 28, web 53 (18 skipped by the suite), no failures |
| `pwsh scripts/forge-verify.ps1 -Adapter Redis -Plane record` | FORGE GREEN (1 of 1) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | FORGE GREEN (5 of 5) |
| `pwsh scripts/docs-lint.ps1` | `Errors: 0` |
| `pwsh scripts/skills-verify.ps1 -Structure` | structure passed |

**Deviations from the card.** Final count: 43 files, one of them moved (the consultant accepted the scope with the three
rulings). 19 production files (2 new: `CredentialNeed`, `RedisAdapter`), 8 documentation pages, 15 test files (2 new
conformance classes, 1 moved spec, 3 project files), this ledger.

1. *`CredentialNeed` is a new type* the spec does not name: the ruling's single "what a missing credential means", three
   values, replacing `Expected`.
2. *`RetrySchedule.None`* sits on the schedule, not on `HttpProfile`: turning retry off is a property of a schedule, and
   any other user of `RetrySchedule` gets the same word. `Retry.MaxAttempts` counts retries, so AI's
   `Koan:Ai:Retry:MaxAttempts` (sends, unchanged as configuration) maps to it minus one.
3. *`AdapterProfile` gains no member.* Redis's `FailureMap` is consumed by its own probe; the OpenAI-compatible map is the
   AI family's, consumed by `AdapterHttp` through `HttpProfile.Failures`. Nothing in core reads either from a profile, so
   neither is a profile member (spec 2 shows `Failures` on the adapter, beside the profile).
4. *The OpenAI-compatible base now fails with `AiProviderException`* (was `HttpRequestException` from
   `EnsureSuccessStatusCode`) and retries inference within `Koan:Ai:Retry` (was never). This is C3's move for the four
   hosted connectors applied to this base, and what "uses `AdapterHttp`" means here; the two wire specs that pinned
   `HttpRequestException` now pin `AiProviderException` with the same status (not loosened). The warning log that
   carried the raw failed body is gone; `AdapterHttp`'s capture is redacted.
5. *The OpenAI-compatible client is bound before an endpoint exists.* `AdapterHttp.Create` needs a route, and the
   endpoint is elected after construction, so the client is bound to the first configured endpoint or to
   `http://127.0.0.1/` as an anchor; every call goes to the elected or named endpoint through `At`, and a call with
   none fails with a correction. The per-endpoint `HttpClient` cache (unbounded) is deleted.
6. *The key is read twice from one declaration*: `CreateHttp` binds the `Secret` the resolver yields, and the node's
   profile carries the same resolver, so compose holds the same value. `AdapterHttp` binds a credential only at
   creation, before the node exists.
7. *Redis's probe speaks RESP itself* rather than through StackExchange.Redis: the driver's connect has no token and a
   wall-clock connect timeout, and an abandoned connect leaks a multiplexer. The probe never sends the password; reach's
   existing rule (unauthenticated with a credential in hand passes) decides.
8. *The Redis node is not required* for host readiness: Redis serves Data, Cache and Vector, each of which reads election
   its own way (R33). It reports in health detail and facts. Its family is `redis` (a shared driver package, core 5.4).
9. *`RedisAutoDiscoverySpec` moved* to `Koan.Data.Connector.Redis.Tests` rather than deleted: it holds the C4 ruling on
   `auto`. `Koan.Core.Probe.Tests` no longer references `Koan.Redis`.
10. *R7 is not closed*: its three sites are the OpenAI connector, not one of C8's two adapters (re-dispositioned to
    phase 4 AI in the register).

**Renames.** `NodeDeclaration.Probe` → the owner's binding; `CredentialResolver.Expected` → `CredentialResolver.Need`;
`HttpProfile.MaxAttempts` (sends) → `HttpProfile.Retry.MaxAttempts` (retries); `HttpProfile.BaseDelay` →
`Retry.FirstDelay`; `HttpProfile.MaxDelay` → `Retry.MaxDelay`.
**Types and members deleted.** `NodeDeclaration.Probe`; `CredentialResolver.Expected`; `HttpProfile.MaxAttempts`,
`BaseDelay`, `MaxDelay`; `AdapterHttp.Pipeline.Backoff` (R27); `OpenAiCompatibleAdapterBase` `_endpointClients`,
`GetHttpClientForRequest`, `ApplyConfiguredBaseAddress`, `AttachAuth`; Redis's driver-based probe body.
**Bridge users remaining.** `IDescribesCapabilities`: unchanged, C8 adds no reader.
**Adapter lines.** `OpenAiCompatibleAdapterBase` 864 → 857; `RedisDiscoveryAdapter` 78 → 54; `RedisModule` 64 → 67;
`RedisAdapter` new, 161; LlamaCpp and LM Studio modules 48 → 50 each; `AdapterHttp` 682 → 679; `HttpProfile` 59 → 64.

**Consolidation seen.**

- `ServiceDiscoveryAdapterBase.cs:122`: the discovery probe's client on `TimeProvider.System`. Seam: each family folds
  discovery into its node's probe (R31).
- `OpenAiCompatibleProviderContributor.cs:177` and `OpenAiCompatibleDiscoveryAdapterBase.cs:65-69`: the key as a plain
  discovery parameter, attached by hand, beside the node's credential. Seam: the node's credential and AI's validate
  step (R32, with R19).
- `DataSourceRegistry.cs:110`, `:191`; `CacheServices.cs:154-168`; `VectorService.cs:159`; the AI modules' own
  `KoanProviderPreferences.Get(..., "Ai")`: election asked per pillar, so a node shared by pillars cannot be marked
  required in one place. Seam: election marks elected nodes required (R33).
- `OpenAiCompatibleAdapterBase.cs:333` and `:102`: default timeouts restated beside their owners. Seam: the options'
  defaults (R34).
- `RedisOptionsConfigurator.cs:90` discovers synchronously when options bind, beside the graph's discovery of an `auto`
  route at reach: already R17.

**Seen, not done.**

- The Redis data plane connects with `ConnectionMultiplexer.Connect` on the wall clock (`RedisConnectionFactory.cs:21`,
  5 s connect timeout): a conformance host pointed at a dead or silent port spends 4 to 15 s in boot and dispose,
  outside the probe. The key-value rebuild opens through the node.
- Redis consumers do not await the node's first use (`Ready`); the family contract was left unchanged. The key-value
  rebuild routes first use through the node.
- The two OpenAI-compatible probes (node: health path with key; discovery: `v1/models` without) remain two statements
  until phase 4 AI (R19, R21).
- `OpenAiCompatibleAdapterBase` still serializes by reflection with its own `WireJsonOptions` (R15).

### Phase 1 review · the core layer against `specs/core.md` — Done

**By:** consultant, 2026-12-03, after C8. **Verdict:** phase 1 is accepted; phase 2 starts.

**Delivered and proved.** `BoundedMemo` (C1); the failure vocabulary, `Secret`, `CredentialResolver` with one
`CredentialNeed` (C2, C8); `AdapterHttp`, `HttpProfile` with one `RetrySchedule`, `Redactor` (C3, C8); `IAdapterProbe`,
`LocalRoute`, `RouteHolder` (C4); the node graph, the initialization pipeline, the readiness projection, child nodes
and the provisioning gate (C5a, C5b); `CapabilityBinding`, `AdapterProfile`, `AdapterWorker`, `RetrySchedule` (C6);
the core conformance class, adopted by inheritance (C7); two adapters, Redis and llama.cpp, deriving it with all three
specs green (C8). No guard spec, analyzer or exception list was added in the phase.

**Not delivered in phase 1, and where each lands.** None of these blocks phase 2.

| Gap | Lands in |
|---|---|
| The node hands its owner a bound `AdapterHttp` (R35) | phase 4, AI; each family's rebuild for its HTTP adapters |
| Clock specs beyond the probe: credential and route expiry | D8 (data), phase 4 (cache) |
| Nodes for the data families, with route and probe (R22, R26); election marks a node required (R33) | phase 2 (D-tasks that touch the source node), each family's rebuild |
| Discovery probes on the host clock (R31) | each family's rebuild, as discovery folds into the node's probe |
| Name limits and grammar in `AdapterProfile` | D3 |
| `Redactor` for child processes and CLI output | phase 4, AI (CLI adapters) |
| `LocalRoute` and `RouteHolder` adoption (R18) | each family's rebuild |
| `IDescribesCapabilities` and the capability enums removed | D8 and each family's rebuild; counted at phase 5 |
| Per-family `FailureClassification` specs | D7 (data), then each family |
| Background loops on `AdapterWorker` (R28) | each owning family's rebuild |

**Watch in phase 2.** The Redis data plane's `ConnectionMultiplexer.Connect` runs on the wall clock (4 to 15 s
conformance boots); the 30 s step timeout against DynamoDB's table wait; a failing child that is evicted and never
used again keeps its source degraded.

### D1a · Entity descriptor and member table; EntityShape keeps only dispatch — Done

**Commit:** the child of `c70e6d139`. **Reviewed:** consultant, 2026-12-03; two changes asked of D1b (an invalid declared Entity warns at boot and fails on its first use, not the host; the generated path sets a non-public or init-only identity without the reflective fallback). **Lead:** Opus session, 2026-12-03, in the main checkout. Consultant GO
with five constraints (core parts only; lean, reflection-free on the NativeAOT path, no shims; register rows from R36;
ask past about 40 files; focused suites only). The sweep passed 40 files, so the card was split: D1a builds the
descriptor and moves every descriptive reader onto it; D1b deletes `EntityShape` and updates current guidance. Three
rulings before code: (1) the descriptor describes and holds no delegate into `Data<,>`; `EntityOperations<TEntity,TKey>`
stays the dispatch, registered by the same module-initializer call; (2) the generated table is the NativeAOT path, the
reflective build is one annotated method, lazy once per type, and an equality spec proves both builds agree; `Number` is
process-wide and dense, and `EntityCatalog` is the per-host array D3 hangs bindings from; (3) unread lazies are
deleted, `VersionToken` and `ParentEdges` become member flags plus getters, and `ValidationPlan`, `ChildEdges` and
`Lifecycle` move unchanged for D2 to fold.

**Explore summary.** Task: one static description per Entity, built once from the generated spec (data 2). Before D1a,
`EntityShape` was both description and dispatch. The description was split over a generated spec record
(`GeneratedEntityShapeSpec<T>`, 11 positional fields plus `RenamedAliases`), a reflective twin inside `EntityShape<T>`,
a `GetProp_N` switch helper per Entity, and per-concern objects (`VersionTokenSpec`, `CompiledParentEdge`,
`RenamedPropertyAlias`). Readers lived in Data.Core, Relational, Mongo, Cache, Classification, Storage, Media.Web,
Web, Web.Admin, Web.OpenApi, Mcp, Data.AI and SoftDelete. Intent and expression: a reader writes
`EntityDescriptor.For<T>()` and then `.Identity`, `.Version`, `.Parents`, `.Member(name)`, `.ParseKey(raw)` or
`.GetId(e)`. Getters and setters are `member.Get(e)` and `member.Set(e, v)`. Guarantee: the generated and reflective
builds produce equal descriptors; a declared Entity builds no reflection. Failure boundary: invalid declarations
(no identity, two versions, a `SetNull` parent on a non-nullable reference) throw in the descriptor's constructor, so
`For` refuses them as `InvalidOperationException`. Closest pattern: `AiWorkRegistry`, one generated registration per
type at `[ModuleInitializer]`. Owner: `Koan.Data.Core.Model`. Proof: the equality spec over the fixture assembly, plus
the focused suites below.

**Public surface (new).**

- `EntityDescriptor`:
  - Identity and types: `Number`, `EntityType`, `KeyType`, `RootType`, `VariantType`, `IsRoot`, `IsVariant`.
  - Members: `Members`, `Identity`, `Version`, `Parents`, `Member(name)`, `RequireMember(name)`, `GetPriorNames(name)`,
    `HasRenamedMembers`.
  - Type attributes: `DataSource`, `Adapter`, `Storage`, `Traits`, `IsAudited`, `IsSoftDelete`, `StreamsChanges`.
  - Identity helpers: `EnsureIdentity`, `GetId`.
  - Keys: `CoerceKey`, `TryParseKey`, `ParseKey(string)`, `ParseKey(object)`, static `FormatKey`.
  - Moved unchanged, for D2 to fold: `ChildEdges`, `HasOnDeletePolicies`, internal `ValidationPlan`.
  - Registry: static `For(Type)`, `For<T>()`, `TryFor`, and `Register<TEntity,TKey>(Func<EntityDescriptor>)`
    (`EditorBrowsable(Never)`, the generator's one call).
  - The public constructor, which the generator emits.
- `EntityMember`: `Name`, `ClrType`, `JsonName`, `Flags`, `Parent`, `OnDelete`, `PriorNames`, `CanWrite`, `Has`, `Get`,
  `Set`; an `EditorBrowsable(Never)` constructor.
- `EntityMemberFlags`: `Identity`, `Ignored`, `Ttl`, `Classified`, `Searchable`, `Version`, `ParentReference`,
  `Privileged`.
- `EntityCatalog`: `Descriptors` and the `this[int number]` indexer. A singleton built at composition from every declared
  Entity (`ServiceCollectionExtensions.RegisterKoanDataCoreServices`).
- `EntityStorageBinding` and `CompiledChildEdge` moved from `EntityShape.cs` to `EntityDescriptor.cs` unchanged.

**Member-table rule (one statement, both builds).**

- Members are the public, non-indexer instance properties with a public getter, using the most-derived declaration per
  name, ordered by ordinal name. Pointer, ref-like and by-ref types are skipped.
- A member has a setter only when the setter is public and not init-only.
- `JsonName` is `[JsonPropertyName]`, else camelCase.
- Attributes are read on the property or on the properties it overrides.
- Identity is the `[Identifier]` property, else `Id`.

The generator falls back to the reflective build when a member or parent type is inaccessible, when the identity setter
is init-only or inaccessible, for a `SetNull` parent on a non-nullable reference, and for an unknown custom trait.

**Deviations.**

1. *The setter rule is public-only.* The old reflective path set an identity through a non-public setter, but the
   generated table cannot reach one. Such an Entity now has a read-only identity, and the generator falls back to
   reflection for it.
2. *Validation is eager and fail-fast.* The old shape validated the version token and parent edges lazily, on first read.
   The descriptor validates in its constructor. `ParentCascadesAndTtlSpec` now asserts the refusal on `For`.
3. *`IsSoftDelete` still reads `OperationOverrideRegistry`.* Removing that read changes behaviour, so it was carried as
   it is. The host half moves to D4 (R37).
4. *`EntityShape` remains, holding the dispatch half only*: `Ops`, the key-erased operations, `Accept`,
   `LoadByKeysUntyped`, `Lifecycle`, and the legacy-alias read tracker. D1b deletes the type and moves `Lifecycle` and
   the tracker.
5. *Docs.* Current guidance named the deleted `GeneratedEntityShapeSpec<T>` and the now-internal
   `EntityShapeRegistry`. Those mentions now name `EntityDescriptor` member tables. They are in README, llms.txt,
   architecture index and principles, capability directory, single-binary (and its skill snapshot), NativeAOT how-to
   and reference, recipes, core and data references, glossary, and what-works. The `EntityShape<T>` mentions
   (CLAUDE.md, docs/MEMORY.md, skills) wait for D1b, as ruled. `day2-strategic-roadmap.md` is a dated record and is
   unchanged.

**Renames.**

| Before | After |
|---|---|
| `EntityShape.VersionToken` | `EntityDescriptor.Version` (an `EntityMember`) |
| `ParentEdges` | `Parents` |
| `IdPropertyName` / `IdProperty` | `Identity.Name` |
| `GetIdBoxed` | `GetId` |
| `SetIdBoxed` | `Identity.Set` |
| `GetPropertyGetter(name)` | `RequireMember(name).Get` |
| `CoerceKeyObject` | `CoerceKey` |
| `ParseKeyBoxed` | `ParseKey` |
| `DeclaredDataSource` / `DeclaredAdapter` / `StorageBinding` | `DataSource` / `Adapter` / `Storage` |
| `RenamedAliases` | `Members` with `PriorNames` |

Spec files were renamed as well: `EntityShapeSourceGeneratorSpec` → `EntityDescriptorSourceGeneratorSpec`, and
`GeneratedEntityShapeAndPrivilegedSpec` → `GeneratedEntityDescriptorAndPrivilegedSpec`.

**Types and members deleted.**

- Types: `GeneratedEntityShapeSpec<T>`, `GeneratedEntityShapeFields`, `RenamedPropertyAlias`, `VersionTokenSpec`,
  `CompiledParentEdge`.
- `EntityShapeRegistry`'s public `Register` and `ResetForTesting`; the class is now an internal operations-factory map.
- Every descriptive member of `EntityShape`/`EntityShape<T>`: the reflective twin, the unread lazies (`Indexes` and the
  rest), `ParseKeyBoxed`, and the key coercion helpers.
- The generator's `GetProp_N` helpers and `ReadablePropertyNames`.

**Bridge users remaining.** None added.
**Lines.** `EntityShape.cs` 1717 → 1089; `EntityShapeRegistry.cs` 77 → 21; `EntityDescriptor.cs` new, 729;
`EntityCatalog.cs` new, 27. Overall 70 files, +706 / −1315.

**Consolidation seen.**

- `HygienePropertyBag.cs:29`, `TimestampPropertyBag.cs:38`, `TtlPropertyBag.cs:37`, `IdentityEncoding.cs:50` and
  `MirrorTransferBuilder.cs:308` each walk an Entity's public properties again and read attributes the member table now
  holds. Seam: per-type caches fold into the descriptor (R36, D2).
- `EntityDescriptor.cs:249` decides soft delete in two places: the type's trait, or a host's
  `OperationOverrideRegistry`. Seam: the type fact stays on the descriptor; the host's override joins the operation
  context (R37, D4).
- `StorageBlobGcContributor.cs:193` and `MediaDerivationGcContributor.cs:146` each define the same private
  `IsSoftDelete(Type)` over the descriptor. Seam: the descriptor's `IsSoftDelete`, read directly, after R37 (R38).
- `KoanStudioController.cs:280` and `:286` list properties by reflection and resolve `FieldPolicy` per property, beside the
  member table's flags. Seam: the descriptor's members (R39, D2).

**Seen, not done.**

- `EntityEndpointService.TransitionGuard` still takes an unused `EntityShape shape` parameter; D1b removes it with
  the type.
- `SchemaBuilder.cs:189` and `:240` map a version's CLR type to a JSON schema type twice in one file.
- An invalid declared Entity now fails every host of its assembly at composition (`EntityCatalog` builds all declared
  descriptors). Before, it failed on first use. This is consistent with fail-fast composition, and it is recorded here
  because it changes when the failure shows.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors, 0 warnings |
| `pwsh scripts/aot-lint.ps1` | OK. Two allowlist entries were rewritten for the `Descriptor.KeyType` line text. |
| Equality spec `EntityDescriptorEqualitySpec` (generated vs reflective, 5 fixture Entities + member-rule spec) | 6/6 |
| `Koan.Core.Tests` (generator spec updated) | 508/508 |
| `Koan.Tests.Data.Core` | 1007/1007 |
| InMemory connector | 59/59 |
| Json connector | 45/45 |
| Sqlite connector | 340/340 |
| SqliteVec vector surface | 64/64 |
| Dynamo hermetic | 46/46 |
| Relational | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 (record InMemory, Json, Sqlite; vector InMemory, SqliteVec) |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |
| `pwsh scripts/update-agent-skills.ps1` | single-binary snapshot regenerated |

### D1b · `EntityShape` deleted; operations own dispatch; invalid declarations warn — Done

**Commit:** the child of `bbb40f90c`. **Reviewed:** consultant, 2026-12-03, no change asked; the consultant renamed the `EntityShape<T>` mentions in `CLAUDE.md:38` and `.github/copilot-instructions.md:66`, `:78`. **Lead:** Opus session, 2026-12-03, in the main
checkout. GO with two review changes folded in. (1) An invalid declared Entity must not fail the host: the catalog
keeps the error, composition warns once, the Entity's first use throws, and the other Entities serve. (2) A
non-public or init-only identity setter must not send the Entity to reflection: the generator reaches it with an
`UnsafeAccessor`, or else reports a diagnostic. `CLAUDE.md` is left to the consultant; its lines are listed in the
report.

**Explore summary.** Task: delete `EntityShape`. The dispatch half moves to `EntityOperations` as its own owner,
registered in the same module-initializer call as the descriptor (ruling Q1: one registration call, two facts, no third
type). Readers before: 222 references in 47 files, 142 of them `EntityShape<T>.Current.Ops`. Intent and expression: a
caller that names the Entity writes `EntityOperations<T>.Current.All(...)`; one that holds a `Type` writes
`EntityOperations.For(type).Accept(visitor)`. Guarantee: one operations object per Entity; the generated
`EntityOperations<TEntity, TKey>` remains the one static generic root (ARCH-0150). Failure boundary: a refused
declaration is kept by `EntityCatalog.Refused`, warned in `KoanDataCoreModule.Start`, skipped by `TablesAtBoot`, and
thrown at first use by `EntityDescriptor.For`, which builds it again. Proof: the equality spec now covers private-set and
init-only identities, and an `AddKoan()` host spec covers the invalid declaration.

**Public surface.**

- `EntityOperations` (abstract, key-erased; was `EntityShape`):
  - `For(Type)`, `TryFor(Type, out EntityOperations?)`, `EntityType`.
  - `Accept<TResult>(IEntityKeyVisitor<TResult>)`, now abstract and implemented by the generated class.
  - `GetRepositoryUntyped`.
  - Unchanged internal untyped members.
- `EntityOperations<TEntity>` (static; was `EntityShape<TEntity>`):
  - `Current` (`IEntityOperations<TEntity>`, was `.Current.Ops`).
  - `SupportsConditionalReplace`, `Hold`.
- `EntityOperations<TEntity, TKey>` (internal, generated root) now derives from `EntityOperations` and carries the
  untyped overrides that `EntityShape<TEntity>` held.
- `EntityCatalog.Refused` (`IReadOnlyDictionary<Type, InvalidOperationException>`).
- `LegacyAliasReads` (static; was `EntityShape`'s alias-read statics):
  - Public: `Notify(Type, string, string)` (`EditorBrowsable(Never)`, read by Relational).
  - Internal: `Notify(..., instance)`, `Enter()` → `Tracker`, `PublishAliasesFact`.
- Diagnostic `KOAN0006` (Warning, Koan.Data): the identity setter is declared on a generic or inaccessible type, which
  generated code cannot name.

**Where things landed.**

- `Lifecycle` stays on its existing owner, the `TEntity.Lifecycle` static extension (`EntityModelExtensions`). The two
  framework callers that hold only a type parameter (`DataAiModule`, `IdentityAuditHooks`) use its disambiguated form,
  `EntityModelExtensions.get_Lifecycle<TEntity>()`, because C# does not look up an extension member on a type parameter.
- The legacy-alias tracker moves to `Model/LegacyAliasReads.cs`, beside the backfill that opens it.
- `EntityShapeRegistry` is deleted. Its map is `EntityOperations.Register<TEntity, TKey>()`, reached only from
  `EntityDescriptor.Register`.

**Deviations.**

1. *The identity is the one member whose setter may be non-public or init-only*, in both builds. The generated table
   reaches such a setter with an `UnsafeAccessor` declared on the setter's own type, and the reflective build uses
   `GetSetMethod(nonPublic: true)`. Other members keep the public, non-init rule. An init-only setter matches without
   declaring its `IsExternalInit` modifier; the equality and identity specs prove both kinds.
2. *A diagnostic remains for one case.* A setter declared on a generic or inaccessible type cannot be named by an
   `UnsafeAccessor`, so the generator leaves that Entity to reflection and reports `KOAN0006` (Warning). It is reported
   from the generator, which owns the decision, so there is no second rule in the analyzer.
3. *Refused declarations are built again on each use*, not cached, so every use throws the same corrective
   `InvalidOperationException`. They are never numbered, and `Number` stays dense over the valid Entities.
4. *The member table's setter cast keeps nullable annotations* (`CastTypeName` beside `TypeOfName`). D1a's cast dropped
   them, which surfaced as `CS8619` in `Koan.Canon` once that project recompiled.
5. *The generator spec's skip rule changed with the ruling.* `EntityDescriptorSourceGeneratorSpec` asserted D1a's rule
   (an init-only or private-set identity is not generated); it now asserts those two are registered through accessors,
   and adds an Entity whose private-set identity sits on a generic base, which gets `KOAN0006` and no registration.
   That spec found a defect: a candidate whose only result was the diagnostic was dropped before the report loop. It
   is now kept.
6. *`.github/copilot-instructions.md`* names `EntityShape<T>` (lines 66, 78). It is agent configuration like
   `CLAUDE.md`, so it is listed for the consultant rather than edited.

**Renames.**

| Before | After |
|---|---|
| `EntityShape` | `EntityOperations` (`Model/EntityShape.cs` → `Model/EntityOperations.cs`, via `git mv`) |
| `EntityShape<T>.Current.Ops` | `EntityOperations<T>.Current` |
| `EntityShape<T>.Current.SupportsConditionalReplace` / `.Hold` | `EntityOperations<T>.SupportsConditionalReplace` / `.Hold` |
| `EntityShape<T>.Current.Lifecycle` | `TEntity.Lifecycle` |
| `EntityShape.NotifyLegacyAliasRead` / `EnterLegacyReadTracker` / `LegacyReadTracker` | `LegacyAliasReads.Notify` / `Enter` / `Tracker` |
| `EntityDescriptor.BuildDeclared()` | `EntityDescriptor.BuildCatalog()` (returns the catalog with its refusals) |
| `EntityShapeGuardSpec` | `EntityRootGuardSpec` |

**Types and members deleted.** `EntityShape`, `EntityShape<TEntity>`, `EntityShapeRegistry`, `EntityShape.KeyedOperations`,
the `EntityShape<TEntity>` reflective constructor (one `MakeGenericType` instead of two), and the unused `EntityShape`
parameter of `EntityEndpointService.TransitionGuard`.

**Lines.** `EntityShape.cs` 1089 → `EntityOperations.cs` 932; `LegacyAliasReads.cs` new, 144; `EntityCatalog.cs` 27 → 35.
67 files changed against `bbb40f90c`, +808 / -580.

**Consolidation seen.** None new: R36 to R39 stand.

**Seen, not done.**

- `IEntityTransitionOps`, `IEntityRepositoryReadiness` and `IEntityKeyErasedOperations` are three internal contracts
  that only `EntityOperations<TEntity, TKey>` implements. Now that the base class is the key-erased owner, they could
  become base members; that was left alone to keep D1b's surface to the card.
- `Koan.Identity/Audit/AuditChain.cs:13` warns `CS0419` (ambiguous cref) on a full rebuild. It is unchanged since
  `bbb40f90c` and outside the card.
- `day2-strategic-roadmap.md` and the single-binary evidence scope still name `EntityShapeRegistry`. Both are dated
  records and are unchanged.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors; 1 warning, the existing `CS0419` in `AuditChain.cs`; no `KOAN0006` in the repository |
| `pwsh scripts/aot-lint.ps1` | OK (the `EntityOperations` allowlist row replaces the two `EntityShape` rows) |
| `Koan.Core.Tests` | 508/508 (generator spec: accessors and `KOAN0006`) |
| `Koan.Tests.Data.Core` | 1012/1012 (equality 10 cases, with private-set and init-only identities; `InvalidDeclarationBootSpec`) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |
| `pwsh scripts/update-agent-skills.ps1` | run; no snapshot change kept |

### D2a · Type facts and identity folded into the descriptor — Done

**Commit:** the child of `7f3193fc0`. **Reviewed:** consultant, 2026-12-03, no change asked. **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. D2 is split into three slices with a review between each (consultant, accepted): D2a type
facts and identity, D2b member-derived caches, D2c paths and the remaining per-operation reflection. Rulings for
D2a:
- `EntityMember.Property` is resolved once (Q1 (a)); `MemberPath` stays on `PropertyInfo`, and readers take
  `member.Property` and never look a property up again.
- The adapter rule has one owner, the descriptor. It keeps the resolver's behaviour (`[SourceAdapter]` first; a blank
  name is none), and the resolver reads `descriptor.Adapter`.
- Q2 (where the member table lives for Abstractions readers) is open; its reference graph goes in the D2b report.

**Explore summary.** Task: the Descriptor row's "Replaces" items whose facts are type attributes or the identity
(data 2). Before D2a:
- `AdapterResolver.cs:225` and `EffectiveStoragePolicy.cs:48` read type attributes on every operation (E §4, sites 1
  and 2).
- `RoutedSource` kept its own `[DataSource]` dictionary.
- `AggregateMetadata` kept a second identity lookup (`GetProperties` plus `[Identifier]`), read in 17 places.
- `StorageOptimizationExtensions` kept a nested CWT of `StorageOptimizationInfo`.
- `IdentityEncoding` had no production reader.
- Four more places read the type's own `[Storage]`: `EntityStoragePolicies`, `StorageFacts`, the relational
  repository and the boot route scope.

Intent and expression: a reader holding the Entity's type asks `EntityDescriptor.For(type)` for `Adapter`,
`DataSource`, `Policy`, `StorageOptimization` or `Identity.Property`. Guarantee: each type attribute is read once, by
the generated registration or the reflective build, under one rule applied in the descriptor's constructor. Failure
boundary: a refused declaration still answers at its first use; the boot-time variant check skips it as
`TablesAtBoot` does. Proof: the equality spec now covers adapter precedence, blank names and a declared policy, and
compares each member's `PropertyInfo`.

**Public surface.**

- `EntityPolicy` (new record): `Layout`, `ReadOnly`, `IgnoreAmbientPartition`, `IsFramework`, `Optimization`,
  `OptimizationReason`; `Default`; `DeclaresStorage`. It holds what the type declares on itself, never inherited,
  except `[OptimizeStorage]`, which is `Inherited = true`.
- `EntityDescriptor`:
  - `Policy` and `StorageOptimization` (new).
  - `Adapter` and `DataSource` now carry the rule: blank is none; `[DataSource]` is trimmed; `[SourceAdapter]` comes
    before `[DataAdapter]`.
  - The constructor takes `sourceAdapter`, `dataAdapter` and `policy` in place of `adapter`.
- `EntityMember.Property` (new): the property as the Entity type reflects it. The constructor takes the
  `PropertyInfo` in place of the name and CLR type, which it derives.
- `AggregateConfig<TEntity, TKey>.Id` is now the identity `EntityMember` (was `AggregateMetadata.IdSpec?`).
- Generated registration emits `typeof(E).GetProperty("Name", Public | Instance, null, typeof(T), Type.EmptyTypes,
  null)!` per member, with literals, which is trim-safe. Naming the property type picks the most derived
  declaration where a base's is hidden, as the reflective build does.

**Types deleted.**

- `AggregateMetadata` (and `IdSpec`).
- `AggregateIdentity`. Its non-Entity branch had no caller; `EnsureIdentity` on the descriptor is the one identity
  generator.
- `StorageOptimizationExtensions` (`GetStorageOptimization`).
- `IdentityEncoding` and `IdentityEncodingTests` (no production reader).
- `AdapterResolver.ResolveFromAttribute`.
- `RoutedSource`'s `DeclaredSources` dictionary.

**Deviations.**

1. *`EntityMember.Property` is the Entity-reflected form* (`ReflectedType` is the Entity), not the declaring type's.
   That is the form `AggregateMetadata`, `ProjectionResolver` and `IndexMetadata` handed out, so every existing
   `PropertyInfo` comparison (`QueryStreamCoordinator`'s identity check, `ProjectionResolver`'s `p == id`,
   `IndexMetadata`'s primary-key skip) keeps its meaning.
2. *The boot route scope follows the adapter rule.* `DataApplicationManifest.ScopeOf` treated any `[DataAdapter]` or
   `[SourceAdapter]` as outside the default route, even with a blank name. It now reads the descriptor, so a blank
   name is none there too, matching the resolver.
3. *The boot-time variant check skips a refused declaration* (`TryFor`). It now reads the descriptor rather than
   the attribute, and the invalid-declaration boot spec caught it throwing for the refused fixture at `Start`.
4. *Readers of the D2b caches were touched only for identity.* `IndexMetadata`, `ProjectionResolver` and
   `SearchableMetadata` read `Identity.Property` instead of `AggregateMetadata`, through `TryFor` because they accept
   any type. Their own caches fold in D2b.
5. *`RoutedSource` reads the descriptor through `TryFor`.* The vector plane routes probe types that are not Entities
   (`VectorNamePinWarningSpec`), and only an Entity declares a home source.
6. *The generator spec's stubs and assertions follow the new constructors.* `EntityDescriptorSourceGeneratorSpec`
   compiles generated code against stub types; it now asserts the per-member `GetProperty` emission.

**Lines.** `EntityDescriptor.cs` 748 → 827. Deleted: `AggregateMetadata.cs` 37, `AggregateIdentity.cs` 38,
`IdentityEncoding.cs` 88, `StorageOptimizationExtensions.cs` 141. 38 files changed against `7f3193fc0`, +319 / -482.

**Consolidation seen.**

R40 and R41 are new; no row is closed.

- R40: `StorageNameResolver.cs:25,29,51` (Abstractions) reads `[Storage]`, `[StorageName]` and `[StorageNaming]`
  again, beside the descriptor's `Storage` binding. Seam: issued names read the binding (D3).
- R41: `StorageOptimizationInfo.IdPropertyName` restates `Identity.Name` for the document and relational plans.
  Seam: those plans move onto the source binding (D3).

**Seen, not done.**

- `[OptimizeStorage]` has no use in the repository. It is honoured as before, on both builds.
- `docs/architecture/redesign-completion-ledger.md:158` names `AggregateIdentity.Ensure`; it is a dated record and is
  unchanged.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors; the existing `CS0419` in `AuditChain.cs` only |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 (generator spec: per-member property emission) |
| `Koan.Tests.Data.Core` | 1011/1011 (equality 13 cases with both-adapter, blank-adapter and policy fixtures; boot spec; `IdentityEncodingTests` deleted) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Data.Connector.Mongo` (touched) | 159/159 |
| `Koan.Data.Connector.Couchbase` (touched) | 26/26 |
| `Koan.Data.Connector.CouchDb` (touched) | 28/29. "The whole shared corpus is answered by the store" fails identically at `7f3193fc0` in a temporary worktree, three runs out of three (since removed). The outbox sweeper's unbounded `KoanOutboxEntry` read lands in the pushdown guard's window. |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D2b1 · Member facts folded into the descriptor; child edges move to the host catalog — Done

**Commit:** the child of `b8c42d487`. **Reviewed:** consultant, 2026-12-03, no change asked. **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. D2b is split in two with a review and commit between (consultant, accepted): D2b1 the
member-derived write stamps, the lifecycle getters, the relationship metadata, and the validation-plan and child-edge
folds; D2b2 the search, index and projection caches, Studio (R39) and the Q2 reference graph. Rulings for D2b1:
- Trim, Lowercase, Uppercase, Timestamp and TimestampOnSave are declarations, so they are flags; the data spec's
  flag list says so in the same slice.
- The validation plan is built eagerly from the member table. Its validation attributes are read from
  `member.Property` at composition, the one attribute read on the generated path.
- Child edges are a fact about two types and depend on what a host knows, so `EntityCatalog` owns them, not the
  descriptor. The descriptor keeps `Parents` only and loses `ChildEdges` and `HasOnDeletePolicies`.
- Every Entity the generator sees is declared at module initialization; the six reflective-fallback cases are
  declared with a factory that runs the reflective build. Only an Entity no generator saw is admitted lazily, and the
  catalog then recomputes the edges once, under its gate.
- Lifecycle stays on its static generic holder (deviation 1).

**Explore summary.** Task: the Descriptor row's "Replaces" items that derive from members (data 2), the first half.
Before D2b1:
- `TtlPropertyBag`, `HygienePropertyBag` and `TimestampPropertyBag` each walked an Entity's public properties again,
  read the attributes, and compiled their own expression-tree getters and setters (R36).
- `MirrorTransferBuilder` walked the properties again for `[Timestamp]` (R36).
- `EntityLifecycleContext<T>` compiled a static getter map per Entity type.
- `RelationshipMetadataService` kept four caches and found children by scanning every cached assembly's types.
- The validation plan walked `GetProperties` and took a getter compiler from the descriptor.
- The descriptor computed its own child edges from the process-wide registry.
- The generator skipped six kinds of Entity: an inaccessible type, a custom trait attribute, a member type it cannot
  name, a generic member type, a non-nullable `SetNull` parent, and an identity setter it cannot reach (`KOAN0006`).
  A host knew those only once they were first used.

Intent and expression:
- A reader holding the Entity's type asks the descriptor for `Ttl`, `TtlDefault`, the members with a hygiene or
  timestamp flag, or `Parents`, and uses the member's own getter and setter.
- A reader of children asks the host's `EntityCatalog` for `ChildEdges(parentType)`.

Guarantee: each member attribute is read once, by the generated registration or the reflective build. The `[Ttl]`
rule is applied once, in the descriptor's constructor. A host's catalog knows every Entity the generator saw, however
its descriptor is built.

Failure boundary:
- An invalid `[Ttl]` is a refused declaration (boot warns, first use throws), like an invalid `[Version]`.
- Relationship navigation without a host throws a corrective error rather than reading a static fallback.

Proof:
- The equality spec covers the five new flags, a private-set hygiene member, a member and a type `[ExpiresAfter]`, a
  `DateTime` TTL, the catalog's child edges, and a generic Entity closed after composition being admitted.
- The generator spec asserts that the reflective-fallback Entities are declared, including a private nested one.

**Public surface.**

- `EntityMemberFlags`: `Trim`, `Lowercase`, `Uppercase`, `Timestamp`, `TimestampOnSave` (new).
- `EntityDescriptor`:
  - `Ttl` (`EntityMember?`) and `TtlDefault` (`TimeSpan?`, the member's `[ExpiresAfter]`, else the type's) (new).
  - The constructor takes `TimeSpan? expiresAfter` before `traits`.
  - `Declare<TEntity, TKey>()` and `Declare(Type)` (new, `EditorBrowsable(Never)`, `[RequiresUnreferencedCode]` and
    `[RequiresDynamicCode]`): the generated declaration of an Entity whose descriptor is the reflective build.
  - `ChildEdges` and `HasOnDeletePolicies` are removed.
  - `ValidationPlan` (internal) is built in the constructor from the member table.
- `EntityCatalog.ChildEdges(Type)` and `HasOnDeletePolicies(Type)` (new). The catalog's indexer also answers an Entity
  admitted after composition.
- `RelationshipMetadataService(EntityCatalog)`: the constructor takes the host's catalog; `IRelationshipMetadata` is
  unchanged.
- `EntityInterceptorPipeline` takes the host's `EntityCatalog` (optional; a pipeline built without a host has no
  child edges).
- Generated registration:
  - It emits `new ExpiresAfterAttribute(<literal>).Duration` for a TTL Entity, so the attribute's own parser rules on
    both builds.
  - It emits one `Declare` per Entity the member table cannot describe. An Entity generated code cannot name is
    reached as `typeof(Outer).GetNestedType("Name", Public | NonPublic)!` from its nearest nameable containing type.

**Types deleted.**

- `TtlPropertyBag`, `HygienePropertyBag`, `TimestampPropertyBag` (the `Koan.Data.Core.Metadata` namespace is now empty).
- `TypeExtensions.IsAssignableFromGeneric`.
- `RelationshipMetadataService`'s assembly scan and caches, and `EntityBase`'s static fallback relationship service.
- `EntityLifecycleContext`'s getter map.
- `EntityDescriptor.ValidateChildEdge` and the descriptor's child-edge build.

**Deviations.**

1. *Lifecycle stays on its owner, `EntityLifecycleHolder<T>`* (the `TEntity.Lifecycle` extension). Its handlers are
   registered by the host at run time; they are not a type fact, and folding them into the descriptor would put
   mutable state in it.
2. *Hygiene and timestamps apply to writable members only* (a public, non-init setter, `member.CanWrite`). The bags
   also stamped a private setter. The member table refuses a non-public setter for every member but the identity, and
   hygiene never throws, so such a member is now left alone. The fixture `DescriptorStamped.Sealed` pins it. No Entity
   in the repository has a hygiene or timestamp member with a private setter.
3. *An invalid `[Ttl]` is refused at composition* (warn at boot, throw at first use), where the bag threw at the first
   write. Its messages are unchanged.
4. *Child edges skip variant types*, and are ordered by child type name. The assembly scan included variants and
   followed assembly order.
5. *One rule for the TTL instant.* `TtlWriteStamp.Instant` gives `now` in the member's clock type. The stamp, the read
   filter and the purge all use it; each had restated the bag's flag.
6. *`MirrorTransferBuilder` reads the timestamp flags*, closing the last site R36 names.
7. *Relationship navigation needs a host.* With no host running, `EntityBase.ResolveRelationshipService` used a
   static `RelationshipMetadataService`. Child edges are the host catalog's, so it now throws
   "compose the host with AddKoan()". Every caller then reads data, which needs a host anyway. This is the one
   host-less static reader of child edges the ruling asked to name.
8. *An Entity no generator saw can occur in this repository*, so admission is built. Generic Entities are closed at
   run time with an application's types (`EmbedJob<TEntity>`, `EmbeddingState<TEntity>`,
   `MediaAnalysisJob<TEntity>`, `VectorModelRegistry<TEntity>`, `CanonStage<TModel>`), and an assembly can be loaded
   after composition. The catalog compares the process's described count on each read and, when it has grown, admits
   the new descriptors and recomputes the edges once under its gate. Because the pipeline asks the catalog on each use
   rather than caching the answer at construction, an admitted child's delete behaviour applies at once.
9. *Two test fixtures changed shape for the new rule.*
   - `CanonRelationshipMetadataSpec` composed no host. It now builds the catalog through `AddKoanDataCore()`, and its
     child test asserts the catalog's edges instead of an assembly scan.
   - `GeneratedEntityDescriptorAndPrivilegedSpec` hand-registers a private fixture. That fixture is now generic and
     closed in the spec, because the generator now declares every private nested Entity.

**Lines.** 31 files changed against `b8c42d487` besides this ledger, +692 / -709. Deleted: `TtlPropertyBag.cs` 140,
`TimestampPropertyBag.cs` 123, `HygienePropertyBag.cs` 90.

**Consolidation seen.**

R36 is done. R42 and R43 are new.

- R42: `ClassifiedPropertyBag.cs` (Abstractions) walks an Entity's properties for `[Classified]` and compiles its own
  accessors, beside the member table's `Classified` flag. Seam: the member table, once Q2 settles where Abstractions
  readers find it.
- R43: `IndexMetadata.EnsureTtlIndexable` restates the descriptor's `[Ttl]` validation. Seam: the descriptor's `Ttl`;
  it goes with `IndexMetadata` in D2b2.

**Seen, not done.**

- `docs/architecture/redesign-completion-ledger.md:155` names `TimestampPropertyBag`; it is a dated record and is
  unchanged.
- `src/*/obj/.../generated` registry files on disk are stale (emission to disk is off), so the generated `Declare`
  calls in the repository's own assemblies were not counted. The generator spec is the proof of the emission.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors; the existing `CS0419` in `AuditChain.cs` only |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 (generator spec: flags, `[ExpiresAfter]`, `Declare` for the reflective-fallback and private nested Entities) |
| `Koan.Tests.Data.Core` | 1013/1013 (equality 15 cases with the stamped and DateTime-TTL fixtures; catalog edges and admission) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Tests.Canon.Integration` (relationship metadata) | 56/56 |
| `Koan.Mcp.Conformance.Tests` (relationship metadata readers) | 180/180 |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

The last two source edits (the reflective build's summary and annotation text, and the Canon `InternalsVisibleTo`)
came after the full run; the solution was rebuilt, and aot-lint, core, the Data.Core model specs, Canon and
docs-lint were run again on them.

### D2b2a · Declarations are their own parsers; indexes, projection and column names fold into the descriptor — Done

**Commit:** the child of `0c4099771`. **Reviewed:** consultant, 2026-12-03, no change asked; R44 ruled (slice D2b3). **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. D2b2 is split in two with a review and commit between (consultant, accepted): D2b2a the
declaration routine and fold, indexes, projection, column names, validation and Studio (R39); D2b2b search, lexical and
the Embed fallback. Rulings for D2b2a:
- The attribute is its own parser. The generator has one routine that re-emits an attribute application as a
  construction (constructor and named arguments as literals) for type- and member-level attributes, and learns no
  attribute's meaning. The descriptor receives the instances and one fold turns them into facts; the reflective build
  feeds the same fold.
- Which attributes are re-emitted is decided by shape: a marker in Abstractions. An application the routine cannot write
  as a constant construction sends the Entity to `Declare`.
- Validation attributes ride the same routine, which removes D2b1's "one attribute read on the generated path".
- `IndexMetadata` (R43 closes) and `ProjectionResolver.Get` are deleted; readers read the descriptor.

**Explore summary.** Task: the Descriptor row's index, projection and column-name items (data 2), and R39.
Before D2b2a:
- `IndexMetadata` walked `GetProperties` and read `[Index]`, `[Unique]` and `[Ttl]` per type into its own cache. It
  restated the descriptor's `[Ttl]` validation (R43).
- `ProjectionResolver.Get` walked the properties again, read `[Column]`, `[StorageName]`, `[NotMapped]` and
  `[IgnoreStorage]`, and asked `IndexMetadata` which were indexed, into a second cache.
- The validation plan read each member's `ValidationAttribute`s and `[DatabaseGenerated]` from `member.Property`.
- The generator parsed `[ExpiresAfter]`'s argument, `[Ttl]` and the type's `[StorageName]` itself.
- `KoanStudioController` listed properties by reflection and resolved field policy per property (R39).

Intent and expression:
- A reader holding the Entity's type asks the descriptor for `Indexes` or `Projection`, or a member for `ColumnName`.
- An attribute becomes a descriptor fact by carrying `IEntityDeclaration`; nothing else changes.

Guarantee: every declaration the descriptor folds is constructed once, by the generated registration or the reflective
build, and folded once, in the descriptor's constructor. Both builds fold the same instances, so they produce the same
facts; the equality spec compares the folded results.

Failure boundary:
- An `[Index]` or `[Unique]` on a classified or unpersisted member, a class-level index naming no fields, or an
  `[ExpiresAfter]` the attribute rejects is a refused declaration: boot warns, first use throws. Before, `GetIndexes`
  threw at first read.
- An application generated code cannot construct (a private attribute, an inaccessible constructor or argument type)
  sends the Entity to the reflective build.

Proof:
- The generator spec asserts the exact constructions for a marked attribute with `params`, enum and named arguments and
  for a foreign `ValidationAttribute`, and `Declare` for an Entity with a private declaration attribute.
- A new fixture, `DescriptorDeclared`, covers grouped, ordered, unique, inherited (through an override) and class-level
  indexes, a TTL merge, `[Column]`, member and type `[StorageName]`, `[Range]`, `[StringLength]` and a custom
  validation attribute with an enum, a double, a `params` array, a type and a negative long. The equality spec compares
  both builds' declarations, indexes, projection and column names for every fixture, and asserts the values.

**Public surface.**

- `IEntityDeclaration` (new, Abstractions): the marker. `[Index]`, `[Unique]`, `[Ttl]`, `[StorageName]` and
  `[ExpiresAfter]` carry it.
- `EntityDeclarationBaseAttribute` (new, Abstractions, assembly-level): names a foreign base the descriptor folds.
  Abstractions declares `ColumnAttribute`, `DatabaseGeneratedAttribute` and `ValidationAttribute`.
- `EntityMember`:
  - The constructor takes `IReadOnlyList<Attribute>? declarations` last.
  - `ColumnName` (new).
  - `Declarations` and `Declared<T>()` (internal).
  - The `Ttl` flag is folded from `[Ttl]`; the generator no longer computes it.
- `EntityDescriptor`:
  - The constructor takes `IReadOnlyList<Attribute>? declarations` in place of `TimeSpan? expiresAfter`.
  - `Indexes` (`IReadOnlyList<IndexSpec>`) and `Projection` (`IReadOnlyList<ProjectedProperty>`) (new).
  - `Storage` folds the type's `[StorageName]`; the generator and the reflective build pass `[Storage]` and
    `[StorageNaming]` only.
  - `TtlDefault` folds `[ExpiresAfter]` from the TTL member's declarations, else the type's.
- `ProjectionResolver`:
  - `DeclaredColumnName(IEnumerable<Attribute>)` (new) is the column rule.
  - `ColumnNameOf` and `TryExplicitColumnName` apply that rule to a bare property.
  - `Get` is deleted.
- Generated registration:
  - One `declarations: new global::System.Attribute[] { ... }` per member that has any, and one array for the type.
  - Each argument is cast to its parameter or member type, so the same constructor is chosen.

**Types deleted.**

- `IndexMetadata`, with its cache, `EnsureTtlIndexable` (R43) and `EnsureIndexable` (now the descriptor's).
- `ProjectionResolver.Get`, its cache and scalar set (now the descriptor's).
- The generator's `ExpiresAfterArgument` and its `[Ttl]`, `[ExpiresAfter]` and type `[StorageName]` symbols.
- Studio's per-property reflection and policy walk (R39).

**Deviations.**

1. *Foreign bases are named on the Abstractions assembly.* BCL attributes cannot carry the marker, so
   `[assembly: EntityDeclarationBase(typeof(...))]` in Abstractions names `ColumnAttribute`, `DatabaseGeneratedAttribute`
   and `ValidationAttribute`. The generator and the reflective build read that one list. It is the one list of types the
   fold accepts, held by the owner of the contracts, and the generator holds none.
2. *Indexes and projection follow the member table's name order.* `IndexMetadata` and `ProjectionResolver` followed
   `GetProperties` order. A relational table created after this change lists its projected columns in name order; an
   existing table is unaffected, because statements name their columns.
   *Correction, 2026-12-03 (D2b2b):* relational columns come from the mapping plan, which keeps the key first and
   orders members with `DeclarationOrder`; no table's column order changed. D2b2b also returns the descriptor's folds to
   declaration order.
3. *Members are the member table's.* A hidden base property (`new`) and a set-only property are no longer indexed or
   projected; the member table does not hold them.
4. *Validation sees an overridden property's base attributes.* The plan read `prop.GetCustomAttributes(inherit: true)`,
   which ignores inheritance for properties. The routine follows `Attribute.GetCustomAttributes`, which walks the
   overridden declarations, as `[Index]` always did.
5. *Index refusals move to composition* (see Failure boundary). Their messages are unchanged. The `[Ttl]` refusals are
   the descriptor's since D2b1; `IndexMetadata`'s second copy is gone (R43).
6. *Studio counts the member table's members* (R39). A hidden base property or a set-only property is no longer listed.
7. *The remaining member flags and type facts are still parsed by name in the generator* (R44). The ruling's fold
   names flags. D2b2a folds the `Ttl` flag, the one whose attribute it marks. Moving the rest (`[NotMapped]`,
   `[IgnoreStorage]`, `[Classified]`, `[Version]`, the hygiene and timestamp attributes, `[Parent]`,
   `[JsonPropertyName]`, `[RenamedFrom]`, and the type's `[Storage]`, `[DataSource]`, adapters, policy and traits) is
   mechanical with the routine: mark each and fold it. It touches every Entity's registration, so it is left for a
   ruling.

**Lines.** 30 files changed against `0c4099771` besides this ledger, +842 / -396. `RegistrySourceGenerator.cs`
2525 → 2753 (the routine is about 230 of it); `EntityDescriptor.cs` 856 → 869; `EntityDescriptor.Declarations.cs` new,
213; `IEntityDeclaration.cs` new, 31; `ProjectionResolver.cs` 111 → 61. Deleted: `IndexMetadata.cs` 180.

**Consolidation seen.**

R39 and R43 are done. R44, R45 and R46 are new.

- R44: the generator's `MemberAttributes` list and its type-level parses interpret attributes by name, and the
  reflective build mirrors each one. Seam: mark them and fold them (deviation 7).
- R45: three readers re-read Entity member declarations from bare properties:
  - `ScopedVectorRepository.cs:88-95` reads `[Privileged]` with `ColumnNameOf`.
  - `RelationalSchemaOrchestrator.cs:466-471` reads `GetProperty` with `ColumnNameOf` and `[Classified]`.
  - `RelationalColumnsMapping.cs:676-679` reads `[ExpiresAfter]` and `[Ttl]`.

  Seam: the member's `ColumnName` and flags, and the descriptor's `Ttl`.
- R46: `Koan.Data.Core/AssemblyInfo.cs:9` gives `Koan.Tests.Canon.Integration` internals. The reason is that the
  duplicate Canon slug fixture (`CanonWebCompositionSpec` `First.Customer` and `Second.Customer`) breaks
  `AddKoanDataCore()` composition in that project. Seam: fix the fixture and drop the row. D2b2a did not otherwise touch
  that project.

**Seen, not done.**

- Dated records (`docs/decisions/*`, `docs/architecture/redesign-completion-ledger.md`, initiative designs) name
  `IndexMetadata` and `ProjectionResolver.Get`. They are unchanged.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors; the existing `CS0419` in `AuditChain.cs` only |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 (generator spec: exact constructions for a marked attribute with `params`, enum and named arguments and for `[Required]`; `Declare` for a private declaration attribute) |
| `Koan.Tests.Data.Core` | 1014/1014 (equality 16 cases with `DescriptorDeclared`: declarations, indexes, projection and column names of both builds) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Tests.Canon.Integration` | 56/56 |
| `Koan.Mcp.Conformance.Tests` | 180/180 |
| `Koan.Web.Admin.Tests` (Studio, R39) | 37/37 |
| `Koan.Classification.Tests` | 72/72 |
| `Koan.Identity.Tests` (index readers) | 170/170 |
| `Koan.Identity.Sqlite.Tests` | 29/29 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.Mongo.Tests` (Docker; index reader) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker; index reader) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker; TTL reader) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; the one failure, `CouchDbFilterConvergenceSpec` (recorded under C4), fails the same at `0c4099771` in a temporary worktree, since removed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D2b2b · Search, lexical and the Embed fallback fold into the descriptor — Done

**Commit:** the child of `0d452d3ec`. **Reviewed:** consultant, 2026-12-03, no change asked. **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. Second half of D2b2 (consultant, accepted): search, lexical and the Embed fallback. Ruling in
force: `[Embedding]`, `[Embed]` and `[EmbeddingIgnore]` live in Koan.Data.AI, which Data.Core does not reference, so
they keep the by-full-name match, as a trait bit and a member flag. Phase 4 AI gives them the marker (R47).

**Explore summary.** Task: the Descriptor row's lexical item (data 2) and R44's `[Searchable]`. Before D2b2b:
- `SearchableMetadata` walked `GetProperties`, read `[Searchable]` on the type and on each property, read
  `[Embedding]` and `[EmbeddingIgnore]` by full name, and asked the descriptor which members were the identity,
  classified, privileged or ignored. It kept two caches per type: the spec and the portable fields.
- `LexicalMetadata` rebuilt a `LexicalSpec` from that spec on every call.
- The generator computed the `Searchable` member flag from `[Searchable]` by name. The reflective build mirrored it.
- `MappingLexicalCompiler` repeated the classified and ignored refusal that `SearchableMetadata` already threw.

Intent and expression:
- A reader holding the Entity's type asks the descriptor for `Search`, `PortableSearchFields` or `Lexical`.
- `[Searchable]` carries `IEntityDeclaration`, so it rides D2b2a's routine like every other declaration.

Guarantee: the search facts are folded once, in the descriptor's constructor, from the declarations both builds
pass. The equality spec compares `Search`, `PortableSearchFields` and `Lexical` across both builds and asserts the
values.

Failure boundary: a `[Searchable]` on a classified, privileged or unpersisted member, or a language name the lexical
spec rejects, is a refused declaration. Boot warns and first use throws, as for an index. The messages are
`SearchableMetadata`'s, unchanged. Before, the throw came at the first search.

Proof:
- `DescriptorSearchTyped` (new fixture) has a type-level `[Searchable(Weight = 2, Language = "simple")]`, a member
  `[Searchable(Weight = 3, CaseSensitive = true)]`, two plain text members and an `int`.
- `DescriptorEmbedded` (in the spec) has `[Embed]`, an `[EmbeddingIgnore]` member, a `[Privileged]` member and an
  `int`.
- The equality spec runs both through both builds and asserts:
  - the weights and the case;
  - the language;
  - the fallback field list, which drops the identity, privileged and `[EmbeddingIgnore]` members;
  - the `Embedded` trait;
  - the `EmbeddingIgnored` flag;
  - that `Lexical` is null without an explicit `[Searchable]`.
- `ClassifiedCrossPillarGuardSpec` asserts the descriptor's refusal for a classified lexical member.

**Public surface.**

- `SearchableAttribute` carries `IEntityDeclaration`.
- `EntityDescriptor`:
  - `Search` (`SearchableSpec?`), `PortableSearchFields` (`IReadOnlyList<string>`) and `Lexical` (`LexicalSpec?`) are
    new.
  - Indexes, projection and search fold over the member table in declaration order (see Deviations, item 1).
- `EntityMember`: the `Searchable` flag is folded from `[Searchable]`; the generator no longer computes it.
- `EntityMemberFlags.EmbeddingIgnored` (`1 << 13`) and `EntityTraitKind.Embedded` (`1 << 3`) are new.
  - The generator sets them from `[EmbeddingIgnore]` and from an attribute deriving from `[Embedding]`, matched as
    symbols.
  - The reflective build matches the same two by full name (R47).
- `SearchableSpec` and `SearchableFieldSpec` move unchanged to `SearchableSpec.cs`.
- `LexicalSpec.IsLanguageName(string)` (new) is the language rule the fold and the spec share.
- Generated registration lists members in declaration order, most derived type first. Before, it listed them in name
  order. The descriptor still sorts `Members` by name.

**Types deleted.**

- `SearchableMetadata` (230 lines) and its two caches.
- `LexicalMetadata` (20 lines).
- The generator's `[Searchable]` symbol and flag line.
- `MappingLexicalCompiler`'s second classified and ignored check (the descriptor's refusal holds it).

**Behaviour an application can see (for the owner).** The consultant asked about two changes made in D2b2a. Re-checked
against the source for D2b2b:

1. *Column order in a new relational table: no change.* D2b2a's entry said a new table lists its projected columns in
   name order. That was wrong. `RelationalSchemaOrchestrator` builds columns from the mapping plan's bindings, not from
   the descriptor's `Projection`. The plan lists the key binding first, then the document column, then the expanded
   members, which `MappingPlanCompiler.Expand` orders with `DeclarationOrder`. Neither D2b2a nor D2b2b touched that
   path. **The identity column still comes first in a new table.** The descriptor's `Projection` has no production
   reader; only `ProjectionResolverSpec` reads it. D2b2b still restores declaration order for the descriptor's folds
   (item 1 below), because indexes and the lexical spec do reach storage.
2. *A hidden (`new`) or set-only property is no longer indexed: still true.* The member table holds the most derived
   declaration of a name that has a public getter. A base property hidden with `new`, and a property with no public
   getter, are not in it.
   - An `[Index]`, `[Unique]` or `[Ttl]` on such a property no longer reaches the document stores' index builders
     (Mongo, Couchbase), Redis's TTL member or `Sequence`'s unique check.
   - Relational indexes come from `MappingIndexCompiler`, which still reads the properties itself, so they are
     unchanged (R48).
   - The descriptor's `Projection` drops those properties too, but nothing in production reads it.

**Deviations.**

1. *Folds follow declaration order.* The descriptor keeps the member array the builder passed, in declaration order, and
   folds indexes, projection and search over it. `Members` stays in name order. The generator walks the most derived
   type first, then each base type, each in source order; the reflective build keeps `GetProperties` order. That is the
   order the deleted readers walked.
   - Without this, the lexical fields came out in name order. That changed the facts (`fields:Title,Body` became
     `Body,Title`) and `koan.lock.json`'s lexical token. It would also have made SQLite's `HasLexicalIndex` see an
     existing FTS index as different, because it compares the FTS definition text.
   - It also puts the descriptor's indexes back in the order `IndexMetadata` produced, which D2b2a had changed to name
     order.
2. *Search refusals move to composition* (see Failure boundary).
3. *`ClassifiedCrossPillarGuardSpec`'s lexical fixtures are now Entities.* The seven fixtures were plain classes, so
   `MappingLexicalCompiler` returned null and the descriptor-refusal assertion tested nothing. That was already true
   after D2b2a. Now they are Entities, and the refusal is asserted.

**Lines.** 28 files changed against `0d452d3ec` besides this ledger, +299 / -327.
- `EntityDescriptor.Declarations.cs` 213 → 325 (the search fold is about 100 lines of it).
- `EntityDescriptor.cs` 869 → 900.
- `RegistrySourceGenerator.cs` 2753 → 2760.
- `SearchableSpec.cs` is new, at 27 lines.
- Deleted: `SearchableMetadata.cs` (230) and `LexicalMetadata.cs` (20).

**Consolidation seen.** R44 is partly done: D2b2b took `[Searchable]`, and D2b3 takes the rest. R47 and R48 are new.

- R47: `[Embedding]`, `[Embed]` and `[EmbeddingIgnore]` are matched by name. The generator matches them as symbols; the
  reflective build matches the full name. Seam: phase 4 AI marks them, and the descriptor folds them.
- R48: `MappingIndexCompiler.cs:22,83,124-136,162-167` reads `[Index]`, `[Unique]` and `[Ttl]` from the properties
  again, beside the descriptor's `Indexes`. It also resolves nested mapping paths, which the descriptor does not hold.
  Seam: read the descriptor's indexes for root members, keeping the nested-path resolution.

**Seen, not done.**

- `docs/initiatives/adapter-convergence/specs/data.md` (Descriptor row) and the inventory name `SearchableMetadata` as
  something the descriptor replaces. These are the plan, and they are unchanged.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` (generator spec) | 508/508 |
| `Koan.Tests.AI.Unit` (`[Embedding]`, `[EmbeddingIgnore]`) | 404/404 |
| `Koan.Tests.Data.Core` | 1016/1016 (equality 18 cases with `DescriptorSearchTyped` and `DescriptorEmbedded`: search, portable fields and lexical of both builds, and their values; guard spec 20/20) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` (FTS) | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` (EntityController, client surface) | 118/118 |
| `Koan.Tests.Canon.Integration` | 56/56 |
| `Koan.Mcp.Conformance.Tests` (search tool) | 180/180 |
| `Koan.Web.Admin.Tests` | 37/37 |
| `Koan.Classification.Tests` | 72/72 |
| `Koan.Identity.Tests` | 170/170 |
| `Koan.Identity.Sqlite.Tests` | 29/29 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.Mongo.Tests` (Docker; lexical reader) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; the one failure, `CouchDbFilterConvergenceSpec` (recorded under C4), fails the same at `0d452d3ec` in a temporary worktree, since removed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D2b3 · Every member flag and type fact folds from declarations; the generator keeps no attribute names — Done

**Commit:** the child of `4cbec7320`. **Reviewed:** consultant, 2026-12-03, no change asked. **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. Consultant rulings:
- R44 converts in full: the generator ends with no list of attribute names and no knowledge of what any attribute
  means. Every flag and type fact folds from marked declaration instances in the descriptor's one fold, for both
  builds.
- Identity is structural (ruling (b)): the key shapes the generated code, which is the setter accessor and its
  compile-time diagnostic. So the generator applies the identity rule (`[Identifier]`, else `Id`), and the
  descriptor's fold confirms the same member. That is the one named exception beside the marker, stated in the
  generator's header comment and in `specs/data.md`.
- ADR rule 1 stands: the policy reads only the type's own declarations. The type's own declarations and its inherited
  ones reach the descriptor as two arrays.
- `[Embedding]` and `[EmbeddingIgnore]` stay matched by name under R47.

**Explore summary.** Task: R44. Before D2b3, the generator's `MemberAttributes` list held 15 attribute symbols, and
its type-level code read `[DataSource]`, both adapters, `[Storage]` (own for the policy, inherited for the binding),
`[StorageNaming]`, `[FrameworkEntity]`, `[OptimizeStorage]` and the four trait attributes. For each, it parsed the
arguments itself into flags, a JSON name, a parent edge, prior names, a storage binding and a policy. The reflective
build mirrored every read with its own reflection. A custom `IEntityTraitAttribute` sent the Entity to `Declare`, and so
did a `[Parent(OnDelete = SetNull)]` on a non-nullable reference.

Intent and expression:
- An attribute becomes a descriptor fact by carrying `IEntityDeclaration`, or by deriving from a base the Abstractions
  assembly names.
- The generator writes constructions, and `EntityMember` and `EntityDescriptor` fold them.

Guarantee: both builds hand the descriptor the same instances and only these structural bits:
- the identity;
- `NonNullableReference`, from the member's type;
- `EmbeddingIgnored` and `Embedded` (R47).

The fold derives every other fact. The equality spec compares every folded fact across both builds for 16 fixtures.

Failure boundary:
- A `SetNull` parent on a non-nullable reference is now refused by the generated descriptor's `ValidateParent`, with
  the same message. Before, the generator sent it to `Declare`.
- A builder whose identity differs from the one the declarations name is refused. This is the fold's confirmation;
  the two rules are the same, so it fires only if they drift apart.
- Both refusals take the descriptor path: boot warns, and first use throws.

Proof:
- `DescriptorStoredChild` (new) inherits `[Storage(Name, Layout, ReadOnly)]` from an abstract base and carries a custom
  `IEntityTraitAttribute`. Through both builds it keeps the inherited storage name, has the default policy (rule 1)
  and has the `Audited` trait. Before, the custom trait sent it to `Declare`.
- The hand-built descriptor in `GeneratedEntityDescriptorAndPrivilegedSpec` passes `[StreamChanges]` as a declaration
  in place of a trait argument, and `StreamsChanges` folds from it.
- `DescriptorKeyed` (`[Identifier] Code` beside a get-only `Id`) covers an identity from `[Identifier]` in both builds.

**Public surface.**

- These attributes now carry `IEntityDeclaration`:
  - `[Storage]`, `[StorageNaming]`, `[FrameworkEntity]`, `[DataSource]`, `[DataAdapter]` and `[SourceAdapter]`;
  - `[Identifier]`, `[RenamedFrom]` and `[Privileged]` (so `[Classified]` and its forms);
  - `[Version]` and `[ConcurrencyToken]`;
  - `[Trim]`, `[Lowercase]`, `[Uppercase]`, `[Timestamp]` and `[IgnoreStorage]`;
  - `[Parent]` and `[OptimizeStorage]` (Data.Core).
- `IEntityTraitAttribute` extends `IEntityDeclaration`.
- `NotMappedAttribute`, `ConcurrencyCheckAttribute` and `JsonPropertyNameAttribute` join the foreign bases the
  Abstractions assembly names.
- `EntityMember`'s constructor is `(property, getter, setter, flags, declarations)`. The JSON name, parent edge, delete
  behaviour and prior names are folded. Its flags carry only the structural bits.
- `EntityMemberFlags.NonNullableReference` (`1 << 14`) is new: a reference member annotated not nullable.
- `EntityDescriptor`'s constructor is `(entityType, keyType, rootType, variantType, members, declarations,
  inheritedDeclarations, traits)`:
  - `DataSource`, `Adapter`, `Storage`, `Policy` and `Traits` are folded.
  - `traits` carries only what a builder matches by name (`Embedded`, R47).
  - `OwnDeclarations` (internal) is new; `Declarations` is the own list followed by the inherited one.
- Generated registration:
  - Each member is `new(property, getter, setter, flags, declarations: ...)`.
  - The type passes two declaration arrays: its own, then the ones it inherits.

**Types deleted.**

- From the generator:
  - the `MemberAttributes` record and its 15 symbols;
  - the type-level parses (data source, adapters, `[Storage]` binding and policy, `[StorageNaming]`,
    `[FrameworkEntity]`, `[OptimizeStorage]`, the four traits);
  - the parent-type, JSON-name and prior-name parses;
  - `FindStringArgInHierarchy` and `FindAttributeInHierarchy`.
  - `RegistrySourceGenerator.cs` goes from 2760 to 2438 lines.
- From the reflective build: the per-attribute reads, `PriorNames` and `Defined<T>`. It now feeds the same fold.

**Deviations.**

1. *The reflective build reads a member's nullability from its read state.* Roslyn's annotation is the declared type,
   while reflection's write state is Unknown for a get-only property. The two differ only for a property with
   `[AllowNull]` or `[DisallowNull]`.
2. *More Entities are generated.* Neither a custom trait nor a `SetNull` parent on a non-nullable reference sends an
   Entity to `Declare` any more. An Entity still goes to `Declare` when one of its newly marked attributes cannot be
   written as a constant construction.
3. *The identity rule exists twice by ruling.* The generator applies it in symbols and the reflective build applies it
   in reflection, and the descriptor confirms the member. This is the exception the ruling names, not a register row.

**Lines.** 25 files changed against `4cbec7320` besides this ledger, +279 / −502.
- `RegistrySourceGenerator.cs` 2760 → 2438.
- `EntityDescriptor.cs` 900 → 896.
- `EntityDescriptor.Declarations.cs` 325 → 371.

**Consolidation seen.** R44 is done. No new row. R42 (`ClassifiedPropertyBag`) and R45 (the bare-property
re-readers) still stand, and they now re-read declarations the descriptor folds.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 (generator spec: type facts and `[RenamedFrom]` emitted as constructions, own and inherited arrays apart, structural flags only, traits argument 0) |
| `Koan.Tests.Data.Core` | 1017/1017 (equality 19 cases with `DescriptorStoredChild`; the hand-built descriptor folds `[StreamChanges]`) |
| `Koan.Data.SoftDelete.Tests` (trait) | 16/16 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Web.Extensions.Tests` (`[Audit]`) | 186/186 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Tests.Canon.Integration` | 56/56 |
| `Koan.Mcp.Conformance.Tests` | 180/180 |
| `Koan.Web.Admin.Tests` | 37/37 |
| `Koan.Classification.Tests` | 72/72 |
| `Koan.Identity.Tests` | 170/170 |
| `Koan.Identity.Sqlite.Tests` | 29/29 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.Mongo.Tests` (Docker) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; the one failure, `CouchDbFilterConvergenceSpec` (recorded under C4), fails the same at `4cbec7320` in a temporary worktree, since removed |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D2c1 · The filter engine moves beside the descriptor; the root rule and the classified bag read the descriptor — Done

**Commit:** the child of `e7137b5c7`. **Reviewed:** consultant, 2026-12-03; one change asked of D2c2 (a member's setter reaches any declared setter, so the classified refusal and the identity and stamping exceptions fall away). **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. D2c split at about 40 files, as the GO allowed:
- D2c1 (this entry): the engine move, the `SameIdIn` extension, R42, the `EntityRootDescriptor` fold, the column
  helpers.
- D2c2 (next): `FieldPathResolver` and `MemberPathResolver` onto the member table, the remaining per-operation
  reflection sites (inventory §4, 3–22) and the D2 close-out.

Consultant rulings:
- Q2: the filtering engine and `FieldPathResolver` move to Koan.Data.Core, namespaces kept.
- The expression overload of `Filter.SameIdIn` moves to Koan.Data.Core as a C# 14 static extension member on
  `Filter` (ARCH-0135's anatomy). Abstractions keeps the `SameIdInFilter` node and its non-generic construction.

**Explore summary.** Before D2c1:
- The engine (`FieldPathResolver`, `ResolvedField`, `LinqFilterCompiler`, the in-memory and dictionary evaluators,
  `JsonFilterParser`, `FilterSplitter`, `VectorFilterReader`) lived in Abstractions, where it could not reach the
  descriptor.
- `ClassifiedPropertyBag` (Abstractions) walked the properties for `[Classified]` and compiled its own accessors (R42).
- `EntityRootDescriptor` was a second per-type cache (a CWT) of the key, root and variant types beside the
  descriptor, with its own property-name validation. Twenty-three readers asked it.
- Classification computed its associated-data column name with `ProjectionResolver.ColumnNameOf` on the bare
  property.

Before moving, checked that no project in `src` uses the moved types with an Abstractions-only reference. Every user
references Koan.Data.Core, directly or (Identity.Tenancy) through Koan.Web. Vector.Abstractions names
`VectorFilterReader` only in a comment. `FieldPath` stays in Abstractions: it is a contract type
(`IAggregateRepository`, `QueryDefinition`).

Intent and expression: a reader holding an Entity type asks `EntityDescriptor.For` or `TryFor` for its key, root,
variant and classified members. A reader holding a member reads its `ColumnName`.

Guarantee:
- The root rule (the highest concrete Entity, DATA-0109), the key rule and the property-name refusal (case collision,
  `__koan_type`) have one runtime owner, the reflective build. The generator still declares such an Entity rather
  than generating it, so both builds refuse with the same message.
- Classification's associated data is computed from the same rule as before (`DeclaredColumnName` over the member's
  declarations, else the name), so stored ciphertext still opens.

Failure boundary:
- `EntityDescriptor.TryFor` answers false for an Entity whose declaration the descriptor refuses.
  `EntityRootDescriptor.TryFor` threw. Its readers (Mongo's plan, `EntityJsonSerialization`, `EntityTypeCatalog`)
  treat false as "not a family root", and the descriptor's refusal still reaches the application at first use.
- A `[Classified]` member with a non-public or init-only setter is refused when the descriptor is built. Before, the
  bag compiled a setter for it.

Proof:
- `EntityRootGuardSpec` and `EntityPolymorphismRuntimeSpec` now assert through `EntityDescriptor`: own root, sibling
  roots under an abstract base, the multi-level variant root, the custom key, and the case-collision refusal with its
  message.
- `ClassificationFieldTransformSpec` and `ClassifiedFieldFactsSpec` run their fixtures as Entities through the
  descriptor; their associated-data specs pass unchanged.
- `EntityCacheCompositionSpec` calls `Filter.SameIdIn<T>` through the extension.

**Public surface.**

- Moved to Koan.Data.Core, namespace `Koan.Data.Abstractions.Filtering` kept: `FieldPathResolver`, `ResolvedField`,
  `InMemoryFilterEvaluator`, `DictionaryFilterEvaluator`, `LinqFilterCompiler`, `JsonFilterParser`, `FilterSplitter`,
  `VectorFilterReader`.
- `Filter.SameIdIn<TEntity>(Expression<Func<TEntity, bool>>, string?)` is a C# 14 static extension member in
  `FilterExpressions` (Koan.Data.Core). `Filter.SameIdIn(Type, Filter, string?)` (Abstractions) is new and builds the
  node. A caller imports `Koan.Data.Abstractions.Filtering`.
- `ClassifiedPropertyBag` moved to Koan.Data.Core (namespace `Koan.Data.Abstractions.Pipeline` kept). It takes a
  `Type` or an `EntityDescriptor` and reads `[Classified]` members in declaration order with the member table's
  accessors.
- `ClassifiedFieldDescriptor` gains `ColumnName`, the member's.
- `EntityDescriptor.DeclaredMembers` (internal) lists the members in declaration order.
- `EntityRootDescriptor` is deleted. Its readers use `EntityDescriptor.For`/`TryFor`; `DeclaredType` is `EntityType`.

**Types deleted.**

- `EntityRootDescriptor` (131 lines) and its CWT cache.
- `ClassifiedPropertyBag`'s property walk and accessor compilation (68 → 48 lines).
- The generic `Filter.SameIdIn<TEntity>` in Abstractions.

**Deviations.**

1. *`TryFor` answers false for a refused declaration* (see Failure boundary).
2. *A `[Classified]` member's setter must be public.* The descriptor refuses a non-public or init-only one, so a
   field is never stored unencrypted for want of a setter the read can call.
3. *The column helpers keep their bare-property form.* Classification, the one helper reader holding a member, now
   reads the member's `ColumnName`. The remaining readers are R45 (`ScopedVectorRepository`,
   `RelationalSchemaOrchestrator`) and the relational mapping's key and nested paths (R48), which the ledger places
   in D3. `ProjectionResolver`'s summary says so.

**Lines.** 41 files changed against `e7137b5c7` besides this ledger (one new), +238 / −274 tracked, plus the new 21.
- `EntityDescriptor.cs` 896 → 966 (the root, key and name rules, 47 lines, and the classified-setter check).
- Deleted: `EntityRootDescriptor.cs` (131).
- New: `FilterExpressions.cs` (21).

**Consolidation seen.** R42 is done. No new row.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 |
| `Koan.Tests.Cache.Topology` (`SameIdIn<T>` through the extension) | 149/149 |
| `Koan.Tests.Data.Core` | 1017/1017 (root guard and polymorphism specs through `EntityDescriptor`; classified facts through the member table) |
| `Koan.Data.SoftDelete.Tests` | 16/16 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Web.Extensions.Tests` | 186/186 |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Tests.Canon.Integration` | 56/56 |
| `Koan.Mcp.Conformance.Tests` | 180/180 |
| `Koan.Web.Admin.Tests` | 37/37 |
| `Koan.Classification.Tests` | 72/72 (associated data from the member's `ColumnName`) |
| `Koan.Identity.Tests` | 170/170 |
| `Koan.Identity.Sqlite.Tests` | 29/29 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.Mongo.Tests` (Docker) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; known, same test, same message (`CouchDbFilterConvergenceSpec`, recorded under C4) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D2c2 · One setter rule; one field-binding owner; per-operation reflection reads the descriptor; D2 closes — Done

**Commit:** the child of `e6467a98b`. **Reviewed:** consultant, 2026-12-03, no change asked; D2 closed. **Lead:** Opus session, 2026-12-03, in the main
checkout, sole writer. Consultant rulings, in force from the D2c1 review:
- Setters: one rule replaces the three special cases. `EntityMember.Set` reaches any declared setter. The generated
  build emits the `UnsafeAccessor` for every member whose setter is non-public or init-only; the reflective build uses
  the setter as found. `CanWrite` means "has a setter". `KOAN0006` stays for a setter generated code cannot name.
- A get-only member stays read-only, and a `[Classified]` get-only member is refused with the correction.
- Then D2c2 as scoped: `FieldPathResolver` and `MemberPathResolver` onto the member table, reflection sites 3–22, and
  the D2 close-out.

**Explore summary.** Before D2c2:
- Setters had three rules. The identity reached a non-public or init-only setter through an `UnsafeAccessor`. Every
  other member needed a public, non-init setter, so hygiene and timestamp stamping skipped a private one. And D2c1
  refused a `[Classified]` member with a private setter, which worked before because the bag set it by reflection.
- `FieldPathResolver` kept a per-type CWT of up to 256 resolved paths. Past that it reflected on every call. It walked
  `GetProperties` per segment and read `[Classified]` per member.
- `MemberPathResolver` (sorting) had no cache. It reflected `GetProperty` per segment on every sort and read three
  attributes per member. Its own summary said it would converge onto `FieldPathResolver`.
- Projection, aggregation and the filter splitter re-read `[Privileged]` (write-only), `[NotMapped]` and
  `[IgnoreStorage]` from the resolved members on every query. The Reads pipeline repeated the analyzer's write-only
  loop.
- Relationship loads, the cascade's foreign-key filter, patch identity protection, the patch copy and the
  state-transition guard each looked properties up by name per operation.

Intent and expression:
- A path on an Entity is the descriptor's to resolve. A reader holding a reflected member asks
  `EntityDescriptor.MemberOf`.
- A member's sensitivity is `EntityMember.Policy`, folded once.

Guarantee:
- A path on an Entity is resolved once, through the member table, and memoized on its descriptor. Its classified,
  write-only and unpersisted members are recorded at resolution.
- Filter, sort, projection, aggregation and the splitter read that one resolution.
- Only a nested type that is not an Entity is reflected, once per path under its root's memo.

Failure boundary:
- An unresolvable path still throws on every call, because a failure is not memoized.
- A sort path that fails resolution still throws `InvalidSortFieldException`, with the failed segment.
- A sort on a dictionary key is refused as unresolvable, as before.
- The classified and unpersisted sort refusals keep their messages.

Proof:
- `FieldPathOwnershipSpec` (new):
  - The same path returns the same `ResolvedField` instance, and the member is the descriptor's property.
  - A nested non-Entity segment still reads.
  - Filtering refuses a classified member, and projection refuses a write-only one.
  - Sorting resolves a private-setter member and a collection path through the same chain, keeps its classified and
    unpersisted refusals, and reports the failed segment.
- `ClassificationFieldTransformSpec`: `[Pii] string Ssn { get; private set; }` and an init-only `[Phi]` member round
  trip. A get-only one is refused with the correction.
- `HygieneTransformSpec`: a private setter and an init-only one are stamped.
- The equality spec: `Stamp` (init) and `PrivateSetter` can write in both builds, and `ReadOnlyLabel` (get-only) cannot.
- The generator spec: `set_Sealed` and `set_Fixed` accessors are emitted for non-identity members, and a get-only
  member's setter is `null`.

**Public surface.**

- `EntityMember.Set` reaches any declared setter, and `CanWrite` means "has a setter". The exception for a member
  with none says "has no setter".
- `EntityMember.Policy` (`FieldPolicy`) is new: the member's `[Privileged]`/`[Classified]` policy.
- `FieldPolicy.Of(PrivilegedAttribute?)` is new: the one rule that `Resolve(MemberInfo)` and the member both apply.
- `KOAN0006` now names any member's setter, not only the identity's (title, message and description).
- `KOAN002` accepts a private or init-only setter. It still requires a readable `string` with a setter.
- Generator: every member whose setter is non-public or init-only gets an `UnsafeAccessor`. The identity's own block
  is gone.
- Internal:
  - `EntityDescriptor.Paths` (a 256-entry `BoundedMemo` of resolved paths) and `EntityDescriptor.MemberOf(MemberInfo)`;
  - `FieldPathResolver.Members(Type, FieldPath)`, the chain without the managed lookup or refusals;
  - `ResolvedField.ClassifiedMember`, `WriteOnlyMember` and `UnpersistedMember`.
- `MemberPathResolver` resolves through `FieldPathResolver`. Its public signature is unchanged.

**Sites 3–22.**

| # | Site | Now |
|---|---|---|
| 3 | `ProjectionExpressionAnalyzer` (`ValidateFieldPolicy`, the visitor's nested check and root-member facts) | The memoized resolution's `WriteOnlyMember`; the visitor asks the descriptor (`Member`, `MemberOf`: `Ignored`, `CanWrite`) |
| 4 | `FieldPolicy.Resolve` from `Data.cs`, the Reads pipeline and the analyzer | `WriteOnlyMember`, recorded at resolution from `EntityMember.Policy`; the Reads pipeline's duplicate loop is deleted |
| 5 | `MemberPathResolver` | Resolves through `FieldPathResolver`'s memo; `EnsureSortable` asks `MemberOf` |
| 6 | `RelationshipQueryExecutor` reference property | `EntityDescriptor.For<TChild>().Member(...)`, read with `Get` |
| 7 | Cascade's `BuildChildForeignKeyFilter`; the conditional guard's `[Classified]` read | The child's `RequireMember(...).ClrType`; `ClassifiedMember` |
| 8 | `EntityMutator` `Activator.CreateInstance` along a `createMissing` chain | Unchanged: it creates a nested value, not an Entity fact |
| 9, 10 | Patch identity by `GetProperty("Id")` | The descriptor's `Identity` (the identity rule, so an `[Identifier]` member is protected) |
| 11 | Patch `CopySettableProperties` (`GetProperties`, `SetMethod.Invoke`) | The member table: every member with a setter, through `Get`/`Set` |
| 12–15 | Direct and SQL parameter objects, the instruction payload | Unchanged: anonymous parameter objects, not Entities |
| 16 | `PropertyEquals` (state-transition guard) | The member's `Property`; the identity's too |
| 17 | `RelationalEntityPlan.ResolveClrPropertyType` | An Entity segment is its member (`Ignored`, `ClrType`); a nested non-Entity segment reflects |
| 18 | `VectorFilterReader` operand object | Unchanged: a filter operand, not an Entity |
| 19, 20 | `FieldPathResolver` | Entity segments from the member table; the descriptor's memo replaces the CWT; the value reader uses the member getter |
| 21 | `StorageNameResolver` | Unchanged: R40, D3 (Abstractions cannot see the descriptor) |
| 22 | `Activator.CreateInstance` for a null `Sum` | Unchanged: a default numeric value, not an Entity fact |

The filter splitter's per-split `[IgnoreStorage]`/`[NotMapped]` read and the conditional guard's `[Classified]` read
were not numbered in the inventory. They read the resolution too.

**Types deleted.**

- `FieldPathResolver.TypePathCache` and its CWT.
- `MemberPathResolver`'s segment walk and attribute reads.
- `EntityDescriptor.Reflect`'s `IsInitOnly`.
- `ValidateClassified`'s public-setter rule.
- The generator's identity-only accessor block.
- The Reads pipeline's write-only loop.

**Deviations.**

1. *Hygiene and timestamps now stamp private and init-only setters.* An application that relied on a private setter
   escaping `[Trim]` or `[Timestamp]` sees the value stamped.
2. *A `[Classified]` get-only member is refused when the descriptor is built.* Before D2c1, the bag skipped it and
   KOAN002 warned; the value was stored unprotected.
3. *Patch identity protection follows the identity rule.* A patch could change an `[Identifier] Code`, because only a
   property named `Id` was protected. Now the identity is protected.
4. *The patch copy writes members only.* It wrote every non-public property with a setter from the document-built
   copy, which reset private non-member state to its default.
5. *A sort segment resolves exact-then-unambiguous.* That is the filter rule. Before, a nested non-Entity type whose
   names differ only by case threw `AmbiguousMatchException`; now it throws `InvalidSortFieldException`.
6. *The relationship reference lookup is case-insensitive*, like the member table. A property without a public getter
   is "not found" instead of "not readable".

**Lines.** 29 files changed against `e6467a98b` besides this ledger (one new spec), +372 / −288 tracked plus the new spec.

**Consolidation seen.** R49 and R50 are new.
- R49: `FieldPolicy.Resolve(MemberInfo)` re-reads `[Privileged]` outside the data layer for Entity members, beside
  `EntityMember.Policy`. The readers are `Koan.Web` `FieldAccess.cs:61,94,129,187,344,474,544,554,580`,
  `KoanClientSurfaceBuilder.cs:1173,1205,1246,1299`, the OpenApi transformers (`EntityOperationOpenApiTransformer.cs:652`,
  `EntitySchemaTransformer.cs:67,100`) and Data.AI (`EmbeddingMetadata.cs:500,529`,
  `EntityUnderstandingExtensions.cs:201`). Seam: an Entity member's reader reads `EntityMember.Policy` (via
  `MemberOf`); `Resolve` stays for a member that is not an Entity's.
- R50: `EntityTypeCatalog.cs:14-15` keeps two static per-type CWTs: the stored type id and the root's family catalog.
  These are derived Entity-family facts beside the descriptor's root and variant types. Seam: the descriptor holds
  the type id, and the root descriptor holds its family. Phase: D3 (variant).
- R40 note, not a new row: `StorageNameResolver` reads `[Storage(Name)]` before `[StorageName]`. The descriptor's
  `Storage` binding folds `[StorageName]` over `[Storage]`. The two precedences disagree, and D3 settles one.

**D2 close-out.**

- *Delivered.* The descriptor is the one static description of an Entity:
  - number, key, root and variant;
  - the member table in name and declaration order, with any declared setter;
  - every member flag, JSON name, parent edge, prior names, column name and policy, folded from declarations;
  - type facts: source, adapter, storage binding and policy, traits, storage optimization;
  - indexes, projection, TTL, search and lexical, version, validation plan.

  Child edges are the host catalog's. The generator knows the declaration marker and the identity rule, nothing else.
  Both builds pass the same declarations and are compared fact by fact.

  Deleted on the way: `EntityShape`'s lazies, `AggregateMetadata`, `EntityRootDescriptor`, `IndexMetadata`,
  `ProjectionResolver`'s cache, `StorageOptimizationExtensions`, `IdentityEncoding`, `TtlPropertyBag`, the hygiene and
  timestamp bags, `SearchableMetadata`, `LexicalMetadata`, `ClassifiedPropertyBag`'s walk and the
  `FieldPathResolver` cache. `RoutedSource`, `RelationshipMetadataService`, `EffectiveStoragePolicy` and
  `MemberPathResolver` read the descriptor.
- *Moved to D3:*
  - R40: issued names read the binding, with the precedence settled.
  - R41: the plans read the identity member.
  - R45: vector and relational re-read member declarations.
  - R48: relational indexes read the descriptor for root members.
  - R50 (new): the family catalog's per-type caches.
- *Per-type static caches left in the data layer.*
  - `EntityTypeCatalog`'s two CWTs (R50, D3).
  - `EntityOperations`' `Declared`/`Cache` and `EntityOperations<TEntity>`. They are the dispatch registry, the
    descriptor's sibling by design (D1b), not derived facts.
  - `EntityLifecycleHolder<TEntity>`: application-registered lifecycle behaviour, not a derived fact.
  - Caches keyed per type that are not Entity facts:
    - `EnumStorageEncoding` (enum orders);
    - `LexicalRoutes` (closed-generic delegates);
    - `Data.UnversionedMutateWarned` (warning dedupe).
  - Caches keyed per host or per options rather than per static type: `AggregateConfigs`, `StorageWritePlan`,
    `ManagedFieldRegistry`, `LegacyAliasReads`, `EntityJsonSerialization.BypassCache`, `StorageNameCache`.
- *Per-operation reflection left in the data layer.*
  - Over Entity facts: none on an Entity's own members.
  - A nested non-Entity type in a path: reflected once per path under its root's memo. Relational projection's nested
    segments (site 17) are the exception: they reflect per `Select`.
  - The relational schema path (`RelationalRepositoryBase.Schema.cs:223-232`, `RelationalStoredCodecs`) and the
    mapping compilers (`MappingPlanCompiler`, `MappingIndexCompiler` (R48), `StructuredValuePlan`,
    `MappingMemberAccess`) reflect at plan compilation, which is cached per plan.
  - Not Entity facts: the parameter objects (12–15), filter operands (18), a nested value's creation (8), a numeric
    default (22), and `QueryStreamCoordinator`'s error-message example.
  - Outside the data layer: R49 (`FieldPolicy.Resolve` in Web, OpenApi and AI) and R40 (`StorageNameResolver`).

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 508/508 (generator: accessors for non-identity private and init setters; get-only setter null) |
| `Koan.Tests.Cache.Topology` | 149/149 |
| `Koan.Tests.Data.Core` | 1021/1021 (`FieldPathOwnershipSpec` 3 new; classified get-only refusal; equality and hygiene setter rule) |
| `Koan.Data.SoftDelete.Tests` | 16/16 |
| `Koan.Tenancy.Tests` | 107/107 |
| `Koan.Web.Extensions.Tests` | 186/186 |
| `Koan.Web.WellKnown.Tests` (patch, private-setter admission) | 377/378, 1 skipped (as before) |
| `Koan.Tests.AI.Unit` | 404/404 |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Tests.Canon.Integration` | 56/56 |
| `Koan.Mcp.Conformance.Tests` | 180/180 |
| `Koan.Web.Admin.Tests` | 37/37 (rerun after the member-policy change) |
| `Koan.Classification.Tests` | 74/74 (private and init setters round trip; get-only refused) |
| `Koan.Identity.Tests` | 170/170 |
| `Koan.Identity.Sqlite.Tests` | 29/29 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.Mongo.Tests` (Docker) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; known, same test, same message (`CouchDbFilterConvergenceSpec`, recorded under C4) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

### D3c · Register rows R41, R45, R48, R50: the plans, the vector scope, relational and the family read the descriptor — Done, committed `12fe04bce`; reviewed (consultant, 2026-12-03)

**Commit:** the child of `b1742a308`, committed by the lead under the consultant's process change (leads commit green slices; review follows). **Lead:** Opus session, 2026-12-03, in the
main checkout, sole writer. Consultant rulings before code (D3 plan review): slices D3c, D3a1, D3a2 (the factory
sweep), D3b; `SourceBinding` and `StorageVariant`; grammar is `MaxBytes` and `Casing`; the R40 precedence is
`StorageNameResolver`'s, with a boot warning when both name attributes disagree; `ResolveStorage` becomes a Core
extension with the same signature; vector names come from the variants; `IndexName` and `FieldName` are issued with
their first reader; a cutover gets a new binding.

**Explore summary.**
- *Task:* the four register rows D2 left to D3 that need no binding. Each is a fact the descriptor already holds and
  some code still works out again from bare properties or a per-type static table.
- *Intent and expression:* a plan, a scope or a schema step asks the descriptor: `descriptor.Identity.Name`,
  `member.ColumnName`, `member.Flags`, `descriptor.Ttl`, `descriptor.Indexes`, `descriptor.TypeId`,
  `descriptor.Family`.
- *Guarantee:* one statement of each fact.
  - The document plans use the identity rule (`[Identifier]`, else `Id`). Before, the optimization record restated it,
    and said "Id" for every non-string key.
  - Relational and the vector scope use the member's column name and flags.
  - A mapping plan's indexes are the descriptor's index fold, resolved through the plan.
  - A family is its root descriptor's.
- *Failure boundary:* unchanged, except the deviations below.
- *Code read:*
  - `EntityDescriptor`, `EntityDescriptor.Declarations` (the index fold), `IndexSpec`;
  - `StorageOptimizationInfo` and the Mongo, CouchDb and Couchbase plans;
  - `ScopedVectorRepository`, `RelationalSchemaOrchestrator.CompileProjections`;
  - `RelationalColumnsMapping` (key, persisted members, the classified string rule, the expiry refusal);
  - `MappingIndexCompiler`, `EntityTypeCatalog` and its eleven callers.
- *Owners:*
  - `Koan.Data.Core.Model` (the descriptor's `TypeId` and `Family`);
  - `Koan.Data.Core.Polymorphism` (`EntityFamily`, discovery);
  - `Koan.Data.Core.Mapping.Runtime` (the index plan of a mapping).

**Public surface.**

- `EntityDescriptor.TypeId` (new): `{assembly}:{full name}` for a concrete, closed class, else null.
- `EntityDescriptor.DeclaresExpiry` (new): whether the type asks for expiry.
- `IndexSpec.Required` (new): the index's `[Index(Required = true)]` or `[Unique(Required = true)]`, folded with the
  rest.
- `StorageOptimizationInfo.IdPropertyName` deleted.
- `EntityTypeCatalog` keeps its signatures (`TypeId`, `Resolve`, `Register`, `HasVariants`). Its state is gone.
- Internal:
  - `EntityDescriptor.Family` (the root's `EntityFamily`; a variant answers with its root's);
  - `EntityFamily`, which holds `Types`, `HasVariants` and `TryResolve`.

**How the parts sit.**
- *The family.* `EntityFamily` is derived from the Entities described so far, as the host catalog's child edges are.
  When the process has described more Entities since it last looked, it takes them in once under its gate. It keeps
  every descriptor with this root and a type id, checks for a shared identifier and the family bound, and swaps its
  snapshot.
- *`EntityTypeCatalog`* now only finds Entities nothing has described yet: the generated registry, then the reflection
  fallback for a stored identifier no type names. Describing a type is what puts it in its family.
- *The mapping compiler* takes the descriptor's indexes (member groups, type indexes, the `[Ttl]` member's merge) in
  the fold's order. It names an unnamed one `IX_{container}_{leaves}` and resolves each member path through the plan,
  so a member mapped to a nested path is indexed there.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors (full rebuild into this checkout's own test folder) |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 520/520 |
| `Koan.Tests.Data.Core` | 1022/1022 (1 new: the descriptor holds the type id, the root holds the family) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 (Columns refusal B4 holds through `DeclaresExpiry`) |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 (34 fixtures made Entities) |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Web.Admin.Tests` | 37/37 |
| `Koan.Data.Cutover.Tests` | 18/18 |
| `Koan.Tests.Cache.Topology` | 149/149 |
| `Koan.Classification.Tests` | 74/74 |
| `Koan.Data.Connector.DuckDb` | 92/92 |
| `Koan.Data.Connector.Mongo.Tests` (Docker) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; known, same test (`CouchDbFilterConvergenceSpec`, whole-corpus push-down) |
| `Koan.Data.Connector.Postgres.Tests` (Docker) | 77/78; known, same test (document filter-convergence) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

**Deviations.**

1. *An index declaration naming a field the Entity does not have no longer fails a relational map's compilation.* The
   mapping compiler threw for it. The descriptor's fold skips it, as every other store's index path already did. The
   two rules disagreed, and the fold is now the only one.
2. *The Columns layout's expiry refusal reads `EntityDescriptor.DeclaresExpiry`* (new): a `[Ttl]` member, or an
   `[ExpiresAfter]` on the type or a member. An `[ExpiresAfter]` alone expires nothing, since it only sets a `[Ttl]`
   member's default, but refusing it is still right: the author asked for expiry. Behaviour is unchanged
   (`SqliteColumnsRefusalSpec` B4 holds).
3. *`HasVariants` and `FamilyTypes` answer from every described descriptor, not only from registered ones.* A variant
   becomes known when it is described (composition describes every declared Entity), not only when a repository or a
   type id asks for it. Family types are listed in description order.
4. *The family holds its types strongly.* The descriptor registry already held every described type, so the weak
   references kept nothing collectable.
5. *A non-string identity's plan name is now its real member.* `IdPropertyName` was "Id" for every non-string key. The
   Mongo and CouchDb plans read it, so an `int`-keyed `[Identifier] Code` Entity was told its identity was `Id`.

6. *The mapping and Columns paths read the descriptor, so they serve Entities.* Production reaches them only through
   a repository, which requires `IEntity<TKey>`. Thirty-four plain test fixtures in `Koan.Data.Relational.Tests`
   (mapping, Columns and SQL filter specs) now implement `IEntity<TKey>` over the `Id` they already had. A
   `Map<T>(...)` over a type that is not an Entity now fails its plan with "is not a Koan Entity", where it used to
   compile a plan no repository could use.

**Context.** Two commits landed under this slice: `bbda5c269` (core: `AdapterProfile.Http`, `AdapterNode.Http`,
`AdapterGraph.BindHttp`, from the AI lane; D3a adds `Names` beside `Http`) and `b1742a308` (test outputs per checkout,
under `%TEMP%\Koan-framework\<hash>`). The proof below ran after a full rebuild into this checkout's own folder.

**Types and members deleted.**
- `StorageOptimizationInfo.IdPropertyName`.
- `EntityTypeCatalog`'s `Registrations` and `Roots` (the two CWTs), `Registration`, `RootCatalog`.
- `MappingIndexCompiler`'s property walk, `CollectPropertyIndexes`, `CollectClassIndexes` and `EnsureIndexable` (the
  descriptor's `EnsureIndexable` is the one).
- `RelationalColumnsMapping`'s second identity rule (`KeyPropertyName` and the `[Identifier]` scan).
- The property walks in `ScopedVectorRepository` and `CompileProjections`.

**Register.** R41, R45, R48 and R50 are done. New:

- R51: `[RowConverter]` is read by reflection in three places and is not a declaration the descriptor folds:
  `DataService.cs:138` (on every repository construction), `RelationalRepositoryBase.Schema.cs:232`,
  `RelationalColumnsMapping.cs:944`. Seam: mark it `IEntityDeclaration` and fold it into the descriptor's storage
  policy.
- R52: `[Stored]` and enum codes are read per property at relational plan compilation (`RelationalStoredCodecs.cs:726`,
  through `RelationalColumnsMapping.cs:175`). Seam: a member declaration on the member table.

**Lines.** 23 files changed against `b1742a308` besides this ledger entry, +255 / −328.

### D3a1 · The name grammar in core: `NameGrammar` on `AdapterProfile.Names`, `NameCasing` to core, the factory sweep; an index on a missing field warns — Done, committed `1d92b9cb6`; reviewed (consultant, 2026-12-03)

**Commit:** the child of `579d71da5`, committed by the lead (process change: leads commit green slices; review
follows). **Lead:** Opus session, 2026-12-03, in the main checkout, sole writer. The D3 rulings stand (see D3c): grammar
is `MaxBytes` and `Casing`. Allowed characters arrive with the first family that needs them, and no issued name changes
in D3.

**Explore summary.**
- *Task:* core layer 5.7 gives the adapter profile the name grammar. Data restated it on `StorageNamingCapability`
  (`Casing`, `MaxIdentifierBytes`), and its case algorithm lived in `NamingUtils.ApplyCase` in Abstractions.
- *Intent and expression:* a store declares `Grammar = new NameGrammar { MaxBytes = 63 }`, and a node profile declares
  `Names = new NameGrammar { ... }`. One type, one case rule.
- *Guarantee:* a profile whose longest name is zero or fewer bytes cannot name anything. Compose refuses the node as
  `Misconfigured` until the declaration changes, as it does for a timeout that is not finite.
- *Failure boundary:* that node only. The host and every other node compose.
- *Code read:* `AdapterProfile`, `AdapterGraph` compose; `StorageNamingCapability`, `StorageNameGenerator`,
  `StorageNameResolver`, `NamingUtils`, `NamingFallbackOptions`; the 23 factories that declare naming; the
  `IdentifierComposer` clamp.
- *Owner:* `Koan.Core.Naming` (the grammar and the case rule), `Koan.Core.Nodes` (the compose check).

**Public surface.**
- `Koan.Core.Naming.NameGrammar` (new): `MaxBytes` (`int?`, null is unbounded), `Casing`, `Unbounded`.
- `Koan.Core.Naming.NameCasing` (moved from `Koan.Data.Abstractions.Naming`, same members) and its `Apply(string)`
  extension (`NameCasingRule`), the case algorithm `NamingUtils.ApplyCase` held.
- `AdapterProfile.Names` (new, `NameGrammar?`), beside `Http`.
- `StorageNamingCapability.Grammar` (new, defaults to `NameGrammar.Unbounded`) replaces `Casing` and
  `MaxIdentifierBytes`.
- `NamingUtils.ApplyCase` deleted.
- Configuration is unchanged: `Koan:Data:Naming:Casing` binds the same values to `NamingFallbackOptions.Casing`.

**An index that names a field the Entity does not have** (the consultant's correction to D3c deviation 1). The fold
skipped the field without a word, and kept the index on the fields it did find. It is now one rule with one owner, the
descriptor's fold, so every store gets it:
- The Entity serves without that index. `EntityDescriptor.Warnings` (new) records the sentence, and composition warns once
  per sentence, beside the refused-Entity warning: *Entity 'X' declares index 'IX_Y' on field 'Missing', which it does not
  have. Name a member of 'X' in the index's Fields, or remove the index.*
- When the index is `Required`, the fold throws that sentence. The catalog keeps it in `Refused`, composition warns once,
  and the Entity's first use throws the same sentence.
- Proof: two new `InvalidDeclarationBootSpec` facts, one for the warning with the Entity serving, and one for `Required`.

**The sweep.** The 23 data factories and the search-engine vector base declare `Grammar = new NameGrammar { MaxBytes =
n }`, or nothing when they had no limit. All of them were `AsIs`, so no `Casing` line survives. Five test fakes and
specs follow.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 529/530; the Async-suffix guard, known, fixed by `579d71da5` (landed after this build); 2 new compose and casing facts plus the casing theory |
| `Koan.Tests.Data.Core` | 1024/1024 (2 new: the index on a missing field) |
| `Koan.Data.Connector.InMemory` | 59/59 |
| `Koan.Data.Connector.Json` | 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` | 64/64 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Data.VectorAdapterSurface.InMemory` | 50/50 |
| `Koan.Data.Connector.DuckDb` | 92/92 |
| `Koan.Storage.Core.Tests` | 51/51 |
| `Koan.Data.Connector.Mongo.Tests` (Docker) | 159/159 |
| `Koan.Data.Connector.Couchbase.Tests` (Docker) | 26/26 |
| `Koan.Data.Connector.Redis.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.Cockroach.Tests` (Docker) | 21/21 |
| `Koan.Data.Connector.MySql.Tests` (Docker) | 28/28 |
| `Koan.Data.Connector.SqlServer.Tests` (Docker) | 75/75 |
| `Koan.Data.Axes.Integration.Tests` | 22/22 |
| Vector Docker: PgVector, Qdrant, RedisVector, Chroma, Weaviate, MongoAtlasVector | 28/28 each |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; known, same test (whole-corpus push-down) |
| `Koan.Data.Connector.Postgres.Tests` (Docker) | 77/78; known, same test (document filter-convergence) |
| `Koan.Data.Connector.Firebird.Tests` (Docker) | 23/27; predates D3c (see below) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

Milvus printed no result line; its outcome is in the slice report.

**Deviations.**

1. *The grammar has two homes until D3a2.* Data nodes declare no `AdapterProfile`; the data factories still declare
   their grammar on `StorageNamingCapability.Grammar`, which the name generator reads. `AdapterProfile.Names` has no data
   reader yet, only the compose check. D3a2 makes the data node's profile carry the factory's grammar and the issuer
   read it there, and the capability's `Grammar` goes.
2. *Names are unchanged.* Every limit and case rule is the value it was. No issued name changes.
3. *App-visible: an index on a missing field.* A type-level `[Index(Fields = ...)]` or `[Unique(Fields = ...)]` naming a
   field the Entity does not have:
   - before, it was kept on the fields that exist (a narrower index, often a wrong unique constraint), and nothing was
     said;
   - now the whole index is left out, with one boot warning;
   - when it is `Required`, the Entity refuses its first use, and the rest of the host serves.

**Failures that predate this slice.**
- `Koan.Core.Tests`, *no Koan-owned member in src/ carries the Async suffix*: `CopyToAsync` and `FlushAsync` (Stream) are
  no longer declared, so their entries in the guard's list are stale. The test fails the same way at `56032ac79` in a
  temporary worktree (removed). It comes from the storage merge; `579d71da5` (consultant) drops the two entries.
- `Koan.Data.Connector.Firebird.Tests` (not in the D3c proof): the Columns F2 collection refusal and the compact
  legacy-map test fail. Both fail the same way at `2f3a1b451`, before D3c, in a temporary worktree (removed). The 'table
  in use' lock conflict that follows the legacy-map failure lands on one or two of the next tests, depending on order.

**Context.** `56032ac79` (storage lane merge point 1) landed after D3c; this slice builds on it and touches no storage
file.

**Review.** D3c (`12fe04bce`) reviewed by the consultant, 2026-12-03: no change asked.

**Register.** New:

- R53: Storage restates the case rule as its own `StorageNameCasing`
  (`src/Koan.Storage/Abstractions/Contracts/StorageNames.cs:110`, read at `:68` and `:85`). Seam: core `NameCasing`
  under the profile's `NameGrammar`. Owner: phase 4, storage lane.
- R54: `NamingUtils.ShortHash`, `ByteLength` and `TrimToBytes` (`NamingUtils.cs:9-24`) restate `IdentifierComposer`'s
  hash and clamp (`IdentifierComposer.cs:96-112`). Readers: the Couchbase factory's own clamp
  (`CouchbaseAdapterFactory.cs:197-199`) and `StorageNameResolver.cs:68`. Seam: one issuer under the node's grammar,
  D3a2.
- R55: MySQL states its 64-byte identifier limit three times: the factory's grammar, `MySqlDdlExecutor.cs:22` and
  `MySqlLexical.cs:21`. Firebird shares one constant. Seam: the DDL composer reads the node's grammar once names are
  issued, D3b.

- R56 (consultant): `EntityDescriptor.Family` holds admitted variants as process-wide state on a static type fact, as
  the two CWTs it replaced did. If two hosts in one process must ever see different variant sets, it moves to
  `EntityCatalog`. Owner D8; no action unless a spec needs it.

**Lines.** 44 files changed against `579d71da5` besides this ledger entry (238 insertions(+), 130 deletions(-), ledger included).

### D3a2 · Issued names: `ContainerName`, `IndexName`, `FieldName`; one issuer in Data.Core reading the descriptor; R40, R54 — Done, committed `4c0fcd171`; reviewed (consultant, 2026-12-03)

**Commit:** the child of `a32439a5e`, committed by the lead (leads commit green slices; review follows). **Lead:** Opus
session, 2026-12-03, in the main checkout, sole writer. Rulings applied:
- `ResolveStorage` becomes a Core extension with the same signature (ruling 4);
- R40 precedence is `[Storage(Name)]`, then `[StorageName]`, with one boot warning (ruling 3);
- `IndexName` and `FieldName` are defined with no issuer until their first reader (ruling 6).

**Explore summary.**
- *Task:* data 3 (the name types) and data 6 (Names). One issuer turns (entity, partition) into a container name under
  the store's grammar. Its anchor is the descriptor's storage binding, and only the framework constructs a name.
- *Intent and expression:* a store announces its capability (`GetNamingCapability`); the framework issues
  `StorageNameGenerator.Issue(...)`, a `ContainerName`. Stores not yet rebuilt keep `factory.ResolveStorage(type,
  partition, services)` and receive the issued name's text.
- *Guarantee:*
  - every container name comes from one issuer, through `IdentifierComposer`'s one hash and clamp;
  - every declared storage name comes from the descriptor's fold, with one precedence.
- *Failure boundary:* two different declared names warn once at boot and the Entity serves under `[Storage(Name)]`
  (owner rule: warn and proceed, fail only on what cannot work).
- *Code read:*
  - `INamingProvider` and its default body;
  - `StorageNameGenerator`, `StorageNameResolver`, `StorageNameCache`, `NamingUtils`;
  - the DI resolver path: `IStorageNameResolver`, `DefaultStorageNameResolver`, `DelegatingStorageNameResolver`,
    `StorageNameSelector`, `OverrideStorageNaming`, `NamingFallbackOptions`;
  - `IStorageNamingPolicy`, `StorageResolvedName`;
  - `VectorAdapterNaming`, the three vector factories' `NameOverride`, Couchbase's identifier clamp;
  - `EntityDescriptor.FoldStorage`;
  - `NpgsqlRepository`'s constructors.
- *Owner:* `Koan.Data.Core.Naming` (the issuer), `Koan.Data.Abstractions.Naming` (the name types),
  `Koan.Data.Core.Model` (the storage binding fold), `Koan.Core.Naming` (hash and clamp).

**Public surface.**
- `ContainerName`, `IndexName`, `FieldName` (new, `Koan.Data.Abstractions.Naming`): sealed records holding `Value`.
  Their constructors are internal; only `Koan.Data.Core` (an `InternalsVisibleTo`) constructs one.
- `Koan.Data.Core.Naming.StorageNameGenerator` (moved from Abstractions):
  - `Issue(provider, entity, partition, capability, services, source)` (memoized) and `Compose(entity, partition,
    capability)` (not memoized) return a `ContainerName`; they replace `Resolve` and `Generate`;
  - `Anchor(entity, style, separator, casing)` replaces `StorageNameResolver.Resolve` and its `Convention`.
- `NamingProviderExtensions.ResolveStorage` (new): a C# 14 extension on `INamingProvider` in namespace
  `Koan.Data.Abstractions.Naming`, so every call site stays as written. `INamingProvider` keeps `Provider` and
  `GetNamingCapability` only.
- `IdentifierComposer.Hash` and `IdentifierComposer.TrimToBytes` (now public): the one hash and byte trim.
- `StorageNameCache` moves to `Koan.Data.Core.Naming` (it goes in D3b).
- `EntityDescriptor.Storage.Name` folds `[Storage(Name)]` first. Two different names add one `Warnings` sentence:
  *Entity 'X' declares the storage name 'a' with [Storage(Name)] and 'b' with [StorageName]; 'a' is used. Declare one
  name.*
- Deleted:
  - `StorageNameResolver`, `NamingUtils`, `IStorageNameResolver`, `DefaultStorageNameResolver`,
    `DelegatingStorageNameResolver`, `StorageNameSelector`;
  - `NamingOverrideExtensions` (`OverrideStorageNaming`, `ConfigureGlobalNamingFallback`), `NamingFallbackOptions`;
  - `IStorageNamingPolicy`, `StorageResolvedName`;
  - the 22 module registrations of `IStorageNameResolver`, and `NpgsqlRepository`'s `resolver` parameter.

**How the parts sit.** The anchor reads `EntityDescriptor.Storage`: the declared name, else the convention under the
store's style (or the type's `[StorageNaming]`), separator and case rule. A closed generic anchors on its type
arguments (DATA-0104). A store's `NameOverride` still wins outright, as it did. The composition is unchanged: anchor,
partition particle, container-name particles, the routed source, then core's clamp.

**Proof.**

| Check | Result |
|---|---|
| `dotnet build Koan.sln` | 0 errors (also on `a32439a5e`, after the messaging merge) |
| `pwsh scripts/aot-lint.ps1` | OK |
| `Koan.Core.Tests` | 530/530 |
| `Koan.Tests.Data.Core` | 1029/1029 (new: `NameLimitsSpec` 3, `StorageNamePrecedenceSpec` 2) |
| `Koan.Data.Connector.InMemory` / `Json` | 59/59, 45/45 |
| `Koan.Data.Connector.Sqlite` | 340/340 |
| `Koan.Data.VectorAdapterSurface.SqliteVec` / `InMemory` | 64/64, 50/50 |
| `Koan.Data.Connector.Dynamo.Hermetic` | 46/46 |
| `Koan.Data.Relational` | 386/386 |
| `Koan.Web.AdapterSurface.Sqlite` | 118/118 |
| `Koan.Web.Admin`, `Koan.Data.Cutover`, `Koan.Tests.Cache.Topology`, `Koan.Classification` | 37/37, 18/18, 152/152, 74/74 |
| `Koan.Data.Connector.DuckDb` | 92/92 |
| Docker: Mongo, Couchbase, Redis, Cockroach, MySql, SqlServer | 159/159, 26/26, 21/21, 21/21, 28/28, 75/75 |
| `Koan.Data.Axes.Integration.Tests` | 22/22 |
| Vector Docker: PgVector, Qdrant, RedisVector, Chroma, Weaviate, MongoAtlasVector | 28/28 each |
| `Koan.Data.Connector.CouchDb.Tests` (Docker) | 28/29; known, same test, same message |
| `Koan.Data.Connector.Postgres.Tests` (Docker) | 77/78; known, same test, same message |
| `Koan.Data.Connector.Firebird.Tests` (Docker) | 23/27; known, same tests, same messages (R57) |
| `pwsh scripts/forge-verify.ps1 -DockerFree` | GREEN, 5 of 5 |
| `pwsh scripts/docs-lint.ps1` | Errors 0 |
| `pwsh scripts/skills-verify.ps1 -Structure` | passed |

**Deviations.**

1. *The data node's profile does not carry the grammar yet* (consultant ruling A on D3a2). The capability
   (`StorageNamingCapability.Grammar`) is the grammar's one data home until D3b. Nothing else states a data grammar:
   `AdapterProfile.Names` is undeclared on data nodes, and no factory sets both. D3b's binding declares its source node
   with `Names` from the store's grammar, the issuer reads it there, and the capability's `Grammar` is deleted. That is
   written into the D3 card and is register row R59.
2. *The DI naming override path is deleted, not moved.* `IStorageNameResolver` was registered by 22 modules and read by
   nothing: `NpgsqlRepository` discarded it (`_ = resolver`), and `StorageNameSelector` had no caller.
   `OverrideStorageNaming` and `ConfigureGlobalNamingFallback` registered services nothing read, and
   `Koan:Data:Naming:*` was bound nowhere. One owner (the issuer) is left.
3. *A declared name is read only from an Entity's descriptor.* `[Storage]`, `[StorageName]` and `[StorageNaming]` on a
   type that is not an Entity are no longer read. Production names only Entities. A generic wrapper's non-Entity type
   argument takes the convention. One spec fixture (`StorageNameResolverGenericSpec.NamedTodo`) became an Entity.
4. *The capability's `NameOverride` doc was wrong.* It said `[Storage(Name)]` wins over the override; the code always
   let the override win, and still does, since no issued name changes in D3. The doc now says what the code does.
5. *`IndexName` and `FieldName` have no issuer* (ruling 6). The relational and Mongo index-name paths and the field-name
   paths (data 6) issue them when they first read one.

**App-visible.**
- No issued name changes. The generator always read `[Storage(Name)]` before `[StorageName]`; only the descriptor's
  unread fold had the other order.
- New: one boot warning for an Entity that declares two different storage names.
- Removed public API that did nothing: `services.OverrideStorageNaming(...)`, `services.ConfigureGlobalNamingFallback(...)`,
  `NamingFallbackOptions`, `IStorageNameResolver` and its implementations, `StorageNameSelector`, `NamingUtils`,
  `StorageNameResolver`, `IStorageNamingPolicy`, `StorageResolvedName`. An app that called one no longer compiles; none
  in this repository did.
- `StorageNameGenerator` moved to `Koan.Data.Core.Naming`; `Resolve`/`Generate` are `Issue`/`Compose` and return
  `ContainerName`.

**Review.** D3a1 (`1d92b9cb6`) reviewed by the consultant, 2026-12-03: accepted, no change asked.

**Grammar shape.** `NameGrammar` stays a record of independent rules (`MaxBytes`, `Casing`). The storage lane adds
`MinBytes` and a refused-character set by a core commit when it folds `StorageNameCasing` and `StorageNameRules` (R53);
nothing here depends on the record having only two members.

**Register.** R40 and R54 are done. New:
- R57 (consultant): Firebird's F2 collection refusal and the compact legacy-map test fail at `2f3a1b451`, and a
  table-in-use lock conflict leaks into the next tests. Owner phase 3, relational; not fixed in D3.
- R58: Couchbase sanitizes its own characters before its clamp (`CouchbaseAdapterFactory.cs:188`, `FormatIdentifier`;
  letters, digits, `_`, `-`, `%`). Seam: the grammar's allowed characters, the first family that needs them (ruling 2),
  when Couchbase receives issued names.
- R59 (consultant ruling A): `StorageNamingCapability.Grammar` is the grammar's data home until D3b. Seam: D3b's
  binding declares its source node with `AdapterProfile.Names` from it, the issuer reads the binding, and the
  capability's `Grammar` is deleted.

**Lines.** 74 paths changed against `a32439a5e`, this ledger included; the line count is in the commit's stat.

### D3b1 · Source binding and storage variant on the record plane; the grammar on the source node's profile; R59 — Done, committed `edebecde8`; reviewed (consultant, 2026-12-03)

**Commit:** the child of `104b9abdc`, committed by the lead. **Lead:** Opus session, 2026-12-03, in the main checkout,
sole writer of Koan.Data.*. Rulings applied (consultant, 2026-12-03):
- the proposed shape: `SourceBinding` keyed by the Entity and its route's repository identity, `StorageVariant` keyed by
  partition and axis signature, the node profile carrying `Names`, `StorageVariantEntries` 256;
- Q1: the ambient current binding is a listed bridge, internal to Koan.Data.Core, set and restored only where the
  pipeline activates an operation's guard, read only by the `ResolveStorage` extension;
- Q2: every route resolution after the first is deleted; one stays per repository lookup; no second cache of the route
  authority;
- Q3: D3b1 is the record plane; D3b2 moves vector names onto variants and deletes `Issue`'s memo. D3 closes with D3b2.

**Explore summary.**
- *Task:* data 3. An Entity on one route generation is one binding; it holds what every operation on it shares, and each
  name it issues once per variant.
- *Intent and expression:* `IDataService.GetRepository<T, K>()` is `SourceBindings.For(typeof(T)).Repository(...)`; a
  store's existing `factory.ResolveStorage(type, partition, services)` answers
  `binding.Variant(partition).Container.Value`.
- *Guarantee:* a second operation on the same Entity and partition composes no name and resolves one route, the one its
  repository lookup makes; no store's naming call resolves a route during an operation.
- *Failure boundary:* nothing new refuses. A binding that cannot be created throws at the lookup, as the repository
  memo did; a name asked for outside any binding (a type that is not an Entity, a store that is not the Entity's route)
  is issued by `StorageNameGenerator.Issue` as before.
- *Code read:* `DataService`, `AdapterResolver`, `DefaultDataRouteAuthority`, `DataRouteBinding`,
  `AdapterResolutionDecision`, `AdapterNaming` and its three readers, `StorageNameCache`, `StorageNameGenerator`,
  `NamingProviderExtensions`, `DataSourceNodes`, `AdapterProfile`, `AdapterNode`, `BoundedMemo`, the pipeline's guard,
  conditional writes and counterpart reads, `VectorAdapterNaming`.
- *Owner:* `Koan.Data.Core.Routing` (bindings, stamps, the bridge), `Koan.Data.Core.Readiness` (the source node and
  its profile), `Koan.Data.Abstractions.Naming` (the store's `Names`).

**Public surface.**
- `INamingProvider.Names` (new): the store's `NameGrammar`, unbounded and cased as given unless the store says
  otherwise. The nine data factories that declared a grammar and the three vector ones declare it here:
  `public NameGrammar Names { get; } = new() { MaxBytes = 63 };`.
- `StorageNamingCapability.Grammar` is deleted (R59).
- `StorageNameGenerator.Compose(entity, partition, capability, names = null)` and `Issue(..., source, names = null)`
  take the grammar as an argument; both read it nowhere else.
- `DataRuntimeOptions.StorageVariantEntries` (new, default 256); `RepositoryEntries` now bounds the bindings.
- `DataSourceNodes` takes the provider catalog; a source's node is declared with `AdapterProfile.Names` set to its
  store's grammar.
- Deleted: `Koan.Data.Core.Configuration.AdapterNaming`; `DataService`'s repository memo; the pipeline's `resolveRoute`
  parameter.
- Internal (Koan.Data.Core): `SourceBinding`, `StorageVariant`, `SourceBindings`, `RouteStamp`, `CurrentSourceBinding`;
  `AdapterResolver.ResolveStamp`; `DefaultDataRouteAuthority.ResolveDefaultStamp`, `Read`, `IsCurrent` and
  `Resolutions`.

**How the parts sit.**
- *One resolution per lookup.* `AdapterResolver.ResolveStamp` answers a `RouteStamp`, a struct: the elected factory, the
  source plan, the origin, and the authority's revision and content generation read once. `SourceBindings` keys its memo
  by `(Entity, RouteIdentity, ContentGeneration, default-derived, AuthorityRevision when default-derived)`, the fields of
  the old `RepositoryIdentity` string, so a lookup that finds its binding allocates neither a `DataRouteBinding` nor
  the identity string. `ResolveDecisionForEntity` is `ResolveStamp(...).Decide()` for its other callers, unchanged.
- *The binding.* It holds the factory, source, receipt, the `DataRouteBinding`, the source's node (`DataSourceNodes.Source`,
  whose `Profile.Names` is the grammar), the mapping plan read once, the facade created once, the default variant as a
  field and a `BoundedMemo` of the others. Its naming capability is read once, on its first variant.
- *The variant.* `Variant(partition)` gathers the ambient container-name particles; no partition and no particles is the
  default field, anything else is keyed by `(partition, axis signature)`. Its `ContainerName` is composed once by
  `StorageNameGenerator.Compose(entity, partition, particles, capability, binding.Names)`.
- *The bridge.* `GuardedOperation.Activate`, which runs in the operation's own frame through the guard's awaiter, makes the
  facade's binding current; its `DisposeAsync` restores the outer one. `SourceBindings.Find`, read only by
  `ResolveStorage`, answers from the current binding when it serves the asked Entity and store, else looks the binding
  up under the ambient context (one resolution), else returns nothing and `Issue` names it.
- *Binding validation.* The pipeline's conditional replace, conditional delete and counterpart reads asked the route
  again to see whether it had moved. They now ask `DefaultDataRouteAuthority.IsCurrent(binding)`, the generation and
  revision check `Validate` already made, and resolve nothing. A counterpart partition is not a route input, so the
  operand's route is the binding's while the authority keeps it.
- *Stores.* CouchDb receives its factory as `INamingProvider`; the relational base asks the provider catalog for its
  plan's adapter once and calls `ResolveStorage`; Npgsql's override falls back to the base.

**Bound and disposal.** Bindings: `RepositoryEntries` (1024), least recently used first. Variants: up to
`StorageVariantEntries` (256) per binding besides its default. The names a host holds are bounded by the product,
about 262k at worst, in practice by the partitions in use. Nothing a binding holds is disposable (the facade, the store's
repository, the names; connections belong to the factory and the source's node), so an aged-out binding disposes
nothing. `SourceBindingSpec` pins it: the binding type is neither `IDisposable` nor `IAsyncDisposable`, an evicted
binding's facade still serves, and the next lookup binds again.

**Specs.** `SourceBindingSpec` (6, new, replaces `AdapterNamingSpec`):
- a second operation on the same Entity and partition composes no name and resolves one route (the counter spec,
  `DefaultDataRouteAuthority.Resolutions` and the capability's compose count);
- each partition is its own variant;
- a nested operation on another Entity answers from its own binding, and the outer one is restored after (two
  resolutions for two lookups, none for three names);
- an operation on one Entity never answers another Entity's name from its binding;
- an aged-out binding disposes nothing and binds again on its next use;
- a binding does not leak across hosts.

**Proof.**

| Check | Result |
|---|---|
| build (`Koan.sln`) | succeeded, 0 errors |
| aot-lint | OK, 2788 files |
| Koan.Core.Tests | 537/537 |
| Koan.Tests.Data.Core | 1032/1032 (6 new in `SourceBindingSpec`; `AdapterNamingSpec`'s 3 deleted) |
| InMemory, Json, Sqlite, SqliteVec | 59, 45, 340, 64 |
| Dynamo hermetic, Relational, Web Sqlite | 46, 386, 118 |
| Cutover, DuckDb, Axes integration | 18, 92, 22 |
| Mongo, Couchbase, Redis (Docker) | 159, 26, 21 |
| Cockroach, MySql, SqlServer (Docker) | 21, 28, 75 |
| PgVector, MongoAtlasVector, ElasticSearch, OpenSearch (Docker) | 28, 28, 33, 33 |
| CouchDb (Docker) | 28/29: known, same test, same message (whole-corpus push-down) |
| Postgres (Docker) | 77/78: known, same test, same message (document filter convergence) |
| Firebird (Docker) | 23/27: known, same tests (R57) |
| forge-verify -DockerFree | GREEN, 5 of 5 |
| docs-lint | 0 errors |
| skills-verify -Structure | passed |

**Deviations.**

1. *`StorageNameCache` stays, for the vector plane only* (ruling Q3). `Issue` is its one reader; D3b2 moves vector
   names onto variants and deletes both. `StorageNameCacheEntries` stays with it.
2. *The grammar is announced on the factory, as `INamingProvider.Names`.* The node profile carries it, as ruled; the
   store has to state it somewhere the framework reads before any node exists, and the factory is the store's one
   declaration. The capability no longer holds it, so there is one home. A default interface member keeps stores and
   fakes that issue unbounded names unchanged.
3. *The pipeline takes the authority's check as a delegate* (`Func<DataRouteBinding, bool> routeIsCurrent`, the
   method group `authority.IsCurrent`), not the authority itself, so the conditional-write spec can still move the
   route under a facade built without a host. It resolves nothing.
4. *Route resolutions outside a repository lookup stay* (ruling Q2: D4 owns the operation inputs). They are R61.
5. *R55 is not closed.* MySQL's DDL executor and lexical index still state 64 bytes. They compose index and lexical
   names, which have no issuer until `IndexName`'s first reader; the seam moves from D3b to that reader.
6. *The binding has no node of its own and no family slot.* The card's deliverable names a status node under the
   source node and a family slot on the binding and the variant. The accepted shape holds the source node itself, whose
   profile carries the grammar; a binding has no status separate from its source today, and no family reads a slot
   yet. Both come with their first reader (status: D8's mandate specs; slots: the first family that needs per-binding
   state).

**App-visible.**
- No issued name changes.
- An adapter outside this repository that set `StorageNamingCapability.Grammar` no longer compiles; it declares
  `NameGrammar Names` on its factory instead.
- `Koan.Data.Core.Configuration.AdapterNaming.GetOrCompute<T, K>(services)` is gone. The same name is
  `factory.ResolveStorage(typeof(T), partition, services)` on the elected factory (for example from
  `DataProviderCatalog.Find(provider)`).
- `DataRuntimeOptions.StorageVariantEntries` (default 256) bounds each binding's variants.
- A store's name during an operation no longer re-resolves the route; a conditional write or counterpart read that
  finds its route moved still refuses, through the authority.

**Review.** D3a2 (`4c0fcd171`) reviewed by the consultant, 2026-12-03: accepted, all five deviations accepted.

**Core changes that landed during D3b1** (consultant, cherry-picked into this checkout): `966764baf` (the provisioning
gate reads the environment of the host whose graph asks), `564b38cbc` (relational asks the gate through its host's
graph; the schema orchestrator takes the graph), `104b9abdc` (`LocalRoute.Replace`). None touches a D3b1 line; the
proof runs on top of them.

**Bridges.** One added: the ambient current binding (`CurrentSourceBinding`). Users: one setter (`GuardedOperation`),
one reader (`SourceBindings.Find`, through `ResolveStorage`). Remover: D4 absorbs it into `DataOperationContext`; D5
hands stores their binding in `Create` and deletes it.

**Register.** R59 is done. New:
- R60: the ambient current binding (the bridge above). Seam: D4's `DataOperationContext`, then D5's `Create(binding)`.
- R61: route resolutions outside a repository lookup, each its own per call: `Data.cs:350`, `:1292`, `:1317`,
  `EntityStoragePolicies.cs:34`, `TrackedOperations.cs:100`, `LexicalRoutes.cs:43`, `AggregateConfig.cs:13`,
  `DataService.DemandForEntity`, `TransferPlace.cs:30`, `EntityContext.cs:145`, `KoanOutboxProcessor.cs:178`,
  `KoanOutboxWriter.cs:131`, `TransactionCoordinator.cs:145`, `EntityInterceptorPipeline.Mutations.cs:1312`. Seam: D4,
  which owns the operation inputs; each reads the operation's binding.
- R62: `DataService.GetScopeDiagnostics` builds a second, undecorated facade by hand beside the binding's, with its
  own argument list. Seam: D5's pipeline primitive path, one construction.

**Lines.** 49 paths changed against `104b9abdc`, this ledger included; the line count is in the commit's stat.

### D3b2 · Vector names onto storage variants; one `StorageVariants` for both planes; `Issue` and `StorageNameCache` deleted; D3 closes — Done, committed `a444c5759`; reviewed (consultant, 2026-12-03)

**Commit:** the child of `78613dd4c` (the consultant's docs-only phase 3 card merges, on `edebecde8`), committed by the lead. **Lead:** Opus session, 2026-12-03, in the main checkout,
sole writer of Koan.Data.*. Rulings applied (consultant, 2026-12-03):
- Q1: one `StorageVariants` type for both planes;
- Q2: (a), the same bridge widened: the vector facade `ScopedVectorRepository` sets it and `VectorAdapterNaming` reads
  it. It stays one bridge (R60 amended); its removers are D4 and D5 on the record plane, and on the vector plane V4
  (rebuilt vector stores) and V16 (the rest) (consultant, from the phase 3 vector cards). The nested and no-cross-answer specs gain a
  vector case, and a vector counter spec pins that a second vector operation on the same Entity and partition composes
  no name;
- Q3: `Issue`, `StorageNameCache` and `StorageNameCacheEntries` are deleted; a name no variant serves is composed by
  `Compose`, unmemoized; the specs are rewritten against variants;
- VectorService's per-call election and its throw-at-cap dictionary are not fixed here: register rows R63 and R64,
  owner phase 3, vector.

**Explore summary.**
- *Task:* data 3, the vector half. A vector repository is the vector plane's binding: it holds its Entity's storage
  variants on its store and routed source, and issues each name once.
- *Intent and expression:* `VectorService` creates the variants with the repository; `ScopedVectorRepository` makes
  them current at each operation's entry; the store's existing `VectorAdapterNaming.GetOrCompute<T>(services, factory,
  plan.Source)` answers `variants.Variant(partition).Container.Value`.
- *Guarantee:* a second vector operation on the same Entity and partition composes no name; a name no variant serves is
  composed, never answered from another Entity's or another source's variants.
- *Failure boundary:* nothing new refuses. A name asked for outside an operation (a test, `ExportAll`'s lazy
  enumeration) is composed as before, without a memo.
- *Code read:* `VectorService`, `ScopedVectorRepository`, `VectorAdapterNaming` and its eleven store readers,
  `StorageNameGenerator`, `StorageNameCache`, `SourceBinding`, `SourceBindings`, `NamingProviderExtensions`, the
  pipeline's guard, `StorageNameParticleRegistry`.
- *Owner:* `Koan.Data.Core.Naming` (`StorageVariants`, the bridge, the issuer); `Koan.Data.Vector` (the facade sets
  the bridge, the naming call reads it).

**Public surface.**
- `StorageNameGenerator.Compose(entity, partition, capability, names = null, source = null, services = null)`: composes
  now, unmemoized; `source` folds the Database-mode routed source in as a leading particle, `services` gathers the
  ambient container-name particles.
- Deleted: `StorageNameGenerator.Issue` (both overloads), `StorageNameCache`, `DataRuntimeOptions.StorageNameCacheEntries`
  and its constant.
- `DataRuntimeOptions.StorageVariantEntries` now bounds each vector repository's variants too.
- Internal (Koan.Data.Core, visible to Koan.Data.Vector): `StorageVariants`, `StorageVariant` (moved from
  `SourceBinding.cs`), `CurrentStorageVariants` (replaces `CurrentSourceBinding`); `SourceBinding.Variants` (replaces
  `SourceBinding.Variant` and `Serves`); `SourceBindings.Find` answers `StorageVariants?`.

**How the parts sit.**
- *One type, two planes.* `StorageVariants` holds one Entity's names on one store and source: the store's capability
  read once, the default variant as a field, the others in a `BoundedMemo` keyed by `(partition, axis signature)`. A
  record binding holds one with no source; each vector repository holds one with its routed source.
- *The bridge.* `CurrentStorageVariants` holds the operation's variants. The record pipeline's guard makes its
  binding's current in `Activate` and restores the outer ones in `DisposeAsync`, as before. The vector facade enters
  them at the top of each of its 19 operations: the facade's methods return the inner store's task, so the inner
  method's first frame and its captured context carry them, and the facade's frame restores the outer ones on return.
- *Readers.* `SourceBindings.Find` (through `ResolveStorage`) and `VectorAdapterNaming` answer from the current
  variants when they serve the asked Entity, store and source, else (record plane only) from the binding the ambient
  context routes to, else compose.

**Bound and disposal.** Unchanged for bindings. A vector repository holds at most `StorageVariantEntries` (256) variants
besides its default, and the repository dictionary bounds the repositories (R64). Variants hold names only; nothing
is disposable.

**Specs.**
- `StorageVariantsSpec` (7, new, replaces `StorageAnchorCacheSpec`): a variant is issued once and read after; each
  partition is its own variant under one capability read; blank partitions are the default variant; at most capacity
  variants besides the default; a name no variant serves is composed unmemoized; variants serve only their Entity,
  store and source; a routed source leads every name.
- `VectorStorageVariantsSpec` (3, new): the vector counter spec; a nested vector operation answers from its own
  variants and the outer ones are restored; an operation never answers another Entity's name from its variants.
- Rewritten against variants: `StorageNameParticleSpec` and `ContainerModeSpec` (the axis value is in the variant's
  key); `AdapterResolveStorageSpec` (blank partitions name the unpartitioned container; the host-cache identity fact
  deleted); `DataDiagnosticsConformanceSpec` (the name half deleted: no host name cache remains, and
  `SourceBindingSpec` pins that a binding does not leak across hosts); `VectorSourceFoldInjectivitySpec` and the
  MongoAtlasVector, PgVector and RedisVector conformance specs call `Compose` with the source and the store's grammar.

**Proof.**

| Check | Result |
|---|---|
| build (`Koan.sln`) | succeeded, 0 errors |
| aot-lint | OK, 2788 files |
| Koan.Core.Tests | 537/537 |
| Koan.Tests.Data.Core | 1039/1039 (10 new: `StorageVariantsSpec` 7, `VectorStorageVariantsSpec` 3; `StorageAnchorCacheSpec`'s 2 and one host-cache fact deleted) |
| InMemory, Json, Sqlite, SqliteVec | 59, 45, 340, 64 |
| Dynamo hermetic, Relational, Web Sqlite | 46, 386, 118 |
| Cutover, DuckDb, Axes integration | 18, 92, 22 |
| Mongo, Couchbase, Redis (Docker) | 158 (1 skipped), 26, 21 |
| Postgres, Cockroach, MySql, SqlServer (Docker) | 78, 21, 28, 75 |
| Vector: InMemory, PgVector, MongoAtlasVector, ElasticSearch, OpenSearch | 50, 28, 28, 33, 33 |
| Vector: Qdrant, Weaviate, Chroma, RedisVector (Docker) | 28, 28, 28, 28 |
| Vector: Milvus | 28 skipped (not runnable here; B1 did not run it either) |
| CouchDb (Docker) | 28/29: known, same test, same message (whole-corpus push-down) |
| Firebird (Docker) | 23/27: known, same tests (R57) |
| forge-verify -DockerFree | GREEN, 5 of 5 |
| docs-lint | 0 errors |
| skills-verify -Structure | passed |

Under six parallel lanes, Couchbase (6), Postgres (15, all within one second), Cockroach (1), SqlServer (1), Qdrant (3)
failed and ElasticSearch skipped 28. Each was run again alone and passed with the counts above; the SqlServer and
Postgres failures were connection and handshake timeouts. Postgres's known document-filter failure passed this time.

**Deviations.**

1. *The bridge holds variants, not the binding.* It is renamed `CurrentStorageVariants`, since one type now serves
   both planes (Q1). Still one bridge: two setters (the pipeline's guard, the vector facade) and two readers
   (`SourceBindings.Find`, `VectorAdapterNaming`).
2. *`ExportAll` composes its names.* It returns an async enumerable that runs after the facade's frame has returned,
   so the bridge is not current there; its names are composed, unmemoized, as an admin path. D5's `Create(binding)`
   removes the gap with the bridge.
3. *Koan.Data.Core grants Koan.Data.Vector its internals,* so `StorageVariants` and the bridge stay internal.
4. *The anchor is no longer memoized apart from the variant.* Each variant composes its anchor once; a new partition
   composes its anchor again (one `NameOverride` call per variant). The old `StorageAnchorCacheSpec` pinned the shared
   anchor; `StorageVariantsSpec` pins the per-variant count.
5. *The three vector conformance specs now pass the store's grammar.* They passed none to `Issue`, so they composed
   unbounded where the store clamps (PgVector 63, MongoAtlasVector 120); at these names' lengths the text is the same.

**App-visible.**
- No issued name changes.
- `StorageNameGenerator.Issue` is gone; `StorageNameGenerator.Compose(..., names, source, services)` gives the same text,
  composed each call.
- `StorageNameCache` and `DataRuntimeOptions.StorageNameCacheEntries` are gone; a configured `StorageNameCacheEntries`
  is ignored.
- A vector operation no longer composes its container name after the first operation on the same Entity, partition
  and axis values; `StorageVariantEntries` bounds those names per vector repository.

**Review.** D3b1 (`edebecde8`) reviewed by the consultant, 2026-12-03: accepted, all six deviations accepted. On
deviation 2: the factory states the grammar and the node profile is derived from it, and nothing else may state one.

**Core changes recorded** (consultant, 2026-12-03):
- `966764baf`: `ProvisioningGate.Allows` takes the graph; the gate reads the environment of the host whose graph asks.
- `564b38cbc`: relational call sites. `RelationalSchemaOrchestrator` takes `AdapterGraph` as its first, required
  constructor parameter; `RelationalDdlGate.MayCreate` takes the graph; the Postgres and Sqlite factories pass
  `services.GetRequiredService<AdapterGraph>()`; relational tests use `Hosts.Development()` and `Hosts.Production()`.
- `104b9abdc`: `LocalRoute.Replace` commits a file written beside its target, so a reader sees the old file or the new
  one.
- A known flake: `AdapterGraphSpec` line 68, a health-ordering failure about 1 run in 40 under load, being fixed on
  `fix/graph-health-order`. Not seen in this proof.

**D3 closes.** The card, line by line:
- *Deliver, the binding:* route decision, pipeline instance (the facade) and mapping plan: done (D3b1). Family slot and
  status as a node under the source node: moved, R68 (D3b1 deviation 6, accepted).
- *Deliver, the variant:* issued names: done (record plane D3b1, vector plane D3b2). Family slot and status: moved, R68.
- *The default variant is a field on the binding; others come from a `BoundedMemo`:* done, in `StorageVariants` for
  both planes.
- *`ContainerName`, `IndexName` and `FieldName`, constructible only by the framework:* done (D3a2, internal
  constructors). Issuers of `IndexName` and `FieldName`: moved, R67 (D3a2 ruling 6: no issuer before a reader).
- *`StorageNameGenerator` issues names under the grammar in core's `AdapterProfile`, through `IdentifierComposer`:*
  done (D3a1 the grammar in core; D3b1 the source node's profile; D3b2 the vector plane).
- *Stores not yet rebuilt receive the issued name's text through their existing naming call:* done (`ResolveStorage`
  D3b1, `VectorAdapterNaming.GetOrCompute` D3b2, both through the bridge, R60).
- *Delete `StorageNameCache`:* done (D3b2). *`AdapterNaming`:* done (D3b1). *`DataService`'s repository cache:* done
  (D3b1). *Per-call route resolution:* done for repository lookups and names during an operation (D3b1); the rest
  moved, R61 (D4), and the vector plane's per-call election moved, R63.
- *Grammar (R59):* done (D3b1).
- *Proof, a `NameLimits` spec:* done (D3a1, `NameLimitsSpec`). *A counter spec:* done (record D3b1, vector D3b2).
  *The docker-free set passes:* done (forge docker-free in every D3 slice).
- R55 (MySQL's 64 bytes stated three times) stays open; it rides with R67's relational index-name reader.

**Bridges.** None added. The ambient current source binding is now `CurrentStorageVariants`: two setters
(`GuardedOperation` in the pipeline, `ScopedVectorRepository`), two readers (`SourceBindings.Find` through
`ResolveStorage`, `VectorAdapterNaming`). Removers unchanged: D4 absorbs it into `DataOperationContext`; D5 hands
record stores their binding in `Create`; V4 does the same for rebuilt vector stores and V16 for the rest, deleting it.

**Cards amended** (consultant, from the phase 3 cards):
- D6: the vector connectors' `Describe` bodies and `VectorCaps` are not D6's to delete (`ScopedVectorRepository`'s
  `_canFilter`, `VectorFilterCoordinator` and `Vector.cs` read them); V6 replaces their readers, V16 deletes them.
- D7: `FilterWalker` passes each leaf's operand as a typed value, never text (Couchbase binds its parameters from
  them).
- D9 added to phase 2 and to the status table: the data source as a full node (route, probe, data §8's Validate,
  Provision and Verify tiers with Provision asking `ProvisioningGate` first) and, as a core commit, election's
  "required" read once per host. Lifted from the appendix of `phase-3-key-value.md`, adjusted: the source node
  already carries the grammar and the binding holds it (D3b1); the status node and slots are R68's; the vector
  plane's election reads stay with R63. Proposed order: after D5 (the pipeline reads the binding's status on the
  primitive path), before D8 (data's conformance class then proves the tiers on every store). It folds into no
  existing task.

**Register.** R60 amended (the widened bridge). New:
- R63: `VectorService` elects per operation: `RoutedSource.Resolve` and the space resolution each call, then
  `SelectFactory` reads `[VectorAdapter]`, then (through `PreferredRecordProvider`) `[SourceAdapter]` and `[DataAdapter]` by reflection
  (`VectorService.cs:163`, `:201`, `:204`) and two configuration reads (`:165` the vector defaults, `:166` the provider
  preference). The descriptor already folds the declared adapter, so the reflection half should disappear, not be
  re-cached. Owner: phase 3, vector, where the vector binding owns its repository.
- R64: `VectorService`'s repository dictionary throws at its cap (`VectorService.cs:93`) instead of aging repositories
  out. Owner: phase 3, vector, where the vector binding owns its repository with disposal on eviction.
- R65: `JsonRepository.cs:355` and `JsonIndividualFilesRepository.cs:322` commit with a temporary file and
  `File.Move(overwrite)`, which Windows refuses while a reader holds the target (found by the storage lane). Seam:
  core's `LocalRoute.Replace` (`104b9abdc`). Owner: phase 3, key-value and document.
- R66: `LocalFileClassificationKeyProvider.cs:158`: the same gap, the same seam (found by the storage lane). Owner:
  whoever rebuilds classification; phase 5 checks it is not left behind.
- R67: `IndexName` and `FieldName` have no issuer (D3a2 ruling 6). Seam: their first readers, the relational and Mongo
  index-name paths and the field-name paths (data 6). R55 closes with the relational reader. Owner: phase 3,
  relational and document.
- R68: the binding has no status node and neither the binding nor the variant has a family slot (D3b1 deviation 6).
  Seam: their first readers. Owner: status, D8's mandate specs; slots, the first family that needs per-binding state.

**Lines.** 29 paths changed against `78613dd4c`, this ledger and the phase 2 card included; the line count is in the commit's stat.

**Review** (consultant, 2026-12-03): accepted from the report; D3 is closed. Deviations 1, 2, 4 and 5 accepted.
Deviation 3 accepted with R69 naming its remover (V4). D9 after D5 and before D8 accepted: the order is D4, D5, D9,
D6, D7, D8 unless a dependency says otherwise. R70 added for the Docker timeouts under parallel lanes.

### D4a · One `DataOperationContext` per operation; everything below the entry reads it; one builder for the vector facade and Direct — Done, committed (the child of `16137b789`); reviewed (consultant, 2026-12-03)

**Commit:** the child of `16137b789`, committed by the lead, with the D3b2 review edits to this ledger. **Lead:** Opus
session, 2026-12-03, in the main checkout, sole writer of Koan.Data.*. Rulings applied (consultant, 2026-12-03):
- Q1: D4 splits. D4a (this): one `DataOperationContext` built in `GuardCore`; every re-bind and ambient read below the
  entry reads it; the R60 bridge carries it; one builder for the vector facade and `DirectSession`; no public change.
  D4b and D4c may be one commit if deleting the `Func` forces it;
- Q2 to Q5 (typed per-point inputs, the captured `KoanContext` frame, `Axis.Field(name, type)`, the grade declaration
  types) are D4b and D4c's.

**Explore summary.**
- *Task:* data 3, the operation context. An operation's inputs are captured once at its entry and everything below it
  reads them, never the ambient.
- *Intent and expression:* `DataOperationContext.Capture(scope, operation, schemaOnly, variants, hostClock, ct)` binds
  every scope grade once and captures the entity context, the unit of work the writes wait on, the clock, the
  cancellation token and the storage variants. The record pipeline's guard, the vector facade and `DirectSession`
  call it; nothing else binds a scope.
- *Guarantee:* one operation reads each scope dimension once; the storage name its store asks for reads none (it is
  issued from the bound container particles); a hook, a nested operation or a store that changes the ambient after
  entry changes nothing the operation decided.
- *Failure boundary:* the same refusals at the same entry. Two orderings move (deviation 4).
- *Code read:* the pipeline's five partial files and `WriteEnvelopePipeline`, `DataScopePlan`, `EntityContext`,
  `TransactionCoordinator`, `ScopedVectorRepository`, `VectorAdapterNaming`, `DirectSession`, `SourceBindings`,
  `StorageVariants`, `StorageNameParticleRegistry`, `DataService`.
- *Owner:* `Koan.Data.Core.Pipeline` (the context, its builder and the bridge).

**Public surface.** None. Internal:
- `DataOperationContext` (Koan.Data.Core.Pipeline): `Capture` (two overloads: over a subject scope, and over a binding
  already bound), `Operation`, `Bound`, `Ambient`, `Partition`, `UnitOfWork`, `Deferring`, `IsHeld`, `Uncommitted`,
  `Clock`, `Variants`, `Cancellation`, and the bound scope's members forwarded (`Bindings`, `Values`, `ReadFilter`,
  `ContainerParticles`, `PhysicalSource`, `HasLogicalValues`, `IsEmpty`).
- `CurrentDataOperation` replaces `CurrentStorageVariants`: the bridge carries the whole context.
- `StorageVariants.Variant(partition, bound)`: with bound container particles it gathers particles from them and reads
  no dimension; `StorageNameParticleRegistry.Gather(entity, bound, services)` (internal) is that gather.
- `EntityInterceptorPipeline` takes the host's `IServiceProvider` (its clock, and the services an operation asks of the
  host) in place of `AppHost.Current`.

**How the parts sit.**
- *Entry.* `GuardCore` captures the context where it bound the scope; `GuardedOperation.Scope` is the context, and
  `Activate` makes it current (restored in `DisposeAsync`). The pipeline's helpers take the context, not the binding.
  A check that runs at its own entry (preflight, scope diagnostics, the analytics compose, the TTL purge, the
  counterpart evidence callback, the instruction refusals raised before the guard) captures its own through the one
  private `Capture`.
- *Below the entry.* The held and uncommitted checks (`InScope`, `ReleaseBeforeCompletion`, the batch receipt,
  `NotifyChanged`), the insert's deferring refusal, the partition reads (`TryEnterProjection`, the counterpart read)
  and the two conditional writes' second bind read the context. The conditional writes' routing drift check stays: a
  store still reads the ambient route until D5 (deviation 2).
- *Vector.* `ScopedVectorRepository` captures a context at the top of each of its 19 operations (`Enter`), with the
  same builder, and enters the bridge with it; `CompileScope`, `RefuseInHold` and `RejectUnscoped` read it.
  `VectorEnsureCreated` captures as a schema operation, as the record plane's ensure-ready does.
- *Direct.* `GuardDirect` captures the session operation's context over the host's untyped dimensions and refuses as
  before; `RefuseWriteInHold` reads its unit of work.
- *Readers.* `SourceBindings.Find` and `VectorAdapterNaming` answer from the current operation's variants with its
  bound particles.

**Specs.** `DataOperationContextSpec` (Data core, 3): a save and a get on a host with one logical and one container
dimension read each once (naming reads none); a captured context keeps its partition, values and particles when the
ambient changes after entry; a schema operation binds no shared-row dimension while a write refuses a missing one.

**Deviations.**
1. Deferred to D4b, where contributors take typed inputs: the contributor reads still on the ambient (the TTL
   contributor's clock, `ManagedFieldDescriptor.ValueProvider()` in the pipeline's managed stamping, the vector
   facade's `CompileScope` and `DirectSession.GuardIsolationAxes`, `ReadScopeFold`), `ManagedFieldWriteScope` as
   `KeyValueStore` and `ManagedFieldJsonInjector` read it, the captured `KoanContext` frame (Q3), and R37.
2. The conditional writes' `Equals(routing, EntityContext.Current)` drift check stays, bridge-era: the store reads the
   ambient route until D5 hands it its binding. Noted on R60.
3. The OnDelete horizon's child-route resolutions (R61's `EntityInterceptorPipeline.Mutations.cs:1312`) read the
   pipeline's host services instead of `AppHost.Current`; they still resolve each child's route per call, since the
   operation's binding holds no child bindings. R61 keeps the site, with D5 as its reader.
4. Two refusal orderings move on the vector plane: the operation binds its scope at entry, so a missing scope value is
   reported before the hold refusal and before an argument-null check when both apply. The record plane already
   ordered them so.

**App-visible behaviour.** `VectorEnsureCreated` on an Entity with a required container or physical dimension now
refuses without that value, as the record plane's ensure-ready does; before, it named the container from whatever the
ambient held. Nothing else changes.

**Register.** R60 amended: the bridge is `CurrentDataOperation` and carries the context. R61: the in-pipeline site moves
off `AppHost.Current` (deviation 3).

**Proof.** build, aot-lint, core 549, Data core 1042 (3 new), InMemory, Json, Sqlite 340, SqliteVec, Dynamo hermetic, Relational 386, Web Sqlite, Cutover, DuckDb, Axes, Vector InMemory, Tenancy 107, Analytics 47, Mongo 159 and Couchbase 26 (rerun alone, R70), Redis, Cockroach, MySql, SqlServer, nine vector suites (PgVector and MongoAtlasVector rerun alone, R70; Milvus skipped), CouchDb, Postgres and Firebird (known), forge docker-free, docs, skills.

**Lines.** 17 paths changed against `16137b789`, this ledger included; the line count is in the commit's stat.

### D4b · One mechanism per grade; contributors take typed inputs read from the operation; the captured `KoanContext` frame — Done, committed (the child of `d572b0d8c`); reviewed (consultant, 2026-12-03)

**Commit:** the child of `d572b0d8c`, committed by the lead, with the D4a review edits to this ledger. Core's
`KoanContext.Capture` / `KoanContextFrame` is the core-only `0762e0842` (accepted by the consultant, already on the branch). **Lead:**
Opus session, 2026-12-03, in the main checkout, sole writer of Koan.Data.*. Rulings applied (consultant, 2026-12-03):
- trim: `DataOperationContext` no longer forwards `Bound`'s members; callers read `ctx.Bound.X`;
- P1: one mechanism per grade. Logical is a managed field, Container a name particle, Physical a routed source, each
  realized from a declared scope dimension; `ManagedFieldDescriptor.ValueProvider`, the particle contributors, the
  database route registry, `AxisMode` and `ManagedEqualityReadContributor` are deleted;
- P2, with one cut: read-filter contributors take a `ReadScopeInput` and have no `Id` or `Order`; they fold in their
  type's full name order, so the query text is deterministic. Lifecycle contributors get no `Order` (Media and Storage
  both run after commit on their own Entities; neither depends on the other). The field transform keeps its `Order`;
- P3: `IStorageGuard` is deleted;
- Q-a: the frame and `Capture()` are core-only (`0762e0842`, accepted);
- Q-b: D4b and D4c are one commit, and `AxisMode` goes;
- Q-c: the grade is the declaration; no logical-scope answer type;
- Q-d: `ManagedFieldWriteScope`'s readers are D5's (R71);
- Q-e: `CachedRepository` reading `EntityContext.Current.CacheBehavior` is D5's (R72); the bridge is not widened.

**Explore summary.**
- *Task:* data 3 and 4, contributors declare their inputs. A contributor reads what the operation captured at its
  entry, never the ambient; an isolation value comes only from a declared scope dimension.
- *Intent and expression:* `IReadFilterContributor.ReadFilter(ReadScopeInput input)`, where the input is the Entity's
  descriptor, the bound scope values, the captured `KoanContextFrame` and the operation's clock;
  `DataOperationContext.ReadScope(entity)` builds it. An axis declares `.Field(name, type)` only for a field its own
  operation sets (`.OnDelete`), and `.Reads(input => ...)` for its predicate.
- *Guarantee:* an operation's read predicate, stamped values and storage name come from one capture. A value read from
  the ambient is a scope dimension, so the plan, the cache key, Direct's refusal and the vector stamp all see it.
- *Failure boundary:* an axis that declares a field without the operation that sets it refuses at composition, with a
  message that points at scope dimensions. Everything else refuses where it did.
- *Code read:* the axis builder and expander, `DataAxis`, `DataAxisPreflight`, the particle registry, the route
  registry, `RoutedSource`, the pipeline's partial files, `DataService`, `Sequence`, `DirectSession`,
  `ScopedVectorRepository`, `EntityCachePlan`, `WebContext`, the soft-delete axis, the two GC lifecycle contributors.
- *Owner:* `Koan.Data.Core.Pipeline` (the input and the fold), `Koan.Data.Core.Axes` (the builder).

**Public surface.**
- `ReadScopeInput(EntityDescriptor Entity, IReadOnlyDictionary<string, object?>? Values, KoanContextFrame Frame,
  TimeProvider Clock)`, with `Now(Type)` for a check that runs at its own entry.
- `IReadFilterContributor.ReadFilter(ReadScopeInput input)` (was `ReadFilter(Type)`).
- `IEntityLifecycleContributor.AppliesTo(EntityDescriptor entity)` (was `AppliesTo(Type)`).
- `Axis.Field(string storageName, Type? clrType = null)` and `Axis.Reads(Func<ReadScopeInput, Filter?>)`; `Axis.Mode`
  and the field's value provider are gone.
- `ManagedFieldDescriptor(StorageName, ClrType, AppliesTo, RequiredCapability, Indexed, Priority)`: `ValueProvider`,
  `AutoReadFilter` and `Provenance` are gone. A descriptor's field is operation-sourced.
- Deleted: `AxisMode`, `IStorageNameParticleContributor` and `StorageNameParticleRegistry.Register` / `Reset`,
  `DatabaseRouteRegistry` and `DatabaseRouteDescriptor`, `ManagedEqualityReadContributor`, `IStorageGuard`,
  `DelegatingNameParticleContributor`.
- `SoftDeleteAmbient.Includes(KoanContextFrame, Type)` reads the captured frame.

**How the parts sit.**
- *One mechanism per grade.* `StorageNameParticleRegistry.Gather` returns the Container dimensions' particles only;
  `RoutedSource.Resolve` routes Physical dimensions only (the transfers' escaped-route refusal reads it); a Logical
  dimension is the managed field `__koan_<id>`. `DataAxisExpander.Register` registers an axis's field as an
  operation-sourced managed field, its predicate as a read contributor and its `OnDelete` as an operation override.
- *Reads.* The pipeline, the vector facade, `DataService`, `Sequence`, `DataAxis.Explain` and the preflight fold
  contributors through `ReadScopeFold.Ordered` with `scope.ReadScope(descriptor)` (or `ReadScopeInput.Now` at their own
  entry). `ReadScopeFold.Collect` marks a predicate over a managed field operation-sourced and any other ambient-stamped,
  so the vector push excludes the first.
- *Writes.* The pipeline stamps the bound values only; the purge-skip loop over value providers is gone; the vector
  facade stamps the bound values.
- *Web.* `WebContext.ReadFilter(frame, entityType)` is what the web contributor folds; `CurrentReadFilter` delegates.

**Specs.** The data-core axis specs follow the builder (`AxisBuilderSpec` rewritten, `DataAxisExpanderSpec` and
`ExplainSpec` over Entities with operation-sourced fields). The test kits declare scope dimensions as modules do:
`ConformanceScopeModule` and `ConformanceScope.Logical` / `Container` (record kit), `VectorConformanceShardModule`,
`SpecScopeModule` and `ScopePlans` (data core), `AxesIntegrationScopeModule`, `TenancySpecScopeModule`, and a Physical
shard module per routing spec. The moderation specs keep their non-equality contributor over an Entity property.

**Deviations.**
1. The field transform keeps `Build(Type)`: it lives in Koan.Data.Abstractions, which cannot reference
   `EntityDescriptor`.
2. No lifecycle `Order` (P2): no two lifecycles in src depend on each other's order.
3. The ambient-stamped non-equality field (a "moderation" status stamped from the ambient) cannot be expressed: P1
   deletes the value provider. Its specs read an Entity property the test sets (four connector
   `ReadFilterContributorSpec`s, the tenancy cache-exclusion and vector specs); the equality cases became Logical scope
   dimensions. `ContainerModeSpec`, `ManagedEqualityReadContributorSpec` and the Mongo counterpart's `DateTime`-kind
   case are deleted (a scope value is a string); the TTL purge-skip under a tenant-gated provider, unasserted, went with
   the loop.
4. Messages: `Sequence` names "its scope '<dimension>'"; `EntityCachePlan` names "read-scope axis '<field>' is not an
   equality key segment" for any managed field; Direct refuses whenever any scope dimension is bound (the axis-specific
   refusal went with `GuardIsolationAxes`).
5. Transfers' `AcrossDatabaseRoutes` refusal reads Physical dimensions through `RoutedSource`.
6. Two fixes the proof surfaced: `EntityContext.Clock` falls back to `TimeProvider.System` when the host registers no
   clock, as its doc says (it required one, and a check at its own entry now reads it); the boot preflight skips an
   Entity whose descriptor cannot be built, since the data module already warns once and its first use refuses.
7. A registered operation refuses while the host declares any scope dimension. The test kits' shard dimensions are
   therefore declared only by the spec that boots with them (`ConformanceShardAmbient.Declare()` and the routing specs'
   own); before D4b those shards were axes outside the plan.

**App-visible behaviour.** An axis can no longer stamp a value read from the ambient: it declares a scope dimension
instead, which the cache, the vector plane and Direct now honour. `.Field` without `.OnDelete` refuses at composition.
Read predicates fold in a stable order, so a query's text no longer depends on registration order.

**Register.** R71 and R72 added (D5). R37 is untouched: the descriptor still reads the host's `OperationOverrideRegistry`; it stays open under D4.

**Proof.** build, aot-lint, core 559, Data core 1016, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, Cutover 18, DuckDb 92, Axes 22, Vector InMemory 50, Tenancy 107, Tenancy web 16, Analytics 47, SoftDelete 16, Cache Topology 162, Cache web 22, Classification 74, Media core 625 and web 15, Storage core 77 and Local 148, Mcp conformance 180, Web WellKnown 377, Web Extensions 186; Docker: Mongo 158, Redis 21, Postgres 78, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28 (the record connectors rerun on the kit's shard fix), CouchDb and Firebird (known), nine vector suites (Milvus skipped); forge docker-free, docs, skills.

**Lines.** 108 paths changed against `d572b0d8c`, this ledger included; the line count is in the commit's stat.

### D4d · The elected default source's node is declared at boot and carries `IDataDefaultSource` — Done, committed (`35e232849`, the child of `2b67e627b`); reviewed (consultant, 2026-12-03)

**Commit:** the child of `2b67e627b`, committed by the lead. **Lead:** Opus session, 2026-12-03, in the main checkout, sole
writer of Koan.Data.*. Asked by storage's ST9 (the file catalogue, a rebuildable view in data) through the consultant;
shape accepted by the consultant, 2026-12-03, including the limit on lazily declared routes (R73).

**Explore summary.**
- *Task:* a node elsewhere depends on the host's default data source by capability, not by its id:
  `NodeDependency.OnCapability<IDataDefaultSource>(required: false)`.
- *Before:* `DataSourceNodes.Source` declared a source's node lazily, on its route's first use, with no Owner, so a
  capability lookup found nothing.
- *Owner:* `DataSourceNodes` (the declaration) and `KoanDataCoreModule.Start` (the moment: after the default route is
  hydrated, before any hosted workload binds a route).

**Public surface.** `IDataDefaultSource` (Koan.Data.Abstractions.Sources), a marker. Internal:
`DataSourceNodes.DeclareDefault(plan)`, which declares the source's node with an Owner implementing the marker through the
same route-keyed path `Source(plan)` takes, so the node a route binds on first use is that node.

**How the parts sit.** When Data is operational (a provider candidate, a configured default or a durable route record),
the data module reads the elected default route and declares its node. An inert host (no default elected) declares
none. The graph binds an Owner's capabilities when the node is declared, so the capability is visible from boot.

**Specs.** `DefaultSourceNodeSpec` (Data core, 2): the declared node carries the capability and is the node its route
answers, while another source's does not; a real `AddKoan()` host has exactly one such node from boot, and an Entity's
first save binds that node.

**Deviations.** None to the shape. The node is declared at the data module's start, the first moment the elected route
is known, rather than at service composition.

**App-visible behaviour.** The default source's node shows in the graph's facts and health from boot instead of from
its first use.

**Register.** R73 added: the capability follows the base route elected at boot only.

**Proof.** build, aot-lint, core 567, Data core 1018, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, WellKnown 377, Tenancy 107, Cutover 18, Storage core 77 and Local 148, DuckDb 92, Mongo 158, Redis 21, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28, Postgres 77/78 (the known filter flake: a table a past run left in the shared container, R70 rerun alike), CouchDb 28/29 and Firebird 23/27 known, forge docker-free 5/5, docs (0 errors), skills.

### D4e · A remove's own lifecycle context says whether it kept the row; the descriptor's `IsSoftDelete` is the type fact only (R37, R38) — Done, committed (`3b5bb8879`, the child of `35e232849`); reviewed (consultant, 2026-12-03)

**Commit:** the child of `35e232849`, committed by the lead. **Lead:** Opus session, 2026-12-03, in the main checkout, sole
writer of Koan.Data.*. Asked by the consultant (R37 holds D4 open); shape accepted by the consultant, 2026-12-03.

**Explore summary.**
- *Task:* `EntityDescriptor.IsSoftDelete` read the host's `OperationOverrideRegistry` at read time, so a static type fact
  carried host state (R37). Blob and derivation GC each asked the descriptor through a private helper (R38).
- *Owner:* the remove. `EntityInterceptorPipeline` compiles the delete override once (`_deleteOverride`), and each remove
  path already knows the override it applied: `DeleteOverrideFor(id)` for a keyed remove (null under a target-scoped
  hard delete), `_deleteOverride` for a mass remove.
- *Consumers:* `MediaDerivationGcContributor` and `StorageBlobGcContributor` (`AfterRemove`); Koan Studio's entity
  descriptor.

**Public surface.** `EntityLifecycleContext<TEntity>.RowKept`: true when a completed remove kept the row and marked it
deleted. `EntityDescriptor.IsSoftDelete` keeps only the `[SoftDelete]` trait.

**How the parts sit.** `EntityLifecyclePlan.CompleteRemove(context, rowKept)` sets the member before the `AfterRemove`
handlers run; every remove path passes what it applied (single, with outcome, conditional, batch, mass). The GC hooks
return early on `ctx.RowKept`; their private `IsSoftDelete(Type)` helpers are deleted.

**Specs.** `SoftDeleteRowKeptSpec` (SoftDelete, 1): a soft remove and a mass remove report a kept row, a hard delete of
the same `[SoftDelete]` type does not, and an entity with no override does not. `GeneratedEntityDescriptorAndPrivilegedSpec`
now asserts that a host-registered override leaves `IsSoftDelete` false.

**Deviations.** None to the shape.

**App-visible behaviour.**
- A `.HardDelete()` of a soft-delete entity now collects its blobs and media derivations: the row is gone, and the hooks
  used to skip it because the type was soft-delete.
- Koan Studio shows an entity as soft-delete only for the `[SoftDelete]` trait; a delete override a host registers
  without the trait (a test fixture such as `ArchivedAxis`) no longer shows there.

**Register.** R37 and R38 closed. R74 added (the shared Postgres fixture keeps tables across runs; test hygiene, not now). D4 closes with this slice.

**Proof.** build, aot-lint, core 567, Data core 1018, SoftDelete 17 (+1 spec), Media core 625 and web 15, Storage core 77 and Local 148, Web.Admin 37, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, WellKnown 377, Tenancy 107, Cutover 18, DuckDb 92, Mongo 158, Redis 21, Couchbase 26, Cockroach 21, SqlServer 75, MySql 28, Postgres 77/78 (R74), CouchDb 28/29 and Firebird 23/27 known, forge docker-free 5/5, docs (0 errors), skills.

### D5a · The store contract and one `CrossScopeWriteException` — Done, reviewed

**Commit:** the child of `38073c6a1`. D5 plan accepted (consultant, 2026-12-03), rulings Q1 to Q8: an internal
`IStorePath` taking the operation, with `LegacyPath` the one setter of the bridge (Q1); `ManagedFieldWriteScope` merged
into the bridge, R60 and R71 closed in D5 with one row per phase-3 family for the remaining readers (Q2);
`IDataStoreFactory` beside `IDataAdapterFactory` (Q3); the lead rewrites `CachedRepository` onto the path (Q4);
store-level conditionals only as InMemory and Json use them (Q5); OnDelete children's bindings captured at entry (Q6); a
stable `data:default` node (Q7); `IBulkWrite`, `IBulkRemove`, `IInsertOnly` dispatched by a type test made once (Q8).
Slices: D5a contract; D5b the store path (R61); D5c the primitive path (R60, R71); D5d InMemory; D5e Json and the
deletions; D5f the cache decorator (R72), the default node (R73) and storage's RS8 (the catalogue reads a container
through a bounded stream once InMemory and Json have a `Scan`).

**What changed.**
- `Koan.Data.Abstractions.Stores`: `IDataStore<TEntity,TKey>` (the five primitives), `RecordKey<TKey>`, `StoredRecord<TEntity>`,
  `ScanRequest`, `StoreProfile` (largest key, at least 72 bytes; one writer process).
- `RecordKeys.Issue` (internal) issues an identity's invariant text, or its head plus the whole SHA-256 when longer than the
  store's largest key.
- `CrossScopeWriteException` (an `InvalidOperationException`) replaces the 18 refusals built in 12 files. `DataAxis.AssertNoLeak`
  and six spec files recognise it by type, not by the text "cross-scope".

**App-visible.** A cross-scope refusal is a `CrossScopeWriteException`; its message no longer names the store, container or
identity.

**Proof.** build, aot-lint, core 567, Data core 1023 (+5), Tenancy 107, Axes 22, SoftDelete 17, WellKnown 377, Cutover 18, InMemory 59, Json 45, Sqlite 340, SqliteVec 64, Dynamo hermetic 46, Relational 386, Web Sqlite 118, DuckDb 92, Mongo 158, Redis 21, Postgres 78 (the rest of the Docker matrix stopped under the new proof policy).

### D5b · The store path — Done, awaiting review

**Commit:** `edb224351`.

**What changed.**
- `IStorePath` (internal): every store call the pipeline makes, each taking the operation; `LegacyPath` serves it over the
  existing repository. `StoreCall` carries the managed values and overrides a write needs.
- `LegacyStoreAmbient` holds one frame (operation, managed values, overrides). `ManagedFieldWriteScope` and
  `CurrentDataOperation` read it; only `LegacyPath` and `ScopedVectorRepository` set it.
- OnDelete: each child's route and storage policy are captured once when a delete enters, then reused for the
  admission and the writable check (R61). A variant with its own storage policy is refused at composition.
  If a child's policy cannot be resolved during delete planning, its guarded execution retains the earlier behavior.

**App-visible.** None.

**Proof.** Build, Data core 1023, InMemory 59, Json 45. Consultant review traced managed write values, route admissions,
restrict checks and cascade policy against the previous pipeline. All 20 cascade and storage policy review tests passed.

### D5c1 · The cache on the store path — Done, reviewed with the cache context correction

**Commit:** the child of `10a6c6bbc`. Rulings: ruling 3 of the D5 card and the four rulings on its questions (option b).

**What changed.**
- `CachedPath` (was `CachedRepository`) is an `IStorePath` decorator: it answers an identity read and keeps entries true
  after each write, and forwards every other store call. It reads `operation.Ambient?.CacheBehavior` and
  `operation.Uncommitted`, never `EntityContext` (R72 closed). A batch is tracked at `CreateBatch` and its entries
  retired in `SaveBatch`.
- `IStorePathDecorator` (internal, `Koan.Data.Core.Stores`); `CachePathDecorator` implements it. `Koan.Cache` is a
  friend of `Koan.Data.Core`.
- `DataService.CreateRepository` builds the `LegacyPath`, decorates it once and hands it to the pipeline through one
  optional constructor parameter; a pipeline built alone builds its own `LegacyPath`.
- Left for D5c2 (ruling 1b): `ApplyDecorators` and `IDataRepositoryDecorator` still serve six test seams.

**App-visible.** A `[Cacheable]` Entity regains bounded-candidate queries, native aggregates, lexical search and analytics on a
store that has them: the repository-shaped decorator implemented none of those interfaces and so hid them from the
pipeline. The cache's log category is `CachedPath`.

**Proof.** build 0 errors; Cache Topology 162; Data core 1023; SoftDelete 17; InMemory 59; Json 45 (light proof under the quota freeze)

**Consultant review correction.** The path's dynamic read-scope decision and its partition/source cache key
now take the data operation's captured values. Explicit eviction passes its captured data context to the same
formatter. The regression spec switches partitions after capturing the request and checks both the predicate
and the key. Solution build succeeded; Cache.Topology 162/162, none skipped.


### D5c2 · The primitive path, proven by InMemory — Done, reviewed

**Commit.** Child of `2251a5468`.

**Explore summary.** `Todo.Page(1, 20)` and `Todo.AllStream(ct)` run through the existing Entity surface with
the InMemory reference and an `AddKoan()` host. The Data source binding builds one primitive or legacy path over
the elected adapter. It applies store-path decorators once to the Entity facade. Cutover uses the binding's raw
path and still requires provider-bounded identity traversal. The Data path owns filter, order, page, count,
batch and managed-field policy. InMemory owns detached snapshots and dictionary operations on issued keys and
containers.

**Guarantees.** Exact pages use the complete eligible set and an identity tie-breaker. A bounded-candidate read
returns an empty result and an overflow receipt when its explicit budget is exceeded. InMemory streams order
the eligible scan before yielding, while reporting materialization. Concurrent writes through default and explicit
bindings cannot take over a row held by another scope. A path-local gate supplies no cross-binding atomic claim.

**Deviations.** The Abstractions factory takes the source name. Core keeps its internal binding. The common
`IRecordStoreFactory` owns identity and marker operations. Every addressed primitive write receives the
already-issued `RecordKey<TKey>` alongside its record. InMemory conditionals preserve query equality for
deletion and exact observed scalar values for replacement. Json must prove one physical write boundary across
its file aliases or supply native addressed conditionals in D5e. D6 owns the temporary path capability projection.

**Removed.** `InMemoryRepository`, `InMemoryFeatures`, `IDataRepositoryDecorator`,
`IDataRouteAwareRepositoryDecorator`, `ApplyDecorators` and the key-value-specific filter evaluator. Both
Json implementations still use `KeyValueStore` until D5e. Thirteen record connectors retain `LegacyPath`.
The six repository-decorator fixtures and WellKnown's pagination observer moved to the path. R60 and R71 are
closed for InMemory. R62 is closed.

**App-visible.** InMemory accepts Entity streams with exact ordering, including the implicit identity order.
Its physical containers now follow framework naming, so an explicitly named `default` partition has an issued
name distinct from an unpartitioned container. The host's maximum container count stays at 4096.

**Lines.** InMemory C# source 393 to 349. The source contains the factory, state and native dictionary operations.
The slice removes the connector's dependency on the legacy key-value implementation.

**Consolidation seen.** The numbered-page and stream coordinators both append the identity (R76).

**Proof.** Solution build `-m:2`, 0 errors. Data core 1024/1024, InMemory 62/62, Forge InMemory record 6/6,
Json 45/45, SQLite 340/340, Relational 386/386, Cutover 18/18, Cache Topology 162/162, SoftDelete 17/17,
Web Extensions 186/186, Web WellKnown 377 passed and 1 skipped, Web InMemory adapter surface 140 passed and
8 skipped, Atproto 179 passed and 1 skipped, Jobs 177 passed and 8 skipped.


### D5e · Json on the record primitives — Done

**Explore summary.** Json previously routed through `KeyValueStore`; the two existing JSON layouts
already owned serialization, markers, size limits and atomic replacement. The primitive boundary now
receives the source binding's issued base container. An unqualified individual-file template can serve
that dedicated unpartitioned container but rejects a first scoped write. This follows the D5c2 factory
ruling without parsing or issuing names in a connector.

**Guarantees.** Both layouts use the five data primitives and advertise only their implemented native
conditional, insert-only, bulk and isolation operations. Stable reads remain exact. Canonical path keys
resolve directory symlink/junction aliases, and process-wide slots share snapshots and gates across
independent live Koan hosts; each host releases ownership when disposed. Physical identity is the
addressed directory entry, so hard-link entries remain separate. This is the single-writer-process
contract; separate writer processes are outside `StoreProfile.SingleWriterProcess`. JSON remains a
scan-backed store for shared relationship predicates; only InMemory opts into the `MemoryResident`
physical fact.

**Removed.** Deleted `KeyValueStore`, `KvRecord`, the obsolete key-value write guard spec,
`JsonFeatures`, and the legacy-only filter evaluator. `QueryStreamRejectedException` remains because
the shared stream coordinator and the twelve remaining legacy record connectors still consume it.

**Lines.** Counting all lines in tracked C# files at both revisions, the two JSON layout implementations
went from 858 to 416 lines. The full JSON connector went from 1,680 to 1,283 lines (397 fewer, 24%).

**Proof.** `dotnet build Koan.sln -m:2 --no-restore`: succeeded, 0 errors, one existing XML cref warning.
Data Core 1023/1023, InMemory 62/62, Json 48/48, SQLite 340/340, Relational 386/386,
Forge Json record 6/6. Two-host and path-alias regressions exercise real Koan bindings. D5e ruling:
the factory receives a read-only binding view (`Source`, issued base container); source aliases share
the physical slot and exclusion; registry caches release on final host disposal.

### D5f · R73 stable default data dependency

A host composes its data package through `AddKoan()`. The Storage catalogue and any other node that
declares `NodeDependency.OnCapability<IDataDefaultSource>()` follow the elected physical route before
and after cutover. An inert host declares no default node. The existing physical nodes retain their
store profile and no longer carry that capability. Core owns dependency validation and graph changes
(`6baf4da47`). The Data route authority alone decides when a durable cutover is activated, and it
rebinds the node at that point.

Core proof passed 580 tests. The integrated solution build passed, with Data Core 1,023/1,023,
Cutover 18/18, and Storage Catalogue 56/56. The cutover spec checks that the graph keeps the same
capability node and gives it the newly elected physical dependency.

### D5g · R78 store names, locator and factory bodies

**Commit:** `244ccc34f`.

**Explore summary.** This is an internal connector refactor: application code keeps its existing
package-reference, `AddKoan()` and Entity surface. No new public API, configuration, decoration or
runtime prerequisite is needed. The contract is unchanged; provider validation, routing, corrective
failures, physical identity, distinctness and marker behavior stay intact until D9 moves source
responsibilities once. The JSON locator had one consumer, so it is a private nested `FileLocator`
inside the renamed individual-file store. Current JSON README, TECHNICAL and guides have no old type
references; historical records remain as authored.

**Changed.** Renamed `JsonRepository` / `JsonIndividualFilesRepository` and their files to
`JsonStore` / `JsonIndividualFilesStore`; folded `JsonIndividualFileLocator` into the latter as a
private nested type. Both factories now centralize source normalization; JSON also centralizes route
resolution. All factory contract members remain, and JSON distinctness keeps its absent-first-path
short-circuit. No public concepts were added or moved.

**Lines.** Physical line count (`len(raw_bytes.splitlines())`) over tracked `.cs` files: InMemory
350 to 353; Json 1,283 to 1,278. Factory files: InMemory 111 to 114; Json 194 to 184. The folded
locator source is 220 lines versus its 215-line baseline. R78 remains open until D9 closes the
factory responsibility half.

**Proof.** `dotnet build Koan.sln -m:2`: succeeded, 0 warnings and 0 errors. Json 48/48, InMemory
62/62, and Cutover 18/18 passed.

**Consolidation seen.** `JsonIndividualFileLocator` was a one-consumer type; its path validation and
rendering now share the owning store's private boundary. Both factory source normalizers and JSON
route-resolution setup now have one local implementation.

**Seen, not done.** D9 moves source naming, setup, probing, physical identity, distinctness, markers
and the factory interface shape to the source node; no part of that ownership move is included here.

### D9 · The data source as a full node

**Commits:** Core `e2c972891`; Data child of `e2c972891`.

**Changed.**
- Core (`e2c972891`): added host-owned `ProviderElections` reading `Koan:Providers` once per host; extended `NodeDeclaration` with `Provider`, `ProviderAliases`, `Pillar`, and `ElectionKey`; wired `AdapterGraph.MarkRequired()` so elected pillar nodes (including transitive dependencies) and shared multi-pillar nodes (`Pillar == null`, e.g. `RedisAdapter`) become required when any pillar elects them.
- Data Abstractions & Core: added `IDataSourceNodeFactory`, `DataSourceNodeDescriptor`, `DataTargetValidation`, `DataLifecycleSteps`, and `IDataTargetLifecycle`, and extended `IDataStoreBinding` with `SourceNode` and `Plan`. Deleted direct `KoanProviderPreferences` reads in `DataSourceRegistry` in favor of `ProviderElections`. Added `DataLifecyclePipeline` compiling Data §8 Validate (read-only), Provision (gated by `DataSourcePlan.Demand` and `ProvisioningGate.Allows` before invoking any family provision delegate; skipped when already `Present`), and Verify steps.
- Bindings, variants, and primitive readiness: `SourceBinding` lazily declares `Node` on activation (`Activate()` / first node read) so pure scope diagnostics (`GetScopeDiagnostics`) stay I/O-free; added `BindingNode` and `StorageVariant` child nodes with typed family `Slot<T>` (closing R68); wired `PrimitivePath.EnsureReady` and `EnsureCreated` to await source, binding, and variant node readiness; declared elected named Data sources in `KoanDataCoreModule.Start` while keeping `data:default` required.
- Connectors: implemented `IDataSourceNodeFactory` on `InMemoryAdapterFactory` and `JsonAdapterFactory`; added strictly read-only `JsonSourceProbe`; retired `JsonHealthContributor` (R22) and replaced `JsonHealthContributorSpec` with `JsonSourceNodeSpec`. Tagged `RedisAdapter.Declare` with `Provider = NodeId`. Updated `StorageCatalogueSpec.Host` to await `data:default.Ready` before asserting synchronous `StorageCatalogue.Listing`.

**Proof.** `dotnet build Koan.sln` (0 errors); `Koan.Core.Tests` 591/591 (`ProviderElectionNodeSpec`); `Koan.Tests.Data.Core` 1,033/1,033 (`DataSourceNodeLifecycleSpec` +8); `Koan.Data.Connector.InMemory.Tests` 62/62; `Koan.Data.Connector.Json.Tests` 51/51 (`JsonSourceNodeSpec`, `Pure_scope_diagnostics_do_not_create_the_store_directory`); `Koan.Data.Cutover.Tests` 18/18; `Koan.Data.Relational.Tests` 386/386; `Koan.Data.Connector.Sqlite.Tests` 340/340; `Koan.Tests.Cache.Topology` 163/163; `Koan.Storage.Catalogue.Tests` 59/59; `docs-lint.ps1` 0 errors.

### D6 · Capability binding for data; `DataCaps` deleted

**Commits:** Core `b8e682b`; Testing `455c39634`; Data child of `455c39634`.

**Changed.**
- `Koan.Core` (`b8e682b`): replaced residual `DataCaps` XML doc references in `Capability*.cs` with `VectorCaps`; `Koan.Testing` (`455c39634`): removed `DataCaps.Query.Filter` skip from `EntityConformanceSpecs.cs`.
- `Koan.Data.Abstractions`: added data §5 capability interfaces with limit/support members (`IBulkRead`, `IFastCount`, `IFastClear`, `INativeExpiry`, `IPartialWrite`, `IRevisionedWrite`, `IAtomicBatch`, `IIndexStore`); extended `IBulkWrite`, `IBulkRemove`, `IStoreGeneratedIdentity`, `IQueryRepository`, `ILexicalSearchRepository`, `IConditionalWriteRepository`, `IConditionalDeleteRepository`, `IInsertOnlyRepository`, `IMutationOutcomeRepository`, `IBatchSet` (`IsAtomic` / `ReportsItemOutcomes`); added `DataCapabilities`, `DataCapabilityIds`, `DataIsolationRequirement`, `IDataRepositoryTraits`, and `IHasDataCapabilities`; migrated `ManagedFieldDescriptor.RequiredIsolation`, `IDataClaims`, `DataClaimProfiles`, `DataClaimSet`; deleted `DataCaps`, `IBulkUpsert`, `IBulkDelete`, and `BatchExecutionCapabilities`.
- `Koan.Data.Core`: bound `DataCapabilities` once on `StorePathCapabilities` / `PrimitivePath` / `LegacyPath` and wired all §5 native and fallback paths in `PrimitivePath` and `PrimitivePath.Writes` (including `[Ttl]` `ExpiresAt` resolution into `StoredRecord`); removed `IDescribesCapabilities` and `Describe` from `EntityInterceptorPipeline` and `EntityVariantRepository`; updated `Data<TEntity, TKey>.Capabilities`, `IReadFilterContributor.RequiredIsolation`, `DataAxis*`, `QueryStreamCoordinator`, and `RelationshipQueryExecutor` to read typed `DataCapabilities` directly (closing R77).
- Connectors & externals: migrated `InMemory` (`IBulkRead`, `IFastCount`, `IFastClear`), `Json` (`IBulkRead`), `RelationalRepositoryBase` (`IDataRepositoryTraits`, deleted `RelationalFeatures`), `Npgsql`, `Sqlite`, `DuckDb`, `SqlServer`, `MySql`, `Firebird`, `Mongo`, `Couchbase`, `CouchDb`, `DynamoDb`, and `Redis`; moved the 3 isolation tokens onto `VectorCaps.Isolation` while leaving `VectorCaps` and vector `Describe` bodies intact for phase 3; updated `Web`, `Cache`, `Jobs`, `Identity.Tenancy`, `Data.AI`, `Atproto` (`Data<AtprotoSession, string>.Capabilities.ConditionalReplace`), `DevPortal`, `docs/reference/glossary.md`, and all non-vector test suites.

**Proof.** Added `CapabilityFallbackParitySpec` in `Koan.Tests.Data.Core` comparing native vs interface-hidden behavior on `InMemory` for every data §5 mechanism (`IQueryRepository`, `IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IAggregateRepository`, `IFastCount`, `IFastClear`, `INativeExpiry`, `IPartialWrite`, `IRevisionedWrite`, `IAtomicBatch`, `IIndexStore`, `IStoreGeneratedIdentity`). Full solution build (`dotnet build Koan.sln`) passed with 0 warnings/errors; docker-free suite verification passed (`Koan.Tests.Data.Core` 1,036/1,036, `Koan.Data.Connector.InMemory.Tests` 62/62, `Koan.Data.Connector.Json.Tests` 51/51, `Koan.Data.Connector.DuckDb.Tests` 92/92, `Koan.Data.Relational.Tests` 386/386, `Koan.Data.Connector.Sqlite.Tests` 339/340 + `SqliteSequenceHeadSpec` 10/10, `Koan.Data.Cutover.Tests` 18/18, `Koan.Data.SoftDelete.Tests` 17/17, `Koan.Tests.Cache.Topology` 163/163, `Koan.Tenancy.Tests` 107/107, `Koan.Web.WellKnown.Tests` 377/378, `Koan.Web.Extensions.Tests` 186/186, `Koan.Web.Auth.Atproto.Tests` 179/180, `Koan.Mcp.Conformance.Tests` 180/180, `Koan.Jobs.Tests` 177/185 sequential, `Koan.Identity.Tests` 170/170, `Koan.Storage.Catalogue.Tests` 59/59, `Koan.Data.VectorAdapterSurface.InMemory.Tests` 50/50, `Koan.Data.Connector.Dynamo.Hermetic.Tests` 46/46, `Koan.Tests.EntityLanguage` 28/28, `Koan.Testing.Tests` 25/28, `Koan.Tests.Integration.Bootstrap` 25/25, `Koan.Web.OpenApi.Tests` 23/25, `Koan.Web.AdapterSurface.{InMemory 140/148, Json 68/71, Sqlite 118/118}`); `docs-lint.ps1` passed with 0 errors; `rg -n "\b(DataCaps|IBulkUpsert|IBulkDelete|BatchExecutionCapabilities|ExecutionCapabilities)\b" src/ tests/` returned 0 matches.

### D7 · Data tools

**Commit:** child of `e9767e52c`.

**Changed.**
- `Koan.Data.Abstractions`: added `IFilterSpelling<TNode>` / `FilterField` / `FilterWalkResult<TNode>` (passing typed CLR operand values per operator/combinator), `IndexPlan` / `PlannedIndex` / `PlannedTextField` + `IIndexScopeContributor`, `IDataJsonConverterContributor`, optional `FailureMap? Failures` on `StoreProfile`, and `DataFailure.ProblemWord` / `DataFailure.FromMeaning` deriving code, commit outcome, retry, and replay dispositions from `FailureMeaning` + `DataFailureContext` (closing R8 layer side and R9).
- `Koan.Data.Core`: implemented `FilterWalker` (splitting via `FilterSplitter`, folding empty groups, splitting scalar `In`/`Nin` over `null`, converting typed operands via `FilterValueConverter`), `StoredDocumentWriter`, `StorageNameGenerator.IssueFieldName` / `IssueIndexName`, `IndexPlanBuilder` + memoized `StorageVariant.GetIndexPlan`, `DataBatching` (`Chunk`, `SliceIdentitySet`, `FanOut`), and `RevisionRetry` (`ReplaceConditional`, `RemoveConditional`, `WriteScoped`); wired `DataBatching`, `RevisionRetry`, and `FailureMap`-backed `DataFailurePolicy` translation into `PrimitivePath` and `PrimitivePath.Writes`; added `EntityJsonSerialization.CreateOptions` with ordered `IDataJsonConverterContributor` composition and deleted `Direct/JsonSettings.cs`.
- Adopters: migrated `JsonStore` and `JsonIndividualFilesStore` to `StoredDocumentWriter`; updated `CommandExtensions`, `EntityEndpointService`, `McpRpcHandler`, and `EndpointToolExecutor` to read `DataFailure.ProblemWord(conflict.Failure.Kind, conflict.Failure.DataKind)` (closing R9).

**Proof.** Added `DataToolsSpec` in `Koan.Tests.Data.Core` (+7 specs covering `FilterWalker` equality-only spelling parity against `InMemoryFilterEvaluator`, `In`/`Nin` null-split, typed enum handoff, `StoredDocumentWriter` polymorphism + managed fields, `StorageVariant.GetIndexPlan` grammar clamping + ordered scope contributors, `DataBatching` bounded ordered fan-out, `RevisionRetry` concurrent barrier race + retry recovery, `EntityJsonSerialization.CreateOptions`, and `StoreProfile.Failures` classification through `PrimitivePath`). Full `Koan.sln` build (0 warnings/errors); `Koan.Tests.Data.Core` 1,043/1,043; `Koan.Core.Tests` 591/591; `Koan.Data.Relational.Tests` 386/386; `Koan.Data.Connector.Sqlite.Tests` 340/340; `Koan.Web.WellKnown.Tests` 377/378; `Koan.Web.Extensions.Tests` 186/186; `Koan.Mcp.Conformance.Tests` 180/180; `Koan.Tests.Cache.Topology` 163/163; `Koan.Web.AdapterSurface.InMemory.Tests` 140/148; `Koan.Tenancy.Tests` 107/107; `Koan.Web.AdapterSurface.Json.Tests` 68/71; `Koan.Data.Connector.InMemory.Tests` 62/62; `Koan.Data.Connector.Json.Tests` 51/51; `Koan.Data.Cutover.Tests` 18/18; `Koan.Data.SoftDelete.Tests` 17/17; `docs-lint.ps1` 0 errors; `rg -n "new JsonSerializerOptions" src/Koan.Data.Abstractions src/Koan.Data.Core` matches only `EntityJsonSerialization.cs`.

### D8 · Mandate specs on every store (docker-free slice)

**Commits:** `Koan.Testing` (`c0818594f`); Data TestKit, suites, core perf fixes, `forge-verify.ps1`, and docs (child of `c0818594f`).

**Changed.**
- `Koan.Testing` (`c0818594f`): added protected `AdapterConformance.ResolveNode(AdapterGraph)` hook so anchor-based node graphs (such as `data:default`) resolve to the live physical source node; proved with `AnchoredProofAdapterConformance` in `Koan.Testing.Tests`; updated stale XML doc comment on `EntityConformanceSpecs`.
- `Koan.Data.AdapterSurface.TestKit`: created Data's single conformance class `DataAdapterConformance<TFixture>` deriving `AdapterConformance` with 24 Data `[Fact]` methods + 3 inherited core specs (= 27 methods per store, zero skips), folding in `AodbConformanceSpecsBase` and `UniqueIndexTenancySpecsBase` and adding `FailureClassification`, `NameLimits`, `ReadYourWrites`, capability-driven parity runs via `HideOptionalStoreCapabilities` / `BareDataStoreFactory`, and backward-compatible extensions to `CollectionSetConvergence`, `SetMembershipConvergence`, and `SortPushdownConvergence`.
- Connector test migration: replaced all 14 `*AodbConformanceSpec.cs` files with `<Adapter>Conformance.cs`, folded `PostgresUniqueIndexTenancySpec` and `MongoUniqueIndexTenancySpec`, updated `SqliteUniqueIndexTenancySpec` to keep only SQLite's legacy partition-table spec, and split Mongo's 5 schema-investigation specs into `MongoSchemaInvestigationSpec`.
- `scripts/forge-verify.ps1`: replaced file-suffix discovery and `~Aodb` filtering with base-type discovery (`DataAdapterConformance<` and `VectorAodbConformanceSpecsBase`) and exact type filtering, fixed `-Plane` selection, added `record/DuckDb` to `-DockerFree`, and added `Total` and `FailedTests` to JSON output.
- Performance fixes uncovered at 70k-row scale (`Koan.Data.Core`): replaced $O(|set|)$ linear scan in `InMemoryFilterEvaluator` with O(1) `SetMatcher` for large uniform sets, and batched single-writer scoped `UpsertMany` / `ConditionalDeleteMany` in `PrimitivePath.Writes` so `JsonStore` avoids 70,000 full-file rewrites.

**Proof.** `dotnet build Koan.sln` (0 errors); `Koan.Testing.Tests` 28/31 (3 trait skips, +`AnchoredProofAdapterConformance`); `Koan.Tests.Data.Core` filtered (`CapabilityFallbackParity|DataTools|Primitive|Filter`) 151/151 (full 1,043/1,043 passed prior to `PrimitivePath.Writes` batching edit); `SqliteUniqueIndexTenancySpec` 1/1; all 14 record stores discovered 27 conformance methods each via `--list-tests`; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Output json -NoBuild -DeadlineSeconds 900`: `Sqlite` 27/27 (`GREEN`), `InMemory` 25/27 (`RED`), `DuckDb` 23/27 (`RED`), `Json` 22/27 (`RED`); 10 container stores recorded as pending Docker in [BASELINE.md §4](BASELINE.md#4-phase-2-conformance-matrix-d8); `docs-lint.ps1` 0 errors.

### KV1 · InMemory and Json on the D9 node (2026-12-05)

**Commits:** Testing `7e4224210`; KV1 `6e8a60a95`.

**Changed.**
- `Connectors/Data/InMemory` & `Connectors/Data/Json`: finished moving both local stores onto the D9 source node, `LocalRoute.Of(..., "data")` (R18 Json), and `LocalRoute.Replace` atomic file replacement in `JsonStore` and `JsonIndividualFilesStore` (closing R65); proved `DataAdapterConformance` **27/27 GREEN** on both `InMemory` (`2.40s`) and `Json` (`4.20s`), `InMemory.Tests` **86/86**, `Json.Tests` **75/75**, and `Data.Core` **1,043/1,043**.

### KV2 · Redis rebuilt (2026-12-05)

**Commit:** child of `6e8a60a95`.

**Changed.**
- `Koan.Data.Core`: updated `PrimitivePath` so single-property `[Index(Ttl = true)]` resolves as the expiry member when `EntityDescriptor.Ttl` (`[Ttl]`) is absent, preserving `TtlPurgeService` isolation while enabling `INativeExpiry.WriteExpiring` and `WriteMany` TTL behavior for `RedisTtlSpec`.
- `Koan.Redis`: removed synchronous `Discover()` from `RedisOptionsConfigurator` (`R17`), leaving `"auto"` for the `"redis"` node at reach; updated `RedisConnectionProvider` to resolve `"auto"` lazily from `AdapterGraph`'s `"redis"` node instead of throwing in the constructor.
- `Koan.Cache.Adapter.Redis`: changed `RedisCacheStore` to inject `IRedisConnectionProvider` lazily (`Database` resolved on first use) so host startup (`Boot`) never blocks connecting synchronously to a silent listener (`RedisConformanceSpec.HostClock`).
- `Connectors/Data/Redis`: replaced `RedisRepository`, `RedisFilter`, `RedisFeatures`, and `RedisHealthContributor` (`R22`) with `RedisStore<TEntity, TKey>` implementing `IDataStore`, `IBulkRead(1000)`, `IBulkWrite(1000)`, `IBulkRemove(1000)`, `IInsertOnly`, `IRevisionedWrite` (`Condition.StringEqual`), `INativeExpiry`, and `IFastClear` (`UNLINK`), with keys-only `Scan` over `SMEMBERS`, UTC `ComparableScalarEncoding.JsonConverters()`, bounded `NameGrammar { MaxBytes = 128 }`, `StoreProfile` with `RedisAdapter.Failures` + `NodeNotReadyException` (`R8`), lazy `RedisRoute.Data`, `DeclareSource` over `RedisAdapter` (`R26`, `R33`), and zero `EntityContext.Current` / `ManagedFieldWriteScope.Current` reads; updated `RedisOptions.MaxQueryEntries` to `int?` (default `null`) and removed `RedisNodeConformance.cs` (covered by `DataAdapterConformance<RedisFixture>`).

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/Redis`: 11 files / 1,235 lines → 8 files / 1,179 lines. Remaining `LegacyPath` connector readers: `ManagedFieldWriteScope` in 12 files, `ResolveStorage` in 6 files.

**Proof.** `dotnet build Koan.sln --configuration Debug -v minimal`: 0 warnings/errors; `pwsh scripts/forge-verify.ps1 -Adapter Redis -Plane record -Tier verify -Output table -NoBuild`: **27/27 GREEN** (`14.10s`); `Koan.Data.Connector.Redis.Tests` (non-scale): **39/39** (`RedisTtlSpec` 2/2); `pwsh scripts/forge-verify.ps1 -Adapter Redis -Plane record -Tier scale -Output table -NoBuild`: **3/3 GREEN** (`173.00s`); `Koan.Cache.Adapter.Redis.Tests`: **23/24** (1 skipped, `HostClock` passing); `Koan.Communication.Connector.Redis.Tests`: **7/53** (46 skipped); `Koan.Data.VectorAdapterSurface.RedisVector.Tests`: **28/28**; `Koan.Web.AdapterSurface.Redis.Tests`: **53/71** (18 skipped); `Koan.Tests.Data.Core` (`CapabilityFallbackParitySpec|ParentCascadesAndTtlSpec`): **6/6**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output table -NoBuild`: `InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27; `pwsh scripts/docs-lint.ps1`: 0 errors.

### KV3a · DynamoDB as a node: client, route, provision (2026-12-05)

**Commit:** child of `92529fd8e`.

**Changed.**
- `Connectors/Shared/Aws/AwsRoute.cs`: extracted pure-.NET / `Koan.Core` connection grammar (`auto`, bare `http(s)` URL, `Endpoint=..;AccessKey=..;SecretKey=..;Region=..;CaCertificatePath=..`) into `Koan.Aws.Shared.AwsRoute` (safe for S3 and DynamoDB shared source-link without introducing `AWSSDK.*` dependencies in S3); deleted `DynamoDbConnection.cs`.
- `Connectors/Data/DynamoDb/Runtime/DynamoDbClients.cs`: replaced `DynamoDbClientManager` and `DynamoDbHttpClientFactory` with host-owned `BoundedMemo<AwsRoute, ClientEntry>` (`capacity: 8`) + held leases; note that the AWS SDK (`AmazonDynamoDBConfig.HttpClientFactory`) requires an `Amazon.Runtime.HttpClientFactory` subclass for SigV4 transport, so private-CA trust routes through `AwsPrivateTrust` (`RootTrust.Validation`) rather than `AdapterHttp`.
- `Connectors/Data/DynamoDb/Runtime/DynamoDbSourceProbe.cs` & `DynamoDbAdapterFactory.cs`: implemented `IDataSourceNodeFactory.DeclareSource` (stripping credentials into `CredentialResolver.Optional` `Secret` on `AdapterProfile`, exposing redacted `Placement` as `Route`) and `DynamoDbSourceProbe` (`ListTables` limit 1, `MaxErrorRetry = 0`, honoring host cancellation without wall-clock overrides); kept `DynamoDbRepository` on the legacy path pending KV3b.
- `Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs` & `Infrastructure/Constants.cs`: moved table validation/creation onto D9 `DataLifecycleSteps` (`Validate`, gated `Provision`, `Verify`) via `DataSourceNodes.Ready(..., DataLifecycleSteps, consent, ct)`; removed hardcoded 2-minute `TableActiveTimeout` so polling respects the node's own timeout on `TimeProvider` and reports `StepVerdict.CouldNot` (`AdapterReason.Unreachable`) when transitioning past deadline.
- `Connectors/Data/DynamoDb/Initialization/DynamoDbModule.cs`: deleted `DynamoDbHealthContributor` (`R22`), registered `DynamoDbClients`, and removed `Environment.GetEnvironmentVariable` / `DynamoDbEmulatorAdoption.Observe` from `Report(...)`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/DynamoDb`: 22 files / 2,210 lines → 20 files / 2,270 lines; `src/Connectors/Shared/Aws`: 2 files / 195 lines → 3 files / 342 lines.

**Proof.** `dotnet build Koan.sln --configuration Debug -v minimal`: 0 warnings/errors; `Koan.Data.Connector.Dynamo.Hermetic.Tests`: **50/50** (added node credential-stripping, malformed-route, SDK-chain fallback, and `CREATING` timeout `CouldNot` specs); `Koan.Storage.Connector.S3.Tests` (`S3EmulatorAdoptionSpec|PrivateRootTrust`): **23/23**; `DynamoDbTableReadinessSpec`: **3/3** (including `A_refused_provision_in_production_leaves_no_table`); `pwsh scripts/forge-verify.ps1 -Adapter DynamoDb -Plane record -Tier verify -Output json -NoBuild`: **25/27** (`ProbeContract`, `HostClock`, and `SecretRedaction` all pass; only KV3b's `FailureClassification` and `ScopedDeleteRace` remain); `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output table -NoBuild`: `InMemory` 27/27, `Json` 27/27, `Sqlite` 27/27, `DuckDb` 25/27; `pwsh scripts/docs-lint.ps1`: 0 errors.

### KV3b · DynamoDB store rebuilt (2026-12-05)

**Commit:** child of `31b7c3c58`.

**Changed.**
- `Connectors/Data/DynamoDb/Runtime/DynamoDbStore.cs`: implemented `DynamoDbStore<TEntity, TKey>` over the five primitives (`GetItem` consistent, `PutItem`, `DeleteItem` `ALL_OLD`, lazy `Scan` with `ExclusiveStartKey` and `#id` projection + key-populated stub hydration for `KeysOnly`, `Clear` counting batch deletes) and optional Data §5 / D9 interfaces (`IBulkRead(100)`, `IBulkWrite(25, outcomes: true)`, `IBulkRemove(25, outcomes: true)`, `IInsertOnly` via `attribute_not_exists(#id)`, `IRevisionedWrite` via `rev`, and `IDataTargetLifecycle` attaching per-container `VariantLifecycle`); delegates JSON body encoding/decoding to `StoredDocumentWriter` + `EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters())` and table naming to `IdentifierComposer.Hash` + `TrimToBytes` with zero `EntityContext.Current` or `ManagedFieldWriteScope.Current` reads.
- `Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs` & `DynamoDbItems.cs`: removed duplicate `Chunk<T>` in favor of `Koan.Data.Core.Stores.DataBatching.Chunk`, added `TimeProvider`-aware unprocessed backoff and `keysOnly` projection on `BatchGetItem`, and replaced `Fence` with `RevisionCondition(string expectedRevision)`.
- `Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs`, `DynamoDbModule.cs`, & `Constants.cs`: moved to `IDataStoreFactory` with `StoreProfile` carrying DynamoDB's `FailureMap` + `NodeNotReadyException` (`R8`), `NameGrammar { MaxBytes = 255 }` (`Constants.Naming.PartitionSeparator = '_'`), and direct `DescribeClaims`; deleted `DynamoDbRepository.cs`, `DynamoDbFilter.cs`, `DynamoDbFeatures.cs`, `DynamoDbTableNaming.cs`, `DynamoDbEntityPlan.cs`, and `DynamoDbRecord.cs`.
- `Tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit/DataAdapterConformance.cs`: updated `BareDataStore<TEntity, TKey>` (used by `HideOptionalStoreCapabilities`) to forward `IDataTargetLifecycle` (`BindingLifecycle`, `VariantLifecycle`, `ProvisionConsent`) because Data §8 target readiness/provisioning is core lifecycle infrastructure rather than an optional store capability.
- `Connectors/Data/Dynamo*.Tests`: rewrote `DynamoDbBatchAndNamingUnitSpec` against `StorageNameGenerator.Compose`, `DynamoDbStore.TableName`, and `DataBatching.Chunk`; updated `DynamoDbTableReadinessSpec`, `DynamoDbCapabilityTruthSpec`, and `DynamoDbScopedDeleteGapSpec` (atomic `ScopedDeleteRace` now proven at store).

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/DynamoDb`: 22 files / 2,210 lines (pre-KV3a) → 20 files / 2,270 lines (KV3a) → **15 files / 1,879 lines** (KV3b; 0 matches for `EntityContext.Current`, `ManagedFieldWriteScope`, `IDataAdapterFactory`, or `new JsonSerializerOptions`). Remaining `LegacyPath` connector readers: `ManagedFieldWriteScope` in 10 files, `ResolveStorage` in 5 files.

**Proof.** `dotnet build Koan.sln --configuration Debug -v minimal`: 0 warnings/errors; `Koan.Data.Connector.Dynamo.Hermetic.Tests`: **50/50**; `pwsh scripts/forge-verify.ps1 -Adapter DynamoDb -Plane record -Tier verify -Output table -NoBuild`: **27/27 GREEN** (`228.30s`); `Koan.Data.Connector.DynamoDb.Tests` (non-scale): **54 passed, 4 skipped (AI/Cache traits), 0 failed** (`3m 42s`); `pwsh scripts/forge-verify.ps1 -Adapter DynamoDb -Plane record -Tier scale -Output table -NoBuild -DeadlineSeconds 600`: **3/3 GREEN** (`524.50s`); `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output table -NoBuild`: `InMemory` **27/27 GREEN** (`5.30s`), `Json` **27/27 GREEN** (`7.20s`), `Sqlite` **27/27 GREEN** (`9.30s`), `DuckDb` 25/27 (`83.30s`); `pwsh scripts/docs-lint.ps1`: 0 errors.

### RL0 · Relational conformance class and 7-adapter baseline (2026-12-05)

**Commit:** child of `bdfb4d477`.

**Changed.**
- `tests/Suites/Data/Relational/Koan.Data.Relational.TestKit` (`Koan.Data.Relational.TestKit.csproj`, `RelationalConformanceEntities.cs`, `RelationalConformance.cs`): added the relational family conformance class `RelationalConformance<TFixture> : DataAdapterConformance<TFixture>` (registered in `Koan.sln` under `tests/Suites/Data`) with the 6 pinned relational mandate/capability specs: `SchemaValidation`, `IndexDrift`, `RelationalFailureClassification` (live PK + unique duplicate plus core `FailureMap` PK/unique/transient code checks), `Connector_assembly_holds_no_dml_text_outside_dialect` (structural scan), `HeldTransaction`, and `LexicalSearch` (`SearchIndex.Status` fail-closed check when `!caps.Lexical`).
- `scripts/forge-verify.ps1`: updated base-type discovery to recognize `RelationalConformance<` alongside `DataAdapterConformance<` and `VectorAodbConformanceSpecsBase`.
- Migrated all 7 relational test suites (`Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`) to reference `Koan.Data.Relational.TestKit` and derive `RelationalConformance<TFixture>`, moving `CockroachConformance` onto the full relational/data suite (`36` methods total).
- `docs/initiatives/adapter-convergence/BASELINE.md`: recorded section `## 5. Phase 3 relational conformance baseline (RL0)` with exact discovery counts, 7-adapter verify matrix (`174/231` passing), and every baseline failure by adapter and spec without fixing adapter/layer bugs.

**Proof.** `dotnet build Koan.sln`: 0 warnings/errors; `--list-tests`: all 7 relational stores discover **36** conformance methods (`33` verify + `3` scale); `Koan.Data.Relational.Tests`: **386/386**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild`: `InMemory` **27/27** (`2.6s`), `Json` **27/27** (`5.1s`), `Sqlite` 29/33 (`9.2s`), `DuckDb` 27/33 (`118.9s`); sequential Docker verify (`Tier!=Scale`, 33 methods each): `Cockroach` 27/33 (`16s`), `Postgres` 25/33 (`81s`), `SqlServer` 25/33 (`33s`), `MySql` 21/33 (`83s`), `Firebird` 20/33 (`96s`); `pwsh scripts/docs-lint.ps1`: 0 errors.

### RL1 · Provider type and one dialect (2026-12-05)

**Commit:** child of `8ae1800a6`.

**Changed.**
- `Koan.Data.Abstractions` (`StoreProfile.cs`): added `int? MaxParameters` so statement parameter-count limits live once on `StoreProfile` instead of on `IRelationalMappingDialect`.
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`: collapsed `ILinqSqlDialect`, `IRelationalMappingDialect`, `IRelationalStoreFeatures`, `IRelationalRepositoryDialect`, and `IRelationalFullTextDialect` into one `IRelationalDialect` contract (`IRelationalDialect.cs`, `SqlTypes.cs`) plus capability interfaces (`IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalFastCount`, `IRelationalFastClear`, `IRelationalDatabaseCreation`, `IRelationalMutationOutcome`, and `IRelationalFullText` in `Koan.Data.Relational`); deleted `MaximumIdentityTerms`, `MaximumInListMembers`, and `PrefersSetParameters`; derived `FilterSupportOf` and `DescribeClaims` in `RelationalDialectExtensions.cs`; moved raw-read fencing and parameter normalization onto `RelationalRepositoryBase` virtual hooks (`ValidateRawRead`, `NormalizeParam`).
- `docs/initiatives/adapter-convergence/specs/relational.md` §4: removed the proposed `IRelationalPartialWrite` dialect facet — relational partial updates go through `RelationalStore` / Data's `IPartialWrite` capability rather than an extra dialect interface.
- `Koan.Data.Relational.Npgsql` & all 7 relational connectors (`Postgres`, `Cockroach`, `Sqlite`, `DuckDb`, `SqlServer`, `MySql`, `Firebird`): replaced `*Features`, `*StoreFeatures`, `*Dialect`, `*FullTextDialect`, and nested `*RepositoryDialect` types (plus per-store parameter-slice constants) with partial `<Name>Provider` classes (`<Name>Provider.cs` + `<Name>Provider.Dialect.cs`) and static helpers `NpgsqlDialectHelper` / `NpgsqlFullText` in `Koan.Data.Relational.Npgsql`. `DuckDbProvider` carries a temporary `heldTransactionOverride: true` in `DescribeClaims` until `RL10` moves `HeldTransaction` directly onto `DuckDbProvider`.
- Relational tests (`Koan.Data.Relational.Tests` incl. shared `TestRelationalDialect`, connector unit/integration specs, and `Koan.Tests.Data.Core` naming/setup specs): migrated from the deleted dialect/feature interfaces and `*AdapterFactory` types onto `IRelationalDialect`, capability interfaces, and `<Name>Provider`; removed 3 obsolete `SqlFilterSetMembershipSpec` tests covering deleted `MaximumInListMembers` and `PrefersSetParameters` (`386` → `383`).

**Proof.** `dotnet build Koan.sln`: **0 Warning(s), 0 Error(s)**; `pwsh scripts/aot-lint.ps1`: **0 hits in RL1-touched files** (1 pre-existing D6 hit in `src/Koan.Data.Abstractions/Capabilities/DataCapabilities.cs:148` from `e9767e52c`, untouched by RL1); `Koan.Data.Relational.Tests`: **383/383**; `Koan.Tests.Data.Core` (`Naming|Setup`): **69/69**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild`: `InMemory` **27/27 GREEN** (`2.7s`), `Json` **27/27 GREEN** (`5.3s`), `Sqlite` **29/33** (same 4 RL0 failures), `DuckDb` **27/33** (same 6 RL0 failures); connector non-conformance unit/integration runs: `SqlitePrefixRange|SqliteReplacementArchitecture` **15/15**, `SqliteLargeIdentitySet` **2/2**, `DuckDb` (`DuckDbReplacementArchitecture|DuckDbIndexIdempotencyOnReboot|DuckDbTransactionAndFence`) **20/20**, `CockroachParticipation` **2/2**, `PostgresCapabilities` **1/1**, `SqlServerDialectAndFence` **11/11**, `MySqlClassifierAndDdlUnit` **5/5**, `FirebirdClassifierAndDdlUnit` **4/4**; sequential Docker verify (`--filter "FullyQualifiedName~Conformance.&Tier!=Scale"`, 33 methods each, **0 new failures vs RL0**): `Postgres` **25/33** (`81s`), `Cockroach` **27/33** (`15s`), `SqlServer` **25/33** (`32s`), `MySql` **21/33** (`82s`), `Firebird` **20/33** (`90s`); `pwsh scripts/docs-lint.ps1`: **0 errors**.

### RL2 · `SqlFilterSpelling` on data's walker (2026-12-05)

**Commit:** child of `74df3d8ed`.

**Changed.**
- `Koan.Data.Core` (`StorageNameGenerator.IssueFieldName`, `FilterWalker.cs`): rejected control characters in issued `FieldName`s with `NotSupportedException` (`DATA-0187`), added `Not(In)` ↔ `Nin` and `Not(Nin)` ↔ `In` direct complement lowering in `FilterWalker.WalkNode` when the complement operator is pushable, and handled `FilterValue.None` / `null` scalar booleans uniformly across `ScalarRaw`, `SetRaw`, and `BoolRaw`.
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`: added `SqlFragment`, added optional `string? rowQualifier = null` to `IRelationalJsonPaths.Read`, `RelationalDialectExtensions.QualifyColumn`/`ReadPath`, `RelationalMappingReads.ReadWithAliases`, `RelationalCollectionOrder.Term`, `RelationalEnumOrder.Read`, and `RelationalEntityPlan.ManagedPath`; replaced `SqlFilterTranslator`, `RelationalFilterSupport`, `RefuseControlCharacters`, `RowAlias`, `ConditionalUpdateUsesRowAlias`, `ConditionalDeleteUsesRowAlias`, and `QualifyConditionForWrite` with `SqlFilterSpelling : IFilterSpelling<SqlFragment>`; wired `RelationalRepositoryBase` query, count, analytics, update, and delete paths through `FilterWalker.Walk` + `SqlFilterSpelling` qualifying with `plan.QualifiedTable`; added `RelationalEntityPlan.SelectQualified(string rowQualifier)` and overloaded `RelationalColumnsBinding.RefuseOperator(..., bool comparesWithNull)`.
- `Koan.Data.Relational.Npgsql` & all 7 relational connectors (`Postgres`, `Cockroach`, `Sqlite`, `DuckDb`, `SqlServer`, `MySql`, `Firebird`): updated `Read` implementations to qualify with `rowQualifier` when supplied, dropped `koan_row.` aliasing/rewriting across `SqliteEntityPlan`, `DuckDbEntityPlan`, `SqliteDdlExecutor`, `DuckDbDdlExecutor`, `SqliteLexical`, `SqliteRepository`, `DuckDbRepository`, and `NpgsqlEntityPlan`, and updated `SqlServerProvider.StringMatch` to compare with `COLLATE Latin1_General_BIN2` for ordinal case-sensitive matching.
- Tests (`Koan.Data.Relational.Tests`, `DataToolsSpec.cs`): updated `TestRelationalDialect`, `SqlFilterNullSemanticsSpec`, `SqlFilterSetMembershipSpec`, `MappingConformanceSpec`, and `NpgsqlDocumentComparisonSpec` to exercise `FilterWalker.Walk` + `SqlFilterSpelling`, and added `Not(In)`/`Not(Nin)` lowering and control-character refusal assertions in `DataToolsSpec`.

**Proof.** `rg` sweep for `SqlFilterTranslator|RelationalFilterSupport|RefuseControlCharacters|QualifyConditionForWrite|RowAlias|ConditionalUpdateUsesRowAlias|ConditionalDeleteUsesRowAlias|koan_row\.` across `src/` and `tests/Suites/Data/Relational/`: 0 code matches; `dotnet build Koan.sln --no-restore`: **0 Warning(s), 0 Error(s)**; `Koan.Data.Relational.Tests`: **383/383**; `Koan.Tests.Data.Core` (`DataToolsSpec`): **7/7**; `Koan.Data.Connector.Sqlite.Tests` (`DictionaryPathFilterAndColumnsInvestigateSpec|SqliteLexical`): **20/20**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild`: `InMemory` **27/27 GREEN** (`2.7s`), `Json` **27/27 GREEN** (`5.1s`), `Sqlite` **29/33** (same 4 RL0 failures, `8.7s`), `DuckDb` **27/33** (same 6 RL0 failures, `114.9s`); sequential Docker verify (`--filter "FullyQualifiedName~Conformance.&Tier!=Scale"`, 33 methods each, **0 new failures vs RL1**): `Postgres` **25/33** (`81s`), `Cockroach` **27/33** (`15s`), `SqlServer` **26/33** (`31s` — `FilterConvergence_matches_reference_evaluator` now **GREEN**), `MySql` **21/33** (`82s`), `Firebird` **20/33** (`91s`); `pwsh scripts/docs-lint.ps1`: **0 errors**.

### RL3 · Schema at one depth: `IRelationalDdl.Describe`, `SchemaValidation` (2026-12-05)

**Commit:** child of `2fe0e00b0`.

**Changed.**
- `Koan.Data.Relational.Abstractions`: added `IRelationalDdl` (`Describe(DbConnection, RelationalTableDefinition, DbTransaction?, CancellationToken)`, `CreateTable(RelationalTableDefinition)`, `AddColumn(RelationalTableDefinition, RelationalColumnDefinition)`), added `IRelationalJsonPaths.StampsProjections => false`, removed `ColumnMatches` and `DescribeCatalog` from `IRelationalDdlExecutor`, and updated XML doc comments and technical notes (`TECHNICAL.md`, `README.md`).
- `Koan.Data.Relational`: added `RelationalProjectionStamp` (`koan-gen:` SHA-256 stamp), updated `RelationalSchemaOrchestrator` (`Validate` and `Matches`) to inspect every ownership through the single `Describe` and compare at one depth (`FamilyOf` on `StoreType`, key collation tokens from `StoreType`, non-nullable identity keys, store generation when `expected.IsGenerated`, and projection flag + stamp), made `ValidateDeclaredMapping()` and `CreateSchemaMismatchException` private layer rules in `RelationalRepositoryBase`, and renamed `DescribeCatalog` to `Describe` across `RelationalRepositoryBase` and `RelationalRepositoryBase.Schema`.
- `Koan.Data.Relational.Npgsql` & all 7 relational providers (`Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`): implemented `IRelationalDdl` on `<Name>Provider` (`<Name>Provider.Ddl.cs` + `NpgsqlDdl.cs`), moved/fixed `FamilyOf` on all providers (`MySqlProvider.ClassifyFamily` including unsigned ints and `tinyint(1)`/`bit(1)`; `SqlServerProvider` inferred computed column `StoreType` + leading-token `FamilyOf`; `NpgsqlDialectHelper.FamilyOf` SQL aliases), delegated `*DdlExecutor` `Describe`/`Create`/`AddColumn` to `IRelationalDdl`, removed presence-only `Describe`, `DescribeCatalog`, `ColumnMatches`, `DatabaseUnreachable`, and `Sqlite`/`DuckDb` `Validate` + `ValidateDeclaredMapping` overrides, and removed duplicated MySQL/Firebird/DuckDB/SQLite DDL code.
- Tests (`Koan.Data.Relational.Tests` and `DuckDbLegacyMappingSpec`): gave `TestRelationalDialect` real `StoreType`/`FamilyOf`, added `StampsProjections` to `TestJsonRelationalDialect`, migrated `RelationalOwnershipSpec` (adding nullable-PK and key-collation `FamilyOf` assertions), `RelationalForeignOwnershipSpec`, and `MappingConformanceSpec` off `ColumnMatches`/`DescribeCatalog`, and aligned `DuckDbLegacyMappingSpec` JSON column declarations (`TEXT` → `JSON`) with `DuckDbProvider.StoreType`.

**Proof.** `rg "\bColumnMatches\b|\bDescribeCatalog\b|\bDatabaseUnreachable\b" src tests/Suites/Data/Relational`: 0 matches; `dotnet build Koan.sln --no-restore`: **0 Warning(s), 0 Error(s)**; `Koan.Data.Relational.Tests`: **384/384**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild`: `InMemory` **27/27 GREEN** (`4.3s`), `Json` **27/27 GREEN** (`6.9s`), `Sqlite` **30/33** (`12.1s`, `SchemaValidation` **GREEN**), `DuckDb` **28/33** (`136.7s`, `SchemaValidation` **GREEN**); Docker-free legacy/Columns/unit specs: `Sqlite` 49/49, `DuckDb` 7/7, `MySql` unit 5/5, `Firebird` unit 4/4, `SqlServer` unit 11/11; sequential Docker verify (`--filter "FullyQualifiedName~Conformance.&Tier!=Scale"`, 33 methods each, **SchemaValidation GREEN on all 7 relational stores**): `Postgres` **26/33** (`84s`, + brownfield/legacy 7/7), `Cockroach` **28/33** (`15s`, + brownfield/legacy 7/7), `SqlServer` **27/33** (`30s`, + brownfield/legacy 7/7), `MySql` **21/33** (`82s`, + projection-drift/brownfield/legacy 9/9), `Firebird` **21/33** (`95s`, brownfield/legacy 4/7 with the 3 known R57 baseline failures in [BASELINE.md §4](BASELINE.md#4-phase-2-conformance-matrix-d8)); `pwsh scripts/docs-lint.ps1`: **0 errors**.

### RL4 · Indexes from the variant's plan; `RelationalStampStore` drift stamps & lexical DDL (2026-12-06)

**Commit:** child of `955795230`.

**Changed.**
- `Koan.Data.Core`: extended `StorageNameGenerator.IssueIndexName` (`partitioned`, `scopeLeading`) and `StorageNameGenerator.IssueLexicalIndexName`, and threaded `partitioned` from `StorageVariants` through `IndexPlanBuilder.Build`.
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`: added `CreateIndex`/`DropIndex` to `IRelationalDdl`, `Indexes` to `RelationalTableShape` (`RelationalIndexState`), `DepthExceeded`/`UnpartitionedName`/`IssuedName`/`MappingName` to `RelationalIndexDefinition`, `Partitioned` to `RelationalSchemaPolicy`, `ReadStamps`/`WriteStamp` and `replace` parameters on `IRelationalDdlExecutor`; added `RelationalStampStore` owning the shared `__koan_store` store-marker and `idx:`/`lex:` fingerprint stamps; updated `RelationalSchemaOrchestrator` (`Plan`, `ValidateCore`, `EnsureCreated`, `EffectiveSchemaPolicy`) to issue index/lexical names via `StorageNameGenerator`, validate `IRelationalJsonPaths.MaxDepth`, detect drift by stamp, and drop/recreate drifted indexes or lexical structures in one step when the DDL gate allows; deleted `RelationalIndexNames`.
- `Koan.Data.Relational.Npgsql` & all 7 relational providers (`Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`): implemented `CreateIndex`/`DropIndex` and `Describe` index discovery on `IRelationalDdl`, switched executors/inspectors/store-markers onto `RelationalStampStore` and `IRelationalDdl`, deleted `NpgsqlIndexNames`, DuckDB's index-SQL tokenizer and `*ForTest` hooks, and MySQL's duplicated 64-byte index/lexical limit constants (closing R55).
- Tests (`Koan.Data.Relational.Tests`, `Koan.Data.Relational.TestKit`, connector specs) & docs: replaced `RelationalIndexNamesSpec`/`NpgsqlIndexNamesSpec` with `IndexNameLimitsSpec`, expanded `RelationalOwnershipSpec` for stamp drift and `MaxDepth`, updated `DuckDbIdempotentProvisioningSpec`/`DuckDbIndexIdempotencyOnRebootSpec`/`SqliteMappedIndexSpec`/`MySqlClassifierAndDdlUnitSpec`/`FirebirdClassifierAndDdlUnitSpec`, implemented `DropReportedIndex` in `CockroachConformance`/`FirebirdConformance`, moved `RelationalConformance`'s drift probe entities to file-local `[DataSource("rel-drift")]` (`Name = "IX_RelDrift_Code"`, routing `Production` to `DdlPolicy=Validate` so embedded stores close DDL while allowing read-only schema validation), and updated `Abstractions`/`Relational`/`Postgres` `TECHNICAL.md`.

**Proof.** `git grep "RelationalIndexNames|NpgsqlIndexNames|EnsureIndexForTest|EquivalentForTest|TokenizeIndexSql"` across `src/` and `tests/`: 0 matches; `dotnet build Koan.sln --no-restore`: **0 Warning(s), 0 Error(s)**; `Koan.Data.Relational.Tests`: **377/377**; `Koan.Tests.Data.Core` (`NameLimits|DataToolsSpec`): **10/10**; `Cutover` (`StoreMarker|ColumnsSourceCutoverSpec`): **4/4**; `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild`: `InMemory` **27/27 GREEN** (`3.2s`), `Json` **27/27 GREEN** (`7.3s`), `Sqlite` **31/33** (`15.7s`, `IndexDrift` **GREEN**), `DuckDb` **29/33** (`218.6s`, `IndexDrift` **GREEN**); sequential Docker `forge-verify -Plane record -Tier verify -Output json -NoBuild` (`188/231` vs RL3 `181/231`): `Postgres` **27/33** (`122.9s`, `IndexDrift` **GREEN**), `Cockroach` **30/33** (`32.9s`, `IndexDrift` + `UniqueIndexTenancy` **GREEN**), `SqlServer` **28/33** (`48.0s`, `IndexDrift` **GREEN**), `MySql` **21/33** (`118.6s` — Host 1/2a/2b/3 creation, `Degraded`, `SchemaMismatchException`, drop+recreate, and `Healthy` all pass; final duplicate-save assertion waits on RL6 dialect upsert), `Firebird` **22/33** (`113.4s`, `IndexDrift` **GREEN**); targeted connector specs: `Sqlite` 28/28, `DuckDb` 5/5 (`1m38s`), `Postgres` 18/18 (`37s`), `CockroachMappedIndexSpec` 1/1 (`2s`), `SqlServerMappedIndexSpec` 3/3 (`6s`), `MySqlMappedIndexSpec` 2/2 (`4s`) + unit 5/5, `Firebird` unit 4/4; `pwsh scripts/docs-lint.ps1`: **0 errors**.

### RL5 · Inspector paging and `SqlLiteral` (2026-12-06)

**Commit:** child of `880bb9076`.

**Changed.**
- `Koan.Data.Relational` (`SqlLiteral.cs`, `Mapping/RelationalJsonPath.cs`, `Mapping/RelationalEnumOrder.cs`, `SourceIntegration/RelationalInspector.cs`): added `SqlLiteral` (`Quote` and `Unicode`) as the single helper for non-parameter SQL string literals (with `RelationalJsonPath.SqlLiteral` delegating to `SqlLiteral.Quote`), updated `RelationalEnumOrder` off inline quote doubling, and added `RelationalInspector` in `SourceIntegration` owning container take-one-more paging with continuation, descriptor trait/operation projection, schema shape inspection (`SelectShape`), and bounded sampling through `RelationalNeutralReader`.
- `Koan.Data.Relational.Npgsql` & all 7 relational providers (`Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`): migrated all seven `*Inspector` classes onto `RelationalInspector` (passing `IRelationalDialect` from `<Name>Provider.CreateSource`) so each adapter supplies only its connection opener, `CatalogQuery`, and `Resolve` lookup; deleted all seven take-one-more paging loops, continuation parsers, descriptor helpers, and private quote helpers; replaced every remaining hand-built SQL string literal (DuckDB `nextval` sequence literal, DuckDB Parquet `COPY ... TO`, Npgsql `regconfig` & path literal, SQLite FTS5 `content`/`tokenize`, MySQL `COMMENT` stamp literal, and SQL Server `DB_ID`/`SCHEMA_ID`/`EXEC`/`OBJECT_ID`/`sys.indexes` literals, deleting `SqlServerProvider.Ddl`/`SqlServerDdlExecutor` private `Literal` helpers).
- Tests & docs (`Koan.Data.Relational.Tests`, `src/Koan.Data.Relational/TECHNICAL.md`): added `SqlLiteralSpec` and `RelationalInspectorSpec` (`+10` specs), made `TestRelationalDialect.Quote`/`Select` virtual, and updated `Koan.Data.Relational/TECHNICAL.md` for `SqlLiteral` and `RelationalInspector`.

**Proof.** `rg` sweep for `StorageContainerPageCompletion|more \? \(offset|private static string Literal` across relational `src/` finds `StorageContainerPageCompletion` only in `RelationalInspector.cs` (`0` private `Literal` helpers); `dotnet build Koan.sln -p:NuGetAudit=false --no-restore`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (exit 0); `Koan.Data.Relational.Tests`: **387/387**; `Koan.Tests.Data.Core` (`SourceIntegrationSpec`): **24/24**; `Koan.Data.Connector.Sqlite.Tests` non-conformance: **332/332** (incl. `SqliteSourceIntegrationSpec`, `SqliteStoreMarkerSpec`, `SqliteLexical` 16/16); `Koan.Data.Connector.DuckDb.Tests` (`DuckDbSourceIntegrationSpec|DuckDbInsertOnlySpec|DuckDbIndexIdempotencyOnRebootSpec|DuckDbLegacyMappingSpec|DuckDbAnalyticsProjectionSinkSpec`): **14/14**; Docker targeted specs: `Postgres` (`PostgresSourceIntegrationSpec|PostgresStoreMarkerSpec` **4/4**, `PostgresLexicalSearchSpec|Dictionary` **12/12**), `CockroachSourceIntegrationSpec` **1/1**, `SqlServer` (`SqlServerSourceIntegrationSpec|SqlServerDdl|SqlServerDialect` **12/12**), `MySql` (`MySqlProjectionDriftSpec` **2/2** + unit **5/5**), `Firebird` unit **4/4**; `pwsh -NoProfile -File scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -NoBuild`: `InMemory` **27/27 GREEN**, `Json` **27/27 GREEN**, `Sqlite` **31/33** (same 2 pre-RL6 DML/FailureMap failures), `DuckDb` **29/33** (same 4 pre-RL6+ failures); `forge-verify.ps1 -DockerFree -Plane vector -Tier verify -NoBuild`: `InMemory` **28/28 GREEN**, `SqliteVec` **28/28 GREEN**; `pwsh -NoProfile -File scripts/docs-lint.ps1`: **0 errors**; `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure`: passed.

### RL6 · `RelationalStore`, statement compiler and slots, on SQLite (2026-12-06)

**Commits:** Core (`01b766cc2`: `ICapabilitySource` + `CapabilityBinding.Build`, and `RegistrySourceGenerator` `[StoredValue]` enum-code emission); Data/Relational/SQLite (`3a2032ade`).

**Changed.**
- `Koan.Core` (`01b766cc2`): added `ICapabilitySource` and `CapabilityBinding.Build(primary, configure)` so a single sealed family store (`RelationalStore`) exposes only the Data §5 capability interfaces backed by its provider — keeping dispatch 100% interface-based with zero `Supports*` flags and zero combinatorial wrapper types. Added `[StoredValue]` enum code emission in `RegistrySourceGenerator` (`HasStoredEnumCode` gated) for R52.
- `Koan.Data.Abstractions` & `Koan.Data.Core` (flagged for consultant review per RL6):
  - Marked `RowConverterAttribute` (R51) and `StoredAttribute` (R52) as `IEntityDeclaration` and folded them into `EntityPolicy.RowConverter` and `EntityMember.Stored` (moving reflective readers in `DataService`, `RelationalRepositoryBase.Schema`, `RelationalColumnsMapping`, and `RelationalStoredCodecs`).
  - Added `ContainerName`-explicit store contracts (`IStoreQuery`, `IBoundedStoreQuery`, `IRawStoreQuery`, `IStoreAggregate`, `ILexicalStore`, `IStoreInstructionExecutor`, `IStoreAnalyticsComposer`) plus container-explicit `IStoreGeneratedIdentity.IdentityIsStoreGenerated(ContainerName, CancellationToken)` so `PrimitivePath.Enter` stays `null` (zero `AsyncLocal` on the primitive path).
  - Added `ColumnsLayout` and `SchemaInvestigation` to `StoreProfile` (data §5 layout/store facts) so `PrimitivePath` and `RelationalStore` carry zero dependency on legacy `IDataRepositoryTraits`; wired `PrimitivePath` through `CapabilityBinding.Of(store)`.
  - Added non-node-activating `IDataStoreBinding.Slot<T>(Func<T>)` on `SourceBinding` so constructing `RelationalStore` during pure boot diagnostics (`DataAxisPreflight` / `GetScopeDiagnostics`) never eagerly declares a source node (DATA-0183 / D9 invariant).
- `Koan.Data.Relational`: added sealed `RelationalStore<TEntity, TKey>` (implementing `ICapabilitySource` with private `FastCountFacet`, `FastClearFacet`, `PartialWriteFacet`, and `LexicalFacet`), `RelationalBindingPlan`, `RelationalRoutePlan` + `RelationalStatementCompiler` (with `BoundedMemo` guard/patch memos), `RelationalBulkWriter`, and `RelationalGuardedWrite` (explicit `Filter? guard` separate from `record.Managed` write stamps so unscoped overrides such as soft delete stamp cleanly while scoped mutations enforce `CrossScopeWriteException`); generalized `IRelationalFullText` onto `RelationalFullTextTarget`; deleted `RelationalPlanCache`. Note: `RelationalStoreOperations` is the RL6→RL7 transport hook struct removed when `IRelationalConnector` lands in RL7.
- `Connectors/Data/Sqlite`: moved `SqliteProvider` onto `IDataStoreFactory` with SQLite's `FailureMap` (codes `1555`, `2067`, `5`, `6`, `14`), `StoreProfile(maxParameters: 32_766, singleWriterProcess: true, columnsLayout: true, schemaInvestigation: true)`, and `RelationalStore<TEntity, TKey>`; deleted `SqliteRepository.cs`, `SqliteEntityPlan.cs`, and `SqliteFailureClassifier.cs`. Updated `scripts/aot-verify.ps1`, `tests/Fixtures/AotRelational/Program.cs`, `DataAdapterConformance.MandateSpecs.cs` (`capabilities.Primitive && !capabilities.BoundedPaging`), and SQLite/Relational/Core specs (`EntityDescriptorStoredAndConverterFoldSpec`, `RelationalStoreStatementAndWriteSpec`).

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/Sqlite`: 3,018 (baseline) → **2,270** (16 files; RL7 deletes `SqliteConnections`, `SqliteRoute`, `SqliteHealthContributor`, and options path resolution toward the ≈480 target).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards**; `Koan.Core.Tests`: **597/597**; `Koan.Data.Relational.Tests`: **391/391**; `Koan.Data.Connector.Sqlite.Tests` (non-scale): **365/365**; `forge-verify -Adapter Sqlite -Plane record -Tier verify`: **33/33 GREEN** (`10.5s`); `forge-verify -Adapter Sqlite -Plane record -Tier scale`: **3/3 GREEN** (`17.4s`); `forge-verify -DockerFree -Plane record -Tier verify`: `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` 29/33; `Koan.Web.AdapterSurface.Sqlite.Tests`: **118/118**; `Koan.Identity.Sqlite.Tests`: **29/29**; `Koan.Jobs.Adapter.Sqlite.Tests`: **142/142**; `Koan.Data.Axes.Integration.Tests`: **22/22**; `Koan.Data.Cutover.Tests`: **18/18**; `Koan.Tenancy.Tests`: **107/107**; `Koan.Data.SoftDelete.Tests`: **17/17**; `Koan.Data.Analytics.Tests`: **47/47**; `Koan.Tests.Cache.Topology`: **163/163**; `Koan.Tests.Data.Core`: **1,046/1,047** full + **13/13** targeted (`DataSourceNodeLifecycleSpec` + `CapabilityFallbackParitySpec` + `EntityDescriptorStoredAndConverterFoldSpec`) after `IDataStoreBinding.Slot<T>` fix; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### AI14 · Embedding declarations (R47) & Auth A9 · Atproto node dependency (2026-12-06)

**Commits:** `AI14` Data/AI `d3e5d7cde` + Core `2b6d22cb7`; `Auth A9` `ce18fc2f1`.

**Changed.**
- `AI14` (R47, [LEDGER-ai.md](LEDGER-ai.md)): marked `EmbeddingAttribute` (`IEntityTraitAttribute` → `EntityTraitKind.Embedded`, inherited by `EmbedAttribute`) and `EmbeddingIgnoreAttribute` (`IEmbeddingIgnoreAttribute : IEntityDeclaration`), folded `EmbeddingIgnored` in `EntityMember.FoldFlags`, and deleted all R47 name-based matching from `EntityDescriptor.Reflect` and `RegistrySourceGenerator`.
- `Auth A9` ([LEDGER-auth.md](LEDGER-auth.md)): added `AuthProviderDefinition.Dependencies`, wired `NodeDependency.OnCapability<IDataDefaultSource>()` onto `auth:atproto` when eligible, deleted `AtprotoAuthModule.Start`'s start-time throw, and returned `AdapterReason.MissingDependency` (`untilChanged: true`) from `AtprotoProtocol.Ready` when `AtprotoSession`'s bound store lacks `ConditionalReplace` so the host starts cleanly and `/health/ready` stays healthy.
- Phase 2 closeout audit confirmed: D1–D9, R46, R75, AI14 (R47), and Auth A9 are all closed; R65 closed in KV1; R78 (`IRecordStoreFactory` slimming) remains tracked for Phase 3/5 once the 9 remaining legacy record connectors migrate.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards**; `Koan.Core.Tests`: **597/597**; `Koan.Tests.Data.Core` (`EntityDescriptor`): **29/29**; `Koan.Data.AI.Tests`: **117/117**; `Koan.Tests.AI.Unit`: **456/456**; `Koan.Web.Auth.Tests`: **256/256**; `Koan.Web.Auth.Integration.Tests`: **71/71**; `Koan.Identity.Logins.Tests`: **14/14**; `Koan.Web.Auth.Atproto.Tests`: **180/181** (1 opt-in live skip, incl. `StoreDependency`); `scripts/docs-lint.ps1`: **0 errors**; `scripts/skills-verify.ps1 -Structure`: passed.

### RL7 · Connection, units of work and the source node, on SQLite (2026-12-06)

**Commit:** child of `f5091547e`.

**Changed.**
- `Koan.Data.Relational.Abstractions`: added `IRelationalConnector` (`ConnectionUse` `{ Shared, Dedicated, ReadOnly }`, `RelationalRoute` with `PreserveHeader`, `Open`, `OnOpen`, default `BeginTransaction`); added default `ReadOnlyEnd`/`ReadOnlyRequiresTransaction` on `IRelationalDialect` and default `IRelationalHoldLock.Release`.
- `Koan.Data.Relational`: added `RelationalTransactionManager` (ambient `AsyncLocal` unit flow, per-store hold turn queue, hold-lock `Acquire`/`Release`, bounded host-`TimeProvider` `RetrySchedule` retry on begin, hold-lock, and commit only — never retrying unit body failures), `RelationalReadOnlySession` (joins held units safely via `ReadOnlyBegin`/`ReadOnlyEnd` or savepoints; opens unpooled `Dedicated` outside holds), `RelationalProbe` (`IAdapterProbe` checking local file/ancestor directories without touching disk and probing live targets over `ConnectionUse.ReadOnly` with `FailureMap` classification and `Redactor.DeIdentify`), and `RelationalStoreContext`; deleted `RelationalStoreOperations` and wired `RelationalStore`, `RelationalModule`, and `TECHNICAL.md` onto the connector/manager/read-only-session primitives.
- `Koan.Data.Core` (`DataService.GetRepositoryWithoutActivating`, `Data.Schema.InvestigateSchema`): resolved non-activating repository binding for `Schema.Investigate()` so read-only catalog inspection never activates background source provisioning (DATA-0183 ruling Q4).
- `Connectors/Data/Sqlite`: added published `SqliteConnector` (per-route normalized connection strings and shared-memory `LocalRoute` keeper leases held in Core's `RouteHolder<RouteState>`, connection posture PRAGMAs, `OnOpen` hooks published for `SqliteVec`, and `LocalRoute.Of` anchoring for R18); implemented `IDataSourceNodeFactory.DeclareSource` on `SqliteProvider` (with `RelationalProbe`, Validate/Provision/Verify tiers passing non-creating `External`/`ReadOnly`/`NoDdl`/`Validate` sources through to relational schema inspection while preserving `Directory`/`Unreachable` fault checks, and `StepVerdict.FineWith` reporting observed posture and journal mode); mapped `NodeNotReadyException` in `SqliteProvider.Dialect.FailureMapping`; wired `SqliteDdlExecutor`, `SqliteInspector`, `SqliteConnectionFactory`, `SqliteModule`, and `TECHNICAL.md` onto `SqliteConnector` and `RelationalTransactionManager`; deleted `SqliteConnections.cs`, `SqliteRoute.cs`, and `SqliteHealthContributor.cs` (closing R22 and R26 for SQLite).
- Tests (`Koan.Data.Relational.Tests` and `Koan.Data.Connector.Sqlite.Tests`): migrated `RelationalStoreStatementAndWriteSpec` onto `RelationalStoreContext`; added `RelationalConnectorAndTransactionSpec`; added `PointUnreachable` override in `SqliteConformance`; updated `SqlitePostureSpec` to verify observed posture on SQLite's D9 source node; deleted `SqliteHealthContributorSpec.cs` and added `SqliteSourceNodeSpec.cs`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/Sqlite`: 2,270 (16 files at RL6) → **1,974** (14 files; baseline 3,018).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,864 source files; `Koan.Data.Relational.Tests`: **395/395**; `Koan.Data.Connector.Sqlite.Tests` non-scale: **363/364** + `SqliteSequenceHeadSpec` rerun **10/10** (`1s 998ms` vs `2s` Windows timer jitter; targeted **55/55** incl. all 36 `SqliteConformance` + `ProbeContract`/`SecretRedaction`/`HostClock`, `SqliteSourceNodeSpec` 8/8, `SqlitePostureSpec` 8/8, `SqliteColumnsRefusalSpec` 2/2, `SqliteSchemaInvestigationSpec` 1/1); `forge-verify -Adapter Sqlite -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`18.6s`); `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: `InMemory` **27/27 GREEN**, `Json` **27/27 GREEN**, `Sqlite` **33/33 GREEN**, `DuckDb` 29/33; `Koan.Tests.MultiNodeContention`: **7/7**; `Koan.Identity.Sqlite.Tests`: **29/29**; `Koan.Data.VectorAdapterSurface.SqliteVec.Tests`: **64/64**; `Koan.Tests.Data.Core` targeted **25/25** (`DataSourceNodeLifecycle` 8/8, `SchemaInvestigation` 7/7, `DataToolsSpec` 7/7, `CapabilityFallbackParitySpec` 3/3); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL8 · Npgsql sub-layer and PostgreSQL (2026-12-06)

**Commit:** child of `91db5d492`.

**Changed.**
- `Koan.Data.Relational`: updated `RelationalProbe` with a `Func<string, RelationalRoute>` overload (letting server connectors resolve maintenance routes for both configured and `"auto"` targets) and non-throwing `OperationCanceledException` handling (`AdapterReason.Unreachable` for `HostClock`); updated `RelationalReadOnlySession` (`unit is { }`) so both atomic commits and held transactions share read-only session fences.
- `Koan.Data.Core`: updated `TablesAtBoot.Make` to probe the holding default source node once before iterating discovered roots and short-circuit with one redacted warning when unreachable (preventing multi-entity 15 s boot stalls on `AdapterConformance.Boot`), and gated `KoanDataCoreModule.EnsureOutboxBootReady` on `TablesAtBoot.Make`.
- `Koan.Data.Relational.Npgsql`: added `NpgsqlConnector` (published `IRelationalConnector` owning pooled `NpgsqlDataSource` per normalized route via Core's `RouteHolder<RouteState>`, `Shared`/`Dedicated`/`ReadOnly` opens, `OnOpen` initializers shared with CockroachDB & PgVector, `Quote`, `ResolveUnitKey`, `DisplayRoute`, `ExtractPassword`, `MaintenanceConnectionString`, and `ProbeMaintenance`), `NpgsqlAdvisoryLock`, and `NpgsqlXmaxOutcome`; extended `NpgsqlDialectHelper` with `Failures` `FailureMap` (excluding `PostgresException` subclasses from the fallback `NpgsqlException` unreachable rule), `DateTimeOffset[]` array binding in `CanBind`/`TypedArray` (`UTC`), `JsonParameterExpression`, `PatchFromExcluded`, and `DatabaseExists`; migrated `NpgsqlDdlExecutor` onto `NpgsqlConnector`/`RelationalRoute`/`RelationalTransactionManager` (`IAsyncDisposable`) and `NpgsqlFullText` onto `RelationalFullTextTarget`; deleted `NpgsqlRepository.cs`, `NpgsqlRepositoryOptions.cs`, `NpgsqlEntityPlan.cs`, and `PostgresFailureClassifier.cs`.
- `Connectors/Data/Postgres`: moved `PostgresProvider` onto `IDataStoreFactory` (`RelationalStore<TEntity, TKey>`), `IDataSourceNodeFactory.DeclareSource` (maintenance-DB `RelationalProbe`, Validate/Provision/Verify lifecycle), and `RelationalTransactionManager`; removed `Discover()` from `PostgresOptionsConfigurator` (R17), delegated `PostgresDiscoveryAdapter.Probe` to `NpgsqlConnector.ProbeMaintenance` (R31), wired `PostgresInspector`/`PostgresConnectionFactory`/`PostgresModule` onto `NpgsqlConnector`, and deleted `PostgresHealthContributor.cs` (R22).
- `Connectors/Data/Cockroach` (compile bridge ahead of RL9 D9): migrated `CockroachProvider`, `CockroachProvider.Dialect`, `CockroachModule`, and `CockroachParticipationSpec` onto `RelationalStore`/`NpgsqlConnector`/`IDataStoreFactory`.
- Tests (`Koan.Data.Relational.Tests`, `Koan.Core.Probe.Tests`, `Koan.Data.Connector.Postgres.Tests`): removed Postgres from `Koan.Core.Probe.Tests` (R21); migrated `NpgsqlWriteCapabilitiesSpec` onto `RelationalStore`; isolated `PostgresColumnsFilterConvergenceSpec` and `PostgresFilterConvergenceSpec` per-test schemas (closing R74); updated `PostgresStoreMarkerSpec` to `IDataStoreFactory`; added `PostgresSourceNodeSpec`.

**Lines.** Tracked `.cs` lines: `src/Koan.Data.Relational.Npgsql` 11 files / 1,271 lines → **10 files / 1,362 lines**; `src/Connectors/Data/Postgres` 11 files / 755 lines → **10 files / 808 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,862 source files; `forge-verify -Adapter Postgres -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`93.4s`); `forge-verify -Adapter Postgres -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`147.0s`); `Koan.Data.Connector.Postgres.Tests` non-scale: **104/104**; `Koan.Web.AdapterSurface.Postgres.Tests`: **71/71**; `Koan.Jobs.Adapter.Postgres.Tests`: **114/114**; `Koan.Data.VectorAdapterSurface.PgVector.Tests`: **28/28**; `Koan.Data.Cutover.Tests`: **18/18**; `Koan.Data.Relational.Tests`: **395/395**; `Koan.Core.Probe.Tests`: **14/14**; `Koan.Tenancy.Tests` (`TablesAtBootSpec`): **1/1**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: `InMemory` **27/27 GREEN**, `Json` **27/27 GREEN**, `Sqlite` **33/33 GREEN**, `DuckDb` 29/33; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL9 · CockroachDB (2026-12-06)

**Commit:** child of `9ae8fe6c9`.

**Changed.**
- `Koan.Data.Relational.Npgsql`: updated `NpgsqlConnector.Build` to default `cockroach://`/`cockroachdb://` URIs to port `26257` and `SslMode.Disable`; added `maintenanceDatabase` overload on `NpgsqlDialectHelper.CreateDatabase` (keeping `"postgres"` default).
- `Connectors/Data/Cockroach`: implemented `IDataSourceNodeFactory.DeclareSource` on `CockroachProvider` (maintenance-DB `RelationalProbe` against `"defaultdb"`, Validate/Provision/Verify lifecycle, `CredentialResolver`), moved `CreateSource`/`CockroachInspector`/`CockroachConnectionFactory` onto `NpgsqlConnector`, moved `CockroachOptionsConfigurator` onto `"auto"` default (removing `IServiceDiscoveryCoordinator`/`Discover()` for R17), delegated `CockroachDiscoveryAdapter.Probe` to `NpgsqlConnector.ProbeMaintenance` against `"defaultdb"` (R31), deleted `_transactions`/`CockroachTransactionDriver` and `CockroachHealthContributor.cs` (R22/R26), and updated `TECHNICAL.md`.
- Tests (`Koan.Core.Probe.Tests`, `Koan.Data.Connector.Cockroach.Tests`): removed CockroachDB from `Koan.Core.Probe.Tests` (R21), deleted `CockroachParticipationSpec.cs`, and added `CockroachSourceNodeSpec.cs`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/Cockroach`: 12 files / 634 lines → **11 files / 680 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,861 source files; `forge-verify -Adapter Cockroach -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`37.4s`); `forge-verify -Adapter Cockroach -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`479.0s`); `Koan.Data.Connector.Cockroach.Tests` non-scale: **47/47**; `Koan.Data.Relational.Tests`: **395/395**; `Koan.Core.Probe.Tests`: **13/13**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: `InMemory` **27/27 GREEN**, `Json` **27/27 GREEN**, `Sqlite` **33/33 GREEN**, `DuckDb` 29/33; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL10 · DuckDB (2026-12-06)

**Commit:** `d523f1c79`.

**Changed.**
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`: added `IRelationalDialect.ReadColumn(DbDataReader, int)` and `SupportsBatchedStatements => true` default interface members; routed `RelationalBindingPlan.HydrateRecord` and `HydrateProjected` through `_dialect.ReadColumn` (draining DuckDB `UnmanagedMemoryStream` BLOBs and preserving `TIMESTAMPTZ` UTC offsets); dispatched `!dialect.SupportsBatchedStatements` generated-identity bulk writes per row in `RelationalBulkWriter`; added `ROLLBACK` cleanup on dedicated `RelationalReadOnlySession` close when `!ReadOnlyRequiresTransaction && !string.IsNullOrEmpty(ReadOnlyBegin) && string.IsNullOrEmpty(ReadOnlyEnd)`.
- `Connectors/Data/DuckDb`: added `DuckDbConnector` (per-route normalized byte-identical connection strings and host-private in-memory scratch-file keepers held in Core's `RouteHolder<RouteState>`, `LocalRoute.Of(..., "data/Koan.duckdb")` for R18, extension `INSTALL`/`LOAD` validation, `ConnectionUse.ReadOnly` missing-file refusal, `OnOpen` hooks, and `StripLocalKeys`); moved `DuckDbProvider` onto `IDataStoreFactory` (`RelationalStore<TEntity, TKey>` + `RelationalStoreContext` with `JsonTextColumnsQueryable = true`), `IDataSourceNodeFactory.DeclareSource` (file/directory/ancestor `Validate`, `Provision`, `Verify` lifecycle via `RelationalProbe`), and `RelationalTransactionManager`; implemented `IRelationalDialect.FailureMap` on `DuckDbProvider.Dialect` (`DuckDBErrorType.Constraint` → `UniqueConflict` per Rel §12 Q1 measurement: constraint errors map uniformly through `FailureMap` while `RelationalGuardedWrite.InsertOnly` distinguishes PK conflicts via `ExistsById`), `IRelationalSetParameter` (`MemberOf` for `>16` members & `CollectionMemberOf` via `json_each` folding `decimal` to `DOUBLE`), `Guid` VARCHAR `EncodeScalar`, `ReadColumn`, `JsonParameterExpression`, and `PatchFromExcluded`; migrated `DuckDbDdlExecutor`, `DuckDbInspector`, `DuckDbConnectionFactory`, `DuckDbAnalyticsProjectionSink`, `DuckDbModule`, and `TECHNICAL.md`; deleted `DuckDbHealthContributor.cs`, `DuckDbRepository.cs`, `DuckDbEntityPlan.cs`, `DuckDbConnections.cs`, `DuckDbFailureClassifier.cs`, `DuckDbRoute.cs`, and `ReadOnlyDuckDbTransaction.cs` (closing R8, R18, R22, R26, R60, R71 for DuckDB).
- Tests (`Koan.Data.Connector.DuckDb.Tests`): added `PointUnreachable` (file anchor) and `DropReportedIndex` in `DuckDbConformance`; updated `DuckDbCapabilitySpec` to assert `MutationOutcomes` execution through `RelationalStore`; updated `DuckDbReplacementArchitectureSpec` to compare `GetScopeDiagnostics().AdapterName`; deleted `DuckDbHealthContributorSpec.cs` and added `DuckDbSourceNodeSpec.cs` (**8/8**).

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/DuckDb`: 19 files / 2,615 lines → **13 files / 2,548 lines** (excluding analytics `DuckDbAnalyticsEngine.cs` + `DuckDbAnalyticsProjectionSink.cs`: 17 files / 1,954 lines → **11 files / 1,837 lines**).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,855 source files; `Koan.Data.Relational.Tests`: **395/395**; `forge-verify -Adapter DuckDb -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`100.2s`); `forge-verify -Adapter DuckDb -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`54.8s`); `Koan.Data.Connector.DuckDb.Tests` non-scale: **106/106**; `Koan.Data.Analytics.Tests`: **47/47**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**, `DuckDb` **33/33**); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL11 · SQL Server (2026-12-06)

**Commit:** `159705e22`.

**Changed.**
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`:
  - Added `DbTransaction?`-threaded overloads on `IRelationalHoldLock.Acquire`/`Release` and passed `tx` from `RelationalTransactionManager` (required by `Microsoft.Data.SqlClient` inside active transactions).
  - Added `IRelationalSetParameter.PreferInlineSetsUntilLimit => false` and budget-aware `SqlFilterSpelling.Walk` re-walking after lowering only the largest movable `In`/`Nin` sets needed when a statement exceeds `StoreProfile.MaxParameters` (wired in `RelationalStatementCompiler`, `RelationalStore.Queries`, `RelationalRepositoryBase.Queries`).
  - Added `IRelationalJsonPaths.PatchBindsTypedScalars => false` + `Patch(..., bool isJsonFragment)` and `IRelationalFastCount.Estimate(SqlName, ContainerName)` / `IRelationalFastClear.Clear(SqlName, ContainerName)` default interface members; wired non-`"main"`/`"public"` schema qualification (`policy.DefaultSchema`) and typed scalar patching in `RelationalStatementCompiler`, `RelationalStore`, `RelationalStore.Queries`, and `RelationalGuardedWrite`; widened `RelationalReadOnlySession` savepoint catch (`DbException or InvalidOperationException`) + rollback cleanup when `ReadOnlyBegin` is empty; hardened `RelationalGuardedWrite.UpdateThenInsert` unique-conflict catch to verify `ExistsById` before throwing `CrossScopeWriteException`; scoped `BuildConflictAssignments` in `RelationalStatementCompiler` strictly to `UpsertShape.OnConflict`.
- `Connectors/Data/SqlServer`:
  - Added `SqlServerConnector` (`IRelationalConnector` opening pooled `Shared` and unpooled `Dedicated`/`ReadOnly` connections, `OnOpen` hooks, `Build` with `mssql://` loopback defaults, `ResolveUnitKey`, `DisplayRoute`, `ExtractPassword`, `MaintenanceConnectionString`, `DatabaseExists`, and `ProbeMaintenance`).
  - Rebuilt `SqlServerProvider` onto `IDataStoreFactory` (`RelationalStore<TEntity, TKey>`), `IDataSourceNodeFactory.DeclareSource` (maintenance-`master` `RelationalProbe`, Validate/Provision/Verify lifecycle), and `RelationalTransactionManager`; removed `_transactions`, `SqlServerTransactionDriver`, and `IDisposable`.
  - Updated `SqlServerProvider.Dialect` (`FailureMap` strictly by `SqlError.Number` — `2601`/`2627` → `UniqueConflict`, `18456` excl. State `38` → `Unauthenticated`, `4060` + `18456/38` → `NotFound`, `1205` + transient/transport/timeout codes, `547` kept `Unknown`; `StoreProfile` with `maxParameters: 2_098`, `columnsLayout: true`, `schemaInvestigation: true`; `PreferInlineSetsUntilLimit => true`; `EncodeScalar` handling `TimeSpan`/`DateOnly`/`TimeOnly`/`SqlServerDateTime`; symmetric `TRY_CONVERT(float/real, text)` for JSON array doubles/floats in `Element`/`JsonArrayContains`/`JsonArrayComparand`/`CollectionMemberOf` via `SqlServerJsonSet.SelectRealText`; `SqlServerJsonSet` support for `DateTime` & in-day `TimeSpan`; `PatchBindsTypedScalars = true`; schema-qualified `Estimate`/`Clear`; unpooled `master` `CreateDatabase`).
  - Migrated `SqlServerDdlExecutor`, `SqlServerInspector`, `SqlServerConnectionFactory`, `SqlServerModule`, `SqlServerOptionsConfigurator` (removed `Discover()` for R17), `SqlServerDiscoveryAdapter` (delegated `Probe` to `SqlServerConnector.ProbeMaintenance` for R31), and `TECHNICAL.md`; deleted `SqlServerHealthContributor.cs`, `Runtime/SqlServerRepository.cs`, `Runtime/SqlServerRepositoryOptions.cs`, `Runtime/SqlServerEntityPlan.cs`, and `Runtime/SqlServerFailureClassifier.cs` (closing R8, R17, R21, R22, R26, R31, R60, R71 for SQL Server).
- Tests (`Koan.Data.Relational.Tests`, `Koan.Core.Probe.Tests`, `Koan.Data.Connector.SqlServer.Tests`):
  - Removed SQL Server from `Koan.Core.Probe.Tests` (R21).
  - Added `Budget_aware_set_lowering_keeps_inline_sets_until_parameter_limit` in `SqlFilterSetMembershipSpec`.
  - Updated `SqlServerConformance` (`DropReportedIndex`), `SqlServerDialectAndFenceSpec`, `SqlServerFailureClassifierSpec`, `SqlServerCapabilitiesAndHealthTests`, `SqlServerCollectionSetConvergenceSpec` (`doublesCompareExactly: true`), `SqlServerSetMembershipConvergenceSpec` (`clockColumns: true`), and `SqlServerFilterConvergenceSpec` (ordinal collation matching `SqlServerConformance` and `StringMatch`), and added `SqlServerSourceNodeSpec`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/SqlServer`: 18 files / 1,880 lines → **14 files / 1,730 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,851 source files; `Koan.Data.Relational.Tests`: **396/396**; `Koan.Core.Probe.Tests`: **12/12**; `forge-verify -Adapter SqlServer -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`217.1s`) & `forge-verify -Adapter SqlServer -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`455.8s`, run right before the final `BuildConflictAssignments` `OnConflict`-only fix in `RelationalStatementCompiler`); post-final-edit runs: `Koan.Data.Connector.SqlServer.Tests --filter "FullyQualifiedName~SqlServerFilterConvergenceSpec|FullyQualifiedName~SqlServerLegacyMappingSpec"` **8/8** (pre-final-edit full non-scale run was **101/103** with only those 2 fixed specs failing), `Koan.Web.AdapterSurface.SqlServer.Tests`: **68/71** (3 RawQuery skips, 0 failed), `Koan.Jobs.Adapter.SqlServer.Tests`: **114/114**, `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33**, `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL12 · MySQL (2026-12-06)

**Commit:** `cf05ffdac` (child of `159705e22`).

**Changed.**
- `Koan.Data.Relational`:
  - `RelationalSchemaOrchestrator.Plan`: when `ProjectsScalarColumns && hasJsonFunctions && IndexesManagedFields`, emit projected columns for nested managed scope fields (e.g., `__koan_tenant`) so scoped composite unique indexes resolve directly onto stored generated columns (`DATA-0150/unique`, `DATA-0150/migration`, `ConformanceTenancy`).
  - `RelationalStatementCompiler`: in `UpsertShape.OnDuplicateKey`, fall back to `RelationalGuardedWrite.UpdateThenInsert` / per-row `RelationalBulkWriter` when secondary unique indexes exist (MySQL `ON DUPLICATE KEY UPDATE` silently overwrites rows on secondary unique collisions) or non-identity roots carry nested paths (preserving unmapped external JSON keys).
- `Connectors/Data/MySql`:
  - Added `MySqlRelationalConnector` (`IRelationalConnector` opening pooled `Shared` and unpooled `Dedicated`/`ReadOnly` connections, absorbing `MySqlConnectionStrings.Normalize` with `UseAffectedRows = false`, `OnOpen` hooks, 64-char SHA-256 `ResolveUnitKey` for `GET_LOCK`, `DisplayRoute`, `ExtractPassword`, `MaintenanceConnectionString`, `DatabaseExists`, and `ProbeMaintenance`) and `Runtime/MySqlJsonSet` (`JSON_TABLE` sets supporting `VARCHAR(512)`/`LONGTEXT` `utf8mb4_bin`, exact IEEE-754 mantissa/exponent `double`, `float` promoted to `DOUBLE`, and string-encoded `decimal` preserving all 29 digits).
  - Rebuilt `MySqlProvider` onto `IDataStoreFactory` (`RelationalStore<TEntity, TKey>`), `IDataSourceNodeFactory.DeclareSource` (maintenance-server `RelationalProbe`, Validate/Provision/Verify lifecycle), and `RelationalTransactionManager`; removed `_transactions`, `IDisposable`, and `IDataAdapterFactory`.
  - Updated `MySqlProvider.Dialect` (`FailureMap` strictly by `MySqlException.Number`/`MySqlErrorCode` and `SocketException`/`TimeoutException`/`NodeNotReadyException`; `StoreProfile` with `maxParameters: 10_000`, `columnsLayout: true`, `schemaInvestigation: true`; `ReadOnlyBegin => "START TRANSACTION READ ONLY"` with `ReadOnlyRequiresTransaction => false`; `EncodeScalar` for `TimeSpan`/`DateTimeOffset`; ordinal `utf8mb4_bin` `StringMatch`; `StoreTypeFor` projected `DateTime`/`TimeOnly` & `__koan_*` unique `varchar(191)`; `IRelationalHoldLock` `DbTransaction?` overloads; `IRelationalSetParameter` with `PreferInlineSetsUntilLimit => true`, uncorrelated `IN`/`NOT IN` `MemberOf`, and `CollectionMemberOf`/`JsonArrayContains`/`JsonArrayElementLike` rewritten via scalar `COUNT(*)` subqueries over `JSON_TABLE` to bypass MySQL 8.4's correlated semi-join optimizer bug; `IRelationalJsonPaths.IndexesManagedFields => true`, 7-digit ISO `DateTimeOperand`, and `FLOAT`/`DOUBLE` `Cast`; schema-qualified `Clear`; unpooled `CreateDatabase`; `IRelationalFullText` on `RelationalFullTextTarget`).
  - Migrated `MySqlDdlExecutor` (onto `MySqlRelationalConnector`/`RelationalTransactionManager` `IAsyncDisposable`, preserving indexed `varchar` column types in `RebuildProjection`/`CreateIndex`), `MySqlInspector`, `MySqlConnectionFactory`, `MySqlModule`, `MySqlOptionsConfigurator` (removed `Discover()` for R17), `MySqlDiscoveryAdapter` (delegated `Probe` to `MySqlRelationalConnector.ProbeMaintenance` for R31), and `TECHNICAL.md`; deleted `MySqlHealthContributor.cs`, `MySqlConnectionStrings.cs`, `Runtime/MySqlRepository.cs`, `Runtime/MySqlRepositoryOptions.cs`, `Runtime/MySqlEntityPlan.cs`, `Runtime/MySqlFailureClassifier.cs`, and `Runtime/MySqlTransactionDriver.cs` (closing R8, R17, R21, R22, R26, R31, R60, R71 for MySQL).
- Tests (`Koan.Data.Relational.Tests`, `Koan.Core.Probe.Tests`, `Koan.Data.Connector.MySql.Tests`):
  - Added `Managed_scope_fields_are_projected_when_the_dialect_both_projects_columns_and_indexes_managed_fields` in `RelationalProjectionColumnNameSpec`.
  - Removed MySQL from `Koan.Core.Probe.Tests` (R21).
  - Updated `MySqlConformance` (`DropReportedIndex`) and `MySqlClassifierAndDdlUnitSpec`; added `MySqlSourceNodeSpec`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/MySql`: 20 files / 2,167 lines → **15 files / 1,973 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across 2,846 source files; `Koan.Data.Relational.Tests`: **397/397**; `Koan.Core.Probe.Tests`: **11/11**; `forge-verify -Adapter MySql -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`58.8s`); `forge-verify -Adapter MySql -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`473.7s`); `Koan.Data.Connector.MySql.Tests` (`--filter "Tier!=Scale"`): **57/57**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33**, `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### RL13 · Firebird (2026-12-06)

**Commit:** child of `cf05ffdac`.

**Changed.**
- `Koan.Data.Abstractions` & `Koan.Data.Core`:
  - Added optional guarded bulk facets `IBulkWrite<TEntity, TKey>.WriteMany(..., Filter guard, ...)` and `IBulkRemove<TKey>.RemoveMany(..., Filter guard, ...)` (default returning `null`), dispatched cleanly for multi-writer stores from `PrimitivePath.Writes.cs` (`UpsertMany` under scope & `ConditionalDeleteMany`) before falling back per record.
- `Koan.Data.Relational.Abstractions` & `Koan.Data.Relational`:
  - Added `IRelationalConnector.BeginReadOnlyTransaction` and `RelationalColumnDefinition.IsIndexed`, wired `RelationalReadOnlySession` onto `BeginReadOnlyTransaction`, exposed `RelationalDialectExtensions.CollectionOps` to `RelationalStore.FilterSupport` and `SqlFilterSpelling` under `StorageLayout.Columns` (closing R57 F2 collection refusal), and added depth-1 shadow-column compilation (`CompileShadowColumns`) and binding across `RelationalSchemaOrchestrator`, `RelationalBindingPlan`, `RelationalStatementCompiler`, `RelationalGuardedWrite`, and `RelationalBulkWriter`.
  - Extended `RelationalStatementCompiler` & `RelationalBulkWriter` with multi-row `MERGE INTO ... USING (SELECT ... FROM RDB$DATABASE UNION ALL ...)` batching (including guarded `WHEN MATCHED AND (guard)` conflict checks throwing `CrossScopeWriteException`), inline `VARCHAR(8191)` transport for small `BLOB SUB_TYPE TEXT` structured roots (`<= 8,000` / `8,191` chars, coalesced in `RelationalBindingPlan.HydrateRecord(DbDataReader)`), and guarded `RemoveMany` on `RelationalStore`.
- `Connectors/Data/Firebird`:
  - Added `FirebirdConnector` (`IRelationalConnector` w/ `RouteHolder<RouteState>`, `ClearPool` on host disposal and DDL drops to prevent Firebird table-in-use lock leaks, unpooled `Dedicated`/`ReadOnly`, handshake-timeout-enforcing offloaded `OpenCancellable`, `BeginTransaction`/`BeginReadOnlyTransaction`, `CreateDatabase`, `DatabaseExists`, `ProbeMaintenance`) and `Runtime/FirebirdSetParameter` (scalar `bool` predicates, O(N log K) sorted-OCTETS binary-search `CASE`/`POSITION` string sets, RFC 4122 big-endian `HEX_DECODE` `Guid` sets, IEEE-754 exact `double`, `float` cast, and packed chunks bounded at `<= 8,000` chars).
  - Rebuilt `FirebirdProvider` onto `IDataStoreFactory`/`RelationalStore`/`IDataSourceNodeFactory`/`RelationalTransactionManager` (`DefaultSchema = "main"`, `FirebirdProbe` using configured credentials), updated `FirebirdProvider.Dialect` (`FailureMap` strictly by Firebird ISC codes, `IRelationalSetParameter`, `IRelationalJsonPaths` `MaxDepth = 1`, `IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalDatabaseCreation`), updated `FirebirdDdlExecutor` (`ClearPool` before drops), `FirebirdInspector`, `FirebirdConnectionFactory`, `FirebirdModule`, `FirebirdOptionsConfigurator` (removed `Discover()` for R17), `FirebirdDiscoveryAdapter` (delegated `Probe` to `FirebirdConnector.ProbeMaintenance` for R31), and `TECHNICAL.md`; deleted 8 legacy files (`FirebirdHealthContributor.cs`, `FirebirdConnectionStrings.cs`, `Runtime/FirebirdRoute.cs`, `Runtime/FirebirdRepository.cs`, `Runtime/FirebirdRepositoryOptions.cs`, `Runtime/FirebirdEntityPlan.cs`, `Runtime/FirebirdFailureClassifier.cs`, `Runtime/FirebirdTransactionDriver.cs`), closing R8, R17, R21, R22, R26, R31, R57, R60, R71 for Firebird.
- Tests (`Koan.Data.Relational.Tests`, `Koan.Core.Probe.Tests`, `Koan.Data.Connector.Firebird.Tests`):
  - Added `MaxDepth_one_dialects_compile_non_projected_shadow_columns_for_scalars_and_scope_fields` in `RelationalProjectionColumnNameSpec`.
  - Removed Firebird from `Koan.Core.Probe.Tests` (R21).
  - Updated `FirebirdConformance` (`DropReportedIndex`, `Point` `Connection timeout=3`), `FirebirdFixture`, `FirebirdDiscoveryHealthSpec`, `FirebirdColumnsBrownfieldSpec`, `FirebirdLegacyMappingSpec` (compact JSON assertion `"\"Language\":\"fr\""`), and `FirebirdClassifierAndDdlUnitSpec`; added `FirebirdSourceNodeSpec`.

**Lines.** Tracked `.cs` lines in `src/Connectors/Data/Firebird`: 20 files / 1,795 lines → **14 files / 1,920 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (4 pre-existing XML cref warnings unrelated to RL13); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,840` source files; `Koan.Data.Relational.Tests`: **398/398**; `Koan.Tests.Data.Core`: **1,048/1,048**; `Koan.Core.Probe.Tests`: **10/10**; `forge-verify -Adapter Firebird -Plane record -Tier verify -NoBuild`: **33/33 GREEN** (`88.0s`); `forge-verify -Adapter Firebird -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`94.0s`); `Koan.Data.Connector.Firebird.Tests` (`--filter "Tier!=Scale"`): **56/56**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33**, `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 4 — Phase 3 Relational (RL14): Delete old relational base and contracts

Delivered RL14 across `src/Koan.Data.Relational.Abstractions`, `src/Koan.Data.Relational`, `src/Koan.Data.Relational.Npgsql`, `src/Koan.Data.Analytics`, all 7 relational connectors, `tests/Suites/Data/Relational/Koan.Data.Relational.Tests`, `tests/Suites/Data/Connector.Firebird/Koan.Data.Connector.Firebird.Tests`, and package docs, bringing relational legacy-path adapters to **0**:

1. **Legacy base, plan & transaction contracts removed (`src/Koan.Data.Relational`, `src/Koan.Data.Analytics`):**
   - Moved `UnitBox`, `HeldState`, `Turn`, and `RelationalUnit` from `RelationalTransactionHub.cs` directly into `RelationalTransactionManager.cs` and updated `RelationalSession.cs` and `RelationalStore.cs` (`RelationalTransactionManager.Turn`).
   - Preserved `RelationalProjectionPlan<TEntity>` on `RelationalBindingPlan.cs`; removed legacy `RelationalEntityPlan<TEntity, TKey>` forwarding overloads from `IRelationalFullText.cs`.
   - Removed the unused `Koan.Data.Relational.csproj` project reference from `src/Koan.Data.Analytics/Koan.Data.Analytics.csproj`.
   - Deleted all 7 `RelationalRepositoryBase*.cs` partials, `RelationalEntityPlan.cs`, `IRelationalTransactionDriver.cs`, and `RelationalTransactionHub.cs` (10 files deleted).
2. **Unified `IRelationalDdl` + `RelationalDdlSession` (`Abstractions`, `Relational`, `Npgsql`, all 7 connectors):**
   - Extended `IRelationalDdl` with default connection posture (`ReadDdlConnectionUse`, `WriteDdlConnectionUse`, `WrapWritesInImmediateTransaction`, `SerializationGate`, `CatchMissingStoreOnRead`, `IsMissingStoreError`) and default execution hooks (`ExecuteAddColumn`, `ExecuteRebuildProjection`, `ExecuteCreateIndex`, `ExecuteDropIndex`, `ExecuteCreateLexicalIndex`, `HasLexicalIndex`).
   - Added layer-owned `IRelationalDdlSession` and `RelationalDdlSession` (`src/Koan.Data.Relational/Orchestration/RelationalDdlSession.cs`), updated `IRelationalSchemaOrchestrator` / `RelationalSchemaOrchestrator`, and replaced `CreateDdl` / `DisposeDdl` on `RelationalStoreContext` / `RelationalStore` with internal `CreateDdlSession()` defaulting to `new RelationalDdlSession(_route, _connector, _transactions, Dialect)`.
   - Moved provider-specific DDL execution nuances from the 6 `*DdlExecutor` classes directly into `SqliteProvider.Ddl.cs`, `DuckDbProvider.Ddl.cs`, `NpgsqlDdl.cs` + `PostgresProvider.Ddl.cs` + `CockroachProvider.Ddl.cs`, `SqlServerProvider.Ddl.cs`, `MySqlProvider.Ddl.cs`, and `FirebirdProvider.Ddl.cs`; removed `CreateDdl = ...` field initializers from all 7 `*Provider.cs` files; deleted `IRelationalDdlExecutor.cs` and all 6 `*DdlExecutor.cs` files (7 files deleted).
3. **Tests & docs migrated:**
   - Replaced `SpecPlan` in `ColumnsSpecSupport.cs` with `BoundModel<TEntity, TKey>(...)` over `RelationalBoundModel`; updated `RelationalEntityPlanAotSourceSpec` (`RelationalBindingPlan.cs`), `RelationalColumnsCodecPlanSpec`, `RelationalRowConverterBindingSpec`, `RelationalStoredEncodingSpec`; migrated DDL test fakes to `IRelationalDdlSession`; migrated `SqlParametersDialectSpec` from `RelationalTransactionHub` + `FakeTransactionDriver` to `RelationalTransactionManager` + `FakeTransactionConnector`.
   - Updated stale contract references in `RelationalTableDefinition.cs`, `Relational/TECHNICAL.md`, `Abstractions/TECHNICAL.md`, `Abstractions/README.md`, and `FirebirdCapabilityTruthSpec.cs`.
4. **Post-RL14 C# footprint & consolidations:**
   - Non-`bin`/`obj` `.cs` totals: `Koan.Data.Relational` **58 files / 12,712 LOC**, `Koan.Data.Relational.Abstractions` **25 / 832**, `Koan.Data.Relational.Npgsql` **9 / 1,112**, `Sqlite` **13 / 1,829**, `DuckDb` **12 / 2,167**, `Postgres` **10 / 755**, `Cockroach` **11 / 635**, `SqlServer` **13 / 1,474**, `MySql` **14 / 1,901**, `Firebird` **13 / 1,804**.
   - Confirmed R8, R17, R21, R22, R26, and R31 closed across the entire relational family (relational legacy-path count: **0**).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,824` source files; `Koan.Data.Relational.Tests`: **398/398**; `Koan.Data.Analytics.Tests`: **47/47**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33** `98.70s`, `InMemory` **27/27** `3.50s`, `Json` **27/27** `5.60s`, `Sqlite` **33/33** `19.70s`); container-backed relational `forge-verify -Plane record -Tier verify -NoBuild`: **ALL 5 GREEN** (`Postgres` **33/33** `89.80s`, `Cockroach` **33/33** `33.00s`, `SqlServer` **33/33** `216.90s`, `MySql` **33/33** `58.00s`, `Firebird` **33/33** `88.70s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 4 — Phase 3 Relational (RL15): Measure and trim `RelationalColumnsMapping` / `RelationalStoredCodecs`

Measured and trimmed the Columns-layout mapping and stored-codec layer against `EntityDescriptor` (`src/Koan.Data.Core/Model/EntityDescriptor.cs`) and `RelationalBindingPlan`, completing Phase 3 Relational (`RL0`–`RL15`):

1. **Line-count measurement (before → after):**
   - `src/Koan.Data.Relational/Mapping/RelationalColumnsMapping.cs`: `1,283` → **`1,298`** (+15: replaced 3 `ProjectionResolver.TryExplicitColumnName` reflection reads with descriptor-first `TryExplicitColumnName` helper over `EntityMember.ExplicitColumnName`).
   - `src/Koan.Data.Relational/Mapping/RelationalStoredCodecs.cs`: `1,137` → **`1,120`** (-17: deleted redundant `RelationalStoredCode` and `RelationalStoredDeclaration` wrapper records + `.Select().ToArray()` copy in favor of `EntityMemberStored` / `StoredEnumCode` directly, and deleted duplicate `IsIntegral`).
   - `src/Koan.Data.Relational/Mapping/RelationalBindingPlan.cs`: `1,034` → **`1,019`** (-15: deleted duplicate `IsScalarType` and `IsCollectionType` helpers in favor of `RelationalColumnsMapping.IsScalarValue` / `IsCollection`).
   - `src/Koan.Data.Relational/Mapping/RelationalColumnCodecs.cs`: `374` → **`374`** (unchanged).
   - `src/Koan.Data.Relational/Mapping/RelationalColumnNames.cs`: `270` → **`270`** (unchanged).
2. **What was trimmed (`EntityDescriptor` / shared helpers):**
   - Added `EntityMember.ExplicitColumnName` (`ProjectionResolver.DeclaredColumnName(Declarations)`) in `EntityDescriptor.cs`; `RelationalColumnsMapping` (`Probe`, `ResolveKeyColumn`, `BindProperties`) now reads explicit column declarations from `EntityDescriptor` without re-reflecting attributes when the type has a descriptor (keeping a `ProjectionResolver` fallback for non-entity types).
   - `RelationalStoredEncodings.Read` / `Choose` / `Invalid` / `Enumeration` and `RelationalStoredEnumCodeCodec` now consume `EntityMemberStored` and `StoredEnumCode` directly with zero wrapper allocation.
   - Consolidated `IsIntegral`, `IsScalarValue`, and `IsCollection` on `RelationalColumnsMapping`.
3. **Audit of kept parts and callers (production callers restricted to `RelationalBindingPlan` and `RelationalStore.Schema` (`InvestigateCore`)):**
   - `RelationalColumnsMapping` (`ChooseAutomatic`, `Resolver`, `Probe`): kept — owns relational-specific `(CLR type × RelationalColumnFamily × RelationalForeignValueRules)` choice, 4-pass catalog resolution (`declared`, `exact`/`case`/`fold`, `RenamedFrom`, nearest-column diagnostics), row-converter catalog column binding, catalog fingerprinting, and investigation report output; none of these catalog-dependent decisions live on `EntityDescriptor`.
   - `RelationalStoredCodecs` (12 `IDataMappingCodec` implementations + `RelationalStoredEncodings`): kept — owns relational Columns `[Stored]` / `[StoredValue]` combination validation, order-preserving format/epoch/zone rules, `Null`/`Trim` codec wrappers, and constant-message decode failures.
   - `RelationalColumnCodecs` (6 automatic `IDataMappingCodec` implementations + null decode): kept — owns foreign-column wire conversions (`bool-integer`, `enum-integer`, `guid-text`, `datetime-utc`, `dto-utc`, `dateonly-datetime`, `timeonly-timespan`, `json-text`).
   - `RelationalColumnNames`: kept — owns relational column matching tiers, Levenshtein nearest matcher, and investigation property-line suggestions.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (13 pre-existing warnings unrelated to RL15); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,824` source files; `dotnet build tests/Fixtures/AotRelational/AotRelational.csproj`: **0 Warning(s), 0 Error(s)**; `Koan.Data.Relational.Tests`: **398/398**; `Koan.Tests.Data.Core`: **1,048/1,048**; Columns/Legacy/StoredEncoding specs: Sqlite **65/65**, Postgres **9/9**, Firebird **8/8**; `forge-verify`: `Sqlite` **33/33 GREEN** (`17.50s`), `Postgres` **33/33 GREEN** (`86.50s`), `Firebird` **33/33 GREEN** (`88.90s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Document (X1): CouchDB rebuilt

Rebuilt `src/Connectors/Data/CouchDb` onto `IDataStore` / `IRevisionedWrite` / `IStoreQuery` / `IDataSourceNodeFactory` / `AdapterHttp` / `FilterWalker` + `CouchDbMangoSpelling` and deleted all 7 legacy types (`CouchDbRepository.cs`, `CouchDbHealthContributor.cs`, `Discovery/CouchDbDiscoveryAdapter.cs`, `Runtime/CouchDbClientManager.cs`, `Runtime/CouchDbEntityPlan.cs`, `Runtime/CouchDbFeatures.cs`, `Runtime/CouchDbQueryCompiler.cs`), closing `R8`, `R17`, `R20`, `R21`, `R22`, `R25`, `R26`, and `R31` for CouchDB:

1. **Connectors/Data/CouchDb rebuilt:**
   - Removed hardcoded `admin`/`password` defaults from `Infrastructure/Constants.cs` and `CouchDbOptionsConfigurator.cs` (now honors explicit config, URI user-info, and `COUCHDB_USER`/`COUCHDB_PASSWORD` env vars, leaving credentials null when absent); removed `IServiceDiscoveryCoordinator` from options configuration (`R17`).
   - Added bounded injective `CouchDbEndpoint.DatabaseFor(collection, prefix)` (`^[a-z][a-z0-9_$()+/-]*$` <= 77 chars via sanitized lowercase stem + 8-byte SHA-256 hex digest) and `BasicToken` helper.
   - Rewrote `Runtime/CouchDbClient.cs` over `AdapterHttp` (`Timeout = 120s`, `SecretHeaders = ["Authorization"]`, `Failures` `FailureMap`, JSON `"error"` code extractor `ReadErrorCodes`, `RetryScope.Never` `ProbeUp`, `AllDocsByKeys` and `BulkDocs` chunked at `2,000`, bookmark-paginated `FindAll` up to `2,000`/page instead of CouchDB's default limit of `25`).
   - Added `Runtime/CouchDbMangoSpelling.cs` implementing `IFilterSpelling<JsonNode>` over `FieldPathResolver` + `EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters())`, preserving dynamic dictionary key casing while escaping `.` as `\.`, excluding `HasContains`, guarding Erlang null ordering (`$exists: true` + `$ne: null`), guarding `$size: 0` against null/missing arrays, and expanding `Enum` inequalities into numeric-rank `$in` sets.
   - Added `Runtime/CouchDbStore.cs` implementing `IDataStore<TEntity, TKey>`, `IBulkRead`, `IBulkWrite` (unguarded + scope-guarded), `IBulkRemove` (unguarded + scope-guarded), `IInsertOnly`, `IRevisionedWrite`, `IStoreQuery`, `IDataTargetLifecycle` (honoring `StorageLifecycle.External` and `ProvisioningGate`), and `IStoreInstructionExecutor<TEntity>`; hoists top-level `_`-prefixed members (except `_id`/`_rev`/`_deleted`) into `doc["koan"]` and merges unregistered underscore entries back into `StoredRecord.Managed` on decode. Note: live `couchdb:3` testing proved Erlang Mango `mango_util:parse_field` cannot address object keys containing a literal backslash (`\`), so `CouchDbStore.WalkFilter` isolates backslash-segment predicates cleanly for local `InMemoryFilterEvaluator` evaluation while still pushing all other `AllOf` conjuncts down to `_find`.
   - Rebuilt `CouchDbAdapterFactory.cs` (`IDataStoreFactory`, `IDataSourceNodeFactory`, `IDataAdapterSetup`, `[KoanService]`, `CouchDbSourceProbe` holding raw password `Secret` on `AdapterProfile.Credential` so `SecretRedaction` passes) and slimmed `Initialization/CouchDbModule.cs`.
2. **TestKit & Tests:**
   - Added subject-scoped `PushdownGuard.NothingFallsBack<TEntity>` / `Fallbacks<TEntity>` (`Tests/AdapterSurface.TestKit/PushdownGuard.cs`, used by `FilterConvergence` and `DictionaryKeyConvergence`) so background `KoanOutboxSweeper` queries on `KoanOutboxEntry` do not pollute filter pushdown assertions (`The_whole_corpus_pushes_down` now green).
   - Removed CouchDB project reference and probe theory row from `Koan.Core.Probe.Tests` (`R21`), moving `AdapterConformance.ProbeHolds` into `CouchDbDiscoveryHealthSpec.cs`.
   - Updated `CouchDbDefaultsSpec.cs` (no hardcoded credentials), `CouchDbDiscoveryHealthSpec.cs`, `CouchDbBatchAndNamingUnitSpec.cs` (loopback `HttpListener` stub + `ConformanceScope.Logical` real `PrimitivePath` batch tests), plus CouchDB `README.md` and `TECHNICAL.md`.

**Lines.** Tracked `.cs` files/lines in `src/Connectors/Data/CouchDb`: 15 files / 1,872 lines → **10 files / 2,177 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,819` source files; `Koan.Core.Probe.Tests`: **9/9**; `Koan.Data.Connector.CouchDb.Tests` (`--filter "Tier!=Scale"`): **51/51** (incl. `The_whole_corpus_pushes_down`); `forge-verify -Adapter CouchDb -Plane record -Tier verify -NoBuild`: **27/27 GREEN** (`19.20s`, up from 20/27 baseline); `forge-verify -Adapter CouchDb -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`175.60s`); `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN**; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Document (X2): Couchbase rebuilt

Rebuilt `src/Connectors/Data/Couchbase` onto `IDataStore` / `IRevisionedWrite` / `INativeExpiry` / `IFastCount` / `IStoreQuery` / `IBoundedStoreQuery` / `IDataSourceNodeFactory` / `CouchbaseClusters` / `CouchbaseN1qlSpelling` and deleted all 8 legacy files + `Discovery/` (`CouchbaseHealthContributor.cs`, `Discovery/CouchbaseDiscoveryAdapter.cs`, `Runtime/CouchbaseRepository.cs`, `Runtime/CouchbaseDocumentPlan.cs`, `Runtime/CouchbaseQueryCompiler.cs`, `Runtime/CouchbaseFeatures.cs`, `Runtime/CouchbaseResourcePool.cs`, `Runtime/CouchbaseDeclaredIndex.cs`), closing `R8`, `R17`, `R20`, `R21`, `R22`, `R26`, and `R58` for Couchbase:

1. **Core/Data R58 + Connectors/Data/Couchbase rebuilt:**
   - Core commit `458cf897a` added `AllowedCharacters` on `NameGrammar`/`CompositionPolicy` and `IdentifierComposer.Sanitize`; `X2` updates `StorageNameGenerator` (`Compose` and `IssueIndexName`) to forward `AllowedCharacters` and delegates `CouchbaseAdapterFactory.FormatScope`/`FormatCollection` to `IdentifierComposer.Sanitize`.
   - Removed `IServiceDiscoveryCoordinator`/`Discover()` (`R17`) and hardcoded `Administrator`/`password` defaults (`R20`) from `CouchbaseOptionsConfigurator` and `CouchbaseAdapterFactory` (`ResolveRoute` falls back `COUCHBASE_USERNAME`/`COUCHBASE_PASSWORD` -> `null`).
   - Added `Runtime/CouchbaseClusters.cs` (`BoundedMemo<ClusterKey, ClusterHandle>` keyed by connection/credentials up to 128 routes, `FailureMap` classifying `DocumentExistsException`/`CasMismatchException`/`AuthenticationFailureException`/`TimeoutException`/`ServiceNotAvailableException`/`SocketException`/`NodeNotReadyException`, `ProbeRoute` using TCP pre-check + unbounded SDK timeout honoring strictly the caller `CancellationToken` for `HostClock`).
   - Added `Runtime/CouchbaseN1qlSpelling.cs` (`IFilterSpelling<string>` over `FieldPathResolver` + `EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters())`, parameterized dynamic dictionary lookup `.[$pN]`, canonical parameter deduplication + `And`/`Or` operand deduplication, `IFMISSINGORNULL` handling for `HasNone`/`Size(0)`/`Not`, enum ordinal `CASE` sorting).
   - Added `Runtime/CouchbaseStore.cs` implementing `IDataStore<TEntity, TKey>`, `IBulkRead`, `IInsertOnly`, `IRevisionedWrite`, `INativeExpiry`, `IFastCount`, `IStoreQuery`, `IBoundedStoreQuery`, `IDataTargetLifecycle` (`StorageLifecycle.External` & `ProvisionConsent`), and `IStoreInstructionExecutor<TEntity>` — supporting explicit `MappingPlan` containers/fields/updates (`ApplyMappedWrite`, composite JSON keys), `RequestPlus` reads, and `WHERE META(doc).id IS NOT MISSING` on unfiltered counts (`SELECT RAW COUNT(1)`) so Couchbase 8.0's `CountScan` shortcut cannot return stale post-write counts.
   - Rebuilt `Runtime/CouchbaseSchema.cs`, `CouchbaseInspector.cs`, `CouchbaseSourceIntegration.cs`, `Initialization/CouchbaseModule.cs`, and `CouchbaseAdapterFactory.cs` (`EncodePartitionInName = true` for `NameLimits`, `CouchbaseSourceProbe`, `StoreProfile(maxKeyBytes: 250, failures: CouchbaseClusters.Failures)`).
2. **Tests & Docs:**
   - Removed Couchbase reference & row from `Koan.Core.Probe.Tests` (`R21`), moved node probe contract checks into `Specs/Health/CouchbaseParticipationSpec.cs`, updated `Specs/Routing/CouchbaseResourceOwnershipSpec.cs` to `CouchbaseClusters`, and updated `src/Connectors/Data/Couchbase/{README.md,TECHNICAL.md}`.

**Lines.** Source `.cs` files/lines in `src/Connectors/Data/Couchbase` (excluding `bin`/`obj`): 19 files / 2,265 lines → **14 files / 2,239 lines**.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,814` source files; `Koan.Core.Probe.Tests`: **8/8**; `Koan.Data.Connector.Couchbase.Tests` (`--filter "Tier!=Scale"`): **47/47**; `forge-verify -Adapter Couchbase -Plane record -Tier verify -NoBuild`: **27/27 GREEN** (`173.80s`, up from 20/27 D8 baseline); `forge-verify -Adapter Couchbase -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`309.50s`); `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33 `113.20s`, `InMemory` 27/27 `4.00s`, `Json` 27/27 `6.40s`, `Sqlite` 33/33 `22.60s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Document (X3): `Koan.Mongo` & Mongo source node

Extracted the shared `src/Koan.Mongo` driver package (`Sylin.Koan.Mongo`, modeled on `src/Koan.Redis`) and wired the Mongo data connector as a full D9 source node while leaving `MongoRepository` on the legacy path until `X4` (closing `R17`, `R21`, `R22`, `R26`, and `R31` for Mongo):

1. **New `src/Koan.Mongo/` package:**
   - `MongoAdapter` (`NodeId = "mongo"`, `IAdapterProbe` with host-clock `ping` in `MongoAdapter.Ask`, `TrySanitizeRoute` stripping both username and password so `SecretRedaction` passes cleanly and `MongoClientSettings.FromUrl` accepts credential-stripped routes, `TryParseServers`, and canonical `Failures` `FailureMap`).
   - `IMongoClientProvider` & `MongoClientProvider` backed by `RouteHolder<MongoClient>` (`BoundedMemo` + leases up to 128 routes, lazy node-reach resolution for `auto`, disposal with host).
   - `MongoBackendOptions`, `MongoBackendOptionsConfigurator` (pure, zero synchronous discovery), `MongoBackendDiscoveryAdapter` (delegating `Probe` to `MongoAdapter.Ask` for `R31`), `MongoModule` (`[KoanService]` shared backend), `README.md`, `TECHNICAL.md`.
2. **Connectors/Data/Mongo & Tests:**
   - Deleted `Runtime/MongoClientManager.cs`, `Discovery/MongoDiscoveryAdapter.cs`, `MongoHealthContributor.cs`; updated `MongoAdapterFactory` (`IDataSourceNodeFactory`), `MongoRepository`, `MongoSchema`, `MongoInspector`, `MongoSourceIntegration`, `MongoModule`, `MongoOptionsConfigurator`, and `ProvenanceItems` to consume `IMongoClientProvider`/`MongoAdapter`.
   - Removed Mongo project reference & row from `Koan.Core.Probe.Tests` (`R21`), updated `MongoCounterpartQuerySpec.cs`, and updated `MongoZenGardenInitializationSpec.cs` with `AdapterConformance.ProbeHolds(new MongoAdapter(), ...)` + `RouteHolder` lease/cancellation specs.
   - `MongoAtlasVector` intentionally left untouched until Phase 3 Vector (`V15`).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,821` source files; `Koan.Core.Probe.Tests`: **7/7**; `MongoZenGardenInitializationSpec | MongoDatabaseRoutingSpec`: **7/7**; `Koan.Data.VectorAdapterSurface.MongoAtlasVector.Tests`: **28/28**; `forge-verify -Adapter Mongo -Plane record -Tier verify -NoBuild`: **26/27** (`21.20s`, up from 25/27 D8 baseline; `ProbeContract`, `HostClock`, and `SecretRedaction` pass; only expected X4 `FailureClassification` remains until `MongoStore` replaces `LegacyPath` + `MongoFailureClassifier`); `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN**; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Document (X4): Mongo store rebuilt

Rebuilt `src/Connectors/Data/Mongo` onto `IDataStore<TEntity, TKey>` / `IFilterSpelling<BsonDocument>` / `MongoBsonDocumentCodec` / `MongoSchema` / `FailureMap` (`DataFailures`), fixed primitive streaming capability honor in `QueryStreamCoordinator`, and deleted all 8 legacy Mongo files (`MongoRepository.cs`, `MongoRepository.Aggregates.cs`, `MongoRepository.Lexical.cs`, `Runtime/MongoEntityPlan.cs`, `Runtime/MongoQueryCompiler.cs`, `Runtime/MongoBatch.cs`, `Runtime/MongoFeatures.cs`, `Runtime/MongoFailureClassifier.cs`), closing `R8` for Mongo and bringing Record-plane `LegacyPath` adapters to **0 (`14/14` stores converged)**:

1. **Connectors/Data/Mongo rebuilt:**
   - Added `Runtime/MongoStore.cs`: implements `IDataStore<TEntity, TKey>`, `IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IPartialWrite`, `INativeExpiry`, `IIndexStore`, `IFastCount`, `IStoreQuery`, `IBoundedStoreQuery`, `IStoreAggregate`, `ILexicalStore`, `ICounterpartQueryRepository`, `IDataTargetLifecycle`, `IStoreInstructionExecutor<TEntity>`, and `ICapabilitySource` (`CapabilityBinding.Build` with conditional `InsertOnlyFacet`, `ConditionalReplaceFacet`, `ConditionalRemoveFacet` gated by `!_codec.IsMapped`).
   - Replaced `MongoEntityPlan` with `Runtime/MongoBsonDocumentCodec.cs` using `EntityJsonSerialization.CreateOptions(...)` (zero `new JsonSerializerOptions`), mapping `Descriptor.Identity` to `_id`, preserving polymorphic and managed scope fields, and rejecting generated mapped identities or unmapped managed row fields on explicit maps.
   - Added `Runtime/MongoBsonSpelling.cs` implementing `IFilterSpelling<BsonDocument>` over `FilterWalker` (including null-safe `Ne`/`Exists` predicates and `$lookup` counterpart support), keeping `IgnoreCase` residual.
   - Rebuilt `Runtime/MongoSchema.cs` (`Validate`, `Provision`, `Verify`, including `ReadOnly` missing-collection `DataTargetValidation.Invalid` and explicit/implicit/unique/per-tenant unique/TTL/`[Searchable]` text indexes verified against `listIndexes`).
   - Updated `MongoAdapterFactory.cs` (`IDataStoreFactory`, `Profile` wired to `DataFailures` mapping `MongoWriteException`/`MongoBulkWriteException`/`MongoCommandException` `"11000"` -> `DataFailureKind.UniqueConflict`), `Initialization/MongoModule.cs`, `README.md`, and `TECHNICAL.md`.
2. **Data.Core & Mongo Tests:**
   - Updated `src/Koan.Data.Core/Querying/QueryStreamCoordinator.cs` (`lines 43, 59, 87`) to read `primitive.FilterSupport` rather than hardcoding `FilterSupport.Full` when planning primitive-store streams, ensuring `SupportsSameIdIn` is honored during `QueryStream` / counterpart identity checks.
   - Updated `MongoConditionalPublicationSpec`, `MongoCounterpartQuerySpec`, `MongoInsertOnlySpec`, `MongoTypeLevelConverterSpec`, and `MongoStoreMarkerSpec` to exercise the rebuilt `IDataStore` surface.

**Lines.** Non-`bin`/`obj` `.cs` files/lines in `src/Connectors/Data/Mongo`: baseline `25` files / `3,969` lines → **17 files / 3,534 lines** (with `src/Koan.Mongo` at **10 files / 510 lines** extracted in `X3`); zero `new JsonSerializerOptions` or legacy repository references remain.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (13 pre-existing XML/nullable warnings unrelated to Mongo; Mongo **0w/0e**); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,816` source files; `Koan.Tests.Data.Core` (`EntityStreamingSpec | CapabilityFallbackParitySpec | DataToolsSpec`): **66/66**; `Koan.Data.Connector.Mongo.Tests` (`--filter "Tier!=Scale"`): **178/178**; `forge-verify -Adapter Mongo -Plane record -Tier verify -NoBuild`: **27/27 GREEN** (`23.70s`, up from 26/27 in X3 with `FailureClassification` now green); `forge-verify -Adapter Mongo -Plane record -Tier scale -NoBuild`: **3/3 GREEN** (`107.20s`); `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33** `113.40s`, `InMemory` **27/27** `2.90s`, `Json` **27/27** `9.00s`, `Sqlite` **33/33** `22.50s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Vector (V1a): `VectorConformance<TFactory>` & Docker-free migration

Introduced vector's single conformance class `VectorConformance<TFactory>` deriving core's `AdapterConformance` directly (ruling 5), extracted shared Data-Kit mandate helpers so nothing was copied, updated `scripts/forge-verify.ps1` to discover `VectorConformance<` by base type, deleted `IVectorAdapterCapabilities` and the 4 obsolete matrix base classes (`VectorAdapterSurfaceSpecsBase`, `VectorPartitionSpecsBase`, `VectorSemanticSpecsBase`, `VectorFilterConvergenceSpecsBase`), and migrated the Docker-free `InMemory` and `SqliteVec` suites (`V1b` finishes the 9 Docker vector projects and deletes `VectorAodbConformanceSpecsBase`):

1. **Shared Data-Kit mandate helpers (`Koan.Data.AdapterSurface.TestKit`):**
   - Added `ConformanceMandateAssertions.cs` (`AdapterFailureAssertions.AssertClassifiedUnreachable`, `NameLimitsAssertions.LongPartitionPair`, `NameLimitsAssertions.AssertDistinctWithinGrammar`) and switched `DataAdapterConformance.MandateSpecs.cs` to call them (`R4`).
2. **Vector TestKit (`Koan.Data.VectorAdapterSurface.TestKit`):**
   - Referenced `Koan.Data.AdapterSurface.TestKit` and `Koan.Testing`, removed the duplicate `CapabilityConformanceGate.cs` link, stripped `: IVectorAdapterCapabilities` and `Services` from `IVectorAdapterTestFactory`, and deleted the 5 obsolete files (`R3`, `R30`).
   - Added shared `[HostScoped]` mandate entities in `VectorAodbConformanceFixtures.cs` (`VectorSimilarityCosineDoc`, `VectorSimilarityEuclideanDoc`, `VectorSimilarityDotProductDoc`, `VectorManagedFieldDoc`, `VectorConformanceReadOnlyDoc`, `VectorConformanceExternalDoc`).
   - Added `VectorConformance.cs`, `VectorConformance.AodbSpecs.cs`, and `VectorConformance.MandateSpecs.cs` (**46** conformance methods: 24 `V-01`..`V-24` + 4 `G-09` isolation + 6 `TodoVector` surface/semantic/partition + 9 `V-M01`..`V-M09` mandates + 3 `AdapterConformance` probe/redaction/clock specs, with zero capability skips).
3. **Runner & Docker-free suites (`forge-verify.ps1`, `InMemory.Tests`, `SqliteVec.Tests`):**
   - Updated `scripts/forge-verify.ps1` to discover `VectorConformance<` alongside `VectorAodbConformanceSpecsBase` (until `V1b` removes the legacy base).
   - Replaced `InMemoryVectorSurfaceSpecs` / `InMemoryVectorAodbConformanceSpec` with `InMemoryVectorConformance` and `SqliteVecMatrixSpecs` / `SqliteVecVectorAodbConformanceSpec` with `SqliteVecConformance` (leaving `InMemoryVectorFloorSpec` and `SqliteVecReferenceSpecs` intact); updated `tests/Suites/Data/VectorAdapterSurface/README.md`.
   - Pinned exact `V1a` failures and `SimilarityConvergence` measurements in [BASELINE.md §6](BASELINE.md#6-phase-3-vector-conformance-baseline-v1) without fixing any vector store.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** across `2,816` source files; `--list-tests` parity: **46** methods on both `InMemoryVectorConformance` and `SqliteVecConformance`; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` **33/33**, `InMemory` **27/27**, `Json` **27/27**, `Sqlite` **33/33**); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **41/46** (`5` pinned failures, `0` skips, `2.9s`), `SqliteVec` **37/46** (`9` pinned failures, `0` skips, `7.4s`); `InMemoryVectorFloorSpec`: **1/1**; `SqliteVecReferenceSpecs`: **7/7**; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Vector (V1b): 9 Docker vector suites migrated & full V1 baseline pinned

Completed card `V1` (`88/106` total cards = `83.0%`) by migrating all 9 container-backed vector test projects (`Chroma`, `ElasticSearch`, `Milvus`, `MongoAtlasVector`, `OpenSearch`, `PgVector`, `Qdrant`, `RedisVector`, `Weaviate`) onto `VectorConformance<TFactory>`, deleting `VectorAodbConformanceSpecsBase.cs` and `VectorAdapterTestServices.cs`, removing `VectorAodbConformanceSpecsBase` discovery from `scripts/forge-verify.ps1`, and running all 11 vector stores sequentially without skipping or fixing any vector adapter:

1. **TestKit & Runner (`VectorConformance.MandateSpecs.cs`, `forge-verify.ps1`, `README.md`):**
   - Updated `SimilarityConvergence_matches_reference_formulas_per_metric` to execute and log all three metrics (`Cosine`, `Euclidean`, `DotProduct`) via `Output.WriteLine` before throwing aggregated failures so single runs capture every store's complete score triplet.
   - Deleted `VectorAodbConformanceSpecsBase.cs` and `VectorAdapterTestServices.cs`; updated `VectorAodbConformanceFixtures.cs` comment and `tests/Suites/Data/VectorAdapterSurface/README.md`; removed `VectorAodbConformanceSpecsBase` from `scripts/forge-verify.ps1`. Closes vector rows of `R3`, `R4`, and `R30`.
2. **All 9 Docker vector suites migrated & `MilvusTestFactory` unblocked:**
   - Added direct `Koan.Testing.csproj` references (and restored offline), implemented `IVectorAdapterTestFactory` on all 9 `*TestFactory` classes, and replaced every `<Store>VectorAodbConformanceSpec.cs` with `<Store>Conformance.cs : VectorConformance<TFactory>` (keeping `SearchEngineDialectAndFilterUnitSpec.cs` and `OpenSearchDialectAndFilterUnitSpec.cs` intact).
   - Updated `MilvusTestFactory.cs` to boot `milvusdb/milvus:v2.6.20` with `COMMON_STORAGETYPE=local` against `quay.io/coreos/etcd:v3.5.25` (removing the retired `minio/minio:RELEASE.2024-12-18T13-15-44Z` Docker Hub image that failed in B1) so Milvus executed live for the first time.
3. **Key empirical V1 baseline findings (Open questions 1 & 2, full breakdown in [BASELINE.md §6](BASELINE.md#6-phase-3-vector-conformance-baseline-v1)):**
   - **Open Question 1 (`SimilarityConvergence`):** `InMemory`, `Qdrant`, `RedisVector`, `PgVector`, `Weaviate`, `ElasticSearch`, `OpenSearch`, and `Milvus` all matched the target Cosine `(1.000000, 0.853553, 0.500000, 0.000000)`, Euclidean `(1.000000, 0.500000, 0.166667)`, and DotProduct `(0.880797, 0.500000, 0.268941)` formulas within `1e-3`. **`Chroma`** diverged on Euclidean (`five = 0.038462` = `1/(1+25)` squared distance vs `0.166667`), **`MongoAtlasVector`** diverged on DotProduct (`1.000000 / 0.500000 / 0.000000` vs `0.880797 / 0.500000 / 0.268941`), and **`SqliteVec`** threw `NotSupportedException` on DotProduct.
   - **Open Question 2 (`ReadYourWrites`):** `V-M05/read-your-writes/Adapter` **passed on all 11/11 vector stores** (explicitly confirming `Chroma` and `RedisVector`).
   - **Common gaps pinned across vector stores:** All 11 fail `ProbeContract` / `SecretRedaction` / `HostClock` (`No node 'vector:default'`) and `V-M07` (`__koan_vmfnl` leak in `ScopedVectorRepository`); 10/11 fail `V-M04` (`VectorFilterUnsupportedException`, only `InMemory` passes all filter operators) and `V-M08` (unclassified native transport exceptions / `MongoAtlasVector` 15s timeout, only `InMemory` passes cleanly); `Chroma` also fails 2 `TodoVector` surface/partition specs on a `Utf8JsonWriter` state error (`Cannot write the start of an object or array without a property name`).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,816` files); `--list-tests` parity: **46** conformance methods across all 11 vector suites; `SearchEngineDialectAndFilterUnitSpec`: **5/5**; `OpenSearchDialectAndFilterUnitSpec`: **5/5**; `forge-verify -DockerFree -Plane vector -Tier verify -NoBuild`: `InMemory` **41/46** (`3.4s`), `SqliteVec` **37/46** (`7.5s`); sequential live Docker runs (**0** skips): `Qdrant` **40/46** (`14.7s`), `RedisVector` **40/46** (`19.3s`), `PgVector` **40/46** (`167.4s`), `Weaviate` **40/46** (`38.1s`), `ElasticSearch` **40/46** (`46.5s`), `OpenSearch` **40/46** (`29s`), `Milvus` **40/46** (`1m 48s`), `MongoAtlasVector` **39/46** (`2m 30s`), `Chroma` **37/46** (`14.9s`) — total **434/506** passed across all 11 vector stores; `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-06 — Wave 5 — Phase 3 Vector (V2): One election per vector binding

Completed card `V2` (`89/106` total cards = `84.0%`, closing `R63` and Vector's `R33` election site):

1. **Entity descriptor folding (`Koan.Data.Abstractions`, `Koan.Data.Vector.Abstractions`, `Koan.Data.Core`, `Koan.Data.Vector`):**
   - Added `IVectorAdapterAttribute : IEntityDeclaration` in `src/Koan.Data.Abstractions/Annotations/IEntityDeclaration.cs` and implemented it on `VectorAdapterAttribute`.
   - Added `EntityDescriptor.VectorAdapter` (`FoldVectorAdapter()`) and checked parity in `EntityDescriptorEqualitySpec`; updated `VectorConfigs.cs` to read `EntityDescriptor.VectorAdapter` instead of runtime attribute reflection.
2. **Vector family bindings on `SourceBindings` (`DataSourceNodes.cs`, `SourceBinding.cs`, `SourceBindings.cs`, Ruling 4):**
   - Added `DataSourceNodes.VectorSource(...)` (`vector:{adapter}:{source}:{routeHash}`), `SourceBinding` family constructor holding `StorageVariants`, and `SourceBindings.TryGetFamily` / `ForFamily` keyed by `("vector", Entity, routeKey)` with `SourceBinding` staying non-`IDisposable`.
3. **One election per vector binding (`VectorService.cs`, `VectorBindingSpec.cs`):**
   - Replaced per-call attribute/config reflection (`SelectFactory`, `PreferredRecordProvider`, and `"No vector adapter"` string catch in `TryGetRepository`) with `TryBind<TEntity>()` / `TryResolve<TEntity, TKey>(...)` storing `VectorBindingSlot(Factory, Space, Source)` on the cached `SourceBinding` and reading `ProviderElections.Get("Vector")` + `VectorDefaultsOptions.DefaultProvider` once at host/binding initialization.
   - Added `VectorBindingSpec` (4 specs proving single-election-per-binding, descriptor folding parity, `Koan:Providers:Vector` via `ProviderElections`, and typed unavailable behavior).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (touched projects **0w/0e**); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,816` files); `Koan.Tests.Data.Core` (`EntityDescriptorEqualitySpec|EntityDescriptorStoredAndConverterFoldSpec|SourceBindingSpec|VectorBindingSpec|VectorAdapterResolutionSpec|VectorAdapterParticipationSpec`): **43/43**; `Koan.Data.Axes.Integration.Tests` (`VectorDatabaseRoutingSpec`): **2/2**; `Koan.Tenancy.Tests` (`VectorTenantIsolationSpec`): **5/5**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: unchanged (`InMemory` **41/46**, `SqliteVec` **37/46**, `0` skips); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V3): The binding owns its repository, leased

Completed card `V3` (`90/106` total cards = `84.9%`, closing `R64`):

1. **Leased family bindings in `SourceBindings` (`src/Koan.Data.Core/Routing/SourceBindings.cs`):**
   - Implemented `IAsyncDisposable` and `IDisposable` on `SourceBindings`, backed by `BoundedMemo<BindingKey, BindingEntry>` so family bindings rented via `RentFamily` clean up owned resources upon eviction/host shutdown while record `For(...)` bindings remain unowned and `SourceBinding` itself stays non-disposable.
2. **Lease-owning `VectorExecution` and `Vector<TEntity>` operations (`IVectorRuntime.cs`, `Vector.cs`):**
   - Converted `VectorExecution<TEntity, TKey>` into an `IAsyncDisposable, IDisposable` lease holder and added `IVectorRuntime.RentAsync`; updated async `Vector<TEntity>` operations to hold `await using var execution = await RentAsync(...)` across the awaited repository call, and synchronous `IsAvailable` / `GetCapabilities` to dispose the lease immediately.
3. **Repository ownership moved onto `VectorBindingSlot` (`VectorService.cs`, `VectorBindingSpec.cs`):**
   - Upgraded `VectorBindingSlot` to own `GetOrCreateRepository<TEntity, TKey>` and `DisposeAsync()`, typed unavailable signaling via `VectorAdapterUnavailableException`, and removed `VectorService._repositories`, `CacheKey`, `VectorService`'s `IDisposable`/`IAsyncDisposable`, and the throw-at-cap `VectorDefaults:RepositoryEntries` check (retaining `VectorDefaultsOptions.RepositoryEntries` until `V16`).
   - Updated `VectorBindingSpec` for `RentFamily` and added `Bound_of_two_evicts_least_recently_used_and_disposes_after_in_flight_operation_completes` plus `Idle_eviction_disposes_immediately_and_SourceBinding_stays_non_disposable` (verifying `SourceBinding` stays non-disposable and LRU eviction waits for active leases).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (touched projects **0w/0e**); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,816` files); `Koan.Tests.Data.Core` (`SourceBindingSpec|VectorBindingSpec|VectorStorageVariantsSpec|VectorAdapterResolutionSpec|VectorAdapterParticipationSpec|EntityDescriptorEqualitySpec`): **46/46**; `Koan.Data.Axes.Integration.Tests` (`VectorDatabaseRoutingSpec|HeldVectorSpec`): **4/4**; `Koan.Tenancy.Tests` (`VectorTenantIsolationSpec`): **5/5**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: unchanged (`InMemory` **41/46**, `SqliteVec` **37/46**, `0` skips); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V4): Contract, values and the vector pipeline; InMemory rebuilt

Completed card `V4` (`91/106` total cards = `85.8%`):

1. **Vector store contracts & values (`Koan.Data.Abstractions`, `Koan.Data.Core`, `Koan.Data.Vector.Abstractions`):**
   - Extended `StoreProfile` with `MaxRequestBytes`, `MaxMetadataBytes`, and `ReservedMetadataPrefix`.
   - Extended `DataSourceNodes.VectorSource` (with full `DataSourceNodeDescriptor` profile/route/lifecycle compilation) and added `DataSourceNodes.DeclareVectorDefault` declaring `vector:default` (`Dependencies` -> physical `vector:{adapter}:{source}:{suffix}`).
   - Added `IVectorStore<TKey>`, `IVectorSpaceShape`, `IVectorStoreFactory`, `VectorProfile`, `VectorSpace`, `StorageId` (`Any` / `Uuid` / `Hex`), `VectorWriteBatch`, `StoredVector`, `NearestRequest`, `NativeHit`, and `WriteOutcome`.
2. **Six shared vector tools (`src/Koan.Data.Vector/Tools/`):**
   - Implemented `VectorSimilarity`, `VectorEmbeddings` (including Cosine zero-vector rejection), `VectorStorageIds` (UUIDv5 + SHA-256 hex + AOT-safe `ParseKey<TKey>`), `VectorCanonicalValues` (reserved prefix check/strip, canonical string forms, field path hash, byte estimation), `VectorBatching` (chunk by points + bytes and pre-read on null write outcomes), and `VectorSearchOrchestrator` (boundary tie-widening, residual `DictionaryFilterEvaluator` filtering, `CandidatesConsidered` tracking, deterministic tie-break ordering).
3. **`VectorPipeline<TEntity, TKey>`, `VectorService`, `VectorDataModule`, and rebuilt `InMemory` (`590` → `415` lines):**
   - Implemented `VectorPipeline<TEntity, TKey>` with R60 zero `CurrentDataOperation` reads/writes, `__koan_id` round-tripping, reserved prefix stripping on reads/searches, and `DataFailurePolicy` -> `AdapterFailureException` classification; wired `VectorService` (`IVectorStoreFactory`) and `VectorDataModule.Start` (`DeclareVectorDefault`).
   - Rebuilt `InMemoryVectorAdapterFactory` (`IVectorStoreFactory`, `IDataSourceNodeFactory`) and `InMemoryVectorStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`), deleting `InMemoryVectorRepository.cs` and `InMemoryVectorStoreCatalog.cs` (`6` files / `590` lines → `5` files / `415` lines).
   - Updated `VectorConformance` (`ProveV12EventualDecline` for rebuilt factories), `InMemoryVectorConformance` (default `RejectsZeroVectorForCosine = true`), and added `VectorPipelineSpec` (`6` specs).
   - Recorded `Legacy vector repository path` (`10` users remaining: `Chroma`, `ElasticSearch`, `Milvus`, `MongoAtlasVector`, `OpenSearch`, `PgVector`, `Qdrant`, `RedisVector`, `SqliteVec`, `Weaviate`); kept `VectorConfigs` / `VectorConfig` for `VectorAdapterNaming` until `V16`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,833` files); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`0` failed, `0` skips, `3.7s`), `SqliteVec` unchanged **37/46** (`9` pinned, `0` skips, `7.7s`); `Koan.Data.VectorAdapterSurface.InMemory.Tests`: **47/47**; `Koan.Tests.Data.Core` (`Vector|SourceBindingSpec|EntityDescriptorEqualitySpec`): **106/106**; `Koan.Data.Axes.Integration.Tests` (`VectorDatabaseRoutingSpec|HeldVectorSpec`): **4/4**; `Koan.Tenancy.Tests` (`VectorTenantIsolationSpec`): **5/5**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V5): Provisioning and visibility

Completed card `V5` (`92/106` total cards = `86.8%`):

1. **Variant node family inheritance & compose validation (`DataSourceNodes.cs`, `VectorPipeline.cs`):**
   - Updated `DataSourceNodes.Child(...)` to preserve `parent.Family` instead of hardcoding `"data"` so vector binding/variant child nodes retain `Family == "vector"`.
   - Added constructor compose validation in `VectorPipeline<TEntity, TKey>` enforcing `VectorProfile.Metrics` and `VectorProfile.MaxDimensions` against `VectorSpacePlan`, removing the redundant `MaxDimensions` check from `InMemoryVectorAdapterFactory`.
2. **`IVisibilityBarrier` & `VectorVisibilityPoll` (`IVisibilityBarrier.cs`, `VectorVisibilityPoll.cs`):**
   - Added `IVisibilityBarrier` (`MaxWait`, `MakeVisible(space, written, present, ct)`) in `Koan.Data.Vector.Abstractions.Stores` and `VectorVisibilityPoll` (`WaitUntil`, `WaitByNearest`) in `Koan.Data.Vector.Tools` running over host `TimeProvider`.
3. **Single-flight `VectorVariantLifecycle` & pipeline visibility wiring (`VectorVariantLifecycle.cs`, `VectorPipeline.cs`):**
   - Implemented `VectorVariantLifecycle : IDataTargetLifecycle` (`Validate` -> `Describe` & shape `Compare`; `Provision` -> `Create` behind `ProvisioningGate.Allows`, with `untilChanged: false` on failed `Validate` so failed verdicts are not cached; `Verify` -> records `koan.vector.visibility` `KoanFactKind.Guarantee` fact and `StepVerdict.FineWith`).
   - Wired `_binding.AttachLifecycle(...)`, `EnsureVariantReady`, `IsMissingExternalReadAsync` on `Get`/`Search`, and `_visibilityBarrier.MakeVisible` in `Save`/`Delete`/`Sync` (skipped when `VectorVisibility.Eventual`).
4. **Specs (`VectorProvisioningAndVisibilitySpec.cs`, `InMemoryVectorProvisioningSpec.cs`):**
   - Added unit/integration specs covering compose checks (`Metrics`, `MaxDimensions`), Development vs. Production provisioning (`ProvisioningGate`), non-cached failed `Validate`, external-read pass-through, `IVisibilityBarrier` on `Save`/`Delete`/`Sync` and `Eventual` skip, `VectorVisibilityPoll` host `TimeProvider` timeout, and `InMemory` native visibility fact recording.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,836` files); `Koan.Tests.Data.Core` (`Vector|SourceBindingSpec|DataSourceNodeLifecycleSpec`): **98/98**; `Koan.Data.VectorAdapterSurface.InMemory.Tests`: **50/50**; `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`2.5s`), `SqliteVec` unchanged **37/46** (`8.0s`); `Koan.Tests.Integration.Bootstrap.Pillars` (`VectorInMemoryPillarBootstrapSpec`): **1/1**; `Koan.Data.Axes.Integration.Tests` (`VectorDatabaseRoutingSpec|HeldVectorSpec`): **4/4**; `Koan.Tenancy.Tests` (`VectorTenantIsolationSpec`): **5/5**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V6): Filtering: `IFilteredNearest` over `FilterWalker`; widening

Completed card `V6` (`93/106` total cards = `87.7%`; **100% of shared Vector layer complete**):

1. **`IFilteredNearest<TNode>` & AOT-safe visitor binding (`IFilteredNearest.cs`, `FilteredNearestBinding.cs`):**
   - Added non-generic `IFilteredNearest`, `IFilteredNearestVisitor<out TResult>`, and `IFilteredNearest<TNode> : IFilteredNearest, IFilterSpelling<TNode>` (`Nearest(request, filter, space, ct)` and `Clear(space, scope, ct)`).
   - Added `FilteredNearestAdapterFactory` / `CanonicalFilterSpelling<TNode>` walking filters through `FilterWalker.Walk(...)` with `VectorCanonicalValues.ToIndexedValue` leaf conversion for `IndexedValueForm.CanonicalString` stores, zero `MakeGenericMethod`/`MakeGenericType`.
2. **Walk, residual widening, scoped `Clear`, compose fail-closed, and receipt truth (`VectorPipeline.cs`, `VectorSearchOrchestrator.cs`):**
   - Bound `IFilteredNearest` once at `VectorPipeline` construction alongside `IVectorSpaceShape` and `IVisibilityBarrier`; enforced compose-time scope pushability (`CanEnforceScopePredicate`) so non-memory-resident stores without pushable `IFilteredNearest` fail at compose when a write-stamped read scope is active.
   - Updated `Search` to split pushable vs. residual predicates via `IFilteredNearestAdapter.Walk(...)`, short-circuit `MatchesNone` (`CandidatesConsidered = 0`), route pushable filters to `IFilteredNearest.Nearest`, widen residuals in `VectorSearchOrchestrator` up to `MaxSearchCandidates`, and report `VectorSearchAccuracy.Approximate` in `VectorSearchExecution` whenever a residual filter ran.
   - Updated `Clear` to route active scope predicates through `IFilteredNearest.Clear` and fail on unpushable scope residuals.
3. **Retired `VectorCaps` filter read on rebuilt path & residual-is-error in `VectorFilterCoordinator` (`Vector.cs`, `VectorFilterCoordinator.cs`):**
   - Added internal `IVectorPipelineRepository` marker so `Vector.ValidateQuery` skips legacy `VectorCaps.Describe` on rebuilt pipelines (keeping legacy adapters intact until `V7`–`V16`).
   - Replaced `VectorFilterCoordinator.Validate` / `Gate` with `Plan(filter, capabilities)` returning `FilterSplit`; retained `VectorFilterUnsupportedException` until legacy vector stores converge.
4. **Specs (`VectorFilteringSpec.cs`, `VectorFilterCoordinatorSpecs.cs`):**
   - Updated `VectorFilterCoordinatorSpecs` (9 cases) to assert clean pushable/residual splitting, and added `VectorFilteringSpec` (7 specs) proving full 22-case `FilterConvergence` parity against `DictionaryFilterEvaluator` both with `IFilteredNearest` hidden and with an `Eq`-only `IFilteredNearest` spelling, candidate widening + `MaxSearchCandidates` cap, `MatchesNone` short-circuit, compose fail-closed on unpushable scope predicates, scoped `Clear`, and `IndexedValueForm.CanonicalString` leaf conversion.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,838` files); `Koan.Tests.Data.Core` (`Vector|SourceBindingSpec|DataSourceNodeLifecycleSpec`): **106/106**; `Koan.Data.VectorAdapterSurface.InMemory.Tests`: **50/50**; `Koan.Data.VectorAdapterSurface.SqliteVec.Tests` (`SqliteVecReferenceSpecs`): **7/7**; `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`2.4s`), `SqliteVec` unchanged **37/46** (`5.8s`); `Koan.Tenancy.Tests` (`VectorTenantIsolationSpec`): **5/5**; `Koan.Data.Axes.Integration.Tests` (`VectorDatabaseRoutingSpec|HeldVectorSpec`): **4/4**; `forge-verify -DockerFree -Plane record -Tier verify -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed.


### 2026-12-07 — Wave 5 — Phase 3 Vector (V7): Qdrant

Completed card `V7` (`94/106` total cards = `88.7%`; **`2/11` vector stores converged**, closing Qdrant's `R13`, `R21`, `R22`, `R26`, `R31`):

1. **Failure classification for variant readiness (`VectorPipeline.cs`):**
   - Routed `EnsureVariantReady` node initialization through `Call(context, effect, ...)` and added `ObjectDisposedException` check in `Enter(...)` so unreachable/unauthenticated network readiness failures classify via `StoreProfile.Failures` to `AdapterFailureException` while `Misconfigured` (shape mismatches, Production provisioning refusal) stays `NodeNotReadyException`.
2. **Qdrant store & JSON filter spelling (`QdrantStore.cs`, `QdrantFilterSpelling.cs`, `8` files / `1,512` lines vs. `11` / `1,564`):**
   - Replaced `QdrantRepository`, `QdrantClient`, `QdrantFilter`, `QdrantRoute`, and `QdrantHealthContributor` with `QdrantStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<JsonObject>`) and `QdrantFilterSpelling` (`IFilterSpelling<JsonObject>`, mapping `Eq(null)` to `is_empty`, handling non-string/non-integer `In`/`HasAny` sets cleanly, and wrapping top-level condition leaves in Qdrant `must` filter envelopes).
   - Configured `QdrantHttp` (`HttpProfile` with `api-key` credential/secret header, `FailureMap`, `RetryScope.Never` on collection `PUT`, `RetryScope.Safe` on collection/point reads and idempotent point writes/deletes/queries), `StorageIdForm.Uuid`, native `wait=true` visibility (accepting both `Session` and `Eventual` without legacy `Session`-only refusal), and Cosine norm preservation across writes/reads.
3. **Node declaration, probe, and `"auto"` route (`QdrantVectorAdapterFactory.cs`, `QdrantOptions.cs`, `QdrantOptionsConfigurator.cs`, `QdrantDiscoveryAdapter.cs`, `QdrantVectorModule.cs`):**
   - Removed localhost default and synchronous discovery from `QdrantOptionsConfigurator`; defaulted `QdrantOptions.Endpoint` to `"auto"`.
   - Updated `QdrantVectorAdapterFactory` (`IVectorStoreFactory`, `IDataSourceNodeFactory`) to bind `CredentialResolver.Optional` (`ApiKey`), `HttpProfile`, and `QdrantSourceProbe` (`IAdapterProbe`) on `DataSourceNodeDescriptor`, executing all live HTTP calls through `AdapterNode.Http` and dropping `Microsoft.Extensions.Http` from the csproj; delegated `QdrantDiscoveryAdapter.Probe` to `QdrantSourceProbe` (`R31`).
4. **Live conformance & unit proofs (`QdrantConformance.cs`, `QdrantProbeAndRetrySpec.cs`, `DiscoveryProbeContractSpec.cs`):**
   - Updated `QdrantConformance` (`ConfigureSpaces` + `NodeNotReadyException` in `ProveV01SpacePlan`, `StartsWith` residual widening in `ProveV13Filter`, `ExpectedCandidatesConsidered => 2`, `AssertDisposedRepositoryThrows`) -> **`Qdrant` 46/46 GREEN** (up from 40/46 baseline!).
   - Removed the Qdrant row from `Koan.Core.Probe.Tests` (`R21`), and replaced `QdrantHealthContributorCancellationSpec` with `QdrantProbeAndRetrySpec` (`2/2`) proving cancelled-probe `Unreachable` reporting, `RetryScope.Never` on collection create `PUT`, `RetryScope.Safe` retries on reads/writes/queries, and `api-key` redaction in failures.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (`Qdrant` **0w/0e**); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,835` files); `forge-verify -Adapter Qdrant -Plane vector -Tier verify -Output json -NoBuild`: **`Qdrant` 46/46 GREEN** (`0` failed, `0` skips); `Koan.Core.Probe.Tests`: **6/6** (Qdrant row removed); `Koan.Tests.Data.Core` (`QdrantProbeAndRetrySpec`): **2/2** (`Qdrant|Vector|SourceBindingSpec|DataSourceNodeLifecycleSpec` **107/107**); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN**, `SqliteVec` unchanged **37/46**; `forge-verify -DockerFree -Plane record -Tier verify -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; `Qdrant` C# LOC: `11` files / `1,564` lines → **`8` files / `1,512` lines**.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V8): PgVector (Merge/Review Point)

Completed card `V8` (`95/106` total cards = `89.6%`; **`3/11` vector stores converged**, closing PgVector's `R17`, `R21`, `R22`, `R26`, `R31`; post-`V8` merge/review point reached):

1. **PgVector store & SQL filter spelling (`PgVectorStore.cs`, `PgVectorFilterSpelling.cs`, `8` files / `1,896` lines vs. `10` / `1,960`):**
   - Added `Koan.Data.Relational.Abstractions` and `Koan.Data.Relational.Npgsql` references; deleted `PgVectorRepository`, `PgVectorFilter`, `PgVectorRoute`, and `PgVectorHealthContributor`.
   - Implemented `PgVectorStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<PgVectorSqlFilter>`, no `IDisposable` — pools owned by `NpgsqlConnector`) using `NpgsqlConnector.Quote` everywhere, AOT-clean `Utf8JsonWriter`/`JsonDocument` plan markers, `ToCanonical` (`1 - d` Cosine, `d` Euclidean, `-d` DotProduct), single-statement `ON CONFLICT` CTE `WriteOutcome[]` reporting (`ReportsWriteOutcomes = true`), batched `ANY(@ids)` `Read`/`Remove`, and exact-scan `Nearest` (`SET LOCAL enable_seqscan = on; ...`).
   - Implemented `PgVectorFilterSpelling` (`IFilterSpelling<PgVectorSqlFilter>`) preserving all 14 JSONB/tag operators while letting unsupported ops (`StartsWith`, `IgnoreCase`) widen through `FilterWalker`.
2. **Paired source node, probe & `FailureMap` (`PgVectorVectorAdapterFactory.cs`, `PgVectorOptionsConfigurator.cs`, `PgVectorVectorModule.cs`, `PgVectorDiscoveryAdapter.cs`):**
   - Removed synchronous discovery from `PgVectorOptionsConfigurator` (`R17`), registered `TryAddSingleton<NpgsqlConnector>()` and removed `IHealthContributor` in `PgVectorVectorModule` (`R22`), and delegated `PgVectorDiscoveryAdapter.Probe` to `PgVectorSourceProbe.ProbeRoute` (`R31`).
   - Updated `PgVectorVectorAdapterFactory` (`IVectorStoreFactory`, `IDataSourceNodeFactory`) with paired PostgreSQL route resolution over `NpgsqlConnector.Build`, `CredentialResolver` secret redaction, `DataLifecycleSteps` (`Validate`/`Provision`/`Verify`), `PgVectorSourceProbe` mapping missing `vector` extension to `AdapterReason.MissingDependency`, and `Failures` mapping `58P01`/`0A000`/`42501` alongside PostgreSQL SQLSTATE codes.
3. **Live conformance & unit proofs (`PgVectorConformance.cs`, `PgVectorUnitSpec.cs`, `DiscoveryProbeContractSpec.cs`):**
   - Updated `PgVectorConformance` (`ExpectedSearchAccuracy => Exact`, `ExpectedCandidatesConsidered => 2`, `ConfigureSpaces` + `NodeNotReadyException` in `ProveV01SpacePlan`, `CandidatesConsidered == 1` in `ProveV10ExecutionTruth`, residual-widening `StartsWith` in `ProveV13Filter`, `AssertDisposedRepositoryThrows` disposing a dedicated `NpgsqlConnector`) -> **`PgVector` 46/46 GREEN** (up from 40/46 baseline!).
   - Removed PgVector from `Koan.Core.Probe.Tests` (`R21`), and added `PgVectorUnitSpec` (`3/3`) verifying `FailureMap`, `PgVectorSourceProbe`, and `ToCanonical`/`VectorSimilarity`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,833` files); `forge-verify -Adapter PgVector -Plane vector -Tier verify -Output json -NoBuild`: **`PgVector` 46/46 GREEN** (`0` failed, `0` skips, `154.2s`); `PgVectorUnitSpec`: **3/3**; `Koan.Core.Probe.Tests`: **5/5**; `Koan.Tests.Data.Core` (`QdrantProbeAndRetrySpec|VectorBindingSpec|VectorPipelineSpec|VectorFilteringSpec`): **22/22**; `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN**, `SqliteVec` unchanged **37/46**; `forge-verify -DockerFree -Plane record -Tier verify -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; `PgVector` C# LOC: `10` files / `1,960` lines → **`8` files / `1,896` lines**.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V9): SearchEngine onto `AdapterHttp`; ElasticSearch & OpenSearch

Completed card `V9` (`96/106` total cards = `90.6%`; **`5/11` vector stores converged**, closing SearchEngine `R13`, ElasticSearch & OpenSearch `R21`, `R22`, `R26`, `R31`, `R60`):

1. **Shared `AdapterHttp` transport, probe & failure taxonomy (`SearchEngineHttp.cs`, `ISearchEngineVectorDialect.cs`):**
   - Replaced `SearchEngineClient` (hand-rolled `HttpClient` + retry loop), `SearchEngineHealthContributorBase`, and `SearchEngineRoute` with `AdapterHttp` / `HttpProfile`, `SearchEngineSourceProbe` (`IAdapterProbe` probing `_cluster/health` with `RetrySchedule.None` and `RetryScope.Never`), `CredentialResolver.Optional` (supporting both `ApiKey` and `Basic` via `Authorization` with `SecretHeaders` redaction), and `SearchEngineHttp.Failures` + `ReadErrorCodes` (`resource_already_exists_exception`, `index_not_found_exception`, `security_exception`, `cluster_block_exception`, `es_rejected_execution_exception`, `parsing_exception`).
   - Trimmed `ISearchEngineVectorDialect` down to dialect semantics (`DisplayName`, `ProviderName`, `MapMetricToken`, `WriteIndexDefinition`, `DescribeEngineMapping`, `ValidateEngineMapping`, `WriteKnnSearchBody`), removing `HttpClientName`, `HealthPath`, `MaxAttempts`, `RetryDelayMilliseconds` and dropping `Microsoft.Extensions.Http` from `Koan.Data.Vector.SearchEngine`, `ElasticSearch`, and `OpenSearch`.
2. **`SearchEngineStore<TKey>` & `SearchEngineFilterSpelling` (`SearchEngineStore.cs`, `SearchEngineFilterSpelling.cs`, `SearchEngineVectorAdapterFactoryBase.cs`):**
   - Rebuilt `SearchEngineVectorRepository` and `SearchEngineFilter` into `SearchEngineStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<JsonObject>`) and `SearchEngineFilterSpelling` (`IFilterSpelling<JsonObject>` keeping constant-cardinality SHA-256 nested projections while letting unsupported operators like `StartsWith` and `IgnoreCase` widen through `FilterWalker`).
   - Implemented Lucene `ToCanonical` inversion for Cosine `(2 * score) - 1`, Euclidean `sqrt(max(0, 1 / score - 1))`, and DotProduct piecewise inner product, per-call retry scopes (`RetryScope.Never` on backing index create `PUT`; `RetryScope.Safe` on alias `GET`, `Read`, `Nearest`, `_bulk` with explicit `_id`, and `_delete_by_query`), native `refresh=true|false` visibility, `WriteOutcome[]` bulk reporting (`ReportsWriteOutcomes = true`), and `StorageIdForm.Hex(64)`.
   - Defaulted `SearchEngineVectorOptions.Endpoint` to `"auto"` and removed synchronous coordinator `Discover()` and localhost defaults from `SearchEngineOptionsConfigurator`.
3. **Connector cleanup & test convergence (`ElasticSearch`, `OpenSearch`, `Koan.Core.Probe.Tests`):**
   - Updated `ElasticSearchDialect` / `OpenSearchDialect`, `*VectorAdapterFactory`, `*OptionsConfigurator`, and `*DataModule`, and deleted `ElasticSearchHealthContributor`, `ElasticSearchDiscoveryAdapter`, `OpenSearchHealthContributor`, and `OpenSearchDiscoveryAdapter`.
   - Removed ElasticSearch & OpenSearch from `Koan.Core.Probe.Tests` (`3/3` remaining: Chroma, Milvus, Weaviate), updated `ElasticSearchConformance` (`46/46 GREEN`) and `OpenSearchConformance` (`46/46 GREEN`) with `NodeNotReadyException` shape checks, `StartsWith` residual widening, and `AssertDisposedRepositoryThrows`, and updated `SearchEngineDialectAndFilterUnitSpec` (`6/6`) and `OpenSearchDialectAndFilterUnitSpec` (`5/5`).

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,827` files); `forge-verify -Adapter ElasticSearch -Plane vector -Tier verify -Output json -NoBuild`: **`ElasticSearch` 46/46 GREEN** (`51.1s`); `forge-verify -Adapter OpenSearch -Plane vector -Tier verify -Output json -NoBuild`: **`OpenSearch` 46/46 GREEN** (`50.6s`); `SearchEngineDialectAndFilterUnitSpec`: **6/6**; `OpenSearchDialectAndFilterUnitSpec`: **5/5**; `Koan.Core.Probe.Tests`: **3/3**; `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` unchanged **37/46** (`7.2s`); `forge-verify -DockerFree -Plane record -Tier verify -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33, `InMemory` 27/27, `Json` 27/27, `Sqlite` 33/33); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; C# LOC: `SearchEngine` `11` files / `1,872` lines → **`9` files / `1,660` lines**, `ElasticSearch` `8` files → **`6` files / `232` lines**, `OpenSearch` `8` files → **`6` files / `241` lines**.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V10): Chroma

Completed card `V10` (`97/106` total cards = `91.5%`; **`6/11` vector stores converged**, closing Chroma's `R13`, `R21`, `R22`, `R26`, `R31`, `R60`):

1. **Null-comparison & numeric-range pushdown guards (`FilterSupport.cs`, `FilterSplitter.cs`):**
   - Added defaulted `SupportsNullComparison = true` and `NumericRangeOnly = false` properties to `FilterSupport` and honored both (plus dotted flat keys when `!NestedPaths`) inside `FilterSplitter.IsLeafPushable` so stores whose native syntax rejects null comparisons, non-numeric ranges, or dotted paths widen cleanly to residual evaluation through `FilterWalker` without throwing.
2. **`ChromaStore<TKey>`, `ChromaHttp`, & `ChromaFilterSpelling` (`ChromaStore.cs`, `ChromaFilterSpelling.cs`, `7` files / `1,369` lines vs. `11` / `1,579`):**
   - Replaced `ChromaRepository`, `ChromaClient`, `ChromaFilter`, `ChromaRoute`, `ChromaHealthContributor`, and `ChromaDiscoveryAdapter` with `ChromaStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<JsonObject>`), `ChromaHttp` (`AdapterHttp` / `HttpProfile` with Bearer `Authorization` redaction, `FailureMap` + `ReadErrorCodes`, `RetryScope.Never` on collection create `POST` and `RetryScope.Safe` on collection/point reads, upserts, deletes, and queries), and `ChromaFilterSpelling` (`IFilterSpelling<JsonObject>` declaring `SupportsNegation = false`, `SupportsNullComparison = false`, `NumericRangeOnly = true`).
   - Implemented exact `ToCanonical` (`1 - d` Cosine, `sqrt(max(0, d))` for Chroma's squared `l2` distance, `1 - d` DotProduct), `StorageIdForm.Uuid`, collection-id refresh on stale UUID `404`s, `n_results` clamping to collection count, non-empty `where` clearing (`__koan_id != ""`), and handling Chroma's unpinned `dimension: null` before first write.
   - Removed synchronous discovery and localhost defaults (`"auto"` endpoint default in `ChromaOptions` / `ChromaOptionsConfigurator`), moved `ChromaVectorAdapterFactory` to `IVectorStoreFactory` + `IDataSourceNodeFactory` with `ChromaSourceProbe` (`IAdapterProbe`), and dropped `Microsoft.Extensions.Http` from `Koan.Data.Vector.Connector.Chroma.csproj`.
3. **Live conformance & unit proofs (`ChromaConformance.cs`, `ChromaUnitSpec.cs`, `DiscoveryProbeContractSpec.cs`):**
   - Updated `ChromaConformance` (`ExpectedCandidatesConsidered => 2`, `ConfigureSpaces` + `NodeNotReadyException` in `ProveV01SpacePlan`, `1d / 6d` Euclidean assertion in `ProveV08Similarity`, residual-widening `StartsWith`/`Not`/`Exists`/non-numeric-range/dotted/`null` assertions in `ProveV13Filter`, `AssertDisposedRepositoryThrows`) -> **`Chroma` 46/46 GREEN** (up from 37/46 baseline!).
   - Removed Chroma from `Koan.Core.Probe.Tests` (`2/2` remaining: Milvus, Weaviate), and added `ChromaUnitSpec` (`3/3`) verifying `ToCanonical`, `FilterWalker.Walk` residual splitting, `BuildClearWhere`, `ChromaHttp.Failures` / `ReadErrorCodes`, and `ChromaSourceProbe`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Warning(s), 0 Error(s)**; `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,823` files); `forge-verify -Adapter Chroma -Plane vector -Tier verify -Output json -NoBuild`: **`Chroma` 46/46 GREEN** (`0` failed, `0` skips, `17.2s`); `ChromaUnitSpec`: **3/3**; `Koan.Tests.Data.Core` (`FilterSplitter|FilterWalker|VectorFilteringSpec`): **16/16**; `Koan.Core.Probe.Tests`: **2/2** (Chroma row removed); `forge-verify -DockerFree -Plane vector -Tier verify -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` unchanged **37/46** (`7.6s`); `forge-verify -DockerFree -Plane record -Tier verify -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33 `102.7s`, `InMemory` 27/27 `4.2s`, `Json` 27/27 `6.6s`, `Sqlite` 33/33 `20.1s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; `Chroma` C# LOC: `11` files / `1,579` lines → **`7` files / `1,369` lines**.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V11): Milvus

Completed card `V11` (`98/106` total cards = `92.5%`; **`7/11` vector stores converged**, closing Milvus's `R13`, `R21`, `R22`, `R26`, `R31`, `R60`):

1. **`MilvusStore<TKey>`, `MilvusHttp`, & `MilvusFilterSpelling` (`MilvusStore.cs`, `MilvusFilterSpelling.cs`, `8` files / `1,821` lines vs. `12` / `1,503`):**
   - Replaced `MilvusRepository`, `MilvusClient`, `MilvusFilter`, `MilvusRoute`, `MilvusHealthContributor`, and `MilvusDiscoveryAdapter` with `MilvusStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<string>`, `IVisibilityBarrier`), `MilvusHttp` (`AdapterHttp` / `HttpProfile` with Bearer `Authorization` redaction, HTTP + Milvus REST v2 wire-code `FailureMap` and `ReadErrorCodes` with zero message-text matching, `RetryScope.Never` on collection creation and `RetryScope.Safe` on collection/entity reads, loads, upserts, deletes, queries, and searches), and `MilvusFilterSpelling` (`IFilterSpelling<string>` declaring `SupportsNegation = false` while spelling `Ne`, `Nin`, and `HasNone` with explicit `(<path> is null or ...)` over `koan_metadata[...]`, formatted directly without reflection `JsonSerializer.Serialize`).
   - Implemented exact `ToCanonical` (`nativeScore` Cosine, `sqrt(max(0, nativeScore))` for Milvus's squared `L2` distance, `nativeScore` DotProduct), `StorageIdForm.Hex(64)`, host-clock `VectorVisibilityPoll.WaitUntil` for collection load state, `IVisibilityBarrier.MakeVisible`, and post-delete clear confirmation, `1804` load-retry bounding, AOT-safe UTF-8 JSON `ContractField` hashing, and pure filterable `koan_metadata` JSON alongside `koan_payload` (`VectorMetadata.ToJson`).
   - Removed synchronous discovery and localhost defaults (`"auto"` endpoint default in `MilvusOptions` / `MilvusOptionsConfigurator`), moved `MilvusVectorAdapterFactory` to `IVectorStoreFactory` + `IDataSourceNodeFactory` with `MilvusSourceProbe` (`IAdapterProbe`), and dropped `Microsoft.Extensions.Http` from `Koan.Data.Vector.Connector.Milvus.csproj`.
2. **Live conformance & unit proofs (`MilvusConformance.cs`, `MilvusUnitSpec.cs`, `DiscoveryProbeContractSpec.cs`):**
   - Updated `MilvusConformance` (`ExpectedCandidatesConsidered => 2`, `ConfigureSpaces` + `NodeNotReadyException` in `ProveV01SpacePlan`, residual-widening `Gt`/`StartsWith` assertions in `ProveV13Filter`, `AssertDisposedRepositoryThrows`) -> **`Milvus` 46/46 GREEN** (up from 40/46 baseline!).
   - Removed Milvus from `Koan.Core.Probe.Tests` (`1/1` remaining: Weaviate), and added `MilvusUnitSpec` (`4/4`) verifying `ToCanonical`, `FilterWalker.Walk` residual splitting, `MilvusHttp.Failures` / `ReadErrorCodes`, `CollectionName` normalization, and `MilvusSourceProbe`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (`Milvus` **0w/0e**; 3 unrelated pre-existing warnings in Gemini/Jobs/Identity); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,819` files); `forge-verify -Adapter Milvus -Plane vector -Tier verify -Output json -NoBuild -DeadlineSeconds 360`: **`Milvus` 46/46 GREEN** (`0` failed, `0` skips, `169.4s`); `MilvusUnitSpec`: **4/4**; `Koan.Core.Probe.Tests`: **1/1** (Milvus row removed); `forge-verify -DockerFree -Plane vector -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` unchanged **37/46** (`7.4s`); `forge-verify -DockerFree -Plane record -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33 `104.1s`, `InMemory` 27/27 `3.9s`, `Json` 27/27 `6.3s`, `Sqlite` 33/33 `20.9s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; `Milvus` C# LOC: `12` files / `1,503` lines → **`8` files / `1,821` lines**.

### 2026-12-07 — Wave 5 — Phase 3 Vector (V12): Weaviate

Completed card `V12` (`99/106` total cards = `93.4%`; **`8/11` vector stores converged**, closing **`R13`** and Weaviate's `R21`, `R22`, `R26`, `R31`, `R60`):

1. **`WeaviateStore<TKey>`, `WeaviateHttp`, & `WeaviateFilterSpelling` (`WeaviateStore.cs`, `WeaviateFilterSpelling.cs`, `8` files / `1,460` lines vs. `12` / `1,522`):**
   - Replaced `WeaviateRepository`, `WeaviateClient`, `WeaviateFilter`, `WeaviateRoute`, `WeaviateHealthContributor`, and `WeaviateDiscoveryAdapter` with `WeaviateStore<TKey>` (`IVectorStore<TKey>`, `IVectorSpaceShape`, `IFilteredNearest<string>`, `IVisibilityBarrier`), `WeaviateHttp` (`AdapterHttp` / `HttpProfile` with Bearer `Authorization` redaction, HTTP status `FailureMap` + `ReadErrorCodes`, `RetryScope.Never` on schema `POST` and object `POST`, and `RetryScope.Safe` on schema/object `GET`, object `PUT`/`DELETE`, `v1/graphql`, and `v1/nodes`), and `WeaviateFilterSpelling` (`koanTerms` `IFilterSpelling<string>` declaring `SupportsNegation = false` with scope term projection `s.*` and decimal-normalized numeric tokens).
   - Implemented exact `ToCanonical` (`1 - d` Cosine, `sqrt(max(0, d))` for `l2-squared`, `-d` DotProduct), `StorageIdForm.Uuid`, host-clock `VectorVisibilityPoll.WaitUntil` over `v1/nodes/{class}?output=verbose`, and AOT-safe UTF-8 JSON `ContractMarker` encoding/inspection.
   - Removed synchronous discovery and localhost defaults (`"auto"` endpoint default in `WeaviateOptions` / `WeaviateOptionsConfigurator`), moved `WeaviateVectorAdapterFactory` to `IVectorStoreFactory` + `IDataSourceNodeFactory` with `WeaviateSourceProbe` (`IAdapterProbe` on `/v1/.well-known/ready`), and dropped `Microsoft.Extensions.Http` from `Koan.Data.Vector.Connector.Weaviate.csproj`.
2. **Live conformance, unit, & probe proofs (`WeaviateConformance.cs`, `WeaviateUnitSpec.cs`, `DiscoveryProbeContractSpec.cs`):**
   - Updated `WeaviateConformance` (dropped legacy `ExpectedBulkCapabilities => false`, added `ExpectedCandidatesConsidered => 2`, `ConfigureSpaces` + `NodeNotReadyException` in `ProveV01SpacePlan`, residual-widening `Gt`/`StartsWith` assertions in `ProveV13Filter`, `AssertDisposedRepositoryThrows`) -> **`Weaviate` 46/46 GREEN** (up from 40/46 baseline!).
   - Graduated Weaviate out of `Koan.Core.Probe.Tests` (`0` adapter rows left, `1/1` passed), and added `WeaviateUnitSpec` (`4/4`) verifying `ToCanonical`, `WeaviateFilterSpelling`, `WeaviateHttp.Failures` / `ReadErrorCodes`, `ClassName` normalization, and `WeaviateSourceProbe`.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`: **0 Error(s)** (`Weaviate` **0w/0e**; 13 pre-existing warnings in unrelated projects); `pwsh -NoProfile -File scripts/aot-lint.ps1`: **0 hazards** (`2,815` files); `forge-verify -Adapter Weaviate -Plane vector -Tier verify -Output json -NoBuild -DeadlineSeconds 240`: **`Weaviate` 46/46 GREEN** (`0` failed, `0` skips, `40.2s`); `WeaviateUnitSpec`: **4/4**; `Koan.Core.Probe.Tests`: **1/1** (`0` rows remaining); `forge-verify -DockerFree -Plane vector -Output json -NoBuild`: `InMemory` **46/46 GREEN** (`3.7s`), `SqliteVec` unchanged **37/46** (`7.1s`); `forge-verify -DockerFree -Plane record -Output json -NoBuild`: **ALL 4 GREEN** (`DuckDb` 33/33 `102.7s`, `InMemory` 27/27 `4.0s`, `Json` 27/27 `6.1s`, `Sqlite` 33/33 `20.7s`); `docs-lint.ps1`: **0 errors**; `skills-verify.ps1 -Structure`: passed; `Weaviate` C# LOC: `12` files / `1,522` lines → **`8` files / `1,460` lines**.

### 2026-12-08 — Phase 5 (Z0, S1): clean start; one stream algorithm, the streaming fake becomes a store

**Z0.** No `Koan.Tests.*` process was running; the tree was clean (the planning documents were already committed
in `d437cce49`, and `EntityStreamingSpec.cs` was unmodified, so no wrapper patch was kept); `Koan.sln` built with
0 errors.

**S1.** `QueryStreamCoordinator.Execute`'s primitive branch is the surviving algorithm (the legacy branch goes in
`Z1`). What changed in it:

1. **Faulty-store guards moved into the identity-seek loop.** A batch that contains the row the stream continued
   from is refused with `InvalidStreamReceipt` (text kept). It is checked on the finalized batch, so it also holds
   when Koan applies the seek itself (residual): an honest store's leftover row cannot survive the seek. A store
   that took the page (`remaining is null` **and** `PaginationHandled`) and returned more than the batch is refused
   with `StreamPageLimitExceeded`. `PaginationHandled` is added to the ruling's condition: an honest store that does
   not page returns its candidates whole, and Koan takes the batch.
2. **Receipts are stream refusals.** `RefuseUnusableCandidates` runs `QueryReceiptValidator` before `Finalize` and
   maps its rejection to `InvalidStreamReceipt`, as the legacy branch did; it also refuses an order the store did
   not apply over a key that is not simple (a whole object): Koan orders every simple key itself. Both branches
   (seek loop and the one-shot non-identity read) call it.
3. **The strategy fact comes from the store's answer.** The seek loop used to record `MaterializedBulkRead` before
   it read anything, even on a store that pages and orders. It now records once, after the first receipt:
   `ProviderBoundedPaging` when the seek pushes (`Keyset.Pushes`), nothing remains for Koan, and the store paged
   and ordered; `MaterializedBulkRead` otherwise. The `Keyset.Pushes` condition came from review: on a store that
   pages but cannot take the seek, batch 1 is bounded and every later batch is a whole read.
4. **Non-identity sorts unchanged** (point 3 of the ruling; `R79`, `O4`).

**The fake is a store.** `FakeStreamingRepository` and `FakeStreamingAdapterFactory` are gone. `FakeStreamingStore`
implements `IDataStore<,>` and `IStoreQuery<,>` over a list shared per entity (`FakeStreamingRows<T>`), one store per
source binding; `FakeStreamingStoreFactory` implements `IDataStoreFactory`. Knobs: `filterSupport` and
`advertiseBoundedPaging` (declared), `sortHandled` and `paginationHandled` (honest: without them it returns its
candidates whole and says so), `ignoreFilter` and `returnOneExtraCandidate` (lies). It checks
`TestContext.Current.CancellationToken`, so a runaway stream ends when the test times out. The host still reboots
after `Reset` (ruling point 6). Every asynchronous `[Fact]`/`[Theory]` has `Timeout = 30_000`; the five synchronous
methods cannot take one in xUnit v3 and cannot run a stream.

**Ignored seek, before and after.** With the store fake and the old loop,
`A_provider_that_ignores_the_seek_is_refused_instead_of_streaming_forever` failed with "Test execution timed out
after 30000 milliseconds" and the process exited; with the guard it passes (2 store calls).

**Reclassification** (33 methods in the old file; the card's "35" counted differently):

| Test method | Verdict | Old expectation → new expectation, and why |
|---|---|---|
| `Missing_capability_rejects_before_query` | changed, renamed `A_store_without_bounded_paging_is_streamed_and_the_materialised_read_is_recorded` | `MissingProviderBoundedPaging` refusal, no query → rows 1,2,3 in two store calls (second seeks after `0002`), fact `MaterializedBulkRead`. Missing mechanism: served (ruling 1). |
| `Invalid_batch_size_rejects_before_query` (theory) | kept | invalid input |
| `Streams_exact_candidate_pages_without_counting` | kept | now proves the new strategy fact on the surviving loop |
| `Identity_order_continues_after_the_last_identity_and_keeps_the_callers_filter` | kept | ordering |
| `Descending_identity_order_continues_before_the_last_identity` | kept, strengthened | also asserts rows 3,2,1 (the fake now orders by the requested sort) |
| `A_stream_neither_skips_nor_repeats_rows_when_the_source_changes_during_the_read` (theory) | kept | ordering under change |
| `A_provider_that_ignores_the_seek_is_refused_instead_of_streaming_forever` | kept | the store lied; now against the surviving loop, with the correction text asserted |
| `A_keyset_page_continues_in_the_store_after_the_last_key_and_counts_nothing` | kept | keyset ordering |
| `A_keyset_page_on_a_provider_that_cannot_compare_in_its_store_is_refused_before_it_reads` | kept, **open question S1-Q1** | see below |
| `A_keyset_page_whose_filter_the_provider_cannot_apply_in_its_store_is_refused_before_it_reads` | kept, **S1-Q1** | reboot added: capabilities compile per host shape |
| `A_keyset_page_on_a_provider_that_does_not_apply_the_order_is_refused` | kept, **S1-Q1** | |
| `A_keyset_page_on_a_provider_without_bounded_paging_is_refused_before_it_reads` | kept, **S1-Q1** | |
| `A_keyset_order_over_a_member_that_holds_many_values_or_a_nested_object_is_refused` | kept | invalid input |
| `Materialized_item_query_preserves_null_count_intent_while_explicit_count_still_counts` | kept | |
| `First_yield_does_not_request_a_later_page` | kept | |
| `Early_dispose_does_not_fetch_another_page` | kept | |
| `Empty_residual_page_continues_to_the_next_candidate_page` | changed, renamed `A_filter_the_store_cannot_apply_is_finished_by_the_framework` | numbered candidate pages 1,2 → one unpaged, unfiltered store call; rows [3]; fact `MaterializedBulkRead`. The surviving loop does not page by number. |
| `Provider_that_does_not_handle_pagination_rejects_before_page_yield` | changed, renamed `A_store_that_does_not_page_is_paged_by_the_framework` | `PaginationNotHandled` refusal → rows 1,2,3, two store calls with the second seeking after `0002`, fact `MaterializedBulkRead`. The primitive loop meets the case: `Finalize` takes the batch. |
| `Provider_that_returns_too_many_candidates_rejects_before_page_yield` | kept | the store lied; reason `StreamPageLimitExceeded` now asserted |
| `Provider_that_does_not_handle_sort_rejects_before_page_yield` | changed, renamed `A_store_that_does_not_order_is_ordered_by_the_framework` | `StreamSortNotHandled` refusal → rows given 3,1,2 come back 1,2,3; fact `MaterializedBulkRead`. Koan orders a simple key. |
| `Business_id_member_does_not_replace_the_entity_key_tiebreaker` | kept | |
| `Caller_requested_entity_id_order_reaches_the_provider` | kept | |
| `Custom_entity_key_rejects_before_provider_io` | changed | called the coordinator with a legacy `CustomKeyRepository`, expected `QueryStreamRejectedException`/`UnsupportedStreamSort` → a decimal-keyed Entity routed to the store fake is refused before any store call with `InvalidOperationException` from `Keyset` (the one owner of the identity seek). A key with no shared order is invalid input, not a missing mechanism; only the exception type changed. |
| `Filter_field_resolution_distinguishes_the_entity_key_from_a_business_id` | kept | |
| `A_provider_that_cannot_order_the_key_is_named_in_the_refusal` | kept | invalid input (a whole object); now refused by `RefuseUnusableCandidates` on the surviving loop |
| `Orders_the_store_defines_are_streamed_and_explained` | kept, renamed `Orders_the_store_defines_are_streamed` | the "explained" fact never surfaced on either branch: `R82` |
| `Orders_proven_across_adapters_reach_the_provider` | kept | |
| `Portable_stream_sort_floor_is_exact` (theory) | kept | |
| `Pagination_rejects_an_offset_that_exceeds_the_provider_contract` | kept | invalid input |
| `Cancellation_is_checked_between_items_without_fetching_another_page` | kept | |
| `Cancellation_token_overloads_reject_before_query_when_pre_cancelled` | kept | |
| `Default_literal_calls_remain_source_compatible` | kept | |
| `Enumeration_keeps_its_initial_routing_and_registered_context_across_pages` | kept | observes the store's container (partition), its binding's source and the context axis instead of ambient `EntityContext` |

**Open design questions.**

- **S1-Q1 (keyset pages).** The card's table puts the `..._is_refused_before_it_reads` keyset cases under "served
  by the framework". Those refusals are not in the stream coordinator: they are `Data.Page` (`Data.cs:1440-1470`),
  the DATA-0170 rule that a keyset page refuses rather than paging in memory. They pass unchanged on the store
  fake. Serving them is sound only when Koan does both the comparison and the order (read the caller's pushable
  filter without the seek, then seek, order and page in memory); a store that compares the seek with its
  collation while Koan orders the rows can skip or repeat a row, which is the reason DATA-0170 gives. Ruling
  needed: serve them that way (and amend DATA-0170), or keep the refusal. Kept until answered; not widened into S1.
  **Proposed answer:** [the read-window sketch](../../initiatives/data-spine/READ-WINDOW.md) (2026-12-08, not ruled): one judge
  for the comparison (seek and order), a result take after every filter, a continuation that re-enters the store.
  Its sweep of 165 decision sites also found `R83` to `R85`.
  **Answered (owner, 2026-12-08): sketch accepted.** Keyset pages are served; the work is cards `RW1` to `RW7` in
  [phase 5](tasks/phase-5-close.md).

**Review.** A read-only adversarial workflow (three lenses, refutation per finding) confirmed three findings; all
are fixed in this commit: the strategy fact now requires the seek to push; the two "does not page" tests now prove
Koan took a two-row batch; the provider-defined-order fact was found dead (`R82`). Lower findings were not acted on.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false` 0 errors; `Koan.Tests.Data.Core` **1066/1066**
(8 m 50 s, bounded at 15 min, before the review fixes); `EntityStreamingSpec` **56/56** after them;
`forge-verify -DockerFree -Plane record -NoBuild` **GREEN** (DuckDb 33/33, InMemory 27/27, Json 27/27, Sqlite 33/33).

**Bridges.** None added. `EntityStreamingSpec` no longer uses a legacy type; the legacy branch now has no test user
in this spec.

### 2026-12-08 — Phase 5 (S2): the last legacy fakes

1. **`EntityTransferDsl.Spec.cs`.** `TransferAdapterFactory` is an `IDataStoreFactory`; its store,
   `TransferStore<TEntity>`, implements `IDataStore<,>`, `IStoreQuery<,>`, `IBulkWrite<,>` and `IBulkRemove<>` over
   one dictionary per container, so a partition is a container the store receives, not an ambient read. The hooks
   that act "while the store call is in progress" (another writer deletes or upserts) act on the container of that
   call. Two tests that read the stored row to prove the load lifecycle was not persisted now read it with
   `TransferStore.Peek(partition, id)` (the row as stored, without the pipeline's load lifecycle) instead of a
   repository `Get` under an ambient partition.
   - `Copy_InvalidPageReceipt_FailsBeforeDestinationDispatch` is replaced by
     `Copy_StoreThatDoesNotPage_IsPagedByTheFramework`. A store that says it did not page returns its candidates
     whole and Koan takes the batch (S1, ruling 1). The legacy refusal it pinned is a missing mechanism the
     framework now serves. Copy at batch 2 over 3 rows: 3 copied in 2 destination writes.
2. **`RedisCacheAdapterSpec.cs`** resolves `IDataStoreFactory`.
3. **`DataVectorSeparation.Spec.cs`**: the comment's `cref` and the message match name `IDataStoreFactory`.
4. `git grep -n -E 'IDataAdapterFactory|IRecordStoreFactory' -- tests samples tools templates` is empty.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false` 0 errors; `Koan.Tests.Data.Core` **1066/1066**
(10 m 37 s, bounded at 15 min); `Koan.Cache.Adapter.Redis.Tests` **23 passed, 1 skipped** (the expiry sweep Redis
does not offer), Docker.

**Bridges.** None added. The legacy factory contracts now have no user outside `src`.

### 2026-12-08 — Phase 5 (Z1): the bridges are deleted

Three commits: Core alone (`7485ef750`), a naming fix the Core proof found (`37c7db196`), then data (this commit).

**Core (`7485ef750`).** `IDescribesCapabilities` and `CapabilityResolver` are deleted: the resolver held nothing but
the branch that read the interface, and nothing called it outside one test. The comments in `CapabilitySet.CopyInto`
and `KoanModule` (class remarks and `Report`) no longer name it. `Koan.Core.Tests` 599/599.

**Naming (`37c7db196`).** The first `Koan.Core.Tests` run failed `AsyncSuffixConformanceSpec`. Six members with an
`Async` suffix came from earlier convergence work, not from Z1: `MongoStore.EnsureAsync`,
`VectorPipeline.IsMissingExternalReadAsync`, `VectorVariantLifecycle.ValidateAsync`/`ProvisionAsync`/`VerifyAsync`, and
`IVectorRuntime.RentAsync` with its implementation and the private `Vector.RentAsync`. They are renamed to the plain
verb; no name collided. Proof: `Koan.Core.Tests` 599/599; `Koan.Data.VectorAdapterSurface.InMemory.Tests` 49/49.

**Data (this commit).**

1. **Deleted.** `LegacyPath.cs`, `IDataAdapterFactory.cs` and `IRecordStoreFactory.cs`. `IRecordStoreFactory` was an
   empty marker, so `IDataStoreFactory` now derives `IAdapterFactory` directly and nothing moves. Also gone: the
   reflective `DataCapabilities.FromRepository`/`FromRepositoryType` with `FindInterface` and `ReadProperty`.
   `DataCapabilities.For` returns the capabilities a pipeline bound (`IHasDataCapabilities`) or an empty set. It never
   reads an object's interfaces.
2. **Users removed.**
   - `SourceBinding.Path` has no legacy arm.
   - `DataProviderCatalog` is built from `IDataStoreFactory` services alone.
   - The pipeline's constructor takes `IStorePath<TEntity, TKey> path` as its required first parameter; the `inner`
     repository and its fallback are gone (`DataService` builds it that way).
   - `RequireQuery` and `LegacyPath.QueryUnsupported` are gone: `Query` is true on every path (`PrimitivePath` sets
     it; `CachedPath` and `DelegatingStorePath` pass it through).
   - Readiness no longer tests `Primitive || UsesLegacyProvisioningReadiness`: it always ran, because every path was
     primitive.
   - `UsesPrimitiveStore` is gone. The stream coordinator recognises a pipeline by type, and
     `Data.SupportsUnorderedStream` is a type check.
3. **Renamed, not removed.** `DataSourcePlan.UsesLegacyProvisioningReadiness` is a real predicate, *Managed and
   ReadWrite: Koan may create this source's storage*. It is used by `DataLifecyclePipeline`, the DuckDB and SQLite
   providers and `RelationalStore.Schema`, so it is renamed `MayProvisionStorage`.
4. **Kept, with a register row.** `QueryStreamCoordinator.Execute`'s repository branch still has a user:
   `Data<TVariant>.Stream` hands it an `EntityVariantRepository`, which is not a pipeline. The card deletes the branch
   only "if nothing else calls them", so it stays, and the RW4 card now says its executor serves variant reads (`R86`).
5. **Comments and documents** that named the deleted contracts:
   - `IAdapterFactory`, `IStorePath`, `DataSourceRegistry` (two), `OperationOverrideDescriptor` and
     `ManagedFieldJsonInjector` (two);
   - the pipeline's class remarks ("underlying repository", "inner adapter"), `Data.UnorderedStream`,
     `ServiceCollectionExtensions`, `VectorPipeline` (a `cref` to the deleted `CurrentDataOperation`), the
     `Koan.Data.Abstractions.csproj` comment on its `InternalsVisibleTo` entries, and `EntityInterceptorPipeline.Facets`;
   - `Koan.Data.Abstractions` README (the adapter contract is now the store factory and store) and TECHNICAL, the
     `Koan.Data.Core` TECHNICAL, the SQLite TECHNICAL, `docs/guides/framework-utilities.md` and
     `docs/reference/glossary.md` (a connector implements `IDataStoreFactory`).
   - A CouchDB test named for `ManagedFieldWriteScope` is renamed `Cross_tenant_managed_values_refuse_...`.
   - `docs/engineering/adapter-standards.md` no longer cites `LegacyPath`.
   - Architecture, assessment and initiative documents that still name the old types are history and are left for `Z3`.

**The card missed three specs.** `ConditionalPublicationSemanticsSpec`, `EntityExecutionSemanticsSpec` and
`SourcePolicySpec` built the pipeline over legacy repository fakes (42 constructions). They are migrated in this
commit. Every fake is now a primitive store built on a new test helper,
`tests/Suites/Data/Core/Koan.Tests.Data.Core/Support/SpecStores.cs`:
- `SpecStores.Host` starts an `AddKoan()` host;
- `host.Path(store)` builds a `PrimitivePath` over the Entity's real binding;
- `SpecStore<TEntity,TKey>` is a dictionary-backed `IDataStore` and `IDataTargetLifecycle` that counts reads, writes
  and the readiness and provisioning steps. A store declares its optional primitives through `ICapabilitySource`, so
  "not advertised" really leaves the interface off the path.

A receipt lie a store can no longer tell (a store's `Insert` returns a bool; `WriteMany` returns no count) now comes
from a `DelegatingStorePath` decorator (`LyingPath`). Path-level observations use another one (`SpyPath`). No test was
removed and no test is flagged. The kept rows are in the worker's table; the rows that changed:

| Test method | Verdict | Old → new expectation, and why |
|---|---|---|
| `Impossible_insert_receipts_never_complete_or_replay` | changed (source of the lie) | The forged insert receipt comes from `LyingPath` over a real insert; expectation unchanged (refused, `Unknown`, no `AfterUpsert`, one insert). |
| `Get_many_normalizes_cardinality_order_duplicates_and_missing_slots`, renamed `Get_many_normalizes_order_duplicates_and_missing_slots` | changed (fixture) | The old repository returned 2 rows for 4 ids; a bulk read answers one slot per key, so the store returns 4 slots out of order. Same normalised result. The refusal of a short bulk read (`PrimitivePath.GetMany`) had no test: `Get_many_rejects_a_bulk_read_that_returns_fewer_slots_than_keys` is added (review finding). |
| `Atomic_batch_rejects_before_deferred_load_or_native_save_without_exact_seam` | changed (fixture) | "Advertises atomic but the native batch is not" cannot exist on a store: declaring and executing are one interface. The store has no `IAtomicBatch`; expectation unchanged. |
| `Batch_facade_exposes_only_the_execution_capabilities_proved_by_both_provider_and_native_batch`, renamed `..._the_store_declares` | changed | Unadvertised half: `IsAtomic` false and `ReportsItemOutcomes` true → both false. Item outcomes come only from `IAtomicBatch`; the composed batch reports counts. |
| `Inexact_bulk_receipt_is_unknown_and_never_replayed` | changed (source of the lie) | The short count comes from `LyingPath`; expectation unchanged. |
| `Exact_upsert_outcome_is_capability_and_native_seam_coupled`, renamed `..._is_served_by_the_store_path` | changed | The outcome needed an advertised repository capability; the path serves it for every store (a missing mechanism, served). Same assertions. |
| `External_read_skips_legacy_provisioning_readiness_and_dispatches_once`, renamed `External_read_validates_its_target_but_never_provisions_it` (theory) | changed | Readiness was skipped on an External source. Now readiness always runs through the binding node and provisioning is gated by `MayProvisionStorage`. Target present: validate 1, provision 0, read 1. Missing: `NodeNotReadyException`, provision 0, read 0. Not provisioning is what the old test protected. |
| `Ordinary_read_retains_legacy_readiness_until_adapters_earn_the_new_stage_contract`, renamed `Ordinary_read_provisions_a_missing_target_once_through_its_binding_node` | changed | Repository `EnsureReady` once → on a Managed/ReadWrite source a missing target is validated and provisioned once across two reads. |
| `Managed_delete_all_selects_repository_contract_once_without_instruction_probe`, renamed `..._selects_the_store_path_contract_once_...` | changed | The repository's `DeleteAll` returned a fake 7; the path's `DeleteAll` runs once over 7 seeded rows and returns the real 7. |
| `PrimitivePathUpsertOutcomeAndCapabilitiesSpec.DataCapabilities_For_resolves_value_keyed_repository_without_IHasDataCapabilities`, renamed `DataCapabilities_For_does_not_read_the_interfaces_of_a_repository_that_bound_nothing` | changed | The reflective reader is deleted: a repository that implements data interfaces but bound nothing yields an empty set. |
| `CapabilityResolverTests` (three methods) | changed | They proved the reflective reader. They now prove `For` returns bound capabilities, renames the owner, and is empty for an object that bound nothing. |

`ConditionalProbe` became a private nested type: as a public nested Entity, its binding node was readied when the host
started, so the hand-built store's lifecycle never ran and the readiness-hold test waited forever.

**Review.** A workflow ran the migration (one worker) and then three read-only lenses over the whole diff: src
correctness, spec fidelity, and completeness against the card. Each finding then went through a refutation pass. 9 of
18 survived, all fixed here:
- the stale `PrimitivePathUpsertOutcomeAndCapabilitiesSpec` test;
- the untested short bulk read;
- `CapabilityResolverTests` not proving "never reads interfaces" (now proved by the renamed parity spec above);
- the `Data.UnorderedStream` comment;
- the ledger's bridges rows;
- two dead types (`R87`, `R88`).
Refuted, among others: "`SupportsUnorderedStream` is constant" (variants make it false) and "the README example calls
`For` on a store" (it is called on the pipeline).

**Register.** `R86` (variant read → `RW4`), `R87` (`IDataRepositoryTraits` dead), `R88` (`IMutationOutcomeRepository`
dead), `R89` (`Primitive` flag constant).

**Exit.** `git grep -n -E 'IDataAdapterFactory|IRecordStoreFactory|LegacyPath<|IDescribesCapabilities|ManagedFieldWriteScope' -- src tests`
is empty. The Bridges table reads "Deleted" on every row.

**Proof.** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false` 0 errors; `Koan.Core.Tests` 599/599; the three
migrated classes 101/101 (worker); `Koan.Tests.Data.Core` **1069/1069** in four bounded runs (other classes 825 in 13 m 36 s; streaming 56 in 7 m 52 s; transfers 47 in 4 m; entities 141 in 8 m 9 s). The whole project no longer fits its 15-minute bound: host boots cost 2 to 6 s each today, and Z1 is not the cause (the transfer class takes 3 m 14 s on HEAD and 3 m 21 s with Z1). Cards `T1` to `T6` take that on; `aot-lint.ps1` OK;
`forge-verify -DockerFree -NoBuild` record GREEN (DuckDb 33, InMemory 27, Json 27, Sqlite 33), vector GREEN (InMemory 45, SqliteVec 45).

**Bridges.** None added; three deleted.

### 2026-12-08 — Phase 5 (T1, T2a): one boot measured; test hosts on a memory-resident store and their own content root

**T1** (`cf46a793f`, docs only). A throwaway probe booted a real Data.Core host five times per store: start took 9.1 to
11.4 s on the shared `.koan/data/Koan.sqlite`, 2.0 s on a fresh SQLite file and 65 to 105 ms on InMemory. The shared
file holds 2,858 tables and 2,754 indexes from earlier runs, and SQLite parses the whole schema on every connection.
Discovery costs at most 0.1 s; background workers are not a boot cost. `TEST-HOSTS.md` §1 holds the table and the
ranking. The per-class TRX moved to this slice.

**T2a.** Card `T2` splits in three: `T2a` (store posture and content root, this entry), `T2b` (`TablesAtBoot` per host)
and `T2c` (background workers off by default).

1. **Core (`ea7a97053`).** One posture, `ElectionResidency`, read once per host from `Koan:Election:Residency`
   (`Memory` or `Durable`, the default; an unknown value is refused). It sits outside `Koan:Providers`, where
   `ProviderElections` would read the value as a provider alias. `Koan.Core.Tests` 608/608.
2. **Test host (`649cee91c`).** `KoanIntegrationHost` seeds `Memory` beside the discovery switch, and each host runs
   in a temporary content root of its own, deleted on dispose (best effort); `WithContentRoot(path)` opts out.
   `KoanTestStores` holds the one-verb choices: `Durable` and `SqliteInMemory`. `KoanWebTestHost` keeps its explicit
   InMemory seed: its `memory://` connection string is valid for InMemory only.
3. **Data and vector (`128cfebfa`).** Automatic election takes a memory-resident candidate first when the posture is
   `Memory` (`StoreProfile.MemoryResident`), with the receipt `memory-residency-posture`; without one, the law is
   unchanged. A named store is required as before. The posture does not name an adapter, so a suite without the
   InMemory connector elects as it did (and only gains the content root): naming `inmemory` outright would have
   thrown in 36 of the 60 suites that use the host.

**Specs that named nothing and meant SQLite** now say so: `CompositionLockfileSpec` (records the automatic law, so it
passes `KoanTestStores.Durable`) and `TransactionGuarantee`'s atomic two-route spec (names `sqlite` for `Default`).
`StartKoanHostOwnershipSpec` boots through `StartKoan()` and a raw builder, so it supplies the posture itself; it took
38 s of the suite. Two pre-existing failures in `UniversalProvidersSwitchboardSpec` are fixed: it saved an all-zero
vector into a cosine space, which validation refuses, and behind that its raw host ran as Production, where automatic
provisioning is refused. Both fail on HEAD without T2; the spec now saves a non-zero vector and runs as `Test`.

**Measured.** `Koan.Tests.Data.Core` **1,073/1,073 in 1 m 29 s, one run** (before: about 34 minutes over four bounded
runs). Slowest classes after T2a (TRX `artifacts/test-hosts/datacore-t2a.trx`): `EntityStreamingSpec` 9.4 s,
`EntityTransferDslSpec` 6.1 s, `TransactionalOutboxSpec` 6.0 s.

**Proof.** Build 0 errors. `Koan.Tests.Data.Core` 1,073/1,073; `Koan.Testing.Tests` 28/31 (3 skipped, as before);
`Koan.Data.Connector.Sqlite.Tests` 367/367 (7 m 23 s: it names SQLite, so it still readies every table per boot:
`T2b`); the suites that reference InMemory beside another connector: Cutover 18/18, Axes.Integration 22/22, Tenancy
107/107, Storage.Catalogue 59/59, Web.Auth.Server.IntegrationTests 109/109, AI.Unit 456/456, SqliteVec vector surface
51/51; `forge-verify -DockerFree -NoBuild` GREEN (record DuckDb 33, InMemory 27, Json 27, Sqlite 33; vector InMemory 45,
SqliteVec 45).

**Not done in T2a.** File routes that resolve against the process working directory instead of the content root (Json
data, local storage, the SQLite cache, storage replica state, the blob spill, classification keys) are not isolated
by the new content root. They move to card `T5` with the rest of the process state.

### 2026-12-08 — Phase 5 (T2b, T2c, T3): SQLite readiness pooled, workers moved to T5, discovery once per process

**T2b (`e6b006308`).** A SQLite source opened every read-only connection unpooled, and readiness validates each
Entity's table twice (before and after provisioning), so a boot that readied about 150 tables opened about 300 fresh
native connections with their pragmas. The read-only connection is now pooled, and its string is registered with the
others, so disposal still clears the pool and releases the file. A fresh-file boot starts in **0.44 s instead of 1.4 s**
(probe, boots 2 to 4). `Koan.Data.Connector.Sqlite.Tests` **367/367 in 3 m 47 s** (was 7 m 23 s); `forge-verify` Sqlite
record 33/33 in 10.2 s (was 24.5 s), SqliteVec vector 45/45.

The per-host Entity set of `O8` is **not** done, and it is not a one-line change: `EntityCatalog`,
`DataApplicationManifest` and `KoanRegistry` are all process-wide in membership (`EntityDescriptor.BuildCatalog`
reads the static `Declared` set), so "the Entities this host composed" does not exist as a narrower set yet. With
InMemory as the test default `TablesAtBoot` does nothing, and on SQLite it now costs under half a second, so the
narrowing is register row `R92`, not a T card.

**T2c moved to `T5`.** T1 measured background workers as no boot cost. Turning them off by default is about isolation
between hosts, not speed, and the research found no single switch to reuse: `Koan:BackgroundServices:Enabled` stops
only Jobs and the outbox sweeper, while TTL purge, the embedding worker and the health probes each have their own
option, and three Data/AI specs wait on a worker running by default. One Core-owned worker switch goes into `T5`.

**T3 (`bb90cc612`).** The assembly closure (loaded assemblies, their references, the embedded module manifest, the
loose `Koan.*.dll` files, and the manifest loader over each) was rebuilt on every `AddKoan()`, retrying every failed
`Assembly.Load` and reading every `Koan.*.dll` from disk. One process-level owner in `AppBootstrapper` computes it once
and reuses it while the number of loaded assemblies is unchanged; a boot that finds more computes again, and a spec
that replaces the manifest loader always computes. `AddKoan()` costs **47 to 55 ms instead of 65 to 80 ms** per boot.
Proof: build 0 errors; `Koan.Core.Tests` 608/608; `Koan.Tests.Integration.Bootstrap` 25/25; `Koan.Tests.Data.Core`
**1,073/1,073 in 1 m 13 s**.


### 2026-12-08 — Phase 5 (T4): a host belongs to the flow that builds it; suites run side by side

**Core (`aa216f64e`, `54fa60404`).** `AppHost` has no process-wide fallback, no setter and no `Attach`. A host binds
itself to the flow that built it: `HostFlowBinding` hears the generic host's `HostBuilt` event, which fires inside
`Build()`, and binds `host.Services` into the current flow (opening one when there is none). Hosted services inherit
that flow; Kestrel requests enter through `KoanWebStartupFilter`; work that starts outside it enters with
`AppHost.PushScope`. Release is by reference and transparent, so hosts released out of order leave no dead provider,
and a stopped host leaves its flow before its services are disposed. The binder takes the binding at construction, so a
host whose provider is already disposed still stops (the Admin overlapping-hosts spec found that).

**Testing (`1dc9aea4d`).** Every Koan test project compiles one assembly-level xUnit hook (`tests/Shared/KoanTestFlow.cs`)
that opens a flow per test and binds the collection and class fixtures that implement `IKoanHostFixture`. Projects that
reference no Koan opt out with `KoanTestFlow=false`. About 140 test files moved from the setter to `Bind`, from save and
restore pairs to nothing, and from async-built hosts to a flow opened in the constructor. `ParallelHostsSpec` proves two
hosts started at once, each reading only its own rows, one stopping while the other keeps working. Entry points outside
xUnit open their own flow (O9): the SQLite contender process does; two specs that suppress the flow on purpose push the
host into the new one.

**DuckDb (`b42a61b8b`).** The suite took 7 m 21 s alone. A file route opened the database fresh on every use, and DuckDB
reloads the file's catalog each time with nothing holding it (probe: 44 ms per open cold, 3 ms with a connection held). A
file route now keeps its database open after the first successful open (so a read that declines creation still creates
nothing) and releases it when the host disposes the route. **109/109 in 1 m 34 s.**

**Specs stale before T4, fixed on the way:** Classification still named the `koan_row` alias that RL2 removed; GardenCoop
C04 still looked for the `Functional` source state and an empty global source after a reset (phase 4 AI 7b-a); PulseDesk
read the understand step's kind where its name now carries `Understand<T>`. SnapVault's restyle spec expected no image AI
but elected the machine's signed-in `openai-cli` and called it; the owner keeps subscription CLIs electable on every host
(2026-12-08), so the fixture now pins `Koan:Providers:Ai.Imagine` to a source that renders no images.

**The blackout.** A power loss at 15:09 left 115 zeroed copies of `Koan.Core` and `Koan.Web.OpenApi` outputs whose
timestamps looked current, so MSBuild never recopied them. They read as `FileNotFoundException` for `Koan.Core` and hung
two vector suites. They were found by scanning outputs for zero-filled PE files, deleted and rebuilt.

**Proof.** Build 0 errors; `aot-lint` OK. The 96 suites that need no Docker run in 6 parallel processes, each bounded to 5 minutes
(test processes run side by side; only builds run one at a time): **95/96 green in 7 m 24 s**, the longest suite
`Koan.Testing.Containers.Tests` at 97 s. `Koan.Core.Tests` 610/610, `Koan.Tests.Data.Core` 1,074/1,074 in 84 s,
`Koan.Data.Connector.Sqlite.Tests` 367/367 in 3 m 50 s, SnapVault 32/32. Open: `CouchbaseTransferSpecs`
`Move_between_partitions_that_differ_only_by_case_is_refused` reads 0 rows after seeding. It predates T4: the same spec
fails the same way on `c0575de7c` (a worktree at the commit before T4, 14/15). It is Couchbase's own, and goes to `C1`
triage with the rest of the adapter findings.


### 2026-12-08 — Phase 5 (T5): every catalog, posture and setting belongs to the host that composed it

T5 ran as two rounds of parallel lanes in their own worktrees, merged into `dev` by the consultant. The owner decided O10 to O16 before it started.

**Round 1, the owners.**
- **Core: one owner for composed catalogs (`9ad04aa70`, `aa9126613`).** `KoanCompositionScope.Declare`, `Attach` and `Find` do find-or-add into the collection that is composing; `Declare` can also register interface aliases. A declaration made with no host composing, or after the outermost `AddKoan` has finished, throws and names the operation.
- **Core: the composition session (`8914b4b71`).** The session owns the startup timeline. Each compose keeps its own boot report and provenance in DI. `KoanBootGate` reads `Koan:Boot:Lenient` from the host at start. `KoanEnv.Provenance` and the manifest-loader override for tests are gone.
- **Core: environment posture (`593e36eee`).** `KoanEnvironment` is per host, and `Koan.Core.Configuration` reads only the host's `IConfiguration`, never the raw process environment (O11, O12). A bug in the environment snapshot was found and fixed on the way: it bound the wrong `ReadFirst` overload and reported the environment name as `DOTNET:ENVIRONMENT`.
- **Core: the worker switch (`f61774a7a`).** Every periodic worker registers through `AddKoanWorker<T>` and starts only while `Koan:BackgroundServices:Enabled` holds (O13). Delivery and serving services stay ungated.
- **Testing (`eb32f4972`, `fc13c7f14`).** Test hosts hold their workers unless a spec asks with `WithWorkers()`. `KoanTestHost.Start` and `KoanWebTestHost.Start` take a `declare:` hook that runs inside `AddKoan`.
- **Jobs (`43e8a752d`).** The refusal of Reservation dispatch on an Inline host moved from the worker's constructor to the module's start, so it still holds when the worker is off.

**Round 2, the pillars.**
- **Communication and Identity (`f7e0e5e74`, `93fbdb250`).** Gateway and role handlers are declared into the composing host.
- **Jobs (`a59c53f8c`).** Job schedules, entity schedules and observers are declared into the composing host. `ResetSchedules` and `ResetEvents` are deleted, and the orchestrator and scheduler take the catalogs as required dependencies.
- **Analytics (`560ff1b77`).** The catalog, the golden set and the gap log live on the host's registry.
- **Canon (`23494731e`).** `CanonEntityGateway<T>` is a stateless struct facade over the host's `CanonGatewayCatalog`. `CanonGatewayRegistry`, `ICanonEntityGateway` and `Reset` are deleted.
- **Data (`789314a89`, `d971762d0`).**
  - Managed fields, operation overrides and lifecycle plans are declared only into the composing host.
  - The transition and field access evaluators are the host's own services. One owner validates transition access, at start and when a contributor merges a plan; a host with no evaluator warns once and allows (O14).
  - `AddRule` refuses on a frozen state machine.
  - `EntityMetadataProvider` is deleted.
- **`AggregateConfigs`, `AggregateConfig` and `TestHooks` are deleted (`5291e7952`, O15).** Repositories and their configuration facts belong to `IDataService`.
- **Data.AI (`c4bfb2468`, `71130bffb`).** Each host composes its own `EmbeddingPlan` and `MediaAnalysisPlan` from its filtered Entity discovery. The process registries and the AppDomain scan are gone, and the generator no longer emits the registry (O16). An assembly without the generator declares with `koan.Data.Embedding<T>()` or `koan.Data.MediaAnalysis<T>()`.
- **Environment reads (`8049f4a93` to `5e01291d9`, `eb527a3f4`).**
  - CouchDB, Couchbase, Mongo, Redis, PgVector, the vector and search credential probes, `KoanWeb.Base`, the self-hosted back-channel and the cache trace filter read their host's configuration.
  - The AI CLI home is a host setting, `Koan:Ai:Cli:Home`. The subscription CLIs stay electable on every host.
  - No spec writes a process environment variable any more.

**Overlap proof.** Every pillar adds a spec in which a declaration made in host A neither shows nor runs in host B beside it: `ComposedCatalogSpec`, `EventGatewaySpec`, `RoleCollectionSpec`, `JobsHostIsolationSpec`, `AnalyticsHostIsolationSpec`, `CanonHostIsolationSpec`, `HostOwnedAiPlansSpec`, `RepositoryHostOwnershipSpec`, `HostWorkersSpec`, `CacheTraceFilterSpec`, `AiCliHomeSpec`, and the EntityLanguage `MultiHostIsolationSpec`, which now also covers a host composing while another host is bound in the flow.

**Merge seams.**
- `AppRuntime.Discover`: both sides had removed one line, so the merge keeps neither.
- Eight AI unit specs passed the cancellation token by position.
- The Canon stage-engine spec needed workers on.
- Two Jobs specs declared event handlers before their host composed.

**Proof.** `Koan.sln` builds with 0 errors; `aot-lint` OK; `docs-lint` 0 errors; `skills-verify -Structure` passes. The 96 Docker-free suites ran in 6 lanes, each bounded to 5 minutes: **95/96 green in 7 m 23 s**. The one failure is the Couchbase case-partition spec, which predates T4 and goes to `C1`. The longest suites are `Koan.Jobs.Adapter.Sqlite.Tests` (142/142) and `Koan.Data.Connector.Sqlite.Tests` (367/367), both 278 s. Both still disable parallel tests for a reason that T4 removed; that is `T6`'s.

**Left open, with owners.**
- **To `T6`:**
  - hosts built directly (WebApplicationFactory, `Host.CreateApplicationBuilder`, `StartKoan`) still run their workers;
  - `KoanRegistry.ResetForTesting`, `Ai.Sources.Reset`, `Client.With` and `AiCategoryScope` remain;
  - the Sqlite, Anthropic, Gemini and OpenAI suites keep `DisableTestParallelization`.
- **Process reads that remain:** `Configuration.Normalize` and `CredentialResolver.TryResolve(null)` still fall back to the flow's host. The remaining ambient `KoanEnv` readers are listed in the T5 koanenv brief. Analytics controllers read the static catalog rather than `RequestServices`, and `VectorPipeline` reads managed-field provenance through `ReadScopeFold`.
- **Duplicated standards to centralise:**
  - `ServiceDiscoveryAdapterBase.ConfiguredCandidates`: the four discovery overrides each split their key lists by hand;
  - the hand-written find-or-add copies in Mapping, VectorSpace, StorageWrite, DataOperation, SocialCards and DataAxisOwnership move onto `Declare`;
  - `CommunicationHandlerCatalog.FromDiscovery` calls discovery without services;
  - `EmbeddingWorkerOptions.Enabled` does two jobs.
- **Owner awareness:**
  - `Entity.Transition(user)` gates through the host evaluator, which ignores `AgentGrants` and row predicates that HTTP and MCP apply (O17);
  - `Koan:Ai:Cli:Home` is a production key whose only consumer today is tests;
  - media-analysis types that are not Entities are no longer discovered (before, they threw at compose).

**The S1 review (`wf_fcf1ee3a-53d`, 2026-12-08) found S1 not clean.** These are verified by independent refuters:
- CouchDB judges the seek with ICU order while Koan orders ordinally, so a stream skips or repeats string keys.
- A residual filter makes every batch an unpaged read of the remaining tail, even on stores that page and take the seek.
- The job scheduler's stream fallback swallows faulty-store refusals and leaves a false Rejected fact.
- A `decimal` identity is refused as invalid input, with no stream fact.
- Specs are missing for the seek-push term, receipt mapping, the unordered seek loop and the Koan-applied seek across batches.
- The `MaterializedBulkRead` correction misdirects.
- Current docs still describe the retired stream.
- The legacy branch is still live for variant streams (Z1 did not delete it; R86).

Card `S1R` takes these. The same review explains M3's parked failure as a timing flake: S1's 30 s per-test timeout also covers the host reboots inside multi-shape streaming specs. The streaming filter passed 57/57 three times with M3 applied, so `M3` resumes from `stash@{0}` once `S1R` moves those reboots outside the timed part.

### T6: one host per shape, parallel runs on (2026-12-08)

**Law.** A suite runs its classes in parallel. It shares one host per shape and keeps tests apart by data. It stays serial only for an external, singular resource, and states that resource. `tests/README.md` and `docs/engineering/test-authoring.md` now say this (`0975c0119`); the "disable parallelization" step of "Adding a suite" is gone.

**What changed.** Six lanes worked in parallel worktrees and merged into dev. One conflict was resolved by hand, in the jobs kit's `JobsHarness` (`ClearLedger` and `Lease` share one row reset).
- **Parallel on.** Every Docker-free suite that disabled parallel tests now runs its classes in parallel, except two. Their reasons are true: `Koan.Tests.MultiNodeContention` contends for one SQLite file on purpose, and `Koan.Tests.Integration.Bootstrap.Infrastructure` is a Docker lane run by script.
- **One host per shape.**
  - `EntityStreamingSpec` boots 4 hosts instead of about 64, one per declared store profile, booted outside each test's timed body. This removes the timing flake that parked `M3`.
  - `EntityTransferDslSpec` boots 6 hosts instead of 40.
  - The jobs kit lends one host to every behaviour spec that touches only rows (`JobsHarness.Lease`, `JobBehaviorSuite.LeaseHost`). 55 of the 113 specs keep a host of their own because the scheduler, gate, pool and reaper state lives in the host, not in rows.
  - Tenancy leak and storage specs, the durable-carrier specs, SqliteVec and the Sqlite connector classes each share a fixture.
- **State that parallelism exposed, moved to its owner.**
  - `EntityDescriptor.Facet<T>()` could compile a facet twice when two hosts asked together, which recorded a warning twice (`aa915d928`).
  - A process-static tenancy segment leaked a scope dimension into other specs' hosts.
  - The durable playbook run store and the typed-answer cache belong to the host (`bde3826d8`).
  - The fail-loud boot module is armed per host by a probe in its services.
  - The assembly summary writes to the writer its caller names (`19152e155`).
  - The jobs kit's run counters belong to the test flow that reset them.
  - Each Json boot computes its own store directory, and the unsafe `JsonFixture.RootPath` is gone (`4f950fc86`).
  - Kestrel fixtures bind port 0.
- **Statics.** `KoanRegistry.ResetForTesting` is deleted (`19072dbc6`). `Ai.With` and `Ai.Scope` (the former `Client.With` and `AiCategoryScope`) stay: both are flow-local, restore on dispose and keep no static fallback. `Ai.Sources.Reset` resets the current host's election and is a product verb.
- **Hosts built directly** in the touched suites set `Koan:BackgroundServices:Enabled=false` unless the spec needs workers.
- **O17 (`bc60b341a`, `316d74c2d`).** `Entity.Transition(user)` and `States.AllowedFor` ask the gate that the HTTP route and the MCP tool ask (`EntityTransitionGate`): the write ladder, server-side agent grants, the `EntityAccess` update constraint and the row's owner.
  - `IEntityTransitionAccessEvaluator` now decides asynchronously on the entity.
  - With Koan.Web, a run with a user is gated even when the transition declares no access, as HTTP and MCP already were. A row the constraint excludes refuses with `Reason.Absent`.
  - `OneTransitionAnswerSpec` proves that HTTP, MCP and the direct call agree, both before and after an agent grant and on an excluded row.

**Proof.**
- `Koan.sln` builds with 0 errors. `aot-lint`, `docs-lint` and `skills-verify -Structure` pass.
- The 96 Docker-free suites ran on 6 lanes, each bounded to 5 minutes.
  - Queued in file order: **95/96 in 6 m 37 s**. Summed suite time fell from 2,856 s to 1,971 s.
  - Queued longest-first: **95/96 in 5 m 30 s**.
  - The one failure is again the Couchbase case-partition spec, which goes to `C1`.
- Each lane ran each of its suites three times, all green. Selected before and after times:

  | Suite | Before | After |
  |---|---|---|
  | `Koan.Jobs.Adapter.Sqlite.Tests` | 278 s | 42 s |
  | `Koan.Data.Connector.Sqlite.Tests` | 278 s | 76 s |
  | `Koan.Tests.Data.Core` | 76 s | 17 s |
  | `Koan.Mcp.Verbs.Tests` | 124 s | 27 s |
  | `Koan.Tenancy.Tests` | 57 s | 13 s |
  | `Koan.Web.Auth.Atproto.Tests` | 66 s | 25 s |
  | `Koan.Tests.AI.Unit` | 50 s | 28 s |
  | `Koan.Jobs.Tenancy.Tests` | 33 s | 6 s |

  `Koan.Tests.AI.Unit` also no longer has the two failures that predated the change.

**Left open.**
- `Koan.Data.Connector.Sqlite.Tests` is at about 76 s, not 60 s. Parallel boots in one process level off at about 8 to 10 a second, even with idle CPU. That contention in host composition or start is a Core investigation (the largest boot counts are in `SqliteHeldTransactionSpec`, `SqliteCommandSpec` and the shared conformance kits).
- Longest suites now:
  - the Couchbase web surface, at about 160 s, with mostly host boots;
  - `Koan.Testing.Containers.Tests`, at about 116 s;
  - `Koan.Identity.Sqlite.Tests`, held by one 5,000-member role spec of about 44 s;
  - DuckDb, held by one 37 s batch case.
- Several WellKnown and Mcp.Verbs classes still boot a host per fact (for example, `FieldAccessSpec` boots 21). They need per-fact partition isolation first.
- The 29 Docker suites keep `DisableTestParallelization` with a reason that T4 made false; `C1` reruns them and can drop it.
- Five Auth.Integration hosts still probe a free port before start, because the application URL is parsed while the host composes.
- Hosts built with `Host.CreateDefaultBuilder` and no content root still share the test bin directory (Auth.Integration, Streamable, Security.Trust, FieldExclusion and WellKnown). Nothing collides today.

### S1R (coordinator lane): the S1 review's coordinator findings (2026-12-08)

Branch `s1r/coordinator` from `41e7ec6b9`. The scheduler fallback (`src/Koan.Jobs`) is another lane. T6's shared
streaming fixtures are kept: one more profile (`UncomparingStore`) is one more fixture host, booted outside the timed body.

**What changed in `QueryStreamCoordinator`.** One algorithm, two read shapes, and no branch outside the pipeline.

1. **One judge for the comparison (finding: seek by the store, order by Koan).** An identity-ordered stream starts with
   the store judging the seek and the order when the seek pushes (`Keyset.Pushes`). If the first receipt shows the
   store did not apply the order, Koan judges both from then on: each read carries only the filter the store can
   apply, with no seek, no order and no take, and Koan applies the seek, the order, the filter and the batch. The
   first read has no seek, so nothing was mixed. A store that ordered an earlier batch and not a later one is refused
   (`provider-stream-sort-not-handled`): continuing in Koan's order from a key the store compared could skip or repeat.
   CouchDB's Mango (pushes `$gt` on `_id`, returns `NoSortHandled`) now takes the Koan-judged shape. Spec: a store fake
   that compares and orders identities ignoring case: Koan-judged when it does not order (`B, D, a, c`), store-judged
   when it does (`a, B, c, D`). On the old loop it returned `B, D` and ended. This is a re-plan, not a refusal, so no
   RW card is waited for; RW4 replaces it with the plan's comparison judge.
2. **Batch-bounded residual (finding: residual reads the whole tail).** When the store judges the comparison, the batch
   take is always pushed, even with a residual; Koan applies the residual to the batch, continues after the last
   *candidate*, and ends on the store's short batch (READ-WINDOW rule 2). Spec: nested-path residual over a store that
   seeks and pages: three calls, each page 1 of 2, filters `null`, `> 0002`, `> 0004`, a batch the residual empties
   does not end the stream, fact `provider-bounded-paging`.
3. **Decimal identity (finding: bare `InvalidOperationException`).** Served, as the verdict found the framework already
   serves it elsewhere (a non-identity order with the decimal tie-break; `Data.BulkRead`): an identity outside
   `string`/`Guid`/`int`/`long` takes the one-read shape, and the `materialized-bulk-read` fact names the type and the
   correction. **S1-Q2** is therefore not opened as a ruling: whether such an identity may seek in the store is the
   read plan's comparison judge (`RW3`/`RW4`). The S1 reclassification row for `Custom_entity_key_rejects_before_provider_io`
   is superseded: the case is now `A_custom_entity_key_is_read_once_and_ordered_by_the_framework`. `Keyset` keeps its
   refusal for keyset pages (`Data.Page`, S1-Q1).
4. **The fact's correction follows its condition.** `RecordMaterializedBulkRead` takes the correction from its caller.
   Stream conditions: the store cannot compare the identity; did not apply the order; did not take the batch; answered
   from every candidate in memory; the order does not lead with the identity (points at `RW7`/`R79`); the identity type
   is not proven. `Data.BulkRead` keeps the routing correction for its own two reasons. A residual is no longer a
   materialising condition. The fact is re-recorded only if the answer changes.
5. **Receipts mapped in one place.** `ReadCandidates` wraps the candidate read, the page-limit check and
   `QueryReceiptValidator` in one `QueryReceiptRejectedException` catch, so the pipeline's counterpart read (which
   validates inside `QueryCandidates`) maps to `provider-stream-receipt-invalid` like every other read.
6. **Variant streams (R86).** Refused before reading with `unsupported-variant-stream` and the root to stream. The
   repository branch, its numbered pager, the bounded-paging refusal, `RecordProviderDefinedOrder` and the reason
   constants only it used (`unsupported-stream-sort`, `provider-pagination-not-handled`,
   `stream-order-is-provider-defined`) are deleted. `missing-provider-bounded-paging` had no producer left; the review
   pass below deletes it with the scheduler catch that named it.

**Specs** (`EntityStreamingSpec`): new: unordered store over an identity stream (calls after the first carry no seek,
page or order); the case-insensitive pair; a store that stops ordering mid-stream; the unordered-page receipt lie
(`provider-stream-receipt-invalid`, the validator's correction, a `Rejected` fact); the paged residual; a store without
`Gt`/`Gte`/`Lt`/`Lte` (`UncomparingStore`: three calls, none with a seek or a page, fact `materialized-bulk-read`); the
residual over `FilterSupport.None` widened to six rows, three calls (the Koan-applied seek across batches). Tightened:
exact sort on every batch, descending call count and direction, sequences for every store-defined and proven order.
The fake gained `caseInsensitiveIds`, `ordersOnlyFirstRead` and `pageUnordered`. `EntityPolymorphismRuntimeSpec` gained
the variant refusal. Seven of the new or changed stream cases fail on the coordinator at `41e7ec6b9`; the receipt
case passes there (the mapping existed; it had no spec).

**Docs.** `src/Koan.Data.Core/TECHNICAL.md` "Streaming semantics" and `docs/guides/data/entity-access-and-streaming.md`
describe the one algorithm; the "reject before query/yield" claims in `entity-capabilities-howto.md`,
`performance.md` and `reference/web/index.md` are corrected. Open: `R79`, `R82`, `R83`, `R86` (serving), and `R76`'s
new symptom (closed by the review pass below).

#### S1R review pass (2026-12-08)

The S1R review's verified findings, on the same branch.

1. **A caller's `OrderBy(Id)` is the identity order (R76 symptom).** `QueryStreamCoordinator.IsEntityIdentifier`, which
   `EnsureTotalOrder` now uses too, matched the identity by `PropertyInfo` equality; the caller's `record => record.Id`
   reflects through the Entity type and equals neither the interface member nor the descriptor's. The stream read once,
   recorded the non-identity reason with a correction telling the caller to order by the identity (and pointing at
   `RW7`), and sent `ORDER BY Id, Id`, which SQL Server refuses. It now matches a single, non-collection member by
   name, as the filter planner and `Keyset` do, so no tie-break repeats the identity, the stream seeks in batches and
   the fact is `provider-bounded-paging`. The false fact goes with the wrong branch; no `RW3` work is pre-built.
2. **The scheduler surfaces stream refusals.** `EntityScheduleAccessor` dropped its `QueryStreamRejectedException`
   catch and its unbounded `Query` fallback: every store streams, so each refusal left (`invalid-stream-batch-size`,
   `unsupported-variant-stream`, `provider-stream-sort-not-handled`, the page limit, `provider-stream-receipt-invalid`)
   is a real error, already recorded as a `Rejected` fact, and now reaches the schedule's caller instead of an
   unbounded read the facts deny. A variant schedule is refused until `RW4` serves variant streams. The constant
   `MissingProviderBoundedPaging` is deleted. Spec: `EntityScheduleSpec.Entity_Schedule_Every_surfaces_a_stream_refusal_instead_of_reading_everything`.
3. **Every stream correction is asserted by its own text.** Non-identity order (`Order by the identity`, `RW7`), the
   unpaged store and the store without bounded paging (`applies the requested page`), the decimal identity (`Key the
   Entity by ...`), and a new memory-resident case (the fake's `materializesAllCandidates`: seeked batches, fact
   `A memory-resident store reads this way`).
4. **The guide's opening summary** (`entity-access-and-streaming.md`) agrees with its table and its consistency
   boundary: cost follows what the store does and the fact says which; ordering by the identifier yourself is the
   identity order; a caller-key stream is one read and does not drift; a numbered page still drifts.

#### S1R merge (2026-12-08)

Two lanes: the coordinator lane (above) and a scheduler lane. Each was reviewed by three lenses, its findings refuted or verified, and the verified ones repaired before the merge.
- **Scheduler (`0a0e69152`, `c7ca7afdb`, and the coordinator lane's `46157e997`).** `Schedule.Every` reads its set only through the Entity stream, and a refusal fails the run (`JobScheduler.TriggerDue` throws).
  - The materialised fallback is gone. Its only remaining case, a variant Entity, threw `NotSupportedException` from `EntityVariantRepository.Query`, so it never worked.
  - `EntityScheduleStreamSpec` proves two things: a store that streams runs the schedule in batches with a `provider-bounded-paging` fact, and a store that over-returns a page fails the run with `stream-page-limit-exceeded` after one read.
  - The scheduler lane's variant case and its Data.Core message change (`019e0e64b`) were superseded at the merge (`7fd3bf8a0`). The coordinator refuses a variant stream before it reads (`unsupported-variant-stream`), and `EntityScheduleSpec` pins that until `RW4`.
- **Flakes the full run exposed, fixed at the cause.**
  - The MCP explorer fixture probed a free port and bound it later; it now binds port 0 (`e40936424`).
  - `different_entities_run_concurrently` relied on two 60 ms jobs happening to overlap. It now uses a bounded rendezvous job (`fb1cd48c2`).

**Proof.**
- `Koan.sln` builds with 0 errors.
- The 96 Docker-free suites ran on 6 lanes, longest-first, in **5 m 19 s**. Three failures:
  - the Couchbase case-partition spec, which goes to `C1`;
  - the two flakes above, which are fixed and rerun green: Explorer 20/20 three times, Jobs Sqlite 142/142, and `Koan.Jobs.Tests` 183 passed with 8 skipped.
- The coordinator lane's `Koan.Tests.Data.Core` passed 1085/1085 three times.

**Left open.** Several test fixtures still probe a free port and bind it later (Auth.Integration, Auth.Server, the Chroma and ElasticSearch factories, `AiSeveralServersSpec`, `RootTrustSpec`). Some only need a port with nothing listening, which is safe. The Auth fixtures need their URL before the host composes, so they need a pre-bound listener handed to Kestrel. They go to `C1`.

### M3: no ambient read below the entry (2026-12-08; parked after the S1 review, resumed after S1R)

ARCH-0152 §3, in the reduced form of card `M3`: the facade captures `EntityContext` once and nothing below it reads
the static. The operation already reached every store call through `PrimitivePath` (`Z1`); what was left were the
ambient reads below the entry.

**Classification.** `git grep -n -F 'EntityContext.Current' -- 'src/*.cs'` gave 72 reads in 31 files before the
fix. A workflow classified them in four read-only lanes (connectors/AI/vector/cache, pipeline/routing,
facade/commands/transactions/outbox, Web/Jobs/Identity). Every "below" verdict and every register candidate then went
through a separate refutation pass. Five reads survived as below:

| Read | Why it is below | Fix |
|---|---|---|
| `MongoStore.cs:724` (`BindCounterpartTarget`) | A store resolved its collection from the ambient partition, beside the `ContainerName` the framework issues | `ICounterpartQueryRepository.BindCounterpartTarget(ContainerName container)`; the store returns the collection of the container it is given. `IStorePath` gains `BindCounterpartTarget(DataOperationContext)`; `PrimitivePath` resolves the operation's container, `DelegatingStorePath` and `CachedPath` forward. The pipeline binds through its path with the operation it already holds (`scope`, `lease.Scope`, the evidence capture) |
| `MongoStore.cs:782` (`CollectionName`) | A mapped collection also refused when the ambient carried a partition | Deleted: the container already carries the partition, so comparing it with the base container is the whole rule |
| `EntityInterceptorPipeline.Mutations.cs:1058` (conditional replace) | After the Guard, the store call re-read the ambient to detect a route change | Deleted. `_routeIsCurrent(_routeBinding)` still refuses a changed route; `Preparation_cannot_retarget_or_dispatch_after_cancellation(change: "route")` drives that check, not the ambient |
| `EntityInterceptorPipeline.Mutations.cs:1126` (conditional delete) | The same, for delete | Deleted, same reason |
| `EntityLifecycleJobExtensions.cs:95` (Jobs outbox enqueue) | An `AfterUpsert` lifecycle hook inside the pipeline read the ambient route into the outbox payload | Deleted with the payload's `RouteSource`, `RouteAdapter` and `RoutePartition`, and the handler's re-apply. The writer and the hook read the same ambient in the same call, so the handler's "differs from the entry" branch never ran; the entry's route, which `KoanOutboxProcessor` restores, is the only one. An older payload with the three fields still deserializes |

Refuted as below (they are entries): `VectorModelGuard.cs:60` (reached from the public migration and diagnostics
facades), `TransactionExtensions.cs:24`, `KoanOutboxWriter.cs:68` and `:114` (the place the outbox write operation is
first built).

**Entry, allowed (67 reads, 29 files after the fix).**
- Facade and Entity statics: `Data.cs` (18 reads), `EntityModelExtensions.cs:1196,1278`, `Vector.cs:302`,
  `EntityCacheEvictionCoordinator.cs:28`, `VectorModelGuard.cs:60,95,107`.
- First capture of an operation: `DataOperationContext.cs:68`, `EntityInterceptorPipeline.cs:594` (the Guard),
  `Mutations.cs:1028,1084` (before the Guard of the two conditional members), `EntityInterceptorPipeline.cs:361`
  (a self-entering diagnostic probe).
- Route decisions and carriers: `AdapterResolver.cs:47,179` (`:47` is also reached from the pre-Guard cascade
  capture, `R91`), `RoutedSource.cs:40`, `EntityRoutingCarrier.cs:22,125`.
- Commands, transactions, transfers, outbox: `CommandExtensions.cs:68,120`, `Sequence.cs:54,110,124`,
  `TransactionCoordinator.cs:837`, `TransactionExtensions.cs:14` (a doc comment), `:24`,
  `EntityTransferBuilderBase.cs:359`, `MoveTransferBuilder.cs:135`, `TransferPlace.cs:33`,
  `KoanOutboxProcessor.cs:152`, `KoanOutboxWriter.cs:68,114`, `TtlPurgeService.cs:65` (a hosted service).
- Web: `EndpointReadProof.cs:32,58`, `EntityEndpointService.cs:352,1659,2066`.
- Jobs: `JobCoordinator.cs:222,242,272,306`, `DataJobLedger.cs:80,93,265`.
- Identity (each reads `EntityContext.CurrentTransaction` inside a domain verb): `AuditChain.cs:65,70`,
  `RoleCollection.cs:556`, `RoleReads.cs:22`.
- Not a read: `StorageAttribute.cs:30` (doc text for `IgnoreAmbientPartition`; the policy is applied from the
  captured operation in `PrimitivePath.ResolveVariant`).

**Register.** Two rows for reads the reduced card cannot remove by passing an existing value:
- `R90`: lifecycle hooks carry no `DataOperationContext`. A hook that writes an outbox entry (Jobs, Events,
  Transport) reads the ambient twice in the outbox writer: `ShouldUseOutbox` decides outbox or not through
  `ResolveRouteBinding` (`:114`), and `Enqueue` takes the route (`:68`) and the carriers (`:69`). The Jobs hook
  captures carriers again (`EntityLifecycleJobExtensions.cs:95`).
- `R91`: entries that read the ambient a second time in one call: `Mutations.cs:1028,1084` (before the Guard),
  `Mutations.cs:1249` (`CaptureOnDeleteChildren`, reached from `DemandDeleteAdmissible` before the Guard, reads it
  through `SourceBindings.For` and `AdapterResolver.cs:47`),
  `EntityInterceptorPipeline.cs:594`, `TtlPurgeService.cs:65`, `Data.cs:1275`, `Sequence.cs:124`,
  `TransactionCoordinator.cs:837`, `DataJobLedger.cs:80,93,265`, and `KoanOutboxWriter.cs:68` on the Events and
  Transport routes (the facade already carried the route as a carrier). All are entries, so the rule holds; each is a
  second capture that a future plan-at-the-entry would fold.

**Tests.** The Mongo specs pass the container they bind (`MongoCounterpartQuerySpec`, `MongoInsertOnlySpec`); they
construct `ContainerName`, so `Koan.Data.Connector.Mongo.Tests` joins the CouchDB tests in the
`InternalsVisibleTo` list of `Koan.Data.Abstractions`. The Jobs outbox idempotency spec builds the smaller payload.
`docs`: the Mongo `TECHNICAL.md` names the container argument and no longer speaks of an ambient partition.

**Review.** A workflow read the diff through three lenses (correctness, completeness, ledger fidelity), and a
refutation pass checked each finding: 3 of 7 survived, all fixed here. The pre-Guard cascade read joins `R91`, `R90`
cites `:114` under `ShouldUseOutbox` instead of `Enqueue`, and the PLAN.md line is written. Also corrected: the
adapter skill's document reference (`.agents/skills/koan-create-adapter/references/document.md`) still described the
mapped-container rule as an ambient-partition check and named the deleted `ManagedFieldWriteScope`. Refuted, among
others: `IsProjectionIsolated` (a self-entering diagnostic probe) and "the delete row implies coverage that only
exists for replace" (the same `_routeIsCurrent` check guards both).

**Exit.** No read classified below remains. The data-spine `PLAN.md` records M3 closed in this reduced form.

**Proof.** `Koan.sln` builds with 0 errors; the 96 Docker-free suites on 6 lanes, longest-first: 95/96 in 5 m 16 s (the Couchbase case-partition spec goes to `C1`); `Koan.Data.Connector.Mongo.Tests` on Docker 181/181 (3 m 47 s); read census 67 reads in 29 files, all entries

**Bridges.** None added.

**Resumed after `S1R`.** M3 was parked in `git stash` while its one streaming failure was unexplained. The S1 review explained it as a timing flake: S1's 30 s per-test timeout also covered host reboots. `T6` moved the streaming boots outside each test's timed body. The stash applied cleanly on `c8e07d1a2`. The read census is unchanged since parking: 67 reads in 29 files, all of them entries. T5, T6 and S1R added no read below the entry.

**Proof.** `Koan.sln` builds with 0 errors; the 96 Docker-free suites on 6 lanes, longest-first: 95/96 in 5 m 16 s (the Couchbase case-partition spec goes to `C1`); `Koan.Data.Connector.Mongo.Tests` on Docker 181/181 (3 m 47 s); read census 67 reads in 29 files, all entries

### 2026-12-09 — Phase 5 (C1): certification of the converged tree

The first whole proof since 2026-12-02. Run from `eade783e7` (the M3 commit) with six projects at once: 126 projects,
10,689 specs, **10,464 passed, 89 failed, 136 skipped**, 45 m 39 s; 9 projects red. Build, lockfile, docs-lint,
public-docs, doc-code, skills, aot-lint and aot-verify (Sqlite) passed. Each red project was then rerun alone, one
Docker adapter at a time.

**Triage.**

| Failure | Class | Cause and fix |
|---|---|---|
| Qdrant vector 45/45 and OpenSearch vector 50/50 on rerun | environment | Docker networking failed under six-way load |
| MySql 60/60, SqlServer 106/106 (23 min alone), DynamoDb 57 + 4 skipped, Couchbase connector 50/50 on rerun | environment | the 5-minute hang detector fired under load on large identity-set specs; SqlServer is slow alone |
| `Koan.Packaging.Tests`, `DataProviderSelection` probe | convergence regression (`Z1`, the `IDataStoreFactory` contract) | the probe template still used the old factory contract; fixed `6e04e4c12` (on `dev` as `9b834405b`) |
| `Koan.Packaging.Tests`, Weaviate explicit zen-garden intent | convergence regression (`V12`, `55e2239fc`) | `V12` removed the options owner; nothing resolved a required intent on the data and vector planes. Ruling: `AdapterGraph.Reach` resolves `zen-garden://` as a required intent. Card `ZG` |
| Cutover `CrossProvider` 1 | known before 2026-12-02 (baseline `84db11d36` fails the same) | Mongo wrote an `Unspecified` `DateTime` through `ToUniversalTime` (host zone) and BSON reads back `Utc`, so the canonical compare refuses. Ruling: `Unspecified` is a UTC wall clock (`SpecifyKind`) and cutover compares equal ticks across `Unspecified` and `Utc`; fixed `dab4e2fa4` |
| Web `AdapterSurface` Couchbase 1 | convergence regression (`X2`, `0a57562b1`) | the partition was hashed case-sensitively into the collection name; fixed `8a67eed84`. The Couchbase test reset deleted from a hard-coded collection name; fixed `6b8f44b55` (the reset lists the collections the store issued and surfaces errors) |
| `aot-verify -All`, six container cells refused provisioning in Production | convergence regression (`966764baf`, the gate reads the host environment) | the script runs each cell as the Production app it is and now passes the documented consent `Koan:AllowMagicInProduction`; fixed `e4009c6f8` |
| `forge-verify -All` crashed on a TRX with no `Results` element | tooling | the script reads such a file as no outcomes; fixed `2ca00e166` |

**Also recorded.**
- The fixtures that still probe a container and then bind it (`Auth.Integration`, `Auth.Server`, Chroma,
  ElasticSearch, `AiSeveralServersSpec`, `RootTrustSpec`) are register row `R102`.
- The Docker suites keep `DisableTestParallelization` for a reason `T4` and `T6` made false (the shared host and the
  shared state are gone). Register row `R103`: remove the attribute per suite and rerun.
- The SqlServer suite takes 23 minutes alone. It was classed environment; the clustered pass gives it its own lane.
- Register row `R104` records the four regressions above, all fixed.

**Clustered pass owes** (from the fixes): the cutover spec, the Couchbase surface specs (four), the watch N1QL 4000
case in `Reset`, and `Koan.Packaging.Tests` whole.

**Bridges.** None added.

### 2026-12-09 — Phase 5 (RW1): the read window's acceptance specs

`24f1c1fff` and the review commit `6f457e74f`. The acceptance is written against the public verbs
(`Specs/ReadWindow` in `Koan.Tests.Data.Core`): one fake store with seven postures (full, numeric, unpaged, flat,
collating, unordered, uncomparing) and one with no query engine. The specs were red and `Explicit` until the rebuild;
the review made the fake hand out copies, put each posture on its own host, made the stage-order rule fail per verb
and gave the cascade spec a green control. `RW4` and `RW5` un-flagged them (see those entries). `R83`, `R84`, `R85`
were first pinned here as red specs.

### 2026-12-09 — Phase 5 (RW2): the window is one contract axis

Commits `f5df1957f`, `651b979e5`; review `5d4c928d4`, `f3b67144f`, `3737b16c8`, `f59bde355`, `28b6da45d`,
`5562c8331`. Batch mode: every touched project and every user of a changed symbol compiled; the only run was the page
order and receipt specs.

**Rulings.**
- `RW2-R1`: the declaration is per order and whole. `IStoreQuery.Window` is a `WindowSupport`; `Judges(order)` covers
  the order, the seek and the take together. A per-member answer would allow a store that seeks while Koan orders,
  which rule 1 forbids. There is no partial sort.
- `RW2-R2` (owner decision `O4`): null placement is declared once per store as `WindowSupport.Nulls` (`Low`, `High`,
  `Undeclared`; `Undeclared` means Koan judges any order whose seek can meet a null). The seven relational stores,
  Mongo and Couchbase declared `Low`; CouchDB and `PrimitivePath` judge no window. Placement was declared here and
  honoured from `RW7`.
- The seek leaves `Filter` and becomes `QueryDefinition.Seek` (`WindowSeek`); `TakeKind` is `Result` or `Batch`. A
  judging store spells the seek through its filter language (`StoreWindow.FilterWithSeek`); for a declining store the
  window is stripped and Koan applies it.
- The receipt is items, filter handled, window applied, count work, projection handled. `SortHandled`,
  `PaginationHandled`, `MaterializedAllCandidates` and `SortFullyHandled` are deleted; the sort and pagination
  receipt axes fold into `Window`.

**Review.** `5d4c928d4` withdraws the claim that RW2 changed no decision: a declined window now pages by the total
order Koan planned (the identity breaks ties), never by the store's scan order. `f3b67144f`: relational execution
re-checks the bound column's order traits. `3737b16c8`: a store with no query engine writes `store:{entity}` beside
`query:{entity}`, so two facts no longer overwrite each other (`R82` class). `28b6da45d`: a relational window the
bound column cannot order is refused before SQL is issued; a bounded read reports the window it applied and applies
the seek it was sent (Couchbase had dropped it).
- `RW2-R3`: on a fresh relational host the first windowed read over a Columns-layout member whose stored form does not
  keep order is refused (it was served Koan-sorted before RW2). Accepted as an interim refusal; register `R93`.

**Clustered pass must prove:** `aot-lint.ps1`; `Koan.Tests.Data.Core` in full, with an explicit-included run of
`Specs/ReadWindow` (compare each failure with the reason `RW1` recorded; un-flag what is green); the relational suites
(Sqlite with `SqliteStoredEncodingsSpec`, Postgres, SqlServer, DuckDb, Cockroach, `Koan.Data.Relational.Tests`);
InMemory sorting spec (the bounded fallback applies the seek); Json (`JsonUnboundedReadIsVisibleSpec` expects the
`store:` and `query:` facts); Mongo (`MongoCounterpartQuerySpec`); Couchbase, with a bounded read that has a seek, a
cap and a residual; CouchDb; DynamoDb; `Koan.Jobs.Tests`; `Koan.Web.Extensions.Tests`; `Koan.Web.WellKnown.Tests`;
cache bounded pass-through; `forge-verify -Plane record` per adapter. Watch for a store whose `Judges` says yes but
whose execution cannot spell the order: it now fails the receipt on the Window axis.

### 2026-12-09 — Phase 5 (RW3): the read plan

Commits `5937a0b17`, `696f4451e`, `bf36586e3`; review `91524fb33`. No executor used the plan yet.

- **One total-order stage** (`Sorting/TotalOrder.cs`): `EnsureOrderForPage`, `EnsureTotalOrder` and the `Keyset`
  constructor all call it, closing `R76`. Ruling: the identity follows the direction of the last member named and
  ascends when none is named (one index serves the order both ways, the reverse of an order is exact, existing keyset
  tokens keep their meaning). Numbered pages and streams with a descending last member now order ties by descending
  Id; which rows land on which page does not change.
- **The plan** (`Pipeline/Reads/ReadPlan.cs`, internal, immutable, `Compile(ReadShape, StoreReadDeclaration)`, no
  I/O): verbs List, Page, Keyset, Stream, Count, Ranked; filter classes pinned (isolation scope, counterpart conjuncts:
  store or refuse), movable (TTL and the caller's filter, split by `FilterSplitter`), Koan-only (members the store
  holds transformed); one comparison judge from `WindowSupport.Judges`; a result take never stays in the store past a
  Koan filter (the store takes a batch and the read seeks); Koan's stages run in one fixed order (reverse, scope,
  residual, comparison, take, load, evidence); one fact per read shape: code `koan.data.read.plan`, subject
  `read:{Entity}:{verb}:{order}`, reasons `store-judged`, `koan-judged`, `read-refused`.
- Fix found while writing the specs: `StoreWindow.Compares` probed the seek with null values, so a numeric-only store
  never judged a window. It now probes with a value of each member's type.
- **Review (`91524fb33`).** A numbered page and a keyset with a Koan filter seek only when the stream's `Seeks`
  predicate holds; a refused plan carries its order in the fact subject (closes `R82`); `ReadScopeFold.Classes` is
  specified. Ruling: the card's Compose-provenance classification and the removal of `ReadScopeFilter`'s merged filter
  are not delivered in `RW3` (register `R94`).
- `R93` (relational first bind) moved to `RW4`: a relational declaration is stable only after the table is bound,
  binding is I/O, and compiling the plan is pure, so the executor binds before it compiles.

Specs: `ReadPlanSpec`, 22 cases, no host (19 at the implementation, 22 after review).

**Clustered pass must prove:** the build; `Koan.Tests.Data.Core` in full (tie-break direction and the numeric host now
seeking in the store change streaming results); `Koan.Data.Relational.Tests`; the four connector projects (Mongo,
Couchbase, CouchDb, Sqlite) for the descending tie-break; `aot-lint.ps1` (`StoreWindow` uses `Enum.ToObject` and
`Convert.ChangeType` on primitives).

### 2026-12-09 — Phase 5 (RW4): one read executor

Commits `5ebe27c0f`, `ee66be765`; review `713a0e65d`. All five review findings were right.

- `ReadExecutor.cs` (a partial of `EntityInterceptorPipeline`) and `WindowRead.cs` run the plan for every Entity read:
  List, Page, Keyset, Top, Count, the aggregate fallback and Stream. The continuation is a seek over store batches
  (it continues after the last candidate and stops on the store's short batch) or one read judged by Koan.
  `QueryReceiptValidator` checks every store call, counterpart calls included.
- **Replaced:** `QueryStreamCoordinator` (deleted); in `Data.cs` the keyset and numbered paths of `Data.Page`,
  `PageCore`, `Top`, `QueryMaterialized`, `BulkRead`/`StreamCore`, `ResolveFilterSupport`, `ResolveWindow`; the use of
  `FilterPushdownCoordinator.Finalize` on Entity reads; the count and aggregate fallbacks. `EntityVariantRepository`
  serves a variant read through the root (closes `R86`). `Keyset<T>.Required()` is new: a keyset page is served on
  every posture and refused only when `Required` and the comparison is not store-judged or the candidates would be read
  whole (closes `S1-Q1`). Constants `StreamExecution`, `ProviderBoundedPaging`, `MaterializedBulkRead`,
  `UnsupportedVariantStream` are removed. DATA-0170 has a dated amendment (2026-12-09) that replaces Decision 3.
- Closed by specs un-flagged: `R83` and `R84` (`ResultTakeFollowsEveryFilterSpec`, `FilterClassesSpec`), `S1-Q1`
  (`KeysetPagesAreServedSpec`), `OneJudgeForTheComparisonSpec`, `KoanStageOrderSpec`. `MutationFeedContinuation` and
  `Widen` stayed `Explicit` for `RW5`. `R80` is closed with the coordinator.
- **Review rulings.** A read strips its `Select` whenever the Entity has a load hook, whatever `WindowRequest.Load`
  says (the pre-RW4 behaviour; whoever loads needs whole rows). An order that names a transformed member is
  Koan-judged, which means `WindowSupport.None` for that order: the store compares the stored form while the seek key
  is built from the reversed row (this widens READ-WINDOW §4 h from filters to orders; `TransformedMembers` still means
  every member but the identity until a transform says which members it rewrites). An order on a member only the
  variant declares is Koan's. New `VariantReadsSpec`; fake store `Copy` serialises by runtime type.

**Clustered pass must prove:** `Koan.Tests.Data.Core` in full (the whole `ReadWindow` namespace,
`EntityStreamingSpec`, `EntityPolymorphismRuntimeSpec`; no `Explicit` read-window spec may remain); the Jobs suites
that stream through the executor (the two schedule specs changed and were not run); the adapter AODB suites, to see
none still asserts the old fail-closed stream text; `Koan.Data.Relational.Tests`; `forge-verify -DockerFree` on both
planes; the Web and MCP suites; `aot-lint.ps1`.

### 2026-12-09 — Phase 5 (RW5): consumers off their own planners

Six commits: `8de5fde52` (Web), `e22e84273` (MCP), `6d0091d07` (relationships), `bc8e2c07b` (mutation feeds),
`ecae2beff` (Jobs), `e60a05f89` (search onto widen); review `8829a896e` (tests and docs only). The scheduler item was
already done in `S1R`.

- **Web:** the endpoint no longer pages a second time. `RepositoryHandledPagination` and the `Koan-InMemory-Paging`
  header are removed (the read plan's `koan-judged` fact is the explanation); the raw provider `q` takes its window
  inside its own branch. **MCP:** a domain verb's row bound is one Data read. **Relationships:**
  `RelationshipQueryExecutor` is one `Data.QueryWithoutCount` whose examination cap is the policy; the execution-kind
  taxonomy, `RelationshipExecutionMode`, the unbounded-scan reason code and the Web expander's key-type fork are
  deleted. **Mutation feeds:** cascade, set-null, mass delete, the TTL purge and `Data.DeleteWhere`'s non-pipeline
  fallback are streams continued by seek; `R85` is closed in code (a cascade whose first page the caller deleted no
  longer strands admitted rows). The purge reads rows the not-expired scope hides through one internal door
  (`StreamLapsed`). **Jobs:** the lane-head walk is a seek stream in chunks; counts use `Count.Where`. **Search:** one
  public `WidenRule.Until` serves full-text tier 2, hybrid, embedding and vector-orchestrator search.
- **Rulings.** Strict relationship policy is the examination cap, not a relationship-owned refusal: framework law
  refuses only when `Required`, and a cap already belongs to the cut. Strict sets no bound; `Bounded(max candidates,
  max results)` caps at the candidate limit, else the result limit, and refuses as `fallback-candidate-limit` or
  `relationship-result-limit`. A store answering whole examines the rows it returns, so the candidate limit also
  refuses those rows (`R-RW5-a`; the review tried a separate result cap and reverted it because the Json store
  declares pushdown but scans in process). Strict on a scan store now reads Koan-judged where it used to refuse
  (ARCH-0112's strict-rejects-scan sentence is superseded in TECHNICAL.md; the ADR is untouched). Full-text and
  embedding search end the result at the first hit under the minimum score or threshold where full-text used to skip
  and continue.
- Specs un-flagged and green: `MutationFeedContinuationSpec`, both `WidenSpec` cases. New or changed:
  `RelationshipQueryExecutorSpec`, `RelationshipPointwiseSpec`, `CounterpartQuerySemanticsSpec`,
  `ReadOnlyTtlPurgeSpec`, `WidenSpec.FullText`.
- Six changes have no spec that fails without them (register `R100`): the raw `q` window with `WindowApplied` false,
  removal of the `Koan-InMemory-Paging` header, the `DeleteWhere` non-pipeline feed, mass delete over the seek stream,
  the MCP domain-verb single read, the Jobs lane-head walk.

**Clustered pass must prove:** `Koan.Tests.Data.Core` in full with `MutationFeedContinuationSpec` and `WidenSpec`
unflagged; `Koan.Jobs.Tests`; the Web tests (paging, headers, `PaginationCountExecutionSpec`, governed relationship
expansion, read evidence); `Koan.Mcp` tests; `Koan.Data.AI.Tests`; the vector suites that use the orchestrator;
`Koan.Web.OpenApi` tests (the header is gone). Most likely to need a spec edit: anything asserting
`Koan-InMemory-Paging`, the relationship unbounded-scan refusal or the old relationship reason codes.

### 2026-12-09 — Phase 5 (RW6): deletions

Commit `de7539aec`; review `d5ff7190b` (docs). `FilterPushdownCoordinator.Plan`/`Finalize`, `FinalizedQuery` and
`EnsureOrderForPage` had no production caller since `RW4`; they are deleted, and the live projection-field rule moved
to the internal `StoreProjection.Ensure`. Also deleted: `IBoundedQueryRepository`, the pipeline's public
`QueryBoundedCandidates` and its raw twin, the boundary's `QueryCandidates`, the variant view's stubs, the
`DataQueryExecution` candidate helpers, `VectorFilterUnsupportedException.ForResidual` and
`Reasons.UnsupportedRegisteredOperation`. `QueryFallbackFacts` keeps its two live decisions (the computed aggregate,
the store with no query engine). The store-level `IBoundedStoreQuery` stays.

**Rulings.** Delete the parallel planner so a spec cannot pass on dead code. The refusals audit found that every
remaining read refusal in `Koan.Data.Core` is `Required`-gated, caused by a store lying in its receipt, an unorderable
key, a pinned filter the store cannot apply, or an explicit examination cap. The review widened the audit to
`EntityInterceptorPipeline.Facets.cs`: lexical `Search` refuses a caller scope that leaves a residual (a
missing-mechanism refusal, register `R95`); analytics refuses a store without the instructions capability (the caller
asked for a store-computed aggregate, so the mechanism is the ask, and it stays).

**Spec moves.** `PageOrderOwnershipSpec` deleted (`ReadPlanSpec` and the `ReadWindow` suite pin its content); two
planner-only tests deleted; `ConvergenceSpecs` proves split, push and residual against the oracle through
`FilterSplitter`; `QueryCoordinationReceiptSpec` calls `QueryReceiptValidator` directly; the bounded-candidate
assertions left `InMemorySorting.Spec` and `MongoCounterpartQuerySpec` (3 commands and 3 hydrations, not 4, an edit
made blind). The seven vector adapter docs now say an undeclared clause is a residual Koan evaluates over widening
candidates and a declared clause the adapter cannot spell throws.

**Clustered pass must prove:** `aot-lint.ps1`; `Koan.Tests.Data.Core` in full; `forge-verify -DockerFree` on both
planes; the Mongo counterpart spec (Docker); the InMemory sorting spec; the vector residual specs.

### 2026-12-09 — Phase 5 (RW7): sorted streams seek

Commits `327266ab9`, `0af3ec27f`, `f8ed9ccc4`; review `f6cd33b2e`, `8a0de4e79`, `370374e58`. Closes `R79`.

A stream, a keyset page, or a page that continues by seek in a non-identity order seeks in the store's batches,
including when an order member can hold null. `WindowSeek` gains `Nulls` and `CanHoldNull`; its predicate builds the
null segment (a null key continues within the null block and then past it; a value continues past itself and, where
nulls follow values, into the null block). The identity, last, is never null; a nullable non-final term with
`Undeclared` placement throws. The plan carries `Nulls` (the store's declared placement when the store judges, Koan's
`Low` when Koan judges) and stamps it on every seek. `Seeks()` excludes only collection or aggregate terms and an
unstable identity; those are read once in the store's order and the fact names the reason. `Keyset` drops its
"rows where set" narrowing. `TypeClassification.IsSimple` unwraps `Nullable` (an `int?` stream was refused as an
object: a real defect). Fakes that order with `InMemorySorter` declare `NullPlacement.Low`. New spec class
`SortedStreamsSeekSpec` (predicate theory over Low and High and four directions; plan cases; stream and keyset walks
over Low, High, Undeclared and Unpaged hosts); 49/49 filtered, green.

**Review.** Couchbase declares no null placement: N1QL collates MISSING before NULL while the `IS NOT VALUED` seek
matches both, so inside the null block the store orders by (missing-ness, id) and a seek by id alone can skip or
repeat rows. Ruling: declare nothing (Koan judges a seek that crosses a nullable member there) over spelling the term
as `IFMISSING(expr, NULL)`, because the latter needs a live Couchbase to prove (register `R96`). `TECHNICAL.md` states
the seek gate as built. A spec shows the null-segment probe in `StoreWindow.Compares` decides who judges.

**Clustered pass must prove:** `Koan.Tests.Data.Core` in full (watch `EntityStreamingSpec`,
`OneJudgeForTheComparisonSpec`, `KeysetPagesAreServedSpec`, `CapabilityFallbackParitySpec`, transfers);
`Koan.Jobs.Tests` (`EntityScheduleStreamSpec`); `Koan.Data.Relational.Tests`; `forge-verify -Plane record` per adapter
(relational, Mongo and Couchbase receive `IS NULL`, `$eq: null` and `IS NOT VALUED` disjuncts on nullable sorts and
string descending sorts); the Couchbase suite with a document that lacks the member beside one that holds null,
streamed and keyset-paged; `aot-lint.ps1`. Risk to measure: a descending string seek on a nulls-low store gains an
`OR IS NULL` disjunct that may weaken index range use on large relational tables (register `R101`).

### 2026-12-09 — Phase 5 (F1, F2): the HTTP source tool

`F1`: `36887125a` (the tool), `bdb3ea1ae` (Qdrant), `cb27227aa` (Weaviate). `F2`: `0a312e53f` (Chroma), `26ef09507`
(the credential setting is named by the declaration), `9591ae0a5` (Milvus), `764b2645b` (the search-engine base, so
Elasticsearch and OpenSearch), `a672aa0f6` (CouchDB). Closes the HTTP-routed part of `R81`.

`HttpSource` (`src/Koan.Data.Core/HttpSource.cs`) holds, once, what each HTTP-routed factory repeated: the route of a
source (a configured endpoint, `auto`, or an explicit intent), the credential through `CredentialResolver`, the source
node the factory declares with its probe, and the client a store sends through. A factory declares an
`HttpSourceDeclaration` (display name, configuration section, option defaults, HTTP profile, ready path, name grammar,
probe timeout, credential setting) and keeps its `[KoanService]` identity, `Provider`, `Aliases`, naming capability,
`StoreProfile` or `VectorProfile`, its own numeric limits and `CreateStore`. `HttpSourceToolSpec` holds the tool's
contract.

| Factory | Lines before | Lines after | What stays the factory's own |
|---|---|---|---|
| `QdrantVectorAdapterFactory` | 305 | 113 | profile, limits, `CreateStore` |
| `WeaviateVectorAdapterFactory` | 325 | 130 | profile, limits, `CreateStore` |
| `ChromaVectorAdapterFactory` | 330 | 162 | tenant and database |
| `MilvusVectorAdapterFactory` | 351 | 275 | database and its coded probe |
| `SearchEngineVectorAdapterFactoryBase` | 229 | 194 | a Basic sign-in (Elasticsearch, OpenSearch) |
| `CouchDbAdapterFactory` | 333 | 333 | the `couchdb://` route, Basic sign-in and `_up` probe; it reads the auto route and provisioning consent from the tool (the commit removes 24 lines of its own copies from the factory, endpoint and store) |

**Shape.** The tool does not absorb a probe that is the adapter's own (Milvus's coded probe, CouchDB's `_up`); a factory
with a native route or sign-in keeps it and calls the tool for the rest. The credential's setting name is declared (`ApiKey` unless the
declaration says `Token`), so a correction names the key the operator must set.

The card's target of about 120 lines per ported factory was met by Qdrant (113) and nearly by Weaviate (130); Chroma,
Milvus, the search base and CouchDB keep native parts (see the `Z2` entry).

**Clustered pass must prove:** `Koan.Tests.Data.Core` (`HttpSourceToolSpec`); the Qdrant, Weaviate, Chroma, Milvus,
ElasticSearch and OpenSearch vector suites and `forge-verify -Plane vector` per adapter (Docker, one at a time);
`Koan.Data.Connector.CouchDb.Tests`; `Koan.Core.Probe.Tests`.

### 2026-12-09 — Phase 5 (ZG): an explicit `zen-garden://` intent is resolved by the graph

Core: `2fa7dfb9e` (`AdapterGraph.Reach` and the new `ServiceIntent`), spec `bad3d0d29`. Data and adapters: `17e17c0d9`
(HTTP source), `cf2d33bbd` (Mongo and MongoAtlasVector), `ed81ad046` (the AI pillar's check), `7dc9ff6d0` (docs),
`a6581fb56` (the packaging probe), `9b834405b` (the `C1` probe-template fix, cherry-picked). Closes the second `C1`
packaging regression.

`Koan.Core.Orchestration.ServiceIntent` (`Is(route)`, scheme `zen-garden`) is the one rule. `AdapterGraph.Reach`
handles an intent route beside the literal `auto`, through `IServiceDiscoveryCoordinator.ResolveServiceIntent`
(`DiscoveryService ?? node id`, intent, context). Resolved, the route behaves as `auto` does (`node.Resolve`, then
`BindHttp`). Unresolved, or with no discovery on the host, the node is `Misconfigured` with the explicit-intent
diagnosis; it never calls `DiscoverService` and the probe never sees the intent. Options stay pure: `HttpSource`
carries the intent as the node's route and has `IsUnresolved(auto or intent)`, which `SearchEngine`'s Basic client and
`CouchDbRoute.Unresolved` use; `HttpSourceProbe` answers an intent with the explicit-intent result. A Mongo or
MongoAtlasVector source whose connection is an intent declares it as its own node's route; `MongoClientProvider`
opens clients only on resolved routes. Three unused `ZenGardenPrefix` constants are deleted.

**Rulings (consultant).** A reserved scheme constant in Core, not a scheme-registry lookup, so the diagnosis holds even
when `Koan.ZenGarden` is not referenced. An unsatisfied intent is `Misconfigured` (the review below adds a retry when
waiting can help). The packaging probe was adapted because it encoded the old owner: it now proves pure options, the
intent as the node route, and a `Misconfigured` explicit-intent node at reach (one required call, no automatic call).

**Left:** the other non-HTTP factories (relational, Redis, Couchbase and the rest) still treat only `auto` as
unresolved, so a store that parses its connection string directly would see `zen-garden://` and fail with a driver
parse error (register `R97`).

**Clustered pass must prove:** `Koan.Core.Tests` (`ServiceIntentReachSpec`, `NodeHttpSpec`, `AdapterGraphSpec`,
`ServiceDiscoveryPlanSpec`); `Koan.Packaging.Tests` (`SemanticActivationManifestBuildTests` whole class and
`DataProviderSelectionPackageBuildTests`); `Koan.Tests.Data.Core` (the HTTP source specs);
`Koan.Data.Connector.Mongo.Tests` (`MongoZenGardenInitializationSpec`, `MongoDatabaseRoutingSpec`, Docker for
routing); the MongoAtlasVector, Weaviate, Qdrant, Chroma, Milvus, ElasticSearch and OpenSearch surface and unit specs;
`Koan.Data.Connector.CouchDb.Tests` (its build hit a file lock on the shared temp output, so it needs a rebuild);
`Koan.Tests.AI.Unit` (`AiSourceCompositionSpec` intent cases); `forge-verify -DockerFree`; `koan.lock.json` must not
churn (it did not).

### 2026-12-09 — Phase 5 (E8): failure by code in the two vector adapters

`86cee0437` (MongoAtlasVector), `051049cbc` (RedisVector). ARCH-0153 item 8. Batch mode: the two connectors build
with 0 errors; no test ran.

- **MongoAtlasVector.** Mongo's own `FailureMap` (`MongoAdapterFactory.DataFailures`, shared as the Atlas profile's
  map) maps codes 48 `NamespaceExists`, 68 `IndexAlreadyExists`, 85 `IndexOptionsConflict` and 86
  `IndexKeySpecsConflict` to `Conflict`. A lost collection-create or search-index-create race is recognized by
  `Classify(error).Kind == Conflict`; the `error.Message.Contains("already exists")` fallback is gone. Ruling: the
  meanings live in Mongo's one map, not in a vector copy, because a code has one home. Side effect: in the Mongo data
  adapter these four codes now classify as `Conflict` (`NotCommitted`) instead of `Unknown`; no data path keyed on
  them.
- **RedisVector.** Redis gives no code, so the adapter asks before it acts. Create asks `FT._LIST` and runs
  `FT.CREATE` only when the index is absent; `TryInfo` asks `FT._LIST` before `FT.INFO` (this also removes the hidden
  lowercase `message.Contains` in `IsMissingIndex`, which the card's exit grep did not catch); the source probe asks
  `COMMAND INFO FT.CREATE` (a null entry means Search is not loaded: `MissingDependency`) and then `FT._LIST` to prove
  Search answers. Ruling on the create race (the card said to write the question and stop): when `FT.CREATE` fails,
  ask `FT._LIST` again; if the index now exists another host won and the lifecycle compares its shape, otherwise
  rethrow. That is a fact the server reports, not text. Deployment risk: a managed Redis that renames or disables
  `COMMAND` fails the probe through the generic reason path where it passed before; Redis Stack and Redis 8 allow it.

**Exit.** `git grep -n -F 'Message.Contains' -- 'src/Connectors/*.cs'` is empty.

**Clustered pass must prove:** `forge-verify -Adapter RedisVector -Plane vector` (cold create, re-create against an
existing index, a wrong-shape index detected, the probe reaching Redis Stack) and `-Adapter MongoAtlasVector -Plane
vector`; the Mongo data connector suite (the map change); `Koan.Data.VectorAdapterSurface.RedisVector.Tests` and
`.MongoAtlasVector.Tests`. If Atlas Local reports a duplicate search index with a code outside 48, 68, 85 and 86, the
create race surfaces as `AtlasRequired`; the fix is one more map entry read from the code, never a message match.

### 2026-12-09 — Phase 5 (F3): the non-HTTP factories, measured; a proposal and no code

No commit. The nine non-HTTP factories at `051049cbc`: PgVector 504 lines, Mongo 361, Couchbase 350, RedisVector 321,
DynamoDb 285, Json 285, Redis 283, MongoAtlasVector 248, SqliteVec 201; 2,838 in all.

Members repeated in at least three of the nine, with the owner that already holds the same logic:

| # | Repeated member | Where | Owner |
|---|---|---|---|
| 1 | the misconfigured descriptor (Route null, Owner null, profile, `Validate` returning `Invalid(Misconfigured, untilChanged)`), about 16 lines | 8 of 9 (all but Couchbase); also in `HttpSource`, CouchDb, InMemory, Sqlite | `DataSourceNodeDescriptor` (`Koan.Data.Abstractions`) |
| 2 | reading provisioning consent (`AllowProductionProvisioning` or `AllowProductionDdl`) | `ParseConsent` in 5 factories and 3 stores, `HttpSource.Consents`, and SqliteVec's inline read, which accepts only `AllowProductionProvisioning` (drift) | `DataSourcePlan` |
| 3 | the `auto` literal test | 5 private copies among the nine, 19 definitions in `src` | `ServiceIntent` |
| 4 | the `NodeNotReadyException` block of each `FailureMap` | 6 of 9, 20 in `src`; `MissingDependency` maps to `NotFound` in 5 (PgVector, RedisVector, MySql, SqlServer, Firebird), to `Unreachable` in 11, and is absent from 4; only RedisVector maps `NotConfigured` (drift) | `FailureMap` in `Koan.Core` |
| 5 | classify a failure, then turn its kind into a reason (`Kind == Unknown ? Unreachable : AdapterReason.From(kind)`) | 19 sites in `src`; the guard is redundant because `AdapterReason.From(Unknown)` is already `Unreachable` | `ProbeResult.From(Exception, correction)` in `Koan.Core` |
| 6 | a store's route: the configured one when concrete, else the bound node's resolved one | PgVector, Mongo, Couchbase, MongoAtlasVector, Redis, `HttpSource.Http` | the binding (`Koan.Data.Core`) |

The native parts are already shared (PgVector reuses `NpgsqlConnector` and `NpgsqlDialectHelper`, MongoAtlasVector
routes through `MongoAdapterFactory.ResolveRoute`, SqliteVec uses `SqliteConnector` and `RelationalProbe`, Dynamo uses
`AwsRoute`); two `FailureEntries` lists copy a shared one (PgVector's, Mongo's `DataFailures`).

**Proposal, card `F4`** (about 200 lines out of the nine, 7 percent, and about 250 elsewhere; no factory changes shape):
(a) `Koan.Core`, its own commit: `ServiceIntent.IsAutomatic` and `IsUnresolved` replace the 19 copies; `FailureMap`
classifies `NodeNotReadyException` by its reason with no adapter entry (`Unreachable`, `MissingDependency` and
`NotConfigured` to `Unreachable`; `Unauthenticated` to `Unauthenticated`; `Misconfigured` to `InvalidRequest`) and the
20 blocks go; `ProbeResult.From(Exception, FailureMap, correction)` removes the 19 guards. (b) `Koan.Data.Abstractions`:
`DataSourcePlan.ProvisionConsent` read once from the settings, the graph fills the descriptor from it, and the copies
go; `DataSourceNodeDescriptor.Misconfigured(...)` replaces 11 hand-built descriptors. (c) `Koan.Data.Core`: a
`Route(configured)` extension on `IDataStoreBinding`. (d) PgVector's and Mongo's maps extend the shared ones. Risk:
classification changes for the five maps that map `MissingDependency` to `NotFound`; those stores' retry behaviour must
be proved, not assumed. The consultant recommends `F4` after `Z2` and before `Z3` because `R98` and `R99` are live
drift. Whether `F4` runs before `C2` or goes to the next initiative is the owner's call.

Register: `R98`, `R99` (the two drifts), `R97` (from `ZG`).

### 2026-12-09 — Phase 5 (F1, F2, ZG, E8 review)

Commits `bc32672b5` (core fix), `43d070cdb` (core spec), `2d0cdc8e8` (HTTP source spec), `cb2e86792` (CouchDB and
Mongo specs). All three findings were right.

1. A required `zen-garden://` intent that failed once was never retried: `AdapterGraph.Place` returned
   `CouldNot(untilChanged: true)` for every unsatisfied outcome, so a container still starting left the node
   `Misconfigured`. Ruling: `AdapterDiscoveryResult` carries `UntilChanged`, set only for an invalid intent and for a
   scheme no active source handles. A source failure, an empty candidate list and an adapter failure leave it false;
   the node then takes `found.Probe?.Reason` (fallback `Misconfigured`) and a background retry is scheduled, as on the
   `auto` branch. A host with no discovery stays `untilChanged`. Its own `src/Koan.Core` commit.
2. The explicit-intent route has specs at the owners: `HttpSourceToolSpec` (declare and `Http` with an intent, the
   probe's refusal, `IsUnresolved`), `CouchDbExplicitIntentSpec`, `MongoExplicitIntentSpec` (including that
   `MongoClientProvider` throws for an unresolved foreign intent). Not covered: MongoAtlasVector's `DeclareSource`
   intent branch (its shape matches the Mongo factory).
3. A Docker-free spec classifies `MongoCommandException` codes 48, 68, 85 and 86 as `Conflict` through
   `MongoAdapterFactory.DataFailures` and pins that code 2 is not. The Redis ask-before-act path has no Docker-free spec
   (it needs a server); the `forge-verify` rows cover it.

Local checks only: `dotnet build -m` of `Koan.Core.Tests`, `Koan.Tests.Data.Core` and the CouchDB and Mongo connector
tests, and filtered runs of the five spec classes touched (green).

### 2026-12-09 — Phase 5 (Z2): measured against the baseline

Measured on the tree at `89453105d` (local `dev` after the `phase5/rw` and `phase5/f` merges). The two commands of
[BASELINE.md](BASELINE.md) §2 and §3 ran unchanged on every row; `BASELINE.md` is a dated record and is not edited.
No build or test ran (docs-only card).

**§2 Adapter sizes.** Physical lines of non-generated `.cs` under the path, `bin` and `obj` excluded. "Estimate" is the
family page's figure, summed where the baseline gives several. The sum of the baseline rows is 72,748 (the baseline's
stated total of 71,864 differs from its own row sum by 884, an inconsistency in the record) and the sum of the same
rows now is **58,401**, 20 percent less. Tracked C# under `src/Connectors` is 51,419 lines (62.3k at the start of the
convergence, 51.9k on 2026-12-08); data connectors are 37,851 (42.5k, then 38.4k).

| Adapter | Baseline | Estimate | Now | Now / estimate |
|---|---|---|---|---|
| SQLite | 3,018 | 480 | 2,032 | 4.2x |
| DuckDB | 3,583 | 370 | 2,415 | 6.5x |
| DuckDB native package | 0 | none | 0 |  |
| PostgreSQL | 758 | 100 | 837 | 8.4x |
| CockroachDB | 671 | 70 | 709 | 10.1x |
| SQL Server | 1,965 | 430 | 1,634 | 3.8x |
| MySQL | 2,387 | 420 | 2,099 | 5.0x |
| Firebird | 2,085 | 380 | 2,009 | 5.3x |
| Npgsql sub-layer | 1,689 | 550 | 1,236 | 2.2x |
| Mongo | 3,966 | 1,850 | 3,928 | 2.1x |
| CouchDB | 1,878 | 550 | 2,171 | 3.9x |
| Couchbase | 2,257 | 885 | 2,520 | 2.8x |
| InMemory (record) | 393 | 150 | 423 | 2.8x |
| Json | 1,679 | 780 | 1,485 | 1.9x |
| Redis (record) | 1,249 | 400 | 1,199 | 3.0x |
| DynamoDB | 2,238 | 650 | 1,915 | 2.9x |
| Chroma | 1,581 | 350 | 1,387 | 4.0x |
| Elasticsearch | 325 | 120 | 256 | 2.1x |
| InMemory (vector) | 591 | 150 | 410 | 2.7x |
| Milvus | 1,501 | 380 | 1,980 | 5.2x |
| MongoAtlasVector | 2,036 | 450 | 1,376 | 3.1x |
| OpenSearch | 335 | 120 | 265 | 2.2x |
| PgVector | 1,960 | 380 | 1,896 | 5.0x |
| Qdrant | 1,566 | 330 | 1,320 | 4.0x |
| RedisVector | 1,867 | 480 | 1,422 | 3.0x |
| SqliteVec | 1,060 | 260 | 697 | 2.7x |
| Weaviate | 1,525 | 420 | 1,466 | 3.5x |
| Search-engine sub-layer | 1,876 | 800 | 1,723 | 2.2x |
| Anthropic and claude CLI | 2,591 | 750 | 1,132 | 1.5x |
| ComfyUI | 1,278 | 550 | 926 | 1.7x |
| Gemini, gemini and agy CLIs | 3,104 | 1,000 | 1,580 | 1.6x |
| LM Studio | 175 | 30 | 145 | 4.8x |
| llama.cpp | 177 | 30 | 147 | 4.9x |
| Ollama | 1,394 | 350 | 762 | 2.2x |
| ONNX | 904 | 450 | 913 | 2.0x |
| OpenAI, GLM and codex CLI | 3,473 | 760 | 1,170 | 1.5x |
| OpenAI wire sub-layer | 1,303 | 900 | 1,309 | 1.5x |
| CLI sub-layer | 1,561 | 700 | 1,284 | 1.8x |
| Storage Local | 316 | 170 | 747 | 4.4x |
| Storage S3 | 1,214 | 650 | 871 | 1.3x |
| Storage Replicated | 1,082 | 450 | 862 | 1.9x |
| Cache Memory | 243 | 60 | 62 | 1.0x |
| Cache SQLite | 508 | 220 | 367 | 1.7x |
| Cache Redis (whole project) | 945 | 260 | 227 | 0.9x |
| RabbitMQ | 905 | 420 | 684 | 1.6x |
| In-process communication | 363 | 70 | 92 | 1.3x |
| Redis pub/sub (inside Cache Redis) | 243 | 70 | 0 | 0.0x |
| Auth Atproto | 2,675 | 1,600 | 2,564 | 1.6x |
| Auth Discord | 24 | 12 | 24 | 2.0x |
| Auth Google | 22 | 10 | 22 | 2.2x |
| Auth Microsoft | 216 | 60 | 210 | 3.5x |
| Auth Test | 1,102 | 650 | 1,149 | 1.8x |
| AWS shared source | 250 | none | 342 |  |

The Redis pub/sub file (243 lines in the baseline, inside Cache Redis) left the cache package when messaging moved it
to its own connector: `src/Connectors/Communication/Redis` is 180 lines now (estimate 70). `Cache Redis` is 227 lines
for the store (estimate 260).

**Adapters above twice their estimate: 33 of the 51 rows that carry one.** Each line says what the remaining lines
are. "Revised estimate" is the present size rounded up to the next 50 lines; it is the figure the next measure compares
with (owner decision `O5`: accept the gap with revised estimates). A mark in the last column means an unexplained part
and a row in [deferred-capabilities.md](../../engineering/deferred-capabilities.md) section 9.

| Adapter | Now (estimate) | What the remaining lines are | Revised | Deferred row |
|---|---|---|---|---|
| SQLite | 2,032 (480) | store spelling and store class: connector 463, provider 382, dialect 363, DDL 297, options 128, factory 15 | 2,050 | |
| DuckDB | 2,415 (370) | the analytics sink 698 (named in the baseline, outside the estimate), connector 483, provider, dialect and DDL 866, options 148 | 2,450 | |
| PostgreSQL | 837 (100) | store class (provider) 395, dialect 100, inspector 88, DDL 62, options 49; the estimate assumed the Npgsql sub-layer held more, and it holds 1,236 lines (1,689 at the baseline) | 850 | |
| CockroachDB | 709 (70) | provider 340, dialect 75, DDL 62, discovery 58, options 49; the same shape as PostgreSQL | 750 | |
| SQL Server | 1,634 (430) | dialect 415, provider 323, connector 264, DDL 206, options 40 | 1,650 | |
| MySQL | 2,099 (420) | dialect 463, DDL 436, provider 416, connector 305, options 46 | 2,100 | |
| Firebird | 2,009 (380) | connector 419, provider 406, DDL 311, options 46, and the parameter binder 398, which is outside the four named parts | 2,050 | yes |
| Npgsql sub-layer | 1,236 (550) | shared dialect helper 343, connector 341, DDL 326, full text 62: spelling for four stores | 1,250 | |
| Mongo | 3,928 (1,850) | store 1,129, spelling 525, factory 361, options 67, and the document-side native parts: codec 483, schema 428, values 227, inspector 200, neutral reader 118, source integration 108 | 3,950 | yes |
| CouchDB | 2,171 (550) | store 770, HTTP client 482, Mango spelling 343, factory 333 (the `couchdb://` route, Basic sign-in and `_up` probe stay its own), options 77, endpoint 101 | 2,200 | yes |
| Couchbase | 2,520 (885) | store 800, N1QL spelling 447, factory 350, options 75, and clusters 226, schema 180, inspector 123, neutral reader 119, source integration 104 | 2,550 | yes |
| InMemory (record) | 423 (150) | store 171, factory 147, state 52, module 33; the estimate left out the factory | 450 | |
| Redis (record) | 1,199 (400) | store 507, factory 283, and the entity plan 150 and source integration 123 | 1,200 | yes |
| DynamoDB | 1,915 (650) | store 471, factory 285, options 262, and tables 204, clients 173, batching 136 | 1,950 | yes |
| Chroma | 1,387 (350) | store 780, filter spelling 262, factory 162 (330 before `F2`; tenant and database stay its own), options 82 | 1,400 | |
| Elasticsearch | 256 (120) | dialect 126, module 46, factory 32, options 25, constants 27 | 300 | |
| InMemory (vector) | 410 (150) | store 256, factory 92, module and constants 52 | 450 | |
| Milvus | 1,980 (380) | store 1,232, filter spelling 299, factory 275 (351 before `F2`; its database and coded probe stay its own), options 66 | 2,000 | |
| MongoAtlasVector | 1,376 (450) | store 620, spelling 363, factory 248, options 33 | 1,400 | |
| OpenSearch | 265 (120) | dialect 135, module 46, factory 32, options 25, constants 27 | 300 | |
| PgVector | 1,896 (380) | store 789, factory 504, filter spelling 317, discovery adapter 106 | 1,900 | |
| Qdrant | 1,320 (330) | store 678, filter spelling 302, factory 113 (305 before `F1`), options 69 | 1,350 | |
| RedisVector | 1,422 (480) | store 711, factory 321, spelling 278 | 1,450 | |
| SqliteVec | 697 (260) | spelling 428 (the vector SQL, with native loader glue 128), store 267, factory 201 | 700 | |
| Weaviate | 1,466 (420) | store 888, filter spelling 283, factory 130 (325 before `F1`), options 62 | 1,500 | |
| Search-engine sub-layer | 1,723 (800) | store 704, filter spelling 426, factory base 194 (229 before `F2`), HTTP 145, index schema 108 | 1,750 | |
| LM Studio | 145 (30) | registration: module 38, discovery adapter 29, constants 26, service descriptor 21, options 8 | 150 | |
| llama.cpp | 147 (30) | registration: module 38, discovery adapter 29, constants 25, service descriptor 23, options 8 | 150 | |
| Ollama | 762 (350) | adapter (the store class) 537, JSON 64, constants 45, options 36 | 800 | |
| ONNX | 913 (450) | embedding adapter 580, its model loader 217, options 52 | 950 | |
| Storage Local | 747 (170) | provider 442 and the retention sweep 195, a feature the estimate did not count | 750 | yes |
| Auth Google | 22 (10) | one module | 50 | |
| Auth Microsoft | 210 (60) | issuer rule 182 and module 28; Discord and Google have no issuer rule | 250 | yes |

Rows at or under their estimate: Cache Redis and the Redis pub/sub file. Sixteen rows sit between 1x and 2x.

**Owner decision `O5` applied.** The gap is accepted with the revised estimates above. No card is opened. Nine
adapters have a part outside the four named ones (store spelling, store class, factory, options) and outside
registration: Firebird, Mongo, CouchDB, Couchbase, Redis, DynamoDB, Storage Local, Auth Microsoft, and the DuckDB
analytics sink, which the baseline already names. The first eight are rows in `deferred-capabilities.md` section 9
with the files and lines. The document-side native parts of Mongo and Couchbase repeat the same four class roles
(inspector, neutral reader, schema, source integration); a shared owner is the likely reduction and is not designed
here.

**§3 Files containing what the layers remove.** The same commands, run on this tree.

| Text | Baseline, `src/Connectors` | Now | Baseline, `src` | Now |
|---|---|---|---|---|
| `new HttpClient` | 17 | 2 | 24 | 6 |
| `new JsonSerializerOptions` | 7 | 0 | 18 | 10 |
| `DateTime.UtcNow` | 4 | 0 | 12 | 5 |
| `Message.Contains` | 3 | 0 | 4 | 0 |
| `IDescribesCapabilities` | 14 | 0 | 31 | 0 |
| `DataCaps` | 16 | 0 | 70 | 0 |
| `ManagedFieldWriteScope` | 14 | 0 | 25 | 0 |
| `EntityContext.Current` | 9 | 0 | 49 | 29 |

What remains: `new HttpClient` in `S3StorageProvider` and the Atproto `AtprotoHttp` (connectors) and in
`AdapterHttp`, `StorageServiceHelpers`, `CouchbaseFixture` and `KoanWebTestHost` (the framework's own factory and test
hosts); the 29 `EntityContext.Current` files are the entries `M3` classified (register `R90`, `R91`);
`new JsonSerializerOptions` stays in ten framework files and in no connector.

**Exit.** The tables above. The owner's ruling on the gap is `O5`, taken in advance on 2026-12-08.

### 2026-12-09 — Phase 5 (Z3): documents, skills and records (done in part)

Docs only; no `src` code, no test and no Docker. Stale names were found with `git grep` over `docs`, `.agents`,
`README.md`, `llms.txt` and `samples` for every name phase 5 removed (the `RW4` to `RW6` read vocabulary, `F1` and `F2`
copies, the `Z1` bridges, the `V16` vector bridge). Dated records (`docs/initiatives`, `docs/decisions`, `docs/archive`,
`docs/assessment`, `docs/proposals`) are evidence and were left as written.

**Done.**
- `docs/MEMORY.md`, "Durable learnings": six entries (one stream algorithm and a timeout in the test; "every card done"
  is not the outcome until the tree is measured; one judge for the window; a required intent resolves in the graph;
  ask before acting and classify by code; implement, compile, cluster, test once).
- `docs/reference/product-surface.md` regenerated with `dotnet run --project tools/Koan.Packaging -- product-surface
  --markdown docs/reference/product-surface.md`; `--check` reports the outputs current (60 claims, 102 packages). The
  generator first refused: two supported packages depend on packages no supported claim owned
  (`Sylin.Koan.Communication.Connector.Redis`, which messaging moved out of the cache package, and `Sylin.Koan.Mongo`).
  `product/claims.json` now lists the first with the Redis cache claim (it carries that claim's every-node invalidation)
  and the second with the MongoDB claim, each with its README, TECHNICAL and test evidence.
- ARCH-0151 and ARCH-0152: status Implemented, dated amendment 2026-12-09. ARCH-0152 §2 is amended to "facets by
  concern" (owner decision `O2`) and §3 to its reduced form (card `M3`). ARCH-0153 stays Accepted: only items 1 and 8
  are delivered.
- Adapter guidance: the three adapter skill references that name deleted contracts (`data.md`, `document.md`,
  `vector.md`) carry a status note naming the current ones, and `IDataAdapterFactory` and `IDescribesCapabilities`
  are corrected in the lines that used them. `docs/engineering/adding-a-connector.md`,
  `docs/architecture/adapter-and-orchestration-registration.md` and `docs/engineering/filter-vocabulary-register.md`
  name `IDataStoreFactory` and the filtered-nearest declaration; `src/Koan.Data.Vector/TECHNICAL.md` names
  `VectorPipeline` and the binding's storage variants where it named the deleted wrapper and naming helper.
- `git grep` over `docs`, `.agents` and `samples` for the removed read names (`QueryStreamCoordinator`,
  `FilterPushdownCoordinator.Plan`/`Finalize`, `IBoundedQueryRepository`, `RepositoryHandledPagination`,
  `Koan-InMemory-Paging`, `SortHandled`, `PaginationHandled`, `RelationshipExecutionMode`) finds nothing current; the
  hits that remain are dated records.

**Not done, with the reason.**
- `FINDINGS.md` statuses (card item 1): each row needs checking against the code, a separate pass.
- A rewrite of `docs/engineering/adapter-standards.md` (its status table still reads "Phase 3 in progress" and
  "Phase 4 pending") and `adding-a-connector.md` onto the converged contracts for all nine kinds (item 2).
- A rewrite of the adapter skill's `SKILL.md` and the references, and the new `key-value.md`, `storage.md`,
  `cache.md`, `messaging.md`, `auth.md` (item 3). The notes above warn a reader until then; the specs in
  `docs/initiatives/adapter-convergence/specs/` hold the converged design.
- `package-quality.json` and the connector matrix (item 4): not regenerated.
- `docs/guides/ai-vector-howto.md` code samples still use `VectorCaps` and `Vector<T>.GetCapabilities()`, and the
  `Koan.Data.Vector.Abstractions` README and TECHNICAL still describe `VectorCaps`; neither was rewritten without the
  replacement checked against the code.
- Register rows `R87`, `R88`, `R89` (dead public types and the `Primitive` capability flag): deleting them is a `src`
  change. They stay open.
- The lexical-scope residual (`R95`) is a read-path change, not a document change.

**Proof.** `pwsh scripts/docs-lint.ps1` 0 errors and `pwsh scripts/skills-verify.ps1 -Structure` pass (recorded in the
commit that carries this entry).

**Completed (Z3, second pass).**
- `FINDINGS.md`: every row has a status checked against the current source and its card. Four rows stay `Open` (`R4`,
  `V1`, `D7`, `C1`) with one residual of `R7`; register row `R105` carries them. The rest are `Done` with their card
  commit.
- `docs/engineering/adapter-standards.md` and `adding-a-connector.md` are rewritten onto the converged contracts
  (`IDataStoreFactory`/`IDataStore`, `StoreProfile`, `WindowSupport` with null placement, the one read executor, the
  HTTP source tool, `AdapterGraph.Reach` for `auto` and `zen-garden://`, failure by code) for all nine kinds.
- The adapter skill: `SKILL.md` and `data.md`, `document.md`, `vector.md`, `ai.md` are rewritten (the status notes are
  gone); `key-value.md`, `storage.md`, `cache.md`, `messaging.md` and `auth.md` are new.
- `docs/guides/ai-vector-howto.md` and the `Koan.Data.Vector.Abstractions` README and TECHNICAL no longer name
  `VectorCaps` or `GetCapabilities`; they use `Vector<T>.IsAvailable`, `Vector<T>.FilterSupport` and the store
  contracts.
- `docs/reference/package-quality.json` and `connector-matrix.md` regenerated with their scripts, and the `koan` skill
  snapshots with `scripts/update-agent-skills.ps1`.
- Still not done: `R4`, `V1`, `D7`, `C1` and the `R7` residual are `src` changes (`R105`); `.codex/skills` has no
  adapter skill; no test or build ran (docs only).

### 2026-12-09 — Phase 5 (C2): register closure

Every register row that was still open was closed with code or evidence, or deferred to
[deferred capabilities](../../engineering/deferred-capabilities.md) section 10. Decision `O18` (card `F4`, the `F3`
proposal) was ruled backlog by the consultant and is marked decided.

**Closed.**
- `R87`, `R88`, `R89` (commit `d3cc5d621`): `IDataRepositoryTraits` and `DataRepositoryTraits`,
  `IMutationOutcomeRepository<,>` and `DataCapabilities.Primitive` with `StorePathCapabilities.Primitive` are deleted.
  The conformance kit's `!caps.Primitive` branches (pushdown asserts for stores that were not on the primitive path) were
  dead and now read as the one path they already took: the pushdown helpers (`AssertPushesDown` and the like) have no
  caller from the kit and stay for the connector specs that call them. The spec's raw repository stopped listing the
  deleted interface.
- `R104` was already done (`9b834405b`; `ZG`; `8a67eed84` and `6b8f44b55`; `e4009c6f8`).
- `R11`, `R12`, `R15`, `R16`, `R19`, `R32`, `R34` (the phase 4 rows with a phase pointer and no closing record): checked
  against the source; the code they named is gone or adopted (see each row).

**Checked, found still open, deferred.**
- `R93`: `ReadExecutor` does not bind the store before `ReadPlan.Compile`, so `RW4` did not deliver it. The refusal
  of a first window on a column that does not keep order stands.
- `R94`: `ReadScopeFilter` still merges the isolation and non-isolation scopes; `ReadScopeFold.Classes` is specified and
  has no read consumer.

**Deferred.** `R90`, `R91`, `R92`, `R93`, `R94`, `R95` (data-spine plan); `R96`, `R101`, `R102`, `R103`, `R70`
(Docker or a measure); `R97`, `R98`, `R99` (card `F4`, `O18`: `R98` also needs a ruling on whether `MissingDependency`
retries); `R100` (after the rerun); `R49`, `R53`, `R56`, `R66` (older rows with no closing record; `R66` needs a
synchronous `LocalRoute` replace in Core).

**What the clustered rerun must prove.**
- The three projects below build, and the rest of the tree builds, with the deleted types and the flag gone (no
  consumer outside `src/Koan.Data.Abstractions`, `src/Koan.Data.Core` and the conformance kit named them).
- Every adapter conformance class (they derive the kit) stays green: the kit now runs the primitive branches always,
  including `SortPushdownConvergence.AssertStreams`, the hidden-capability host for set membership, collection sets and
  the identity seek, and `ReadWindow` provider-bounded streams for every store without bounded paging.
- `PrimitivePathUpsertOutcomeAndCapabilitiesSpec` stays green without the deleted interface.
- The `R100` assertions the run already covers, and `SqliteStoredEncodingsSpec` unchanged (`R93` stays open).

**Built (this slice, batch mode, no tests).** `Koan.Data.Abstractions`, `Koan.Data.Core`,
`Koan.Data.AdapterSurface.TestKit`, `Koan.Tests.Data.Core`.

**Not done at `C2`.** The certification run, branch and worktree cleanup, the product surface update and the archive
remain with the rest of card `C2`.

### 2026-12-09 — Phase 5 (C2): triage of the merged-tree clustered pass

Branch `c2/exec` from `phase5/close`. Commits `b56e37a8e`, `b8e2f50f6`, `c012ae779`, `0711ddfa1`, `c3a27b9a8`.

**Code regressions, fixed at their owner.**
- A stream Koan judges read its candidates once and handed out the snapshot, so on every store with no query engine
  (InMemory, Json, Redis, DynamoDb) and on CouchDB a row deleted ahead of the read came back and one inserted ahead was
  missed (`IdentitySeekConvergence`). Following READ-WINDOW §3 ("a whole read per call"), the plan now gives a
  Koan-judged stream over a seekable order the seek continuation with no store take. Each call reads the candidates
  whole; Koan seeks past the last row it emitted, orders and takes one batch, and ends when what remains fits one batch.
  `ReadPlanSpec`'s invariant becomes "a seek Koan judges belongs to a stream alone". `EntityStreamingSpec`'s call counts
  follow (2 or 3 calls instead of 1). The streaming guide says the cost grows with the number of batches.
- A counterpart read folded the isolation contributors twice for the outer partition (once in `Prepare`, once in
  `ExecuteCounterpartRead`) and ANDed the scope in twice. The outer operand is now the plan's `PinnedScope`, and the
  target and evidence checks fold through `FoldIsolationScope`.
- Mongo's window judge threw `MappingValueException` for a composite legacy identity when `PrimitivePath` probed the
  identity order at construction. It now answers no, and Koan judges.

**Specs that encoded the replaced structure, updated.**
- `PushdownGuard` read only `koan.data.query.fallback`, whose `query:{entity}` subject RW6 deleted, so every
  `NothingFallsBack` check had become vacuous. It now also counts a read-plan fact that is `koan-judged` or says Koan
  applies the filter the store cannot (Json unbounded read, CouchDB `$like`, Firebird collection residual).
- `QueryDispatchFailureSpec`: the message is now "not an Entity pipeline" (RW4 removed the `IQueryRepository` dispatch).
- `SourcePolicySpec` external delete-all: 1 query call. The delete feed ends on the store's short batch.
- `MongoCounterpartQuerySpec` load hook: 4 loads. RW6 removed a rejected path and left the final count at 5.

**Not mine:** Postgres/Cockroach B-09 `UInt16` parameter.

**Proof here:** Data.Core focused classes 244/244, InMemoryConformance 30/30, Json 31/31, Sqlite `PushdownGuard`
users 56/56.

**Clustered rerun must prove:** Redis, DynamoDb and CouchDB `IdentitySeekConvergence`; CouchDB and Firebird filter
convergence; the Mongo counterpart scope, legacy mapping and load-hook specs; every Docker suite that uses
`PushdownGuard`, which can now fail where it was silently green since RW6.

C2 relational: Postgres/Cockroach B-09 provider-bounded-page InvalidCastException(UInt16) fixed at the dialect parameter-binding owner. Npgsql and SqlClient have no parameter type for unsigned integers, and the Npgsql dialects had no IRelationalDialect.Bind. Any filter or seek value of a ushort/uint/ulong member therefore reached the driver raw. Added RelationalUnsignedBinding.Widen (ushort->int, uint->long, ulong->long or decimal), wired through Postgres, Cockroach and SqlServer Bind. Sqlite, DuckDb and MySql bind unsigned natively. Pure spec added; Docker rerun pending. Build clean for Relational tests and the SqlServer connector.

**Consultant ruling (cost of a Koan-judged stream).** Koan-judged streams over stores with no query engine re-read their candidates for each batch (READ-WINDOW §3, "a whole read per call"), so the cross-adapter `IdentitySeekConvergence` guarantee holds; a stream there costs one full scan per batch. The remedy is the store declaring a window, not a snapshot. The cost is recorded in [deferred capabilities](../../engineering/deferred-capabilities.md) section 10 (`R106`).

**Note for the clustered pass.** The realigned `PushdownGuard` may turn Docker suites red where Koan judges or filters: those are previously hidden findings, not regressions of this slice.

### 2026-12-09 — Phase 5 (C2): register row R105 closed

Branch `c2/r105` from `dev`. Commits `04ef1418b`, `56477fd92`, `1112e0eb3`, `28e893f69`, `c436cf9c0`.

- `C1` (`04ef1418b`): `CommunicationRouteDecision.ExceedsLimit(envelopeBytes, out published, out limit)` owns the payload-limit
  test; the five sites in `EventCoordinator`, `TransportCoordinator` and `FrameworkSignalRuntime` call it and keep their own
  exception and wording.
- `V1` (`56477fd92`): vector metadata writes an enum as its name through `EnumStorageEncoding.Format`. The name is what entity
  storage, the neutral record (`NeutralDataValue`), the comparable encoding and `VectorFilterReader` already use, and the
  filter side was already the name; the number was the one outlier. `VectorEnumEncodingSpec` (pure) compares the stored value
  with the filter comparand.
- `D7` (`1112e0eb3` Core, `28e893f69`): `AdapterOptionsConfigurator<TOptions>` moved from `Koan.Data.Core`
  (`Koan.Data.Adapters.Configuration`) to `Koan.Core.Adapters`, because `Koan.Mongo` and `Koan.Redis` are backends that reference
  Core and not Data. The Mongo connector, `Koan.Mongo`, `Koan.Redis`, SQLite and DuckDB configurators derive it; the other
  twelve configurators changed only their `using`. No call site constructs a configurator by hand.
- `R4` (`c436cf9c0`): `IsMissingStoreError` is the absent file or database only. SQLite: `FileNotFoundException` or error code 14
  (`SQLITE_CANTOPEN`). DuckDB: `IOException` (the connector throws `FileNotFoundException` for an absent file; the driver reports an
  open failure as type `Invalid`, so no driver exception counts). Firebird: the I/O error `335544344` or `335544580` (table unknown).
- `R7` residual (`c436cf9c0`): DuckDB exposes one `Constraint` error type, so the provider reads the constraint kind the driver
  names, and the map holds `Constraint:unique` as `UniqueConflict` and the other kinds as `Conflict`. This reads driver wording,
  against the "never reads message text" rule of `FailureMap`; the driver has no structured code, and
  `DuckDbFailureClassificationSpec` runs real primary-key, unique, not-null, check and foreign-key violations so a wording change
  in the driver turns it red. The relational conformance sample codes for DuckDB are now `Constraint:unique`.

**Proof here.** DuckDB suite 115/115 (embedded), SQLite suite 368/368, `VectorEnumEncodingSpec` 1/1.

**Built.** `Koan.Core`, `Koan.Communication`, `Koan.Data.Core`, `Koan.Data.Vector`, `Koan.Data.Vector.SearchEngine`, `Koan.Mongo`,
`Koan.Redis`, the Mongo, DuckDB, SQLite, Postgres, Firebird and Qdrant connectors, `Koan.Tests.Data.Core`, the DuckDB, SQLite and
Firebird test projects.

**Clustered pass must prove.** The Mongo connector and `Koan.Redis` options binding through a real host (connection string and
`auto` resolution; the configurators now take an `ILogger`); Firebird `IsMissingStoreError` against a container (an absent
database and an unknown table read as absent; a wrong password and a stopped server reach the caller); the Communication
`PayloadTooLarge` specs for events, transport and the framework signal route; the relational unique-conflict and insert-only
kits on DuckDB.

### TT · Test tiers — C2 paused (2026-12-09)

`C2` is paused at owner instruction so the certification can run on tiers instead of the 54-minute whole-suite run, where
16% of the tests cost 89% of the time. The tiers, the `KoanTier` filter, the saturation split, the surface audit and the
record are in [TEST-0004](../../decisions/TEST-0004-test-tiers.md) and
[the test-tiers initiative](../../initiatives/test-tiers/PROPOSAL.md). The certification resumes on the tiered run: Unit, Composition,
Contract and Delivery, with Saturation and Live on demand only. The "Clustered pass must prove" lists above still stand;
the specs they name run in their Contract projects.

### 2026-12-09 — Phase 5 (C2): certification and close

The epic closes here. `C2` ran on the tiered tree (see the `TT` entry). The record below is read from the run artifacts
under `artifacts/c2`; nothing was pushed (owner decision `O1` is open).

**Tiered certification run** (`artifacts/c2/ratchet.log`, `artifacts/c2/test-manifest.json`).
- The ratchet took 2055 s in all. Tools, build and lockfile passed. The test leg ended in a StrictMode crash of
  `aggregate-test-evidence.ps1` (fixed in `13af8d28c`), so the later legs did not run in that pass. They ran on the
  final tree instead (below).
- Tests: 139 of 145 projects passed. The six that failed were Cockroach, DuckDb, Couchbase, Firebird, DynamoDb and Postgres.
  Nine tests failed in those six. They were fixed in branch `c2/tier-fixes` (merged as `f7d84f917`) and in the Npgsql
  commits (`8b68c591e`, `3f1362227`: a char list and a byte list bind as arrays that move to one value past the parameter
  bound).
- Reruns: `artifacts/c2/rerun2/summary.txt` has Postgres 2 failed of 103, Cockroach 1 of 48, DuckDb 112/112,
  Firebird 57/57, DynamoDb 49 passed and 4 skipped, Couchbase 47/47. `artifacts/c2/rerun3` has Postgres 103/103 and
  Cockroach 48/48 after the Npgsql fix.

**`forge-verify -All` verify** (`artifacts/c2/rerun2/forge.log`): 23 of 25 adapters green. The two red ones were Postgres
and Cockroach, fixed and rerun in `rerun3` as above.

**aot-verify** (`artifacts/c2/aot-verify.log`): Sqlite, Postgres, MySql, SqlServer and SqlServerInvariant were green in
the tiered run (Firebird too). Cockroach and CouchDb were red, and the logs in `artifacts/c2/rerun3/aot-*.log` are those
failing runs. Branch `c2/aot-trim` fixed both: `f910a9b03` roots the Guid equality operator so an entity equality
predicate survives trimming (Cockroach: "The binary operator Equal is not defined for the types 'System.Guid'"), and
`ee42ba19e` builds CouchDb key and field arrays and Mango scalars without the serializer. The final-tree check (below)
reran every container cell green.

**Test-tiers interlude** ([TEST-0004](../../decisions/TEST-0004-test-tiers.md), [test-tiers](../../initiatives/test-tiers/PROPOSAL.md)).
The owner stopped `C2` to tier the tests. The tests leg took 54 minutes before the tiers; the whole ratchet took 34
minutes after (2055 s). The Tenancy suite went from 387 s to 14 s.

**Owner-approved surface follow-ups** (the relational kit, the slow specs) were merged. Their Docker reruns are in
`artifacts/c2/rerun4/summary.txt`: Cockroach 62/62, MySql 72/72, Firebird 71/71, Couchbase web 68 passed and 3 skipped,
and DuckDb 118/118 green. Postgres (2 failed of 112), SqlServer (2 of 113) and Sqlite (1 of 365) were red at the time of
writing. Branch `tiers/surface-fix` fixed them (`0a0febfe1`: the shared bounded-read probe is a top-level
non-generic Entity, so its source resolves; `9e9aef12b`: the abandoned-hold spec observes inside its limit) and its reruns
passed: Postgres 112/112, SqlServer 113/113, Sqlite 365/365 three times in a row. The SqlServer "a bounded Direct read that
writes is never cancelled" spec now writes 100 rows past a bound of 3 instead of 500,000, so it proves less about a cancel
landing mid-write; a real-size version belongs in SqlServer Saturation.

**Final tree** (`artifacts/c2/final`, all branches merged, `Koan.sln` 0 errors). `green-ratchet -FullDocs -VerifyAot
-SkipTests`: GREEN, every leg passed (tools, build, lockfile, docs-lint, public-docs, doc-code full, skills-lint,
aot-lint, aot-verify Sqlite) in 145 s. `aot-verify` per cell: Cockroach, CouchDb, Postgres, MySql and SqlServer GREEN on
win-x64.

**Register.** Every row is closed or deferred with a pointer.
- Closed earlier or at `C2`: see the rows and the "register closure" entry. `R35`, `R60`, `R71` and `R78` were checked
  against the source at the close: the OpenAI-compatible base, `ManagedFieldWriteScope`, `CurrentDataOperation` and
  `IRecordStoreFactory` are gone (`Z1`, ARCH-0152 `M4`), so those rows are closed by the deletions.
- Deferred, with the reason: `R18`, `R28`, `R30`, `R31`, `R33` and `R67` still described work "remaining in each family
  rebuild" with no closing record, and the source still shows it. They join the earlier deferrals (`R49`, `R53`, `R56`,
  `R66` to `R70`, `R90` to `R103`, `R106`, card `F4` under `O18`) in
  [deferred capabilities](../../engineering/deferred-capabilities.md) section 10.
- No row is open.

**Closed.** The initiative status is Closed (2026-12-09). The folder moved to `docs/archive/adapter-convergence`.
Open owner decisions: `O1` (push), `O3` (ARCH-0153 items 2 to 7, backlog), `O6` (what `dev` becomes on release), and the
`T`-card rulings `O7` to `O17` as recorded in their rows.

### 2026-12-09 — Phase 5 (C2): the closing certification run

One complete certification run on the final tree (`artifacts/c2/certify3`) is the closing proof.

- `green-ratchet -FullDocs -VerifyAot -TestProjectConcurrency 3`: **GREEN, all legs passed**, 2032 s. Tests: 145 of 145
  projects passed. Per tier (the run manifest): Composition 91 projects, 8,807 tests, 2,886 s summed; Contract 34
  projects, 2,175 tests, 5,031 s; Delivery 1 project, 12 tests, 60 s; Unit 1 project, 1 test; Saturation not run (on
  demand, 18 projects).
- `forge-verify -All -Tier verify`: 23 of 25 adapters green in the run. DuckDb and Json never reached their specs: their
  builds collided writing a deps file while forge built adapters side by side (MSB4018). Run alone they are green
  (DuckDb 50/50, Json 27/27; `forge-DuckDb.json`, `forge-Json.json`).
- What it took after the previous entry. Two earlier full runs were red:
  - Port exhaustion. The Postgres and MySql suites failed under class parallelism with socket error 10048. The cause
    was a product defect: the connectors opened a fresh unpooled connection for every transaction, read-only session,
    schema read and probe. `999f1fa23` pools them (dedicated, read-only and maintenance pools). `0dcff4797` sets
    Npgsql's pruning interval, which must not exceed the idle lifetime. The Postgres suite went from 2 m 58 s to 1 m 11 s.
  - Firebird DDL takes database-wide metadata locks, so its suite runs its classes one at a time with that reason
    stated (`e064e5105`).
- Known after the close:
  - Both items found at the close were then done. forge-verify now builds each selected project once, serially, before
    its parallel runs (`71dbe2c13`). A rerun of `forge-verify -All -Tier verify` on the final tree is **GREEN, 25 of 25
    adapters in one run**, 1,034 tests passed (`artifacts/c2/certify3/forge-final.json`).
  - The Unit tier now holds the pure specs: `Koan.Tests.Data.Core.Unit` (37 spec files, 295 tests) and
    `Koan.Classification.Tests.Unit` (5 spec files, 52 tests) were split from their Composition projects
    (merge `a80b76d02`). Their claim evidence paths followed (`9b7af4c54`).
