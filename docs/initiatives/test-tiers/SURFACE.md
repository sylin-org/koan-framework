# Test surface audit (TT4)

Measured surface of the test projects against the `src` they prove. Companion to [PROPOSAL.md](PROPOSAL.md),
Surface section. Source of the numbers: the 2026-12-09 certification run (126 TRX files, 10,877 tests, 8,937 s
summed) and the working tree on `tiers/work` after TT1 to TT3.

## How it was measured

- **Lines** are non-blank lines of `*.cs` (no `obj`, `bin`, `*.g.cs`). The proposal's 248,537 / 292,444 are raw
  lines; non-blank totals are 257,972 `src` and 214,850 test lines before this card's deletions.
- **Owner src** is the `src` project the test project is named for (`Koan.X.Tests` proves `Koan.X`). Where no
  project carries the name, the owner is the `src` projects the test project references, in parentheses, and the
  ratio is indicative only.
- **Tests and time** come from the TRX of that test project. They predate TT2/TT3 (which moved the volume specs to
  Saturation) and this card's deletions, so they overstate what remains.
- A ratio reads high for an adapter project because the adapter's `src` is small and its tests drive the whole
  data, cache or storage layer through it. It is a prompt to look at the families, not a verdict.
- The median ratio over the 122 projects with `src` and executed tests is **0.29**. Far above means 1.4 or more
  (about five times the median).
- Scripts were throwaway analysis (TRX parse, line counts, identical-body and assertion-free scans); none is kept.

## Deletions

Each row was removed in its own commit, with the reason in the message. A spec went only when a named surviving
spec reaches the same code path with the same assertion or a stronger one.

| Deleted | Why | Surviving spec |
|---|---|---|
| `LlamaCppAdapterWireSpecs.Chat_posts_openai_payload_with_bearer_auth_and_returns_completion` | Same chat POST on the same client: bearer, model, `stream:false`, messages, text, finish, adapter id | `OpenAiCompatibleWireSpecs.Chat_posts_model_and_messages_with_bearer_auth_and_maps_usage`, run for llama.cpp by `LlamaCppWireSpecs` |
| `LlamaCppAdapterWireSpecs.Stream_fails_at_an_error_event_inside_the_200_and_the_chunks_before_it_stand` (and the fixture's `InjectStreamError`) | Same error event inside a 200 stream, same `server_overloaded` code, same node id, earlier deltas stand | `OpenAiCompatibleWireSpecs.Stream_error_event_inside_a_200_stream_surfaces_as_the_shared_exception_after_earlier_deltas` |
| `LlamaCppAdapterWireSpecs.Embed_returns_vectors_dimension_and_records_payload` | Same embeddings POST: input array, bearer, vectors, dimension, input tokens | `OpenAiCompatibleWireSpecs.Embed_posts_the_input_array_and_returns_vectors_aligned_with_inputs` and `Embed_reports_the_input_tokens_the_server_counted` |
| `MongoIdentityValueConvergenceSpec` | Calls `IdentityValueConvergence.AssertConverges()` after a default boot, which is the whole body of the kit spec | `DataAdapterConformance.IdentityValueConvergence_matches_reference_evaluator`, via `MongoConformance` |
| `MongoComparableEncodingSpec` | `TemporalConvergence.AssertConverges` plus `AssertRoundTripAndOffsetStripped`; the kit runs both for a persistent store | `DataAdapterConformance.TemporalConvergence_round_trips_and_compares`, via `MongoConformance` |
| `InMemoryComparableEncodingSpec` | `TemporalConvergence.AssertConverges` only; the kit runs exactly that for a memory-resident store | `DataAdapterConformance.TemporalConvergence_round_trips_and_compares`, via `InMemoryConformance` |
| `DynamoDbFilterConvergenceSpec`: every filter converges, element-LIKE converges, temporal values converge, temporal round trip | Each is one call of what the kit runs (`FilterConvergence.AssertConverges` and `AssertHasContainsConverges`; `TemporalConvergence` both assertions, DynamoDb is persistent) | `DataAdapterConformance.FilterConvergence_matches_reference_evaluator` and `TemporalConvergence_round_trips_and_compares`, via `DynamoDbConformance`. The scan-fallback fact stays: the kit does not assert it |
| `CouchDbFilterConvergenceSpec`: every filter converges | One call of `FilterConvergence.AssertConverges`, the first half of the kit spec | `DataAdapterConformance.FilterConvergence_matches_reference_evaluator`, via `CouchDbConformance`. `Declared_filters_never_fall_back` stays for the pushdown guard |
| `Phase3_AsyncQueueTests.TestAsyncDocument_HasAsyncConfiguration` | Line-for-line the same body: resolve `EmbeddingMetadata` for `TestAsyncDocument`, assert `Async` | `Phase1_CoreInfrastructureTests.EmbeddingMetadata_AsyncConfiguration_IsPreserved` |
| `LocalStorageProviderTests` LOCAL-001..004 (write and read, exists, delete, delete missing) | Same provider operations; the kit drives them through the `Storage` facade on the same Local provider | `StorageProviderConformance.Write_then_Read_round_trips_bytes`, `Exists_distinguishes_present_missing_object_and_missing_container`, `Delete_reports_whether_an_object_was_removed` |
| `LocalStorageProviderTests` RANGE-001..003 (inner, from start, to end) | The kit theory covers (5,9), (0,0), (null,4), (10,null) and the clamp | `StorageProviderConformance.ReadRange_is_inclusive_and_clamps_to_the_last_byte` |
| `LocalStorageProviderTests` STAT-001, STAT-002 (head length and etag, head of a missing file) | Same `Head` assertions, with content type and last modified on top | `StorageProviderConformance.Head_reports_length_content_type_etag_and_last_modified` and `Head_reports_a_missing_object_and_a_missing_container_as_absence` |
| `LocalStorageProviderTests` LIST-001, LIST-002 (list all, list by prefix) | The kit lists a prefix across pages, checks the unprefixed count, and asserts size, etag and last modified | `StorageProviderConformance.ListObjects_returns_exactly_the_prefix_across_pages` |

About 470 test lines and 23 executed tests. They are cheap tests, so the time saved is small; the gain is one
place per claim.

### Looked at and kept

- Relational connector specs that call the same `Convergence` helpers as the kit (DuckDb, Postgres, MySql, Sqlite,
  SqlServer, Cockroach, Firebird): `RelationalConformance` does not run those helpers, so they are the only
  caller on those adapters. Not duplicates.
- Sort-pushdown specs on Mongo, DynamoDb and the relational adapters: they add `AssertNothingFallsBack` and the
  pushed-down scalar ordering, which the kit's `SortPushdownConvergence_matches_reference_sorter` does not.
- `S3ProviderWireSpec` and `S3PrivateCaTrustSpec` scheme theories: the two directions of the same rule
  (http with `UseSsl`, https with `UseSsl=false`).
- `HostClock`, `SecretRedaction`, `ProbeContract` repeated across the provider conformance classes: one spec per
  provider on its own wire, not one path.
- `LocalStorageProviderTests` SECURITY, ATOMIC, COPY, STAT-003 and LIST-003: they call the provider directly or
  assert what the facade-level kit does not (temp-and-rename, container traversal on listing, server-side copy,
  an empty container).

### Vacuous specs

A scan for `[Fact]` or `[Theory]` bodies with no assertion call, no `Throws`, no `Verify` and no helper that
asserts returned 192 candidates. Reading the non-adapter ones, each is a "does not throw" spec
(`RequireScopes` accepts, a well-formed manifest starts the host, an expired token is refused through a helper
that asserts) or delegates to a kit method that asserts. The `PushdownGuard` style defect (a guard that checks
nothing) did not recur: no spec was found whose assertion cannot fail. Nothing was deleted under this heading.

## Spec families in high-ratio packages

Projects at ratio 1.4 or more with 500 or more test lines. "Move tier" means the family belongs in a project of
another tier by [PROPOSAL.md](PROPOSAL.md). Judgement calls are left for the owner.

### Koan.Data.Connector.Sqlite.Tests (ratio 5.94; 10,922 lines, 368 tests, 844 s)

| Family | Lines | Specs | Verdict |
|---|---:|---:|---|
| `SqliteHeldTransactionSpec` | 1,261 | 40 | Done (`b2e45833f`): the claims are SQLite file locks (`BEGIN IMMEDIATE`, busy timeout, cross-process holds), so it stays; the kit's `HeldTransaction_commits_rolls_back_or_fails_closed` already owns the generic claim. Busy and hold bounds, contender counts and counter rounds shrank; same specs |
| `SqliteCommandSpec` | 860 | 25 | Keep, shrink the setup: raw-command mechanics are connector-owned; 50 s is host boot per spec, not per claim |
| `SqliteStoredEncodingsSpec` | 384 | 4 | Keep: stored-form encodings are the connector's own |
| `SqliteAtomicCommitSpec` | 334 | 11 | Keep (28 s): the commit boundary is Sqlite's |
| `SqliteLexicalSearchSpec` | 321 | 14 | Done (`14bd07240`): ten shared specs live in `RelationalLexicalSearchSpecs` (Relational.TestKit); Sqlite keeps seven of its own (page width, typed case-fold, predicate chain, unrunnable predicate, SearchIndex facade, probe measured once, atomic save), Postgres keeps its GIN index spec |
| `SqliteSourceNodeSpec`, `SqliteSequenceHeadSpec`, `SqliteLegacyMappingSpec`, `SqlitePostureSpec` | 1,157 | 31 | Keep: connector mechanics. `LegacyMapping` also repeats in Cockroach, Postgres, MySql, Firebird, DuckDb (see cross-adapter bodies) |
| `ReadFilterContributorSpec`, `ManagedFieldNoLeakSpec`, `StorageNameParticleNoLeakSpec`, `SqliteProviderBoundedPagingSpec`, `SqliteConnectionLifecycleSpec` | about 900 | about 20 | Done (`14bd07240`): read-scope, managed-field and storage-name claims are `RelationalConformance` specs (`RelationalConformance.SharedClaims.cs`) every relational adapter inherits; the connection-lifecycle pair is `EmbeddedConnectionLifecycleSpecs`; the connector copies are deleted |

The src side is only the 1,839-line connector. The tests drive Data.Core and the relational layer through it, so
the ratio mostly says that the relational kit does not yet hold these claims.

### Koan.Storage.Connector.S3.Tests (5.05; 3,811 lines, 150 tests, 20 s)

| Family | Lines | Verdict |
|---|---:|---|
| `S3WireOracle`, `S3SignatureVerifier`, `S3SigV4`, `S3OracleStore`, `S3XmlResponses` | 1,432 | Keep: not specs. The in-process S3 wire stand-in is what lets the suite run without Docker; the spec lines are about 2,400, ratio about 3 |
| `S3OracleStorageConformance` (50 tests), `S3ProviderConformanceSpecs` | 400 | Keep: the kit, on the oracle |
| `S3EmulatorAdoptionSpec`, `S3ModuleReportSpec` | 280 | Keep: the decision table is the product |
| `S3SigV4KnownAnswerSpec` | 140 | Keep: vectors against the published answers |

### Koan.Tenancy.Tests (4.28; 2,621 lines, 107 tests, 387 s)

| Family | Lines | Tests | Verdict |
|---|---:|---:|---|
| `CacheHoldSpec` | 189 | 6 | Done (`38e86817c`): the Closed-posture specs share one assembly-fixture host (`ClosedTenancyHost`) and keep rows apart by partition and tenant (T6) |
| `TenancyIsolationGradeSpec`, `CompositionEntryPathSpec`, `TenantEnforcementSpec` | 363 | 13 | Done for `TenantEnforcementSpec` and the other Closed cells (`38e86817c`); `TenancyIsolationGradeSpec` and `CompositionEntryPathSpec` keep their own hosts because the boot shape is the subject. Suite: 107 tests in about 14 s |
| `StorageTenantIsolationSpec`, `VectorTenantIsolationSpec`, `AssertNoTenantLeakSpec` | 711 | 25 | Keep: each proves isolation on a different pillar. Time sits in the unlabeled display-name specs (141 s in TRX), which the family view cannot attribute |

### Koan.AI.Connector.LlamaCpp.Tests (now 3.99; 41 tests)

`LlamaCppAdapterWireSpecs` (347 lines): three specs deleted above. Remaining overlap with the kit that is not
clean enough to delete: `Stream_yields_deltas_in_order_until_done` repeats the kit's ordered-delta spec but also
asserts `stream_options.include_usage`. Done (`00efac70f`): the per-chunk identity asserts are dropped and the text and wire
claim stay. `Discovery_is_reach_a_port_where_nothing_listens...` now waits 300 ms of ready timeout (6 s to 2.7 s).

### Koan.Mcp.Conformance.Tests (3.45; 4,055 lines, 180 tests, 7 s) and Koan.Web.Extensions.Tests (3.42; 3,379 lines, 186 tests, 3 s)

Fast, Composition-tier, 40 ms per test on average. The ratio is real but the cost is not: no time to recover.
Verdict: keep. If the owner wants a smaller surface, `FieldAccessSpec` (308 lines, 15 specs) and `InProcessSpec`
(309 lines, 12 specs) are the largest families to review for repeated setup.

### Koan.Data.Connector.InMemory.Tests (3.41; 1,276 lines, 86 tests, 38 s) and Koan.Data.Connector.Postgres.Tests (3.19; 2,410 lines, 107 tests, 409 s)

- InMemory: `SortContractUnitSpecs` (243 lines, 21 specs) is pure sort-contract logic in an adapter project: move
  to Unit (`Koan.Tests.Data.Core`). Done (`d1c239dd4`): 21 specs, 0.13 s. `InMemoryPartition.Partition_scopes_isolate_entities` overlaps the
  kit's three isolation-mode specs; judgement, left listed.
- Postgres: `PostgresLegacyMappingSpec` (263 lines) is identical in body to the Cockroach one for two specs
  (27 and 41 lines): lift to the relational kit. `PostgresLexicalSearchSpec` as for Sqlite.

### Koan.AI.Connector.Anthropic.Tests (2.23), Koan.AI.Web.Tests (2.00), Koan.Web.AdapterSurface.InMemory.Tests (2.13)

Wire, projection and hook specs: 1 to 4 specs per 150 to 330 lines because each carries a wire body. Fast
(under 50 s total). Keep. `AnthropicLiveSpec` (197 lines) is a Live spec in a hermetic project; the TT1 exceptions list it for a Live project.

### Koan.Data.Connector.DuckDb.Tests (1.44; 3,206 lines, 115 tests, 380 s) and Koan.Web.Auth.Server.IntegrationTests (1.76), Koan.Classification.Tests (1.61)

- DuckDb: 173 s sit in display-name specs; `DuckDbSourceNodeSpec`, `DuckDbLegacyMappingSpec`,
  `DuckDbIndexIdempotencyOnRebootSpec` are connector mechanics: keep. The Sqlite-identical families move to
  the relational kit as above.
- Auth.Server and Classification: fast, 5 and 12 s. Keep.

### Cross-adapter identical bodies (done, `14bd07240`)

A scan for identical normalized test bodies of four lines or more found 33 groups. The conformance-style ones
(eight adapters each running the same `SortPushdownConvergence` calls; `Scoped_deletes_are_atomic_at_the_store`
on five) are intended: one claim, one cell per backend. These are repeated boilerplate that a kit method would
own once and adapters would call, which fits "thin adapters, centralize commonalities":

- Relational DuckDb and Sqlite: `ReadFilterContributorSpec` (five specs), `ManagedFieldNoLeakSpec` (two),
  `StorageNameParticleNoLeakSpec`, `Raw_predicates_do_not_invent_a_default_page`, the memory-database lifecycle
  pair.
- Postgres and Cockroach: `Batch_operations_apply_atomically`, `Nested_paths_preserve_unmapped_external_values`,
  `Managed_maps_support_object_composite_and_generated_shapes`.
- Postgres and SqlServer: `PostgresDirectEntityQuerySpec` and `SqlServerDirectEntityQuerySpec` (two specs, 19 and
  18 lines).
- Mongo, Postgres, SqlServer: `Field_transform_round_trips`; Firebird and MySql: `An_explicit_map_refuses_an_ambient_partition`.

Lifted into the relational kit (`RelationalConformance.SharedClaims.cs`, `RelationalLexicalSearchSpecs`,
`EmbeddedConnectionLifecycleSpecs`, `RelationalDirectBoundedReadSpecs`): the DuckDb/Sqlite bodies, the batch, field
transform, managed-map and ambient-partition specs, and the Postgres/SqlServer direct-query pair. The connector copies
are deleted; each adapter keeps its dialect SQL and its own bounded-write spec. Kept where they are: Mongo `Field_transform`
and batch (no document kit exists), `Nested_paths_preserve_unmapped_external_values` and the external-table specs
(adapter DDL), Sqlite DirectEntityQuery (different shape). Relational adapters that lacked a moved spec and now gain it by
inheritance: MySql, Firebird and Cockroach (read-scope and mapped shapes), Postgres and SqlServer (lexical kit cells);
adding them is right because the isolation modes are Required of every adapter, so no extra gating is needed.

## Time tail by family

From the same TRX. Volume specs have since moved to Saturation (TT2/TT3); what is listed is what the run measured.

| Family | Tests | Summed | Verdict |
|---|---:|---:|---|
| `Jobs.Adapter.SqlServer.Tests` `SqlServerBehaviors` | 114 | 873 s | Keep in Contract; per-spec cost is the container fixture (7.7 s each); TT3 moved the volume specs |
| `Data.Connector.SqlServer.Tests` display-name specs | 27 | 656 s | Moved by TT2 (70,000-id family); re-measure |
| `Jobs.Adapter.Postgres.Tests` `PostgresBehaviors` | 114 | 295 s | Keep; as SqlServer |
| `Data.Connector.Redis`, `CouchDb`, `Firebird`, `Couchbase`, `Mongo`, `DynamoDb` conformance | 19 to 28 each | 90 to 236 s | Moved by TT2 (volume); re-measure |
| `VectorAdapterSurface` Milvus, PgVector, MongoAtlasVector | 36 each | 104 to 152 s | Keep in Contract; container boot dominates (conformance 36 to 43 s of it) |
| `Jobs.Adapter.Sqlite.Tests` `HighVolumeScanShapeSpec` | 3 | 79 s | Moved to Saturation by TT2 |
| `Web.AdapterSurface.Couchbase.Tests` `CouchbaseTransferSpecs` | 15 | 77 s | Done (`abc5020ee`): the known partitions are provisioned once per factory and each spec cleans only its own; Docker-only, rerun to measure |
| `Identity.Sqlite.Tests` `RoleSqliteSpec` | 7 | 66 s | Moved by TT2 (`RoleCrowds`); the Composition cells are now small |
| `Packaging.Tests` `SemanticActivationManifestBuildTests` | 6 | 44 s | Delivery (nested build): keep |
| `Tests.AI.Unit` `UniversalProvidersSwitchboardSpec` | 4 | 33 s | Done (`1be1c7b9e`): auto-discovery off in every cell's host; 29 s to 3 s |

## Per test project

Sorted by ratio. Rows with no executed tests (kits, Saturation projects, fixtures) follow.

| Test project | Owner src | src lines | test lines | ratio | tests | summed time |
|---|---|---:|---:|---:|---:|---:|
| Koan.Data.Connector.Sqlite.Tests | Data.Connector.Sqlite | 1839 | 10922 | 5.94 | 368 | 844 s |
| Koan.Storage.Connector.S3.Tests | Storage.Connector.S3 | 755 | 3811 | 5.05 | 150 | 20 s |
| Koan.Tenancy.Tests | Tenancy | 612 | 2621 | 4.28 | 107 | 387 s |
| Koan.AI.Connector.LlamaCpp.Tests | AI.Connector.LlamaCpp | 127 | 507 | 3.99 | 41 | 17 s |
| Koan.Mcp.Conformance.Tests | (Testing.Hosting, Data.Connector.InMemory) | 1177 | 4055 | 3.45 | 180 | 7 s |
| Koan.Web.Extensions.Tests | Web.Extensions | 987 | 3379 | 3.42 | 186 | 3 s |
| Koan.Data.Connector.InMemory.Tests | Data.Connector.InMemory | 374 | 1276 | 3.41 | 86 | 38 s |
| Koan.Data.Connector.Postgres.Tests | Data.Connector.Postgres | 756 | 2410 | 3.19 | 107 | 409 s |
| Koan.Data.SoftDelete.Tests | Data.SoftDelete | 163 | 471 | 2.89 | 17 | 15 s |
| Koan.AI.Connector.Anthropic.Tests | AI.Connector.Anthropic | 998 | 2229 | 2.23 | 101 | 48 s |
| Koan.Web.AdapterSurface.InMemory.Tests | (Data.Connector.InMemory) | 374 | 795 | 2.13 | 148 | 5 s |
| Koan.AI.Web.Tests | AI.Web | 820 | 1642 | 2.00 | 29 | 22 s |
| Koan.Web.Auth.Server.IntegrationTests | Web.Auth.Server | 2396 | 4210 | 1.76 | 109 | 5 s |
| Koan.Cache.Adapter.Redis.Tests | Cache.Adapter.Redis | 194 | 330 | 1.70 | 24 | 13 s |
| Koan.Classification.Tests | Classification | 740 | 1190 | 1.61 | 74 | 12 s |
| Koan.Data.Connector.DuckDb.Tests | Data.Connector.DuckDb | 2232 | 3206 | 1.44 | 115 | 380 s |
| Koan.AI.Connector.Gemini.Tests | AI.Connector.Gemini | 1384 | 1926 | 1.39 | 115 | 35 s |
| Koan.Data.Connector.SqlServer.Tests | Data.Connector.SqlServer | 1475 | 2016 | 1.37 | 61 | 933 s |
| Koan.AI.Connector.OpenAI.Tests | AI.Connector.OpenAI | 1025 | 1399 | 1.36 | 120 | 29 s |
| Koan.Communication.Connector.RabbitMq.Tests | Communication.Connector.RabbitMq | 608 | 826 | 1.36 | 74 | 43 s |
| Koan.Mcp.Explorer.IntegrationTests | Mcp.Explorer | 419 | 555 | 1.32 | 20 | 0.9 s |
| Koan.Data.Connector.Json.Tests | Data.Connector.Json | 1337 | 1716 | 1.28 | 75 | 56 s |
| Koan.Data.Connector.Cockroach.Tests | Data.Connector.Cockroach | 636 | 804 | 1.26 | 50 | 61 s |
| Koan.Storage.Connector.Local.Tests | Storage.Connector.Local | 652 | 755 | 1.16 | 150 | 10 s |
| Koan.Mcp.Operations.IntegrationTests | Mcp.Operations | 226 | 261 | 1.15 | 9 | 0.4 s |
| Koan.Data.Connector.Mongo.Tests | Data.Connector.Mongo | 3568 | 4008 | 1.12 | 190 | 282 s |
| Koan.Media.Core.Tests | Media.Core | 6977 | 7752 | 1.11 | 625 | 35 s |
| Koan.Data.Analytics.Tests | Data.Analytics | 1779 | 1827 | 1.03 | 50 | 52 s |
| Koan.Data.Cutover.Tests | Data.Cutover | 1135 | 1082 | 0.95 | 21 | 12 s |
| Koan.Identity.Tests | Identity | 3995 | 3551 | 0.89 | 171 | 4 s |
| Koan.Web.Sse.Tests | Web.Sse | 1003 | 855 | 0.85 | 42 | 5 s |
| Koan.Web.OpenGraph.Tests | Web.OpenGraph | 1146 | 930 | 0.81 | 54 | 12 s |
| Koan.Security.Trust.Tests | Security.Trust | 619 | 495 | 0.80 | 40 | 2 s |
| Koan.Identity.Web.Tests | Identity.Web | 521 | 400 | 0.77 | 5 | 6 s |
| Koan.Cache.Adapter.Sqlite.Tests | Cache.Adapter.Sqlite | 321 | 239 | 0.74 | 15 | 8 s |
| Koan.Communication.Connector.Redis.Tests | Communication.Connector.Redis | 160 | 117 | 0.73 | 53 | 5 s |
| Koan.Testing.Tests | Testing | 717 | 521 | 0.73 | 31 | 27 s |
| Koan.Web.Auth.Integration.Tests | Web.Auth | 3475 | 2277 | 0.66 | 71 | 43 s |
| Koan.Core.Tests | Core | 19351 | 12147 | 0.63 | 633 | 32 s |
| Koan.AI.Connector.Ollama.Tests | AI.Connector.Ollama | 669 | 410 | 0.61 | 24 | 9 s |
| Koan.Data.Connector.Redis.Tests | Data.Connector.Redis | 1080 | 586 | 0.54 | 42 | 242 s |
| Koan.Web.Auth.Tests | Web.Auth | 3475 | 1877 | 0.54 | 257 | 18 s |
| Koan.Samples.GardenCoop.C04.Tests | (Testing.Hosting) | 803 | 431 | 0.54 | 1 | 0.9 s |
| Koan.Data.Connector.MySql.Tests | Data.Connector.MySql | 1901 | 971 | 0.51 | 31 | 41 s |
| Koan.Data.AI.Tests | Data.AI | 6728 | 3214 | 0.48 | 119 | 55 s |
| Koan.Samples.PulseDesk.Tests | (Testing.Hosting) | 803 | 377 | 0.47 | 1 | 1 s |
| Koan.Data.Connector.Firebird.Tests | Data.Connector.Firebird | 1808 | 839 | 0.46 | 59 | 258 s |
| Koan.Web.Admin.Tests | Web.Admin | 1837 | 832 | 0.45 | 37 | 14 s |
| Koan.Data.Connector.CouchDb.Tests | Data.Connector.CouchDb | 1906 | 856 | 0.45 | 57 | 226 s |
| Koan.Tenancy.Web.Tests | Tenancy.Web | 656 | 292 | 0.45 | 16 | 3 s |
| Koan.Jobs.Tests | Jobs | 6304 | 2723 | 0.43 | 191 | 37 s |
| Koan.Jobs.Adapter.Sqlite.Tests | (Data.Connector.Sqlite) | 1839 | 781 | 0.42 | 142 | 178 s |
| Koan.Data.Relational.Tests | Data.Relational | 12811 | 5368 | 0.42 | 401 | 16 s |
| Koan.Observability.Tests | Observability | 260 | 108 | 0.42 | 8 | 1 s |
| Koan.Web.Auth.Atproto.Tests | (Web.Auth.Connector.Atproto, Testing +3) | 7073 | 2796 | 0.40 | 181 | 111 s |
| Koan.Security.Trust.IntegrationTests | Security.Trust | 619 | 241 | 0.39 | 12 | 0.2 s |
| Koan.Web.OpenApi.Tests | Web.OpenApi | 1913 | 703 | 0.37 | 25 | 43 s |
| Koan.AI.Connector.ComfyUi.Tests | AI.Connector.ComfyUi | 835 | 300 | 0.36 | 23 | 9 s |
| Koan.Data.Connector.Couchbase.Tests | Data.Connector.Couchbase | 2257 | 780 | 0.35 | 31 | 197 s |
| Koan.Samples.GardenCoop.C03.Tests | (Testing.Hosting) | 803 | 242 | 0.30 | 1 | 1.0 s |
| Koan.Data.Connector.DynamoDb.Tests | Data.Connector.DynamoDb | 1702 | 488 | 0.29 | 34 | 125 s |
| Koan.Tests.Cache.Topology | (Data.Connector.InMemory, Cache +3) | 11543 | 3273 | 0.28 | 165 | 38 s |
| Koan.Samples.GardenCoop.C02.Tests | (Testing.Hosting) | 803 | 218 | 0.27 | 1 | 0.6 s |
| Koan.Tests.Data.Core | (Testing.Containers, Testing.Hosting +12) | 103561 | 26938 | 0.26 | 1175 | 423 s |
| Koan.Web.AdapterSurface.Sqlite.Tests | (Data.Connector.Sqlite) | 1839 | 458 | 0.25 | 118 | 16 s |
| Koan.Media.Web.Tests | Media.Web | 3079 | 735 | 0.24 | 15 | 1 s |
| Koan.Samples.DevPortal.Tests | (Testing.Hosting) | 803 | 189 | 0.24 | 1 | 3 s |
| Koan.AI.Connector.LMStudio.Tests | AI.Connector.LMStudio | 123 | 28 | 0.23 | 24 | 10 s |
| Koan.Testing.Containers.Tests | Testing.Containers | 1115 | 247 | 0.22 | 19 | 0.7 s |
| Koan.Communication.Tests | Communication | 4630 | 1009 | 0.22 | 92 | 46 s |
| Koan.Samples.FirstUse.Tests | (Testing.Hosting) | 803 | 169 | 0.21 | 1 | 0.5 s |
| Koan.Samples.SnapVault.Tests | (Testing.Hosting, Tenancy +1) | 7719 | 1499 | 0.19 | 32 | 26 s |
| Koan.Data.VectorAdapterSurface.SqliteVec.Tests | (Testing, Data.Connector.InMemory +1) | 1729 | 332 | 0.19 | 51 | 12 s |
| Koan.Samples.GardenCoop.C01.Tests | (Testing.Hosting) | 803 | 153 | 0.19 | 1 | 0.5 s |
| Koan.Storage.Core.Tests | (Storage) | 4402 | 814 | 0.18 | 77 | 3 s |
| Koan.Jobs.Tenancy.Tests | (Data.Connector.Sqlite, Tenancy) | 2451 | 421 | 0.17 | 16 | 7 s |
| Koan.Samples.TaskGraph.Tests | (Testing) | 717 | 119 | 0.17 | 7 | 5 s |
| Koan.AI.Connector.Onnx.Tests | AI.Connector.Onnx | 814 | 135 | 0.17 | 7 | 2 s |
| Koan.Data.VectorAdapterSurface.InMemory.Tests | (Testing, Data.Connector.InMemory +1) | 1455 | 223 | 0.15 | 49 | 8 s |
| Koan.Data.VectorAdapterSurface.ElasticSearch.Tests | (Testing, Data.Connector.Json +3) | 3701 | 478 | 0.13 | 52 | 39 s |
| Koan.Data.VectorAdapterSurface.RedisVector.Tests | (Testing, Data.Vector.Connector.RedisVector +3) | 4496 | 522 | 0.12 | 45 | 20 s |
| Koan.Data.VectorAdapterSurface.PgVector.Tests | (Testing, Data.Vector.Connector.PgVector +3) | 4587 | 500 | 0.11 | 48 | 179 s |
| Koan.Data.VectorAdapterSurface.OpenSearch.Tests | (Testing, Data.Connector.Json +3) | 3710 | 397 | 0.11 | 50 | 41 s |
| Koan.Tests.AI.Unit | (AI, AI.Connector.Anthropic +15) | 88075 | 9187 | 0.10 | 463 | 142 s |
| Koan.Mcp.Verbs.Tests | (Testing.Hosting, Web +6) | 39301 | 4023 | 0.10 | 202 | 76 s |
| Koan.Web.WellKnown.Tests | (Core, Core.Registry.Generators +9) | 95440 | 8609 | 0.09 | 380 | 233 s |
| Koan.Data.VectorAdapterSurface.MongoAtlasVector.Tests | (Testing, Data.Vector.Connector.MongoAtlasVector +3) | 6943 | 606 | 0.09 | 45 | 140 s |
| Koan.Data.VectorAdapterSurface.Weaviate.Tests | (Testing, Data.Connector.Json +3) | 4755 | 394 | 0.08 | 49 | 8 s |
| Koan.Data.VectorAdapterSurface.Milvus.Tests | (Testing, Data.Connector.Json +3) | 5226 | 432 | 0.08 | 49 | 188 s |
| Koan.Data.VectorAdapterSurface.Chroma.Tests | (Testing, Data.Vector.Connector.Chroma +3) | 4691 | 385 | 0.08 | 48 | 17 s |
| Koan.Web.AdapterSurface.Postgres.Tests | (Data.Connector.Postgres) | 756 | 55 | 0.07 | 71 | 9 s |
| Koan.Jobs.Adapter.Postgres.Tests | (Data.Connector.Postgres) | 756 | 52 | 0.07 | 114 | 295 s |
| Koan.Data.Cutover.CrossProvider.Tests | (Data.Cutover, Testing.Containers +4) | 9216 | 633 | 0.07 | 4 | 9 s |
| Koan.Jobs.Adapter.Mongo.Tests | (Data.Connector.Mongo) | 3568 | 215 | 0.06 | 119 | 20 s |
| Koan.Core.Probe.Tests | (Testing) | 717 | 42 | 0.06 | 1 | 0.3 s |
| Koan.Data.VectorAdapterSurface.Qdrant.Tests | (Testing, Data.Vector.Connector.Qdrant +3) | 4626 | 267 | 0.06 | 45 | 18 s |
| Koan.Web.AdapterSurface.Redis.Tests | (Data.Connector.Redis) | 1080 | 55 | 0.05 | 71 | 2 s |
| Koan.Web.AdapterSurface.Json.Tests | (Data.Connector.Json) | 1337 | 61 | 0.05 | 71 | 5 s |
| Koan.Tests.Integration.Bootstrap | (Testing.Hosting, Core) | 20154 | 830 | 0.04 | 27 | 2 s |
| Koan.Tests.Canon.Integration | (Canon, Canon.Web +2) | 66583 | 2732 | 0.04 | 58 | 6 s |
| Koan.Web.AdapterSurface.SqlServer.Tests | (Data.Connector.SqlServer) | 1475 | 54 | 0.04 | 71 | 22 s |
| Koan.Jobs.Adapter.SqlServer.Tests | (Data.Connector.SqlServer) | 1475 | 45 | 0.03 | 114 | 873 s |
| Koan.Web.AdapterSurface.Couchbase.Tests | (Data.Connector.Couchbase) | 2257 | 55 | 0.02 | 71 | 107 s |
| Koan.Web.Auth.Server.Tenancy.Tests | (Data.Connector.Sqlite, Tenancy +1) | 4847 | 115 | 0.02 | 4 | 4 s |
| Koan.Identity.Sqlite.Tests | (Testing.Hosting, Core +3) | 67397 | 1266 | 0.02 | 29 | 86 s |
| Koan.Storage.Catalogue.Tests | (Storage.Connector.Local, Storage +3) | 26116 | 475 | 0.02 | 59 | 6 s |
| Koan.Storage.Connector.S3.AwsEmulator.Tests | (Storage.Connector.S3, Storage +1) | 6272 | 102 | 0.02 | 61 | 14 s |
| Koan.Web.AdapterSurface.Mongo.Tests | (Data.Connector.Mongo) | 3568 | 58 | 0.02 | 71 | 4 s |
| Koan.Tests.MultiNodeContention | (Core, Core.Registry.Generators +7) | 99990 | 1246 | 0.01 | 7 | 17 s |
| Koan.Tests.Cache.CrossEngine | (Testing.Hosting, Cache +2) | 6860 | 83 | 0.01 | 38 | 17 s |
| Koan.Data.Connector.Dynamo.Hermetic.Tests | (Testing, Testing.Hosting +4) | 72115 | 840 | 0.01 | 53 | 4 s |
| Koan.Data.Axes.Integration.Tests | (Testing.Containers, Testing.Hosting +7) | 76736 | 847 | 0.01 | 22 | 30 s |
| Koan.Mcp.Streamable.IntegrationTests | (Testing.Hosting, Web +7) | 77604 | 754 | 0.01 | 24 | 0.9 s |
| Koan.Tests.EntityLanguage | (Cache, Cache.Abstractions +12) | 107115 | 887 | 0.01 | 30 | 10 s |
| Koan.Identity.Logins.Tests | (Testing.Hosting, Core +8) | 92488 | 657 | 0.01 | 14 | 11 s |
| Koan.Mcp.FieldExclusion.Tests | (Testing.Hosting, Core +3) | 48637 | 284 | 0.01 | 4 | 0.4 s |
| Koan.Tests.Integration.Bootstrap.Pillars | (Testing.Hosting, Core +13) | 135073 | 673 | 0.00 | 18 | 74 s |
| Koan.Identity.Revocation.Tests | (Testing.Hosting, Core +7) | 90220 | 433 | 0.00 | 10 | 3 s |
| Koan.Tests.Cache.Web | (Web, Cache.Abstractions +2) | 63259 | 214 | 0.00 | 22 | 5 s |
| Koan.Mcp.CustomTools.Tests | (Core, Mcp) | 29662 | 87 | 0.00 | 3 | 0.6 s |
| Koan.AI.ProviderActivation.Tests | (Core, AI +2) | 34645 | 88 | 0.00 | 2 | 0.9 s |
| Koan.Identity.Mongo.Tests | (Testing.Containers, Testing.Hosting +4) | 70241 | 76 | 0.00 | 3 | 4 s |
| Koan.Packaging.Tests | - | 0 | 1309 | n/a | 71 | 75 s |
| Koan.Samples.CustomerCanon.Tests | - | 0 | 109 | n/a | 1 | 2 s |
| Koan.Samples.LocalChecklist.Tests | - | 0 | 78 | n/a | 1 | 4 s |
| Koan.Samples.ParadigmShift.Tests | - | 0 | 386 | n/a | 1 | 5 s |

### Projects with no executed tests in that run

Shared kits and projects created by TT2/TT3 after the run. Lines are test-code lines.

| Project | test lines |
|---|---:|
| Koan.Data.AdapterSurface.TestKit | 3874 |
| Koan.Jobs.TestKit | 3370 |
| Koan.Web.AdapterSurface.TestKit | 2877 |
| Koan.Communication.AdapterSurface.TestKit | 1989 |
| Koan.Data.VectorAdapterSurface.TestKit | 1515 |
| Koan.Packaging.Policy.Tests | 1444 |
| Koan.Storage.TestKit | 585 |
| AotRelational | 561 |
| Koan.Data.Relational.TestKit | 504 |
| Koan.Tests.Integration.Bootstrap.Infrastructure | 317 |
| Koan.Cache.AdapterSurface.TestKit | 257 |
| Koan.Tests.Data.Core.EntityFamilyFixtures | 237 |
| Koan.Mcp.TestKit | 221 |
| Koan.Data.Connector.Sqlite.Saturation | 209 |
| Koan.Jobs.Adapter.Sqlite.Saturation | 146 |
| PackageConsumer | 135 |
| Koan.Data.Connector.SqlServer.Saturation | 60 |
| Koan.Data.Connector.Mongo.Saturation | 52 |
| Koan.Data.Connector.DuckDb.Saturation | 50 |
| Koan.Mcp.TestHost | 48 |
| AtprotoIdentity | 25 |
| Koan.Communication.Connector.RabbitMq.Saturation | 24 |
| Koan.Communication.Connector.Redis.Saturation | 24 |
| Koan.Data.Connector.CouchDb.Saturation | 23 |
| Koan.Data.Connector.Firebird.Saturation | 23 |
| Koan.Data.Connector.MySql.Saturation | 23 |
| Koan.Data.Connector.Cockroach.Saturation | 21 |
| Koan.Data.Connector.Couchbase.Saturation | 21 |
| Koan.Data.Connector.DynamoDb.Saturation | 21 |
| Koan.Data.Connector.InMemory.Saturation | 21 |
| Koan.Data.Connector.Json.Saturation | 21 |
| Koan.Data.Connector.Postgres.Saturation | 21 |
| Koan.Data.Connector.Redis.Saturation | 21 |
| Koan.Identity.Sqlite.Saturation | 15 |
| Koan.Tests.Integration.Bootstrap.UntouchedApplication | 14 |
