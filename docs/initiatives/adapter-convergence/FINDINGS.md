---
type: GUIDE
domain: data
title: "Adapter convergence: audit findings"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: verified
  scope: findings come from a read-only audit of tracked source on 2026-12-02; each was checked against the
    code by the auditing pass, none has been re-proved by a test unless its row says Done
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
Status values: `Open`, `In progress`, `Done (commit)`.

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
| R1 | Relational | DuckDB sequence name is unquoted and unescaped in `nextval('...')`; a partitioned (dotted) table name breaks generated identity (`DuckDbDdlExecutor.cs:251-256`). SQL Server `CREATE SCHEMA` inside `EXEC(N'...')` does not double `'` (`SqlServerDdlExecutor.cs:146-156`). `OpenOrCreate` on SQL Server, MySQL and Npgsql escapes inline. Lexical comment literals bypass `SqlLiteral`. | One literal owner (`RelationalJsonPath.SqlLiteral`, to be renamed for its wider role) and the dialect `Quote` for every identifier; no private copies | Container-name case with `.` and `'` in the adapter kit | Open |
| R2 | Relational | Textual `Replace("koan_row.", ...)` rewrites over finished SQL corrupt a JSON-path literal that contains that text (`SqliteRepository.cs:514`, `DuckDbRepository.cs:436,503`, `SqliteDdlExecutor.cs:289`, `DuckDbDdlExecutor.cs:286`, `SqliteLexical.cs:85`, `NpgsqlEntityPlan` `ManagedPath`). MySQL rewrites ` ESCAPE '\'` over the whole WHERE clause (`MySqlRepository.cs:502-503`). | Row qualifier passed at build time; `LikeEscapeClause` on the dialect | `DictionaryKeyConvergence` key containing `koan_row.` | Open |
| R3 | Relational | Which key types a store can generate is decided six ways. A `Guid` or `string` key declared generated becomes a plain column on MySQL, Firebird and SQL Server, fails at DDL on PostgreSQL, and gets an integer on SQLite and DuckDB. | `MappingPlanCompiler` refuses a non-integral generated key; one shared integral-type helper | New `GeneratedIdentity` kit spec | Open |
| R4 | Relational | Firebird `Describe` catches every `FbException` and returns null, so an auth or network failure reads as "table absent" and provisioning attempts `CREATE` (`FirebirdDdlExecutor.cs:129-134,196-199`). SQLite and DuckDB repeat the unreachable pattern. | `DatabaseUnreachable` on the executor contract, read by the base | Adapter suites | Open |
| R5 | Relational | `StoreFeatures` is virtual and null by default; SQL Server, Firebird and DuckDB never override it, so projection pushdown is off and lexical status falls back to hard-coded values (`RelationalRepositoryBase.Queries.cs:130`, `.Lexical.cs:114,163`). | `StoreFeatures` abstract on the base; the base passes it to the schema owner | New projection-pushdown convergence spec | Open |
| R6 | Relational | A raw read joins any ambient unit on SQL Server and Npgsql, and only a held unit on MySQL, Firebird, SQLite and DuckDB. Uncommitted writes are visible on two stores and not on four. | `RelationalRepositoryBase.OpenReadOnlySession` template; adapters supply only the read-only begin | New raw-read-in-unit kit spec | Open (needs the visibility rule chosen and recorded) |
| R7 | Relational | Failure classification diverges: DuckDB reports any constraint failure as a unique conflict; SQLite misses primary-key code 1555 and matches message text (`SqliteRepository.cs:367-375`); only SQL Server treats a deadlock as retryable. | `DataFailure.UniqueConflict()` and `TransientConflict()` factories; adapters map native codes | `UniqueIndexTenancy` kit on every store | Open |
| R8 | Relational | Empty-string key: the base `IsDefaultKey` treats `""` as default, 17 inline adapter checks treat it as supplied. | One base check | New insert-only kit spec | Open |
| V1 | Vector | Enum metadata is written as a number (`VectorMetadataMaterializer.cs:51`) and filtered as a name (`VectorFilterReader.cs:390`), so an enum filter matches nothing on every store. | One `VectorMetadata` scalar normaliser used by write and filter; the name, matching entity storage | Enum case in the vector filter kit | Open |
| V2 | Vector | Metadata filter meaning differs per adapter and from the oracle (`DictionaryFilterEvaluator`): null counted as present on Elasticsearch/OpenSearch; `Eq` matching an array element on Elasticsearch/OpenSearch and Qdrant; `In` with null handled four ways; empty sets throw on Milvus and Weaviate; cross-type ranges on Elasticsearch/OpenSearch; timestamps encoded as ticks on Redis and `O` strings elsewhere, none through `ComparableScalarEncoding`; Chroma pushes `Ne`/`Nin` it cannot answer for absent keys. | `VectorMetadataTerms` (one projection walk, one canonical encoder) and a normalising pass in `VectorFilterCoordinator` | `VectorFilterConvergenceSpecsBase` extended with null, missing, array, `Size`, empty set, mixed type, offset timestamp | Open (changes stored projection spelling on four stores; bump each shape marker) |
| V3 | Vector | Four REST clients retry `POST`/`PUT` writes on 429/502/503/504; a gateway timeout after the write landed applies it twice. `SearchEngineClient` retries reads only. | Lift `SearchEngineClient` to a shared `VectorRestClient` | Unit spec with a fake handler | Open |
| V4 | Vector | Zero-magnitude cosine vectors are refused by eight adapters and accepted by SQLite-vec and the in-memory oracle. Chroma Euclidean similarity uses squared L2 without a square root (verify against Chroma). `Top` bound differs on Redis. | `Vector.cs` owns the zero rule; `VectorSimilarity` owns normalisation; the adapter supplies native-to-raw | `VectorSemanticSpecsBase` per metric, zero-vector case | Open |
| D1 | Document | Dictionary-key filter paths are mis-addressed: CouchDB and Couchbase camel-case dynamic segments (`CouchDbQueryCompiler.cs:141-148`, `CouchbaseDocumentPlan.cs:145`); CouchDB does not escape `.` for Mango; MongoDB joins a key holding `.` or a leading `$` verbatim. | One document field-path builder in `Koan.Data.Core`; the adapter keeps one quote function | `DictionaryKeyConvergence` wired into Mongo, CouchDB, Couchbase, Redis, DynamoDB, Json; add a `dot.key` | Open |
| D2 | Document | CouchDB string-pattern escaping loses a backslash before `%` or `_` (`CouchDbQueryCompiler.cs:117-139`). | `FilterPatterns` in `Koan.Data.Abstractions` | `FilterConvergence` with `%`, `_`, `\` | Open |
| D3 | Key-value | Redis sorts on unordered `SMEMBERS` scan order with no identity tie-break, so pages can repeat or skip rows. Redis and DynamoDB copy `KvFilterEvaluator`, the query shaper and the guard check because the originals are internal. | Public `KvFilterEvaluator` and a static shaper with identity tie-break in `Koan.Data.Core` | `SortPushdownConvergence` with ties across pages | Open |
| D4 | Document | Couchbase compares a managed write guard serialised with default options against a document stored with `ComparableScalarEncoding` options. | One guard-match helper in Core | Tenancy specs | Open |
| A1 | AI | The shared failure and redaction layer (`AiProviderFailure`, `AiSecretRedactor`, `AiHttpClientFactory`) is bypassed by Ollama, ComfyUI, the OpenAI-compatible base (LM Studio, llama.cpp) and all three CLI adapters. They log raw upstream bodies and stderr, throw unclassified exceptions, and get no retry. Ollama has no timeout. | `AiProviderFailure.ThrowLogged(...)` and a CLI counterpart; every adapter uses `AiHttpClientFactory` | `AiProviderFailureSpec`, `AiProviderFailureProjectionSpec`, wire specs | Open |
| A2 | AI | CLI adapters override `Stream` and skip the concurrency gate `Chat` uses. | Template `Stream` in `CliAdapterBase` | `CliConnectorsAndAttachmentsSpec` concurrency case | Open |
| A3 | AI | Finish reasons are returned raw; the only mapper knows OpenAI vocabulary, so Anthropic `max_tokens` and Gemini `SAFETY` are never recognised. The truncated-structured-output guard exists only in the Anthropic adapter. Stream token usage is uneven. | `AiFinishReason.Normalize`; the structured-output guard in the `Ai.Chat<T>` path | Wire specs, `AiChatStreamProjectionSpec` | Open |
| A4 | AI | The discovery probe sends the configured API key to every auto-discovered candidate URL (`OpenAiCompatibleDiscoveryAdapterBase.cs:114-119`). | Credentials only to explicitly configured endpoints; shared `HttpGetProbe` on `ServiceDiscoveryAdapterBase` | `ProviderActivationSpec` | Open |
| A5 | AI | Attachments that are `AiAttachment` instances or data URIs never reach CLI providers (`AiAttachment.cs:211-254`); OpenAI and Anthropic decode any unknown binary as UTF-8 text. | One `AiPartContent.TryResolve` | `CliConnectorsAndAttachmentsSpec`, wire specs | Open |
| S1 | Storage | The key language (`.`/`..`, control characters, `\`, leading `/`) is enforced only by Local; S3 accepts keys Local refuses, which breaks provider swap and replication. | `StorageKey.Normalize` in `Koan.Storage`, applied before routing | Local, S3 and replicated-provider specs | Open |
| W1 | Auth | The Test provider re-implements PKCE with a non-constant-time compare and no verifier length check; the correct `Pkce` is internal. | Public `Pkce` in the auth server project | `ResourceEdgeTestProviderSpec` | Open |

## Wave 2: duplication with a divergence already inside it

| # | Family | Finding | Move to | Status |
|---|---|---|---|---|
| R9 | Relational | Index naming and existing-index verification: DuckDB, Firebird and SQL Server bypass `RelationalIndexNames`, so a named index collides across partitions; verification direction differs per store and SQLite drops and recreates. Changes index names in existing databases. | `RelationalIndexNames.Name` and a shared `Verify`; the orchestrator decides the outcome | Open (schema spelling change; record a decision) |
| R10 | Relational | Insert preamble, conflict outcome and `IdentityExists` copied in six adapters. | Template `Insert` on the base; `LimitOne` on the dialect | Open |
| R11 | Relational | "auto" connection handling, the `SchemaMatchingMode` alias and store identity differ across configurators and factories; Cockroach identifies a server by raw connection string, PostgreSQL by host, port and database. | `AdapterOptionsConfigurator<TOptions>`; a relational factory base; shared Npgsql driver | Open |
| A6 | AI | `OpenAiAdapter` re-implements the wire that `OpenAiCompatibleAdapterBase` holds; the base is the stale copy. LM Studio streaming gates on readiness where chat does not. | Harden the base with the OpenAI implementation; adapters pass an `OpenAiWireDialect` profile | Open |
| A7 | AI | Ten provider activators in three templates with diverging not-found results; Gemini ignores `ConnectionStrings:Gemini`; LM Studio and llama.cpp are missing from the endpoint catalog. | Hosted, discovery and CLI activator bases in `Koan.AI.Providers` | Open |
| A8 | AI | API-key resolution copied six times; Gemini does not fall through a whitespace `GEMINI_API_KEY`. | `AiCredential.Resolve` | Open |
| A9 | AI | Four SSE parsers; only Gemini's handles multi-line `data:` and comments. | `ServerSentEventReader` in `Koan.AI` | Open |
| V5 | Vector | Reserved metadata prefix checked case-sensitively in the materializer and case-insensitively in two adapters. | The materializer | Open |
| S2 | AWS | Emulator adoption preconditions written twice with different rules (S3, DynamoDB). | `Koan.Aws.Shared` | Open |

## Wave 3: mechanical duplication

No behaviour change intended; generated SQL and stored spelling must stay byte-identical.

| # | Family | Finding | Move to |
|---|---|---|---|
| R12 | Relational | SQLite and DuckDB repositories are near twins (upsert, `BuildUpdateSet`, `PrepareInsert`, conflict assignments); Npgsql holds a third `ON CONFLICT` builder. | `RelationalOnConflictUpsert` helper with dialect hooks |
| R13 | Relational | MySQL and Firebird `UpsertScoped`/`Exists` differ only in the locking-read suffix. | Base scoped upsert; `LockingRead` on the dialect |
| R14 | Relational | `BuildInsert` column-group skeleton copied six times. | Base `BuildInsertColumns` |
| R15 | Relational | `EscapeLike`, `Quote`, `IsCollection`, integral-type helpers copied across dialects; null ordering stated twice per store. | `ILinqSqlDialect` defaults; one `NullOrdering` capability |
| R16 | Relational | Seven inspectors share paging and descriptor scaffolding; PostgreSQL and Cockroach inspectors and discovery are near identical; four health contributors differ in probe SQL. | `RelationalInspectorBase`; shared Npgsql inspector; generic health contributor |
| V6 | Vector | `Scalar`/`Set`/`Unsupported` helpers copied eight times; `ValidateEmbedding`, request validation and `Norm` copied about ten times. | `Koan.Data.Vector.Abstractions` guards |
| V7 | Vector/Document | Identity-to-text copied nine times in vector adapters and four in document adapters; fallback differs (`ToString` or JSON). | `IdentityText.Format/Parse<TKey>` with the fallback as a parameter |
| V8 | Vector | Deterministic UUIDv5 copied three times. | `DeterministicGuid.V5` in `Koan.Core` |
| D5 | Document | Document JSON options literal repeated four times. | `ComparableScalarEncoding.DocumentOptions` factory |
| D6 | Document | Per-route client cache re-implemented (Mongo, Atlas vector, Couchbase, Json). | Public async `BoundedSingleFlightCache` |
| D7 | Document | Mongo, Redis and two vector adapters bypass `AdapterOptionsConfigurator`. | Derive from the base |
| A10 | AI | Per-endpoint HTTP client pool, `NormalizeBase`, `Inspect`, `Dispose`, `ResolveModel` copied six times. | `AiEndpointClients` pool; `AiInspection` helper |
| A11 | AI | About 70% of each CLI adapter is triplicated; three base helpers are dead code. | `CliProfile` and a shared turn-prompt builder; delete the dead helpers |
| A12 | AI | Image magic-byte and MIME sniffing copied four times. | `AiMediaSniffer` |
| C1 | Communication | Payload-limit rejection repeated five times inside the framework. | `route.EnsureWithinLimit` |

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
