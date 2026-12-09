---
type: GUIDE
domain: architecture
title: "Adapter convergence: baseline"
audience: [ai-agents, maintainers]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: tested
  scope: conformance results, adapter line counts and guarded-pattern file counts at 84db11d36, before any adapter rebuild
---

# Baseline

Task B1 ([card](tasks/phase-0-baseline.md)). Taken on 2026-12-02 at commit `84db11d36` on `arch/greenfield-v2`,
with a clean working tree, .NET SDK 10.0.401 and Docker 29.7.2 on Windows. This is a dated record: later results
are compared with it, and it is not updated.

## 1. Conformance results

`forge-verify` runs only the specs whose name matches `Aodb` (`--filter FullyQualifiedName~Aodb`). That is 6 specs
per record adapter (11 for Mongo) and 28 per vector adapter. It is not the whole of any connector's test project.

The run took 12 minutes, exited 2 and reported `INCONCLUSIVE`: 25 targets, 24 green, 0 red, 1 inconclusive
(vector Milvus), 0 errors.

| Plane | Adapter | Passed | Failed | Skipped | State |
|---|---|---|---|---|---|
| record | Cockroach | 6 | 0 | 0 | green |
| record | CouchDb | 6 | 0 | 0 | green |
| record | Couchbase | 6 | 0 | 0 | green |
| record | DuckDb | 6 | 0 | 0 | green |
| record | DynamoDb | 6 | 0 | 0 | green |
| record | Firebird | 6 | 0 | 0 | green |
| record | InMemory | 6 | 0 | 0 | green |
| record | Json | 6 | 0 | 0 | green |
| record | Mongo | 11 | 0 | 0 | green |
| record | MySql | 6 | 0 | 0 | green |
| record | Postgres | 6 | 0 | 0 | green |
| record | Redis | 6 | 0 | 0 | green |
| record | SqlServer | 6 | 0 | 0 | green |
| record | Sqlite | 6 | 0 | 0 | green |
| vector | Chroma | 28 | 0 | 0 | green |
| vector | ElasticSearch | 28 | 0 | 0 | green |
| vector | InMemory | 28 | 0 | 0 | green |
| vector | Milvus | 0 | 0 | 28 | not run: its containers cannot start |
| vector | MongoAtlasVector | 28 | 0 | 0 | green |
| vector | OpenSearch | 28 | 0 | 0 | green |
| vector | PgVector | 28 | 0 | 0 | green |
| vector | Qdrant | 28 | 0 | 0 | green |
| vector | RedisVector | 28 | 0 | 0 | green |
| vector | SqliteVec | 28 | 0 | 0 | green |
| vector | Weaviate | 28 | 0 | 0 | green |
| record | **total**: 14 run, 0 not run | 89 | 0 | 0 | |
| vector | **total**: 10 run, 1 not run | 280 | 0 | 28 | |

Command: `pwsh scripts/forge-verify.ps1 -All -Output json -DeadlineSeconds 3600`. The script reports counts only and
deletes its TRX files on exit; the files were copied while it ran, and the spec names below come from those copies.

### Failing specs under `forge-verify`

None.

### Skipped specs

All 28 are vector Milvus. Each gives the same reason: `Milvus/Docker unavailable: DockerApiException`, status
`NotFound`, `pull access denied for minio/minio, repository does not exist or may require 'docker login'`. The
fixture starts `minio/minio:RELEASE.2024-12-18T13-15-44Z` beside Milvus (`MilvusTestFactory.cs:47`), and that image
was neither present locally nor pullable. Milvus therefore has **no baseline result**.

- `G-09/container/Adapter: each vector partition resolves to an isolated container`
- `G-09/database/Adapter: each vector shard resolves to an isolated source`
- `G-09/declarations/Adapter: vector isolation claims are mandatory and executable`
- `G-09/row/Adapter: vector row scope isolates or fails closed`
- `V-01/space-plan/Framework: immutable vector space plan is bound before provider I/O`
- `V-02/embedding-boundaries/Framework: embedding shape and values validate before mutation`
- `V-03/upsert/Adapter: repeated identity atomically replaces one vector point`
- `V-04/delete-outcome/Adapter: vector delete reports existing missing and failure honestly`
- `V-05/get-many/Framework: vector get-many preserves positional missing slots`
- `V-06/metadata/Framework: vector metadata uses the neutral value algebra`
- `V-07/search-order/Framework: vector search is bounded unique and deterministically ordered`
- `V-08/similarity/Family: similarity normalization is finite monotonic and higher-is-closer`
- `V-09/space-integrity/Framework: vector queries cannot mix source space metric or model`
- `V-10/execution-truth/Adapter: exact approximate and candidate facts report actual work`
- `V-11/session-visibility/Adapter: awaited mutations are visible in Session mode`
- `V-12/eventual-sync/Adapter: Sync is a bounded visibility barrier for Eventual mode`
- `V-13/native-prefilter/Family: metadata Where filters candidates before ranking or fails closed`
- `V-14/hybrid/Adapter: hybrid weighting has portable endpoints and normalized rank`
- `V-15/named-spaces/Adapter: named vector spaces preserve independent immutable shape`
- `V-16/continuation/Adapter: vector continuation is opaque source-bound and gap-free`
- `V-17/native-bulk/Adapter: vector bulk preserves per-item outcomes guards and isolation`
- `V-18/atomic-batch/Adapter: claimed vector atomic batch is all-or-nothing under fault`
- `V-19/export/Adapter: vector export is provider-bounded complete and cancellable`
- `V-20/lifecycle-policy/Framework: vector ensure validate clear and sync obey source policy`
- `V-21/isolation/Adapter: vector isolation protects every read and mutation surface`
- `V-22/coordination/Framework: entity vector coordination reports partial commit truth`
- `V-23/failure-lifecycle/Adapter: vector failures and disposal use shared safe semantics`
- `V-24/warm-path/Adapter: vector warm paths reuse one compiled plan within pinned budgets`

Command: the same run.

### Firebird, whole test project

The three Firebird specs that [BOOTSTRAP.md](BOOTSTRAP.md) names as failing are outside the `Aodb` filter, so record
Firebird is green above. The whole project was run once to record them. They still fail.

| Project | Passed | Failed | Skipped | Total |
|---|---|---|---|---|
| `Koan.Data.Connector.Firebird.Tests` | 24 | 3 | 0 | 27 |

| Failing spec | First line of the failure |
|---|---|
| `Firebird Columns: upper-case catalog, json-text codec, and F2 collection refusal` | expected `NotSupportedException`, none was thrown |
| `FirebirdLegacyMappingSpec.An_explicit_map_refuses_an_ambient_partition` | `FbException`: lock conflict on no wait transaction, table `CUSTOMER` is in use |
| `FirebirdLegacyMappingSpec.Compact_map_reads_queries_and_updates_an_external_table` | `FbException`: lock conflict on no wait transaction, table `CUSTOMER` is in use |

Command: `dotnet test tests/Suites/Data/Connector.Firebird/Koan.Data.Connector.Firebird.Tests/Koan.Data.Connector.Firebird.Tests.csproj --logger "trx;LogFileName=firebird-full.trx"`

No other connector's whole test project was run, so this record says nothing about specs outside the `Aodb` filter
elsewhere.

## 2. Adapter sizes

Lines are physical lines, blank and comment lines included, of non-generated `.cs` files under the path, without
`bin` and `obj`. "Estimate" is the family page's figure for what the rebuilt adapter keeps. Every count agrees with
the "today" figure on its family page where the page gives one.

| Adapter | Path | Lines | Estimate (family page) |
|---|---|---|---|
| SQLite | `src/Connectors/Data/Sqlite` | 3,018 | ≈480 ([relational](specs/relational.md)) |
| DuckDB | `src/Connectors/Data/DuckDb` | 3,583 | ≈370, of 2,885; the other 698 are the analytics sink |
| DuckDB native package | `src/Connectors/Data/DuckDb.Native` | 0 | none; the project has no `.cs` file |
| PostgreSQL | `src/Connectors/Data/Postgres` | 758 | ≈100 |
| CockroachDB | `src/Connectors/Data/Cockroach` | 671 | ≈70 |
| SQL Server | `src/Connectors/Data/SqlServer` | 1,965 | ≈430 |
| MySQL | `src/Connectors/Data/MySql` | 2,387 | ≈420 |
| Firebird | `src/Connectors/Data/Firebird` | 2,085 | ≈380 |
| Npgsql sub-layer | `src/Koan.Data.Relational.Npgsql` | 1,689 | ≈550 |
| Mongo | `src/Connectors/Data/Mongo` | 3,966 | ≈1,850 ([document](specs/document.md)) |
| CouchDB | `src/Connectors/Data/CouchDb` | 1,878 | ≈550 |
| Couchbase | `src/Connectors/Data/Couchbase` | 2,257 | ≈885 |
| InMemory (record) | `src/Connectors/Data/InMemory` | 393 | ≈150 ([key-value](specs/key-value.md)) |
| Json | `src/Connectors/Data/Json` | 1,679 | ≈780 |
| Redis (record) | `src/Connectors/Data/Redis` | 1,249 | ≈400 |
| DynamoDB | `src/Connectors/Data/DynamoDb` | 2,238 | ≈650 |
| Chroma | `src/Connectors/Data/Vector/Chroma` | 1,581 | ≈350 ([vector](specs/vector.md)) |
| Elasticsearch | `src/Connectors/Data/Vector/ElasticSearch` | 325 | ≈120 |
| InMemory (vector) | `src/Connectors/Data/Vector/InMemory` | 591 | ≈150 |
| Milvus | `src/Connectors/Data/Vector/Milvus` | 1,501 | ≈380 |
| MongoAtlasVector | `src/Connectors/Data/Vector/MongoAtlasVector` | 2,036 | ≈450 |
| OpenSearch | `src/Connectors/Data/Vector/OpenSearch` | 335 | ≈120 |
| PgVector | `src/Connectors/Data/Vector/PgVector` | 1,960 | ≈380 |
| Qdrant | `src/Connectors/Data/Vector/Qdrant` | 1,566 | ≈330 |
| RedisVector | `src/Connectors/Data/Vector/RedisVector` | 1,867 | ≈480 |
| SqliteVec | `src/Connectors/Data/Vector/SqliteVec` | 1,060 | ≈260 |
| Weaviate | `src/Connectors/Data/Vector/Weaviate` | 1,525 | ≈420 |
| Search-engine sub-layer | `src/Koan.Data.Vector.SearchEngine` | 1,876 | ≈800 |
| Anthropic and claude CLI | `src/Connectors/AI/Anthropic` | 2,591 | ≈550 + ≈200 ([ai](specs/ai.md)) |
| ComfyUI | `src/Connectors/AI/ComfyUi` | 1,278 | ≈550 |
| Gemini, gemini and agy CLIs | `src/Connectors/AI/Gemini` | 3,104 | ≈650 + ≈350 |
| LM Studio | `src/Connectors/AI/LMStudio` | 175 | ≈30 |
| llama.cpp | `src/Connectors/AI/LlamaCpp` | 177 | ≈30 |
| Ollama | `src/Connectors/AI/Ollama` | 1,394 | ≈350 |
| ONNX | `src/Connectors/AI/Onnx` | 904 | ≈450 |
| OpenAI, GLM and codex CLI | `src/Connectors/AI/OpenAI` | 3,473 | ≈450 + ≈60 + ≈250 |
| OpenAI wire sub-layer | `src/Koan.AI/Adapters` | 1,303 | ≈900 for both wires (2,440 today) |
| CLI sub-layer | `src/Koan.AI/Cli` | 1,561 | ≈700 |
| Storage Local | `src/Connectors/Storage/Local` | 316 | ≈170 ([storage](specs/storage.md)) |
| Storage S3 | `src/Connectors/Storage/S3` | 1,214 | ≈650 |
| Storage Replicated | `src/Koan.Storage/Replication` | 1,082 | ≈450 |
| Cache Memory | `src/Koan.Cache/Adapters/Memory` | 243 | ≈60 ([cache](specs/cache.md)) |
| Cache SQLite | `src/Koan.Cache.Adapter.Sqlite` | 508 | ≈220 |
| Cache Redis (whole project) | `src/Koan.Cache.Adapter.Redis` | 945 | ≈260 for the store, 702 today without the pub/sub file below |
| RabbitMQ | `src/Connectors/Communication/RabbitMq` | 905 | ≈420 ([messaging](specs/messaging.md)) |
| In-process communication | `src/Koan.Communication/Runtime/InProcessCommunicationRuntime.cs` | 363 | ≈70 |
| Redis pub/sub (inside Cache Redis) | `src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs` | 243 | ≈70 |
| Auth Atproto | `src/Connectors/Web/Auth/Atproto` | 2,675 | ≈1,600 ([auth](specs/auth.md)) |
| Auth Discord | `src/Connectors/Web/Auth/Discord` | 24 | ≈12 |
| Auth Google | `src/Connectors/Web/Auth/Google` | 22 | ≈10 |
| Auth Microsoft | `src/Connectors/Web/Auth/Microsoft` | 216 | ≈60 |
| Auth Test | `src/Connectors/Web/Auth/Test` | 1,102 | ≈650 |
| AWS shared source | `src/Connectors/Shared/Aws` | 250 | none given |
| **Total** (the pub/sub file counted once) | | **71,864** | |

Command, run from the repository root with `$path` set to the row's path:

```powershell
(Get-ChildItem $path -Recurse -File -Filter *.cs | Where-Object { $_.FullName -notmatch '[\\/]+(bin|obj)[\\/]' -and $_.Name -notmatch '\.(g|g\.i|designer|generated)\.cs$' } | Get-Content | Measure-Object).Count
```

`src/Connectors/Web/Auth/Oidc`, `src/Connectors/Web/Swagger` and `src/Connectors/Messaging` hold no tracked file
(local build leftovers only), so they have no row.

## 3. Files containing what the layers remove

Measured once here and once at the close (phase 5). It is a measure of the outcome, not a standing check.

Counts are tracked `.cs` files that contain the text anywhere, comments included.

| Text | Files in `src/Connectors` | Files in `src` | Card's figure for `src` |
|---|---|---|---|
| `new HttpClient` | 17 | 24 | 24 |
| `new JsonSerializerOptions` | 7 | 18 | 18 |
| `DateTime.UtcNow` | 4 | 12 | 12 |
| `Message.Contains` | 3 | 4 | 3 (connectors only) |
| `IDescribesCapabilities` | 14 | 31 | 31 |
| `DataCaps` | 16 | 70 | 70 |
| `ManagedFieldWriteScope` | 14 | 25 | 25 |
| `EntityContext.Current` | 9 | 49 | 49 |

Command, per row, with `$text` set to the first column:

```powershell
@(git grep -l -F $text -- 'src/Connectors/*.cs').Count; @(git grep -l -F $text -- 'src/*.cs').Count
```

Every `Message.Contains` hit is inside a catch filter: `MongoAtlasVectorRepository.cs`, `RedisVectorRepository.cs`
and `RedisVectorHealthContributor.cs` in the connectors, and `src/Koan.Data.Core/Axes/DataAxisAssertNoLeak.cs`
outside them.

## 4. Phase 2 conformance matrix (D8)

Task D8 ([card](tasks/phase-2-data.md)). Taken on 2026-12-05 on branch `dev` (`3d9c46b1d`, child of `c0818594f`, .NET SDK `10.0.401`, Docker `29.7.2`). All 14 record store test projects derive Data's single conformance class `DataAdapterConformance<TFixture>` (itself deriving `Koan.Testing.AdapterConformance`) with `AodbConformanceSpecsBase` and `UniqueIndexTenancySpecsBase` folded into it, and `scripts/forge-verify.ps1` discovers every suite by base type rather than `*AodbConformanceSpec.cs` / `~Aodb`.

**Discovery proof (all 14 record stores):** `dotnet test <project> --no-build --list-tests --filter "FullyQualifiedName~<Namespace>.<Class>."` discovered the exact same **27** test methods across every record store (`Cockroach`, `Couchbase`, `CouchDb`, `DuckDb`, `DynamoDb`, `Firebird`, `InMemory`, `Json`, `Mongo`, `MySql`, `Postgres`, `Redis`, `Sqlite`, `SqlServer`).

**Live run scope:** All **14** record stores were run live (`--configuration Debug --no-build`, vector suites remain untouched until Phase 3 vector). Per D8, no failing store was fixed. **13 of 14** completed all 27 conformance methods with `0` skips (`Sqlite` 27/27 green; 12 red with store failures); `Firebird` executed 19 of 27 specs (`14` passed, `5` failed) before hitting the `420s` per-test `--blame-hang-timeout` inside `HostClock` (8 remaining specs unexecuted/aborted).

| Plane | Adapter | Conformance class | Discovered | Executed | Passed | Failed | Skipped | State |
|---|---|---|---|---|---|---|---|---|
| record | Sqlite | `SqliteConformance` | 27 | 27 | 27 | 0 | 0 | green |
| record | InMemory | `InMemoryConformance` | 27 | 27 | 25 | 2 | 0 | red |
| record | Mongo | `MongoConformance` | 27 | 27 | 25 | 2 | 0 | red |
| record | Postgres | `PostgresConformance` | 27 | 27 | 25 | 2 | 0 | red |
| record | Cockroach | `CockroachConformance` | 27 | 27 | 24 | 3 | 0 | red |
| record | DynamoDb | `DynamoDbConformance` | 27 | 27 | 24 | 3 | 0 | red |
| record | DuckDb | `DuckDbConformance` | 27 | 27 | 23 | 4 | 0 | red |
| record | Redis | `RedisConformance` | 27 | 27 | 23 | 4 | 0 | red |
| record | SqlServer | `SqlServerConformance` | 27 | 27 | 23 | 4 | 0 | red |
| record | Json | `JsonConformance` | 27 | 27 | 22 | 5 | 0 | red |
| record | Couchbase | `CouchbaseConformance` | 27 | 27 | 20 | 7 | 0 | red |
| record | CouchDb | `CouchDbConformance` | 27 | 27 | 20 | 7 | 0 | red |
| record | MySql | `MySqlConformance` | 27 | 27 | 20 | 7 | 0 | red |
| record | Firebird | `FirebirdConformance` | 27 | 19 | 14 | 5 | 0 | error (`HostClock` hung > 420s; 8 unexecuted) |
| record | **Total (14 stores: 1 green, 12 red, 1 hang error)** | | **378** | **370** | **315** | **55** | **0** | |

### Failing specs by store (record baseline)

| Store | Failing / aborted spec | Observed failure summary |
|---|---|---|
| Cockroach | `DATA-0150/migration/Adapter` | Expected single `"global unique index"` warning log during legacy index migration; warning collection was empty |
| Cockroach | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `NpgsqlException` (`Failed to connect to 127.0.0.1`) unclassified by `FailureMap` / `IDataFailureClassifier` |
| Cockroach | `SetMembershipConvergence_matches_member_by_member_eq` | `[columns:Seen in 70000]` threw `NotSupportedException` (filter binds 70000 parameters) |
| Couchbase | `ScopedDeleteRace_preserves_competing_scope_row` | `RaceDoc.Remove` returned `True` across scope boundary instead of `False` and deleted `owned-by-b` |
| Couchbase | `NameLimits_respects_store_grammar_and_isolates_long_partitions` | Long partition names sharing a prefix collapsed to `Koan_Data_AdapterSurface_TestKit_ConformancePartitionDoc` |
| Couchbase | `PushdownGuard_records_fallback_honestly` | Ordinary equality filter and page finished in memory instead of executing on the store |
| Couchbase | `CollectionSetConvergence_matches_per_member_has` | `[Names $nin 1]` divergence (`per member: [l3,l4,l5]`, `list: [l3,l4]`) |
| Couchbase | `DictionaryKeyConvergence_escapes_and_addresses_every_key` | `[back\slash]` key failed to address its member on the store |
| Couchbase | `SetMembershipConvergence_matches_member_by_member_eq` | `[document:1050-flag-sets]` threw `UnambiguousTimeoutException` |
| Couchbase | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `UnambiguousTimeoutException` (`Timed out after 00:01:15 with 0 nodes`) unclassified |
| CouchDb | `PushdownGuard_records_fallback_honestly` | Ordinary equality filter and page finished in memory instead of executing on the store |
| CouchDb | `SortPushdownConvergence_matches_reference_sorter` | `QueryStreamRejectedException` (`missing-provider-bounded-paging` for `SortedWidget`) |
| CouchDb | `LargeIdentitySets_reads_and_removes_beyond_parameter_limits` | `TaskCanceledException` (`HttpClient.Timeout` of 30s elapsed) |
| CouchDb | `DictionaryKeyConvergence_escapes_and_addresses_every_key` | `[back\slash]` key failed to address its member on the store |
| CouchDb | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `HttpRequestException` unclassified by `FailureMap` / `IDataFailureClassifier` |
| CouchDb | `FilterConvergence_matches_reference_evaluator` | Shared filter corpus finished in memory instead of executing on the store |
| CouchDb | `ScopedDeleteRace_preserves_competing_scope_row` | `RaceDoc.Remove` returned `True` across scope boundary instead of `False` and deleted `owned-by-b` |
| DuckDb | `IdentitySeekConvergence_streams_consistently_across_writes` | `DuckDBException`: Binder Error: Cannot compare values of type VARCHAR and type UUID - an explicit cast is required |
| DuckDb | `CollectionSetConvergence_matches_per_member_has` | `[Names $in 2502]` threw `DuckDBException`: Binder Error: Max expression depth limit of 1000 exceeded |
| DuckDb | `LargeIdentitySets_reads_and_removes_beyond_parameter_limits` | `NotSupportedException`: filter binds 70000 parameters, more than the 30000 statement parameter limit |
| DuckDb | `SetMembershipConvergence_matches_member_by_member_eq` | `[document:Id in 70000]` threw `NotSupportedException`: filter binds 70000 parameters, more than the 30000 statement limit |
| DynamoDb | `ScopedDeleteRace_preserves_competing_scope_row` | `RaceDoc.Remove` returned `True` across scope boundary instead of `False` and deleted `owned-by-b` |
| DynamoDb | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `HttpRequestException` unclassified by `FailureMap` / `IDataFailureClassifier` |
| DynamoDb | `CollectionSetConvergence_matches_per_member_has` | `[Amounts has 12345678901234.123456]` finds no row, though `l3` holds it as read back |
| Firebird | `DATA-0150/migration/Adapter` | `FbException`: `unsuccessful metadata update` (`CREATE INDEX IX_ConformanceMember_...___koan_tenant_Email failed`) |
| Firebird | `LargeIdentitySets_reads_and_removes_beyond_parameter_limits` | `NotSupportedException`: filter binds 70000 parameters, more than the 1000 statement parameter limit |
| Firebird | `FilterConvergence_matches_reference_evaluator` | Shared filter corpus finished in memory instead of executing on the store |
| Firebird | `DictionaryKeyConvergence_escapes_and_addresses_every_key` | Dictionary-key corpus finished in memory instead of executing on the store |
| Firebird | `SetMembershipConvergence_matches_member_by_member_eq` | `[document:Id in 2502]` threw `NotSupportedException` (filter binds 2502 parameters > 1000 limit) |
| Firebird | `HostClock` (+ 7 remaining specs) | Hung and aborted by `--blame-hang-timeout 420s` (8 specs unexecuted in aborted run) |
| InMemory | `IdentitySeekConvergence_streams_consistently_across_writes` | `AssertDeletesDuringReadSkipNothing`: expected `k09` and skipped `k05`, got `k05` and missed `k09` (scan snapshot vs live seek) |
| InMemory | `CollectionSetConvergence_matches_per_member_has` | `[Amounts has 12345678901234.123456]` finds no row, though `l3` holds it as read back |
| Json | `ProbeContract` | Expected `Unreachable`, actual `null` (`JsonSourceProbe` reports local root/ancestor directory reachable) |
| Json | `TemporalConvergence_round_trips_and_compares` | `AssertRoundTripAndOffsetStripped`: expected UTC offset (`default`), found `5h` |
| Json | `CollectionSetConvergence_matches_per_member_has` | `[Amounts has 12345678901234.123456]` finds no row, though `l3` holds it as read back |
| Json | `IdentitySeekConvergence_streams_consistently_across_writes` | `AssertDeletesDuringReadSkipNothing`: expected `k09` and skipped `k05`, got `k05` and missed `k09` |
| Json | `NameLimits_respects_store_grammar_and_isolates_long_partitions` | `DirectoryNotFoundException` (`0x80070003`) under `LocalRoute.PosixRename.Replace` with unbounded long partition path |
| Mongo | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `TimeoutException` (`server selection timeout`) unclassified by `FailureMap` / `IDataFailureClassifier` |
| Mongo | `CollectionSetConvergence_matches_per_member_has` | `[Amounts has 12345678901234.123456]` finds no row, though `l3` holds it as read back |
| MySql | `DATA-0150/migration/Adapter` | `UniqueValueConflictException` on `ConformanceMember` unique index migration |
| MySql | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `MySqlException` (`Connect Timeout expired`) unclassified by `FailureMap` / `IDataFailureClassifier` |
| MySql | `DATA-0150/unique/Adapter` | `UniqueValueConflictException`: per-tenant uniqueness collided across tenants |
| MySql | `SetMembershipConvergence_matches_member_by_member_eq` | `MySqlException`: `Incorrect datetime value: '2026-03-01T09:30:00.1234567Z' for column 'At'` |
| MySql | `CollectionSetConvergence_matches_per_member_has` | `[Names $in 70000]` threw `NotSupportedException` (filter binds 70000 parameters) |
| MySql | `LargeIdentitySets_reads_and_removes_beyond_parameter_limits` | `NotSupportedException`: filter binds 70000 parameters, more than the 10000 statement parameter limit |
| MySql | `IdentityValueConvergence_matches_reference_evaluator` | `MySqlException`: `Incorrect datetime value: '2026-03-01T09:30:00.1234567Z' for column 'PlacedAt'` |
| Postgres | `SetMembershipConvergence_matches_member_by_member_eq` | `[columns:Seen in 70000]` threw `NotSupportedException` (filter binds 70000 parameters) |
| Postgres | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `NpgsqlException` (`Failed to connect to 127.0.0.1`) unclassified by `FailureMap` / `IDataFailureClassifier` |
| Redis | `LargeIdentitySets_reads_and_removes_beyond_parameter_limits` | `InvalidOperationException`: Redis bulk operation contains 70000 entries; configured `MaxBulkEntries` is 1000 |
| Redis | `CollectionSetConvergence_matches_per_member_has` | `[Amounts has 12345678901234.123456]` finds no row, though `l3` holds it as read back |
| Redis | `ScopedDeleteRace_preserves_competing_scope_row` | `RaceDoc.Remove` returned `True` across scope boundary instead of `False` and deleted `owned-by-b` |
| Redis | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `InvalidOperationException` (`Redis is not available`) unclassified by `FailureMap` / `IDataFailureClassifier` |
| SqlServer | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `SqlException` unclassified by `FailureMap` / `IDataFailureClassifier` |
| SqlServer | `CollectionSetConvergence_matches_per_member_has` | `[Ratios has 0.3333333333333333]` finds no row, though `l1` holds it as read back |
| SqlServer | `SetMembershipConvergence_matches_member_by_member_eq` | `SqlException`: `Operand type clash: time is incompatible with bigint` |
| SqlServer | `FilterConvergence_matches_reference_evaluator` | `[prefix-case-mismatch]` `{ "Name": "al*" }` divergence |

## 5. Phase 3 relational conformance baseline (RL0)

Task RL0 ([card](tasks/phase-3-relational.md#rl0--relational-conformance-class-every-relational-project-derives-it)). Taken on 2026-12-05 on branch `dev` (`.NET SDK 10.0.401`, Docker `29.7.2`) after introducing `RelationalConformance<TFixture>` in `tests/Suites/Data/Relational/Koan.Data.Relational.TestKit` and migrating all seven relational adapter conformance classes (`Sqlite`, `DuckDb`, `Postgres`, `Cockroach`, `SqlServer`, `MySql`, `Firebird`) to derive it. Per RL0, adapter and layer gaps are recorded here without fixes.

**Discovery proof (all 7 relational stores):** `dotnet test <project> --no-build --list-tests --filter "FullyQualifiedName~<Namespace>.<Class>."` discovered the exact same **36** conformance methods across every relational store (**33** `verify` + **3** `[Trait("Tier", "Scale")]`: 30 inherited from `DataAdapterConformance<TFixture>` plus 6 added by `RelationalConformance<TFixture>`).

**Verify-tier run scope (`33` methods per store):** All 7 relational stores were executed sequentially (`--no-build`, `-Tier verify` / `Tier!=Scale`) with `0` skips (`0` hangs). `Sqlite` and `DuckDb` ran via `pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -Tier verify -Output json -NoBuild` (`InMemory` 27/27 `GREEN` and `Json` 27/27 `GREEN` also verified clean in the same run); the 5 container-backed stores ran one at a time (`R70`) via `dotnet test --no-build --filter "FullyQualifiedName~<Adapter>Conformance.&Tier!=Scale" --blame-hang-timeout 90s`. (`Koan.Data.Relational.Tests` also passed **386/386**.)

| Plane | Adapter | Conformance class | Discovered (Verify) | Executed | Passed | Failed | Skipped | State |
|---|---|---|---|---|---|---|---|---|
| record | Sqlite | `SqliteConformance` | 36 (33) | 33 | 29 | 4 | 0 | red (`9.2s`) |
| record | DuckDb | `DuckDbConformance` | 36 (33) | 33 | 27 | 6 | 0 | red (`118.9s`) |
| record | Cockroach | `CockroachConformance` | 36 (33) | 33 | 27 | 6 | 0 | red (`16s`) |
| record | Postgres | `PostgresConformance` | 36 (33) | 33 | 25 | 8 | 0 | red (`81s`) |
| record | SqlServer | `SqlServerConformance` | 36 (33) | 33 | 25 | 8 | 0 | red (`33s`) |
| record | MySql | `MySqlConformance` | 36 (33) | 33 | 21 | 12 | 0 | red (`83s`) |
| record | Firebird | `FirebirdConformance` | 36 (33) | 33 | 20 | 13 | 0 | red (`96s`) |
| record | **Total (7 relational stores: 0 green, 7 red)** | | **252 (231)** | **231** | **174** | **57** | **0** | |

### Failing specs by store (RL0 verify baseline)

| Store | Failing spec | Observed failure summary |
|---|---|---|
| Sqlite | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` (`Describe` returns null column definitions) |
| Sqlite | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| Sqlite | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| Sqlite | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`SqliteConnections.cs:376`, `SqliteRepository.cs`) |
| DuckDb | `IdentitySeekConvergence_streams_consistently_across_writes` | `DuckDBException`: Binder Error: Cannot compare `VARCHAR` and `UUID` |
| DuckDb | `CollectionSetConvergence_matches_per_member_has` | `[Names $in 2502]` threw `DuckDBException`: Max expression depth limit of 1000 exceeded |
| DuckDb | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` (`Describe` returns null column definitions) |
| DuckDb | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| DuckDb | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| DuckDb | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`DuckDbRepository.cs:418`) |
| Cockroach | `DATA-0150/migration/Adapter` | Expected single `"global unique index"` warning log during legacy index migration; none logged |
| Cockroach | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `NpgsqlException` (`Failed to connect to 127.0.0.1`) unclassified |
| Cockroach | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` |
| Cockroach | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| Cockroach | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| Cockroach | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`NpgsqlRepository.cs:419`, `NpgsqlStoreMarker.cs:40`) |
| Postgres | `ProbeContract` | Host startup against loopback port timed out after 15 s (blocks boot) |
| Postgres | `SecretRedaction` | Host startup against loopback port timed out after 15 s (blocks boot) |
| Postgres | `HostClock` | Host startup against silent listener timed out after 15 s (blocks boot) |
| Postgres | `FailureClassification_classifies_conflicts_and_unreachable_store` | Unreachable backing store did not fail within 15 s |
| Postgres | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` |
| Postgres | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| Postgres | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| Postgres | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`NpgsqlRepository.cs:419`, `NpgsqlStoreMarker.cs:40`) |
| SqlServer | `FailureClassification_classifies_conflicts_and_unreachable_store` | Raw `SqlException` unclassified on closed loopback port |
| SqlServer | `FilterConvergence_matches_reference_evaluator` | `[prefix-case-mismatch]` `{ "Name": "al*" }` divergence |
| SqlServer | `SetMembershipConvergence_matches_member_by_member_eq` | `SqlException`: `Operand type clash: time is incompatible with bigint` |
| SqlServer | `CollectionSetConvergence_matches_per_member_has` | `[Ratios has 0.3333333333333333]` finds no row, though `l1` holds it as read back |
| SqlServer | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` |
| SqlServer | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| SqlServer | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| SqlServer | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`SqlServerRepository.cs:263`) |
| MySql | `ProbeContract` | Host startup against loopback port timed out after 15 s |
| MySql | `SecretRedaction` | Host startup against loopback port timed out after 15 s |
| MySql | `HostClock` | Host startup against silent listener timed out after 15 s |
| MySql | `FailureClassification_classifies_conflicts_and_unreachable_store` | Unreachable backing store did not fail within 15 s |
| MySql | `IdentityValueConvergence_matches_reference_evaluator` | `MySqlException`: `Incorrect datetime value: '2026-03-01T09:30:00.1234567Z'` |
| MySql | `SetMembershipConvergence_matches_member_by_member_eq` | `MySqlException`: `Incorrect datetime value: '2026-03-01T09:30:00.1234567Z'` |
| MySql | `CollectionSetConvergence_matches_per_member_has` | DateTime collection divergence (`[Ats has 3/1/2026 9:30:00 AM]` etc.) |
| MySql | `DATA-0150/unique/Adapter` | `UniqueValueConflictException`: per-tenant uniqueness collided across tenants |
| MySql | `DATA-0150/migration/Adapter` | `UniqueValueConflictException` on `ConformanceMember` unique index migration |
| MySql | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | `report["State"]` was `"Healthy"` instead of `"Degraded"` in Production |
| MySql | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Expected `UniqueValueConflictException` on duplicate unique `Code`; none thrown |
| MySql | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`MySqlRepository.cs:358`) |
| Firebird | `ProbeContract` | Host startup against loopback port timed out after 15 s |
| Firebird | `SecretRedaction` | Host startup against loopback port timed out after 15 s |
| Firebird | `HostClock` | Host startup against silent listener timed out after 15 s |
| Firebird | `FailureClassification_classifies_conflicts_and_unreachable_store` | Unreachable backing store did not fail within 15 s |
| Firebird | `FilterConvergence_matches_reference_evaluator` | Shared filter corpus finished in memory instead of executing on the store |
| Firebird | `SortPushdownConvergence_matches_reference_sorter` | `QueryStreamRejectedException` (`provider-pagination-not-handled` for `SortedWidget`) |
| Firebird | `DictionaryKeyConvergence_escapes_and_addresses_every_key` | Dictionary-key corpus finished in memory instead of executing on the store |
| Firebird | `SetMembershipConvergence_matches_member_by_member_eq` | `[document:Id in 2502]` threw `NotSupportedException` (2502 > 1000 limit) |
| Firebird | `DATA-0150/migration/Adapter` | `FbException`: `Unknown columns in index IX_ConformanceMember_...___koan_tenant_Email` |
| Firebird | `SchemaValidation_validates_column_family_nullability_and_key_membership` | `report["State"]` was `"Degraded"` instead of `"Healthy"` |
| Firebird | `IndexDrift_replaces_drifted_index_when_gate_allows_and_degrades_when_closed` | Expected `SchemaMismatchException` in Production for required drifted index; none thrown |
| Firebird | `RelationalFailureClassification_classifies_pk_unique_and_transient_codes` | Provider has no `StoreProfile.Failures` `FailureMap` yet |
| Firebird | `Connector_assembly_holds_no_dml_text_outside_dialect` | DML strings outside dialect (`FirebirdRepository.cs:318`) |

## 6. Phase 3 vector conformance baseline (V1)

Task V1 ([card](tasks/phase-3-vector.md#v1--the-vector-conformance-class-pinned-on-all-eleven)). Split into `V1a` (Docker-free conformance class + `InMemory` & `SqliteVec`, `393cd9101`) and `V1b` (migration of the 9 container-backed vector suites onto `VectorConformance<TFactory>`, deletion of `VectorAodbConformanceSpecsBase`, and full 11/11 sequential baseline).

### V1 complete vector baseline (2026-12-06)

Taken on branch `dev` (`.NET SDK 10.0.401`, Docker `29.7.2`) after migrating all **11** vector test projects (`InMemory`, `SqliteVec`, `Chroma`, `ElasticSearch`, `Milvus`, `MongoAtlasVector`, `OpenSearch`, `PgVector`, `Qdrant`, `RedisVector`, `Weaviate`) onto `VectorConformance<TFactory>` (deriving `Koan.Testing.AdapterConformance`) and deleting `VectorAodbConformanceSpecsBase`, `VectorAdapterTestServices`, `IVectorAdapterCapabilities`, and the 4 old matrix bases. In `MilvusTestFactory`, the retired `minio/minio:RELEASE.2024-12-18T13-15-44Z` Docker Hub image (no longer pullable since B1) was replaced with Milvus local storage (`COMMON_STORAGETYPE=local`) against `quay.io/coreos/etcd:v3.5.25` and `milvusdb/milvus:v2.6.20` so all 11 vector stores executed live. Per V1, no vector store was fixed and zero capability skips were used.

**Discovery parity (`V1`, all 11 stores):** `dotnet test <project> --no-build --list-tests --filter "FullyQualifiedName~<Class>."` discovered the exact same **46** conformance methods on every vector store (`24` `V-01`..`V-24` + `4` `G-09` isolation + `6` surface/semantic/partition + `9` `V-M01`..`V-M09` mandates + `3` core `AdapterConformance` specs). ElasticSearch's and OpenSearch's standalone dialect unit specs (`SearchEngineDialectAndFilterUnitSpec` `5/5`, `OpenSearchDialectAndFilterUnitSpec` `5/5`), `InMemoryVectorFloorSpec` (`1/1`), and `SqliteVecReferenceSpecs` (`7/7`) stay green alongside `VectorConformance<TFactory>`.

**Sequential live run (`46` methods per store):** All **11** vector stores executed all **46** methods with **0 skips** (`InMemory` & `SqliteVec` via `forge-verify -DockerFree -Plane vector`; `Qdrant`, `Chroma`, `RedisVector`, `PgVector`, `Weaviate` via sequential `forge-verify -Adapter <Name> -Plane vector`; heavyweight `ElasticSearch`, `OpenSearch`, `MongoAtlasVector`, `Milvus` via single-lifecycle sequential `dotnet test --no-build --filter "FullyQualifiedName~<Class>."` + TRX).

| Plane | Adapter | Conformance class | Discovered | Executed | Passed | Failed | Skipped | State |
|---|---|---|---|---|---|---|---|---|
| vector | InMemory | `InMemoryVectorConformance` | 46 | 46 | 41 | 5 | 0 | red (`3.4s`) |
| vector | Qdrant | `QdrantConformance` | 46 | 46 | 40 | 6 | 0 | red (`14.7s`) |
| vector | RedisVector | `RedisVectorConformance` | 46 | 46 | 40 | 6 | 0 | red (`19.3s`) |
| vector | PgVector | `PgVectorConformance` | 46 | 46 | 40 | 6 | 0 | red (`167.4s`) |
| vector | Weaviate | `WeaviateConformance` | 46 | 46 | 40 | 6 | 0 | red (`38.1s`) |
| vector | ElasticSearch | `ElasticSearchConformance` | 46 | 46 | 40 | 6 | 0 | red (`46.5s`) |
| vector | OpenSearch | `OpenSearchConformance` | 46 | 46 | 40 | 6 | 0 | red (`29s`) |
| vector | Milvus | `MilvusConformance` | 46 | 46 | 40 | 6 | 0 | red (`1m 48s`) |
| vector | MongoAtlasVector | `MongoAtlasVectorConformance` | 46 | 46 | 39 | 7 | 0 | red (`2m 30s`) |
| vector | Chroma | `ChromaConformance` | 46 | 46 | 37 | 9 | 0 | red (`14.9s`) |
| vector | SqliteVec | `SqliteVecConformance` | 46 | 46 | 37 | 9 | 0 | red (`7.5s`) |
| vector | **Total (11 stores: 0 green, 11 red)** | | **506** | **506** | **434** | **72** | **0** | |

### Failing specs by store (V1 baseline)

| Store | Failing specs | Observed failure summary |
|---|---|---|
| InMemory | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M03`, `V-M07` | No `vector:default` node (`V4`); `V-M03` zero cosine vector did not throw `ArgumentException` (`V4`); `V-M07` leaked `__koan_vmfnl` (`V4`) |
| SqliteVec | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M01`, `V-M02`, `V-M03`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V13`); `V-M01` `NotSupportedException` on DotProduct (`V13`); `V-M02` `SqliteException` unique key collision across tenants (`V4`+`V13`); `V-M03` zero cosine accepted (`V4`); `V-M04` `Eq` unsupported (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `IOException` unclassified (`V13`) |
| Qdrant | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V10`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V10`) |
| RedisVector | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V11`); `V-M04` `VectorFilterUnsupportedException` (`V6`+`V11`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `RedisConnectionException` unclassified (`V11`) |
| PgVector | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V12`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `NpgsqlException` unclassified (`V12`) |
| Weaviate | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V16`); `V-M04` `VectorFilterUnsupportedException` (`Gt` on `Priority`, `V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V16`) |
| ElasticSearch | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V14`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V14`) |
| OpenSearch | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V14`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V14`) |
| Milvus | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V16`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V16`) |
| MongoAtlasVector | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M01`, `V-M04`, `V-M07`, `V-M08` | No `vector:default` node (`V15`); `V-M01` DotProduct returned `1.000000` / `0.500000` / `0.000000` vs `0.880797` / `0.500000` / `0.268941` (`V2`+`V15`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` timed out at 15s (`V15`) |
| Chroma | `ProbeContract`, `SecretRedaction`, `HostClock`, `V-M01`, `V-M04`, `V-M07`, `V-M08`, `Surface_flush_and_ensure_created`, `Partition_isolation_flush_and_concurrent_writes` | No `vector:default` node (`V16`); `V-M01` Euclidean `five` returned `0.038462` (`1/26`, squared L2) instead of `0.166667` (`1/6`, `V2`+`V16`); `V-M04` `VectorFilterUnsupportedException` (`V6`); `V-M07` leaked `__koan_vmfnl` (`V4`); `V-M08` raw `HttpRequestException` unclassified (`V16`); two `TodoVector` surface/partition specs failed with `InvalidOperationException` JSON writer state error (`V16`) |

### Measured similarity scores (Open question 1 — all 11 vector stores)

Target formulas (`V2` / `V-M01`, tolerance `1e-3`): Cosine `1.000000`, `0.853553`, `0.500000`, `0.000000`; Euclidean `1.000000`, `0.500000`, `0.166667`; DotProduct `0.880797`, `0.500000`, `0.268941`.

| Store | Cosine (`[1,0]`, `[1,1]`, `[0,1]`, `[-1,0]`) | Euclidean (`[0,0]`, `[1,0]`, `[3,4]`) | DotProduct (`[2,0]`, `[0,1]`, `[-1,0]`) | Notes |
|---|---|---|---|---|
| InMemory | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| Qdrant | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| RedisVector | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| PgVector | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| Weaviate | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| ElasticSearch | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| OpenSearch | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| Milvus | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | `0.880797`, `0.500000`, `0.268941` | Convergent |
| MongoAtlasVector | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | **`1.000000`**, `0.500000`, **`0.000000`** | DotProduct diverges (`V2`/`V15`) |
| Chroma | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, **`0.038462`** | `0.880797`, `0.500000`, `0.268941` | Squared L2 (`1/(1+25)`, `V2`/`V16`) |
| SqliteVec | `1.000000`, `0.853553`, `0.500000`, `0.000000` | `1.000000`, `0.500000`, `0.166667` | unsupported (`NotSupportedException`) | DotProduct unsupported (`V13`) |

### Immediate read-your-writes consistency (Open question 2)

`V-M05/read-your-writes/Adapter` (`Session` visibility, no `Settle()` between `Save`/`Delete` and `Search`) **passed on all 11/11 vector stores** (specifically verified on both **Chroma** and **RedisVector**, as well as `MongoAtlasVector`, `Milvus`, `Qdrant`, `PgVector`, `Weaviate`, `ElasticSearch`, `OpenSearch`, `InMemory`, and `SqliteVec`). Every store already satisfies `V-M05` unconditionally under `Session` visibility.


