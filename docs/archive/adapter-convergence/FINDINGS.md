---
type: GUIDE
domain: data
title: "Adapter convergence: audit findings"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: verified
  scope: findings come from a read-only audit of tracked source on 2026-12-02; statuses were checked against the
    source of 2026-12-09 by name and by reading the owner, not by a test run in the checking pass
---

# Adapter convergence: audit findings

**Rule.** An adapter owns mechanics: how its store spells a thing. A rule, an algorithm or an escaping that two
adapters both need lives once, at the level where every adapter already needs it (core, data, relational,
document, key-value, vector, AI). The adapter passes what genuinely differs, ideally one argument or one small
function. The proof lives in a shared test kit, so every store runs it.

**Why.** Dictionary-key escaping written in four SQL dialects was wrong in four dialects (DATA-0187). A
nullability rule only MySQL enforced refused legacy tables the other stores accepted. Both moved to one owner
on 2026-12-02. An audit of every adapter family the same day found the items below.

**There are no external consumers.** Break and rebuild. Do not keep an API or add a shim to avoid a move.

**This page is evidence, not the design.** It lists what the audit found, ranked. The rows are symptoms of how
the adapter layers are shaped. The design that answers them is
[ARCH-0151](../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md): each row is closed by the layer that owns
it, in the order that record gives, and no row here is fixed in isolation.

The standards every adapter must meet are in [adapter standards](../../engineering/adapter-standards.md).
Status values: `Open`, `In progress`, `Done (commit)`. Every row was checked against the code on 2026-12-09 (adapter convergence `Z3`); a row that cites a type or file that no longer exists is closed by the rebuild named in its status. Four rows stayed `Open` at that check (`R4`, `V1`, `D7`, `C1`) with one residual of `R7`; register row `R105` carried them and closed them at `C2`.

## Done before the audit

| Item | Owner now | Proof |
|---|---|---|
| JSON-path and SQL-literal escaping | `RelationalJsonPath` (`Koan.Data.Relational`) | `DictionaryKeyConvergence` on five stores |
| Column nullability rule | `RelationalSchemaOrchestrator.Matches` | MySQL, SQL Server, PostgreSQL legacy-mapping specs |
| `Async` suffix | removed from every Koan-owned member | `AsyncSuffixConformanceSpec` |

## Wave 1: wrong results and security

Ordered. Each row names the owner the logic moves to and the kit that proves it.

| # | Family | Finding | Move to | Proof | Status |
|---|---|---|---|---|---|
| R1 | Relational | DuckDB sequence name is unquoted and unescaped in `nextval('...')`; a partitioned (dotted) table name breaks generated identity (`DuckDbDdlExecutor.cs:251-256`). SQL Server `CREATE SCHEMA` inside `EXEC(N'...')` does not double `'` (`SqlServerDdlExecutor.cs:146-156`). `OpenOrCreate` on SQL Server, MySQL and Npgsql escapes inline. Lexical comment literals bypass `SqlLiteral`. | One literal owner (`RelationalJsonPath.SqlLiteral`, to be renamed for its wider role) and the dialect `Quote` for every identifier; no private copies | Container-name case with `.` and `'` in the adapter kit | Done (`55d806fe8` RL5; DuckDB `d523f1c79`, SQL Server `159705e22`): `SqlLiteral` and the dialect `Quote` are the only spelling, in `DuckDbProvider.Ddl.cs` and `SqlServerProvider.Ddl.cs` |
| R2 | Relational | Textual `Replace("koan_row.", ...)` rewrites over finished SQL corrupt a JSON-path literal that contains that text (`SqliteRepository.cs:514`, `DuckDbRepository.cs:436,503`, `SqliteDdlExecutor.cs:289`, `DuckDbDdlExecutor.cs:286`, `SqliteLexical.cs:85`, `NpgsqlEntityPlan` `ManagedPath`). MySQL rewrites ` ESCAPE '\'` over the whole WHERE clause (`MySqlRepository.cs:502-503`). | Row qualifier passed at build time; `LikeEscapeClause` on the dialect | `DictionaryKeyConvergence` key containing `koan_row.` | Done (`2fe0e00b0` RL2): no `Replace("koan_row.", ...)` remains in `src`; `SqlFilterSpelling` qualifies at build time |
| R3 | Relational | Which key types a store can generate is decided six ways. A `Guid` or `string` key declared generated becomes a plain column on MySQL, Firebird and SQL Server, fails at DDL on PostgreSQL, and gets an integer on SQLite and DuckDB. | `MappingPlanCompiler` refuses a non-integral generated key; one shared integral-type helper | New `GeneratedIdentity` kit spec | Done (`3a2032ade` RL6): `RelationalColumnsMapping` refuses a generated key that is not integral |
| R4 | Relational | Firebird `Describe` catches every `FbException` and returns null, so an auth or network failure reads as "table absent" and provisioning attempts `CREATE` (`FirebirdDdlExecutor.cs:129-134,196-199`). SQLite and DuckDB repeat the unreachable pattern. | `DatabaseUnreachable` on the executor contract, read by the base | Adapter suites | Done (`c436cf9c0`): a missing store is the absent file or database only: `FileNotFoundException` or `IOException` for DuckDB (a driver failure is never "absent"), `FileNotFoundException` or SQLite error code 14 (`SQLITE_CANTOPEN`), and for Firebird the I/O error `335544344` (database file absent) or `335544580` (table unknown); an authentication or network failure now reaches the caller. Carried by register row `R105` |
| R5 | Relational | `StoreFeatures` is virtual and null by default; SQL Server, Firebird and DuckDB never override it, so projection pushdown is off and lexical status falls back to hard-coded values (`RelationalRepositoryBase.Queries.cs:130`, `.Lexical.cs:114,163`). | `StoreFeatures` abstract on the base; the base passes it to the schema owner | New projection-pushdown convergence spec | Done (`74df3d8ed` RL1): the base is deleted; `IRelationalDialect` declares the store features for every store |
| R6 | Relational | A raw read joins any ambient unit on SQL Server and Npgsql, and only a held unit on MySQL, Firebird, SQLite and DuckDB. Uncommitted writes are visible on two stores and not on four. | `RelationalRepositoryBase.OpenReadOnlySession` template; adapters supply only the read-only begin | New raw-read-in-unit kit spec | Done (`91db5d492` RL7): one `RelationalReadOnlySession`; adapters supply the read-only begin |
| R7 | Relational | Failure classification diverges: DuckDB reports any constraint failure as a unique conflict; SQLite misses primary-key code 1555 and matches message text (`SqliteRepository.cs:367-375`); only SQL Server treats a deadlock as retryable. | `DataFailure.UniqueConflict()` and `TransientConflict()` factories; adapters map native codes | `UniqueIndexTenancy` kit on every store | Done (RL8 to RL13, `9ae8fe6c9` to `5daccdb93`): every store classifies by native code through its `FailureMap`; SQLite maps 1555, SQL Server maps 1205 and Firebird maps its deadlock as `Transient`. Residual closed (`c436cf9c0`, `R105`): DuckDB's driver reports one `Constraint` type, so the provider reads the kind the driver names and only a key or unique violation is a `UniqueConflict`; a not-null, check or foreign-key failure is a plain `Conflict` |
| R8 | Relational | Empty-string key: the base `IsDefaultKey` treats `""` as default, 17 inline adapter checks treat it as supplied. | One base check | New insert-only kit spec | Done (`3a2032ade` RL6): `IsDefaultKey` is one two-line rule in `RelationalGuardedWrite`, repeated once in `RelationalBindingPlan`; the adapters hold none |
| V1 | Vector | Enum metadata is written as a number (`VectorMetadataMaterializer.cs:51`) and filtered as a name (`VectorFilterReader.cs:390`), so an enum filter matches nothing on every store. | One `VectorMetadata` scalar normaliser used by write and filter; the name, matching entity storage | Enum case in the vector filter kit | Done (`56477fd92`): `VectorMetadataMaterializer` writes an enum through `EnumStorageEncoding.Format`, the name that entity storage, the neutral record and `VectorFilterReader` already use, so write and filter meet; `VectorEnumEncodingSpec`. Carried by register row `R105` |
| V2 | Vector | Metadata filter meaning differs per adapter and from the oracle (`DictionaryFilterEvaluator`): null counted as present on Elasticsearch/OpenSearch; `Eq` matching an array element on Elasticsearch/OpenSearch and Qdrant; `In` with null handled four ways; empty sets throw on Milvus and Weaviate; cross-type ranges on Elasticsearch/OpenSearch; timestamps encoded as ticks on Redis and `O` strings elsewhere, none through `ComparableScalarEncoding`; Chroma pushes `Ne`/`Nin` it cannot answer for absent keys. | `VectorMetadataTerms` (one projection walk, one canonical encoder) and a normalising pass in `VectorFilterCoordinator` | `VectorFilterConvergenceSpecsBase` extended with null, missing, array, `Size`, empty set, mixed type, offset timestamp | Done (`e3d062c3d` V6): `IFilteredNearest<TNode>` over `FilterWalker`, the residual widened by the coordinator; specs V-13 and V-M04 (`FilterConvergence_matches_dictionary_oracle`) hold every store to the `DictionaryFilterEvaluator` |
| V3 | Vector | Four REST clients retry `POST`/`PUT` writes on 429/502/503/504; a gateway timeout after the write landed applies it twice. `SearchEngineClient` retries reads only. | Lift `SearchEngineClient` to a shared `VectorRestClient` | Unit spec with a fake handler | Done (V7 to V15, `567177152` to `3b2964073`; `36887125a` F1): every call states its `RetryScope`; a non-idempotent write is `Never`, and only a call that repeats harmlessly (a read, a search, an id-keyed upsert or delete in Chroma) is `Safe` |
| V4 | Vector | Zero-magnitude cosine vectors are refused by eight adapters and accepted by SQLite-vec and the in-memory oracle. Chroma Euclidean similarity uses squared L2 without a square root (verify against Chroma). `Top` bound differs on Redis. | `Vector.cs` owns the zero rule; `VectorSimilarity` owns normalisation; the adapter supplies native-to-raw | `VectorSemanticSpecsBase` per metric, zero-vector case | Done (`f4957d2db` V4, `7b11d1e72` V10): `VectorEmbeddings` refuses a zero cosine vector for every store; Chroma maps Euclidean with a square root; spec V-02 and V-08 |
| D1 | Document | Dictionary-key filter paths are mis-addressed: CouchDB and Couchbase camel-case dynamic segments (`CouchDbQueryCompiler.cs:141-148`, `CouchbaseDocumentPlan.cs:145`); CouchDB does not escape `.` for Mango; MongoDB joins a key holding `.` or a leading `$` verbatim. | One document field-path builder in `Koan.Data.Core`; the adapter keeps one quote function | `DictionaryKeyConvergence` wired into Mongo, CouchDB, Couchbase, Redis, DynamoDB, Json; add a `dot.key` | Done (X1, X2, X4: `7eaa5e995`, `0a57562b1`, `9ea1b56eb`): a dynamic segment is addressed verbatim and escaped by each store spelling |
| D2 | Document | CouchDB string-pattern escaping loses a backslash before `%` or `_` (`CouchDbQueryCompiler.cs:117-139`). | `FilterPatterns` in `Koan.Data.Abstractions` | `FilterConvergence` with `%`, `_`, `\` | Done (`7eaa5e995` X1): the Mango spelling escapes with `Regex.Escape`; no LIKE pattern is built |
| D3 | Key-value | Redis sorts on unordered `SMEMBERS` scan order with no identity tie-break, so pages can repeat or skip rows. Redis and DynamoDB copy `KvFilterEvaluator`, the query shaper and the guard check because the originals are internal. | Public `KvFilterEvaluator` and a static shaper with identity tie-break in `Koan.Data.Core` | `SortPushdownConvergence` with ties across pages | Done (`92529fd8e` KV2; `5ebe27c0f` RW4): Redis and DynamoDB declare no window of their own and read through the one executor, which orders by the planned total order; the evaluator copies are gone |
| D4 | Document | Couchbase compares a managed write guard serialised with default options against a document stored with `ComparableScalarEncoding` options. | One guard-match helper in Core | Tenancy specs | Done (`0a57562b1` X2): a guard is a `Filter` the store spells; nothing serialises it for comparison |
| A1 | AI | The shared failure and redaction layer (`AiProviderFailure`, `AiSecretRedactor`, `AiHttpClientFactory`) is bypassed by Ollama, ComfyUI, the OpenAI-compatible base (LM Studio, llama.cpp) and all three CLI adapters. They log raw upstream bodies and stderr, throw unclassified exceptions, and get no retry. Ollama has no timeout. | `AiProviderFailure.ThrowLogged(...)` and a CLI counterpart; every adapter uses `AiHttpClientFactory` | `AiProviderFailureSpec`, `AiProviderFailureProjectionSpec`, wire specs | Done (AI1, AI5: `126d4d839`, `7416c7449`): every AI adapter classifies through `AiFailure` over `AdapterHttp`, and the credential redaction is the core `Secret` |
| A2 | AI | CLI adapters override `Stream` and skip the concurrency gate `Chat` uses. | Template `Stream` in `CliAdapterBase` | `CliConnectorsAndAttachmentsSpec` concurrency case | Done (`c6301d323` AI7): `CliAdapterBase` owns `Chat` and `Stream` under one gate |
| A3 | AI | Finish reasons are returned raw; the only mapper knows OpenAI vocabulary, so Anthropic `max_tokens` and Gemini `SAFETY` are never recognised. The truncated-structured-output guard exists only in the Anthropic adapter. Stream token usage is uneven. | `AiFinishReason.Normalize`; the structured-output guard in the `Ai.Chat<T>` path | Wire specs, `AiChatStreamProjectionSpec` | Done (AI1 `23daab7f8`, `68244f91d`): `FinishMap` is declared per adapter; `Truncated` is a failure kind |
| A4 | AI | The discovery probe sends the configured API key to every auto-discovered candidate URL (`OpenAiCompatibleDiscoveryAdapterBase.cs:114-119`). | Credentials only to explicitly configured endpoints; shared `HttpGetProbe` on `ServiceDiscoveryAdapterBase` | `ProviderActivationSpec` | Done (`9543701b9` AI4): activation and election resolve the credential through `CredentialResolver`, and a discovered candidate receives none |
| A5 | AI | Attachments that are `AiAttachment` instances or data URIs never reach CLI providers (`AiAttachment.cs:211-254`); OpenAI and Anthropic decode any unknown binary as UTF-8 text. | One `AiPartContent.TryResolve` | `CliConnectorsAndAttachmentsSpec`, wire specs | Done (AI3, `f989b7350`): `AiMedia` attachments are resolved once for every provider |
| S1 | Storage | The key language (`.`/`..`, control characters, `\`, leading `/`) is enforced only by Local; S3 accepts keys Local refuses, which breaks provider swap and replication. | `StorageKey.Normalize` in `Koan.Storage`, applied before routing | Local, S3 and replicated-provider specs | Done (ST3, [storage ledger](LEDGER-storage.md)): `ObjectKey` is the one key grammar, applied before any provider is called |
| W1 | Auth | The Test provider re-implements PKCE with a non-constant-time compare and no verifier length check; the correct `Pkce` is internal. | Public `Pkce` in the auth server project | `ResourceEdgeTestProviderSpec` | Done (A9 and the auth ledger): the Test provider calls `Pkce.Verify` (`src/Koan.Web.Auth/Infrastructure/Pkce.cs`, public) |

## Wave 2: duplication with a divergence already inside it

| # | Family | Finding | Move to | Status |
|---|---|---|---|---|
| R9 | Relational | Index naming and existing-index verification: DuckDB, Firebird and SQL Server bypass `RelationalIndexNames`, so a named index collides across partitions; verification direction differs per store and SQLite drops and recreates. Changes index names in existing databases. | `RelationalIndexNames.Name` and a shared `Verify`; the orchestrator decides the outcome | Done (`126d4af8b` RL4): index names come from the variant plan, drift from `RelationalStampStore` |
| R10 | Relational | Insert preamble, conflict outcome and `IdentityExists` copied in six adapters. | Template `Insert` on the base; `LimitOne` on the dialect | Done (`3a2032ade` RL6): insert is one compiled statement in `RelationalStore`; the dialect declares `UpsertShape` |
| R11 | Relational | "auto" connection handling, the `SchemaMatchingMode` alias and store identity differ across configurators and factories; Cockroach identifies a server by raw connection string, PostgreSQL by host, port and database. | `AdapterOptionsConfigurator<TOptions>`; a relational factory base; shared Npgsql driver | Done (RL7 to RL13): `AdapterOptionsConfigurator<TOptions>` and the source node own `auto` and store identity |
| A6 | AI | `OpenAiAdapter` re-implements the wire that `OpenAiCompatibleAdapterBase` holds; the base is the stale copy. LM Studio streaming gates on readiness where chat does not. | Harden the base with the OpenAI implementation; adapters pass an `OpenAiWireDialect` profile | Done (`889ecc364`, `e0325a5b0` AI8): one `OpenAiWireAdapterBase` for OpenAI, LM Studio, llama.cpp and GLM |
| A7 | AI | Ten provider activators in three templates with diverging not-found results; Gemini ignores `ConnectionStrings:Gemini`; LM Studio and llama.cpp are missing from the endpoint catalog. | Hosted, discovery and CLI activator bases in `Koan.AI.Providers` | Done (`9543701b9` AI4): one activation and election path |
| A8 | AI | API-key resolution copied six times; Gemini does not fall through a whitespace `GEMINI_API_KEY`. | `AiCredential.Resolve` | Done (C2): `CredentialResolver`, one resolution order for every adapter |
| A9 | AI | Four SSE parsers; only Gemini's handles multi-line `data:` and comments. | `ServerSentEventReader` in `Koan.AI` | Done (`cb0be7db3` AI2): `AiStreamReader` and `AiStreamAssembler` |
| V5 | Vector | Reserved metadata prefix checked case-sensitively in the materializer and case-insensitively in two adapters. | The materializer | Done (`f4957d2db` V4): `VectorCanonicalValues` checks the reserved prefix once, ignoring case |
| S2 | AWS | Emulator adoption preconditions written twice with different rules (S3, DynamoDB). | `Koan.Aws.Shared` | Done (KV3a `31b7c3c58`, ST7a): `AwsEmulatorDiscovery` in `src/Connectors/Shared/Aws` holds the explicit-environment rule both adopters read |

## Wave 3: mechanical duplication

No behaviour change intended; generated SQL and stored spelling must stay byte-identical.

| # | Family | Finding | Move to | Status |
|---|---|---|---|---|
| R12 | Relational | SQLite and DuckDB repositories are near twins (upsert, `BuildUpdateSet`, `PrepareInsert`, conflict assignments); Npgsql holds a third `ON CONFLICT` builder. | `RelationalOnConflictUpsert` helper with dialect hooks | Done (`3a2032ade` RL6): `UpsertShape` on the dialect; `RelationalStore` builds the one statement |
| R13 | Relational | MySQL and Firebird `UpsertScoped`/`Exists` differ only in the locking-read suffix. | Base scoped upsert; `LockingRead` on the dialect | Done (RL6, RL12, RL13): the locking read is a dialect declaration |
| R14 | Relational | `BuildInsert` column-group skeleton copied six times. | Base `BuildInsertColumns` | Done (RL6): the insert columns are compiled once by the statement compiler |
| R15 | Relational | `EscapeLike`, `Quote`, `IsCollection`, integral-type helpers copied across dialects; null ordering stated twice per store. | `ILinqSqlDialect` defaults; one `NullOrdering` capability | Done (RL1, RL14): `IRelationalDialect` holds the defaults; `NullPlacement` is declared once on `WindowSupport` |
| R16 | Relational | Seven inspectors share paging and descriptor scaffolding; PostgreSQL and Cockroach inspectors and discovery are near identical; four health contributors differ in probe SQL. | `RelationalInspectorBase`; shared Npgsql inspector; generic health contributor | Done (RL7 to RL14): `RelationalInspector` is the one base, the shared Npgsql layer serves PostgreSQL and CockroachDB, and the health contributors are deleted |
| V6 | Vector | `Scalar`/`Set`/`Unsupported` helpers copied eight times; `ValidateEmbedding`, request validation and `Norm` copied about ten times. | `Koan.Data.Vector.Abstractions` guards | Done (`f4957d2db` V4): `VectorEmbeddings`, `VectorBatching`, `VectorCanonicalValues` in `Koan.Data.Vector` |
| V7 | Vector/Document | Identity-to-text copied nine times in vector adapters and four in document adapters; fallback differs (`ToString` or JSON). | `IdentityText.Format/Parse<TKey>` with the fallback as a parameter | Done (`f4957d2db` V4): `VectorStorageIds` issues and parses the identity form once |
| V8 | Vector | Deterministic UUIDv5 copied three times. | `DeterministicGuid.V5` in `Koan.Core` | Done (`f4957d2db` V4): `VectorStorageIds` holds the one UUIDv5 issuer (it lives in `Koan.Data.Vector`, not `Koan.Core`) |
| D5 | Document | Document JSON options literal repeated four times. | `ComparableScalarEncoding.DocumentOptions` factory | Done (X1 to X4): `EntityJsonSerialization.CreateOptions(ComparableScalarEncoding.JsonConverters())` is the one factory |
| D6 | Document | Per-route client cache re-implemented (Mongo, Atlas vector, Couchbase, Json). | Public async `BoundedSingleFlightCache` | Done (`84db11d36` C1): `BoundedMemo<TKey, TValue>` replaced `BoundedSingleFlightCache` in Couchbase and Mongo |
| D7 | Document | Mongo, Redis and two vector adapters bypass `AdapterOptionsConfigurator`. | Derive from the base | Done (`1112e0eb3`, `28e893f69`): `AdapterOptionsConfigurator<TOptions>` moved to `Koan.Core.Adapters` (`Koan.Mongo` and `Koan.Redis` reference Core and not Data), and the Mongo (connector and backend), Redis, SQLite and DuckDB configurators derive it. Carried by register row `R105` |
| A10 | AI | Per-endpoint HTTP client pool, `NormalizeBase`, `Inspect`, `Dispose`, `ResolveModel` copied six times. | `AiEndpointClients` pool; `AiInspection` helper | Done (AI3, `406cae868`): `AiModelCatalog` and the per-source slot own endpoint clients and inspection |
| A11 | AI | About 70% of each CLI adapter is triplicated; three base helpers are dead code. | `CliProfile` and a shared turn-prompt builder; delete the dead helpers | Done (`c6301d323` AI7): `CliProfile` and `CliAdapterBase` |
| A12 | AI | Image magic-byte and MIME sniffing copied four times. | `AiMediaSniffer` | Done (AI3, `f989b7350`): `AiMedia` |
| C1 | Communication | Payload-limit rejection repeated five times inside the framework. | `route.EnsureWithinLimit` | Done (`04ef1418b`): `CommunicationRouteDecision.ExceedsLimit` is the one payload-limit test; `EventCoordinator`, `TransportCoordinator` and `FrameworkSignalRuntime` call it and keep only their own exception and message. Carried by register row `R105` |

## Already central; do not re-audit

`RelationalJsonPath`; `RelationalSchemaOrchestrator.Matches`; `SqlFilterTranslator`; identity-set batching;
`RelationalSession`; `RelationalDdlGate`; `VectorFilterReader`; `VectorFilterCoordinator.Gate`;
`VectorAdapterNaming`; the Elasticsearch/OpenSearch shared engine; `KeyValueStore` for Json and InMemory;
`AdapterConnectionResolver`; `ComparableScalarEncoding` for document stores; `CliProcessRunner` (argument list,
no quoting risk); `AiSourceHealthMonitor`; OAuth/OIDC provider definitions; RabbitMQ payload, trust and routing
in `Koan.Communication`.

## Working method for each row

1. Read the adapter copies named in the row and the proposed owner.
2. Write or extend the kit spec first and watch it fail on the stores the row names.
3. Move the logic; each adapter keeps one call or one small function.
4. Run the kit on every store in the family, then the adapter suites that changed.
5. Mark the row `Done (commit)`, and move any rule it settled into the standards page.
