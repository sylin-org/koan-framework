---
type: ASSESSMENT
domain: data
title: "Adapter inventory: document and key-value families"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: read-only inventory of seven data adapters for ARCH-0151; facts with path:line, candidates only, no decisions
---

# Adapter inventory: document and key-value

Method: [README](README.md). Raw reports: `raw/dockv-<adapter>.md`. Every cell traces to a raw row; the manager
resolved rows the workers left `UNSURE` where the answer lives in a shared type (marked †, evidence given below
each table). Paths are repo-relative; `KVS` = `src/Koan.Data.Core/KeyValue/KeyValueStore.cs`.

| Group | Adapter | Directory | `.cs` lines | Repository base |
|---|---|---|---|---|
| Document | Mongo | `src/Connectors/Data/Mongo` | 3,966 | none |
| Document | CouchDb | `src/Connectors/Data/CouchDb` | 1,878 | none |
| Document | Couchbase | `src/Connectors/Data/Couchbase` | 2,257 | none |
| Key-value | Redis | `src/Connectors/Data/Redis` | 1,249 | none |
| Key-value | DynamoDb | `src/Connectors/Data/DynamoDb` | 2,238 | none |
| Key-value | Json | `src/Connectors/Data/Json` | 1,679 | `KeyValueStore` (two repositories: Aggregate, IndividualFiles) |
| Key-value | InMemory | `src/Connectors/Data/InMemory` | 393 | `KeyValueStore` |

**The headline fact:** the key-value layer exists and is used by two of four key-value adapters. Redis and
DynamoDb implement the whole repository surface themselves; `KVS:236` and `KVS:308` still name Redis (`MSET`)
as an overrider of `WriteMany`, which it is not.

## Layer today

### Document

No document layer exists. Mongo, CouchDb and Couchbase each implement the repository, query compiler, schema
ensure, client cache and batch themselves; the matrix shows what each writes alone.

### Key-value (`src/Koan.Data.Core/KeyValue`, 527 lines)

| Type | Path | What it offers |
|---|---|---|
| `KeyValueStore<TEntity,TKey>` (abstract) | `KVS:32` | Implements `IDataRepository`, `IQueryRepository`, `IBoundedQueryRepository`, `IDescribesCapabilities`, `IInstructionExecutor`; owns Get/GetMany/Query/Count/Upsert/UpsertMany/Delete/DeleteMany/DeleteAll/RemoveAll/batch/Execute |
| — abstract `Read`, `Scan`, `ScanBounded`, `Write`, `Remove`, `Clear` | `KVS:46-66` | The six backend primitives an adapter supplies |
| — abstract `DescribeBackend(ICapabilities)` | `KVS:70` | Adapter adds capabilities; base adds Linq, Filter=Full, Row/Container/DatabaseScoped (`KVS:74-86`) |
| — virtual `WriteMany`, `RemoveMany`, `RemoveIf(id, match)` | `KVS:279, 310, 321` | Default loops; override for a native bulk or compare-and-remove |
| — `Exclusive(work)` | `KVS:212` | One in-process `SemaphoreSlim` per closed type guarding read-then-write |
| — `GuardAndSnapshot(model)` | `KVS:289` | Cross-scope write guard + managed-value stamp per row |
| — `ExecuteQuery` (private) | `KVS:141-191` | Scan → `KvFilterEvaluator` → `InMemorySorter` or Id order → Skip/Take, reports handled axes |
| — `KvBatch` (nested) | `KVS:350` | `IBatchSet` + `IConditionalBatchDelete`; rejects `RequireAtomic` without `AtomicBatch` (`KVS:379`) |
| `KvRecord<TEntity>` | `KvRecord.cs:15` | Entity plus its stamped managed values |
| `KvFilterEvaluator` (internal) | `KvFilterEvaluator.cs:24` | Routes managed leaves to `DictionaryFilterEvaluator`, the rest to `InMemoryFilterEvaluator` |

Shared types used by the whole family, outside the layer (looked up only as reported `SHARED(...)`):
`InMemoryFilterEvaluator` (`src/Koan.Data.Abstractions/Filtering/InMemoryFilterEvaluator.cs`), `InMemorySorter`
(`src/Koan.Data.Core/Sorting/InMemorySorter.cs`), `QueryStreamCoordinator`
(`src/Koan.Data.Core/Querying/QueryStreamCoordinator.cs`), `QueryDefinition.EffectivePageSize`
(`src/Koan.Data.Abstractions/QueryDefinition.cs:40`, default 50, no maximum), `ManagedFieldJsonInjector`,
`EntityJsonSerialization`, `ComparableScalarEncoding`, `INamingProvider`, `AdapterConnectionResolver`,
`DataAdapterHealthContributorBase`, `DataSourceReadinessCoordinator`.

## Matrix

Cell legend: `S` = SHARED, `O(n)` = OWN with lines, `M` = MIX, `—` = ABSENT, `n/a` = N/A, `?` = UNSURE.
Short note after the code where it carries meaning. Json shows Aggregate / IndividualFiles where they differ.

### A. Shape

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| A1 largest type | O(603) repo | O(669) repo | O(420) repo | ‖ | O(462) repo | O(639) repo | O(480) / O(376) repos | O(151) repo |
| A2 repo base | none | none | none | ‖ | none | none | S `KeyValueStore`, 10 / 8 overrides | S `KeyValueStore`, 8 overrides |
| A2 factory base | none | none | none | ‖ | none | none | none | none |
| A3 interfaces | O 13 on one type | O 7 | O 6 | ‖ | O 7 | O 7 | S base 5 + O `IConditionalWrite` (Aggregate) | S base 5 + O 3 |
| A3 health base | S | S | S | ‖ | S | S | S | — static Ready |
| A4 caps by value | O(60) 16 `DataCaps` + `FilterSupport` | O(62) 11 + Mango profile | O(40) 11 + native profile | ‖ | M 11, drops query caps when not Managed | M 10 + Scan profile | M 9 claimed, layout-specific additions | O(28) 11 claimed + 6 re-added |

### B. Writes

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| B1 save one | O(40) native upsert | O(28) GET rev then PUT | O(48) native upsert; read+CAS when guarded | ‖ | O(38) MULTI SET+SADD; read when scoped | M PutItem; read+fence when scoped | M base `Upsert` + O whole-file / one-file write | M base `Upsert` + O indexer set |
| B2 insert-only | O(30) `$setOnInsert`, Conflict outcome | O(8) 409 rethrown | O(5) insert on not-found only | ‖ | — overwrites | — overwrites | — | O(18) `TryAdd`, Conflict outcome |
| B3 save many | O(40) one ordered BulkWrite, no chunk | O(44) one `_bulk_docs`, no chunk, per-doc | O(13) parallel ×16 per item | ‖ | O(45) one MULTI, cap 1000 else throw | O(45) BatchWriteItem 25, retry ×8 | O(19) one file commit / S `WriteMany` loop | S† `WriteMany` loop |
| B4 delete one | O(6) DeleteOne | O(13) GET rev then DELETE | O native Remove; CAS when guarded | ‖ | O(20) MULTI + StringEqual | O(20) DeleteItem ALL_OLD | M base + O file rewrite / file delete | O(5) `TryRemove` |
| B4 delete many | O(18) 1000-id `$or` slices | O(26) keyed read + `_bulk_docs` | O parallel ×16 | ‖ | O(27) one MULTI, cap 1000 | O(25) BatchGet then BatchWrite | O(17) one commit / S `RemoveMany` loop | S† `RemoveMany` loop |
| B4 by predicate | — | — | — | ‖ | — | — | — | — |
| B4 delete all | O(6) DeleteMany `{}` | O(16) all revs + tombstones | O read ids then delete | ‖ | O(22) bounded; Fast=UNLINK | O(25) unbounded id scan + BatchWrite | O(9) / O(43) validate-then-delete | O(8) `Clear` |
| B5 replace-if | O(20) native filtered ReplaceOne | M read, eval, PUT rev, 1 retry | M read, eval, CAS Replace, 5 tries | ‖ | M read, eval, StringEqual MULTI, 5 tries | M read, eval, rev-conditioned Put, 2 tries | O(21) eval in file commit / — | O(15) read, eval, `TryUpdate` |
| B5 delete-if | O(20) native guarded Delete | — | — | ‖ | — | — | S `KVS.RemoveIf` gate | O(11) KeyValuePair `Remove` |
| B6 transaction | — session plumbed, always null | — | — | ‖ | — per-call MULTI only | — | — | — |
| B7 key generation | — caller assigns | — caller; Guid "D" | — caller; >250 B → SHA-256 | ‖ | — caller; Generated refused | — caller; stringified | — | — |
| B8 TTL | O(3) native TTL index | — | — TTL indexes filtered out | ‖ | M native per-key expiry from `[Ttl]` | — | — | — |

† `KVS:310-330` default loops; neither InMemory nor IndividualFiles overrides them.

### C. Reads

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| C1 get one | O Find Limit 1 | O GET | O KV Get | ‖ | O StringGet | O GetItem consistent | M base + O Read | M base + O Read |
| C1 get many | O 1000-id slices, aligned | O one `_all_docs`, no chunk | O parallel ×16 | ‖ | O one MGET, cap 1000 | O BatchGet 100, retry | S `KVS.GetMany` loop | S† `KVS.GetMany` loop |
| C2 filter | O(100) → BSON, unsupported throws | O(98) → Mango, throws | M → N1QL params, throws | ‖ | M scan + in-memory | M scan + in-memory | S `ExecuteQuery` scan + `KvFilterEvaluator` | S† same |
| C3 null / case | O native; IgnoreCase throws | O Mango; IgnoreCase throws | O `IS [NOT] VALUED`; IgnoreCase throws | ‖ | S† in-memory evaluator | S† | S† | S† |
| C4 sort | M pushed, all-or-nothing, no tie-break | O only `_id` pushed | M pushed + `META().id` tie-break | ‖ | M `InMemorySorter`, Id when unsorted | M same | S `ExecuteQuery` same | S† same |
| C5 paging | M Skip/Limit pushed | M pushed only when sort handled | M pushed only when ordered | ‖ | S in memory after full read | M in memory | S in memory | S† in memory |
| C6 stream | S† coordinator pages | S† rejected | S† coordinator pages | ‖ | S† rejected | S† rejected | S† rejected | S† rejected |
| C7 count | O CountDocuments, exact | O Mango find, materializes all | O `COUNT(1)` RequestPlus | ‖ | O bounded read, exact | O full scan, exact | S `KVS.Count` scan | S† `KVS.Count` |
| C7 aggregates | O(60) `$group` | — | — | ‖ | — | — | — | — |
| C8 projection | O(60) native | O count only | — | ‖ | O mapped paths only | O identity-only scan | — | — |
| C9 raw query | O(60) pipeline binding | — | O(30) SQL++ binding | ‖ | M FCALL_RO functions | — | — | — |
| C10 lexical | O(263) `$text` + regex | — (`$regex` Contains) | — (LIKE) | ‖ | — | — | — | — |

† C3: `InMemoryFilterEvaluator.cs:135-139` — `Ne` is `!Eq`, so `Ne null` matches non-null and `Ne v` matches null;
`IgnoreCase` honoured with `OrdinalIgnoreCase`. C4: `InMemorySorter.cs:20-27` uses `ValueComparer`, adds no
identity tie-break when a sort is given; `KVS:166` orders by Id only when unsorted. C5: `QueryDefinition.cs:40`
default page 50, no maximum. C6: `QueryStreamCoordinator.cs:42` rejects any adapter without
`DataCaps.Query.ProviderBoundedPaging`; only `MongoFeatures.cs` and `CouchbaseFeatures.cs` declare it.

### D. Names and text

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| D1 storage name | M `INamingProvider`, verbatim | M `AdapterNaming` + O lower, 6-byte hash, 48/60/115 caps | M + O sanitize, >251 B hash, scope ≤30 B | ‖ | M + O 12-byte hash-tag prefix | M + O sanitize, 64/160 caps, 6-byte hash | M + O `:`→`.`, `.json`; % encoding | O no name; tuple key |
| D2 secondary names | M `{name}_{scope}`, `LX_{coll}` | — | M declared index name | ‖ | O `prefix:members`, `prefix:record:id` | — | — | — |
| D3 quoting | n/a | O `Uri.EscapeDataString` | O backtick doubling | ‖ | O key base64url | n/a placeholders | O path validation | n/a |
| D4 values in text | O `Regex.Escape` into `$regex` | O `"^"+` after Regex.Escape | O LIMIT/OFFSET ints, enum CASE | ‖ | n/a | O placeholders only | n/a | n/a |
| D5 field path | O camelCase dotted, dict keys verbatim | M + O `koan.<name>` for managed | M + O backtick camelCase | ‖ | M `PhysicalPath` walk | S `FieldPathResolver` | S | n/a |
| D6 string surgery | O `$field`→`$__koanRow.field`; `{{param}}` | O 2 dead Replace | O LIKE escape | ‖ | O base64 `+/=` | — | O path template tokens | n/a |

### E. Schema and lifecycle

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| E1 provisioning | O(60) first use, create collection | M coordinator + O create db | O(60) first use, scope+collection+GSI | ‖ | n/a | M coordinator + O CreateTable, wait ACTIVE | O(40) EnsureCreated or first write | O(20) lazy store |
| E2 indexes | O(170) single/compound/unique/TTL/text; conflict throws | — | O(30) GSI, retry 30 s | ‖ | n/a | — | n/a | — |
| E3 existing container | O(25) compares options, mismatch throws | O(4) no-op | O(10) existence only | ‖ | — | O(25) key-schema check | O(45) load validation | O(4) type cast |
| E4 probe | M `ping` | M GET `_up` | M Ping + readiness | ‖ | M PING | M ListTables 1 | M temp-file write | O static Ready |
| E5 caches | O LRU 1024 + routes 128; lexical set unbounded | O clients 8; validated set unbounded | O clusters 128, buckets unbounded, schema 2048 | ‖ | O static TTL property | O tables unbounded, clients 8 | O files 1024; claims unbounded | O stores 4096; markers unbounded |
| E6 client / retry | O driver pool, no retry | O handler 64 conns, 30 s, no retry | O pool, CAS ×5, readiness poll | ‖ | M shared multiplexer, CAS loops | O ≤8 clients, SDK retry + batch ×8 | n/a | n/a |

### F. Cross-cutting

| Q | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| F1 reads ambient scope | M partition + write-scope guard | M via naming + O guard | M partition→scope + O guard | ‖ | M partition + O guard | M partition + O guard | O partition + S base guard | O partition, default `"default"` |
| F2 managed fields | M; mapped+managed throws | O(19) hoist under `koan` | M shared injector | ‖ | M shared injector | M shared injector | S injector | O(4) sidecar dictionary |
| F3 serialization | M STJ + O(120) BSON values | M own options | M own options; SDK defaults | ‖ | M + O two converters | M own options | S `EntityJsonSerialization` | S |
| F4 failure mapping | O(37) classifier + code 11000 | O(13) parse `error`/`reason` | O(45) type catches | ‖ | O(12) none caught | O(20) conditional check → false | O(8) `InvalidDataException` | O(6) |
| F5 options / auto | M + O `auto`, `zen-garden://`, discovery | M + O discovery; `auto` rejected at route | M + O discovery; default creds | ‖ | M; `auto` rejected | M + O emulator ladder; `auto`=empty | M; IsAutomaticFloor | O no options |
| F6 logs / secrets | M sanitized provenance | O store reason in exceptions | O type name only | ‖ | O none | O redacted | — | O |
| F7 env reads | O `MONGO_URLS` | M `COUCHDB_USER/PASSWORD` | O `COUCHBASE_USERNAME/PASSWORD`, `_URLS` | ‖ | — | M via `KoanEnv.Gate` + env var | — | — |

## Same question, different meaning

| Question | Behaviour A | Behaviour B |
|---|---|---|
| Insert-only duplicate | Conflict outcome, no throw: `Mongo/MongoRepository.cs:167-178`, `InMemory/Runtime/InMemoryRepository.cs:33-37` | Throws 409 / `InvalidOperation`: `CouchDb/CouchDbRepository.cs:308-314`; no insert-only at all, overwrites: `Redis/Runtime/RedisRepository.cs:268`, `DynamoDb/DynamoDbRepository.cs:116`, Json |
| `IgnoreCase` filter | Throws `NotSupported`: `Mongo/Runtime/MongoQueryCompiler.cs:193-266`, `Couchbase/Runtime/CouchbaseQueryCompiler.cs:72-73`, CouchDb (`CouchDbFeatures.cs:48` ignoreCase false) | Honoured ordinal-ignore-case: every scan adapter via `InMemoryFilterEvaluator.cs:135` |
| `Ne null` over a missing field | Excludes missing (`$exists` / `IS VALUED`): `Mongo/Runtime/MongoQueryCompiler.cs:233-236`, `Couchbase/Runtime/CouchbaseQueryCompiler.cs:100`, `CouchDb/Runtime/CouchDbQueryCompiler.cs:100-101` | POCO has no missing; `!Eq(null)`: `InMemoryFilterEvaluator.cs:139` (agree on present values) |
| Sort tie-break | `META(doc).id` appended: `Couchbase/Runtime/CouchbaseQueryCompiler.cs:165` | None when a sort is given: `Mongo/Runtime/MongoQueryCompiler.cs:337`, `InMemorySorter.cs:20-27` (all scan adapters) |
| Partial sort push | All-or-nothing, framework sorts: Mongo `:335`, Couchbase `:146` | Only `_id` ever pushed: `CouchDb/CouchDbRepository.cs:491-497` |
| Save many outcome | One native bulk, count only: Mongo, CouchDb, Redis, Json Aggregate | Per-item complete outcomes declared: `DynamoDb/DynamoDbRepository.cs:587,663`; per-item parallel, count only: Couchbase `:142` |
| Save many limit | Throws over 1000: `Redis/Runtime/RedisRepository.cs:385-390` | Chunks 25 / 1000: DynamoDb `DynamoDbBatching.cs:43`, Mongo `:207`; unbounded single call: CouchDb `:318`, Json |
| Conditional replace attempts | 1 retry CouchDb `:260`; 2 DynamoDb `Constants.cs:93`; 5 Couchbase `:31`, Redis `:244` | Native single call: Mongo `:278-296`; in-process gate: Json `:96`, InMemory `:43` |
| Delete applies write guard | Guarded: CouchDb `:124`, Couchbase `:170`, Redis `:160`, DynamoDb `:430` | Not guarded: `Mongo/MongoRepository.cs:195,210,222` |
| Delete all bound | Bounded by `MaxQueryEntries`: Redis `:204` | Unbounded scan: DynamoDb `:335-360`, Couchbase `:191`, CouchDb `:162` |
| `RemoveStrategy.Fast` | Distinct path (UNLINK): Redis `:222` | Ignored: Mongo `:227`, Couchbase `:194`, DynamoDb `:184`, `KVS:340` |
| Count | Native count: Mongo, Couchbase | Materializes every match: CouchDb `:231`; full scan: DynamoDb `:228`, Redis `:81`, `KVS:193` |
| TTL declared | Honoured natively: Mongo `MongoSchema.cs:113`, Redis `:425` | Silently filtered out: `Couchbase/Runtime/CouchbaseDocumentPlan.cs:159,168`; ignored: CouchDb, DynamoDb, Json, InMemory |
| Stream | Paged by coordinator: Mongo, Couchbase | Rejected `QueryStreamRejectedException`: the other five (`QueryStreamCoordinator.cs:42`), against ARCH-0151 §5 |
| `auto` connection | Resolved via discovery: `Mongo/Runtime/MongoClientManager.cs:387`, `CouchDb/CouchDbOptionsConfigurator.cs:50` | Rejected: `Redis/RedisAdapterFactory.cs:38`, CouchDb route `:99`; means empty/SDK chain: `DynamoDb/DynamoDbConnection.cs:39` |
| Default credentials | `Administrator`/`password`: `Couchbase/CouchbaseAdapterFactory.cs:135,137`; admin/password: `CouchDb/Infrastructure/Constants.cs:19-20` | None: the rest |
| Storage name post-processing | Verbatim: Mongo `:421`, Redis container | Lowercase+hash+caps: CouchDb `:433-460`; sanitize+hash: DynamoDb `DynamoDbTableNaming.cs:17-40`, Couchbase `:188`; char swap: Json `JsonRoute.cs:86` |

## Offered and not used

| Shared type | Used by | Implemented again by |
|---|---|---|
| `KeyValueStore` (whole surface) | Json, InMemory | Redis (462-line repo), DynamoDb (639-line repo) |
| `KVS.GuardAndSnapshot` cross-scope guard | Json, InMemory | Redis `:396-416`, DynamoDb `:544-554`, CouchDb `CouchDbEntityPlan.cs:163-184`, Couchbase `:274`, Mongo `:576-589` |
| `KVS.ExecuteQuery` scan-filter-sort-page | Json, InMemory | Redis `:329-361`, DynamoDb `:258-291` (same `InMemorySorter` + Id order, line for line) |
| `KVS.KvBatch` | Json, InMemory | Redis `:456-478`, DynamoDb nested Batch (~90), CouchDb (~166), Couchbase `:414-437`, Mongo `:343-384` |
| `KvFilterEvaluator` managed/POCO split | Json, InMemory | Redis `RedisFilter.cs:14-42`, DynamoDb `DynamoDbFilter.cs:24-58` (both via `DictionaryFilterEvaluator`) |
| `DataSourceReadinessCoordinator` | CouchDb, DynamoDb | Mongo `MongoSchema.cs:74-93`, Couchbase `CouchbaseSchema.cs:50` |
| `DataAdapterHealthContributorBase` | six | InMemory (static Ready in factory probe) |
| `FieldPathResolver` | CouchDb, Couchbase, DynamoDb | Mongo `MongoEntityPlan.cs:197-227` (own camelCase walk) |
| `ManagedFieldJsonInjector` | Couchbase, Redis, DynamoDb, Json | CouchDb (own `koan` hoist), InMemory (sidecar), Mongo (own) |
| `ServiceDiscoveryAdapterBase` / coordinator | Mongo, CouchDb, Couchbase | — (Redis, DynamoDb resolve otherwise) |

## Irreducible per adapter

What a thin adapter for each store would still contain (merged G1; full lists in the raw reports).

- **Mongo** — `ReplaceOne`/`UpdateOne` upsert and `$setOnInsert` receipt; Filter → `$and/$or/$in/$elemMatch/$regex`
  BSON; counterpart `$lookup` with `$__koanRow`; BSON type mapping and `_id` rename; index models (collation,
  text weights, TTL); `$text`/`textScore`; `$group`; duplicate key 11000; `hello` processId proof; `ping`.
- **CouchDb** — Mango operators; `_find` body; `_all_docs?include_docs`; `_bulk_docs` with `_deleted`
  tombstones; `_id`/`_rev`, `?rev=` delete; `koan` subdocument for underscore members; `_up`; PUT db with 412
  accepted; basic auth; port 5984.
- **Couchbase** — N1QL `SELECT RAW`, `IS [NOT] VALUED`, `IFMISSINGORNULL`, `ANY/EVERY … SATISFIES`,
  `ARRAY_MAX/MIN`; KV Get/Upsert/Insert/Replace/Remove with CAS and durability; RequestPlus; GSI DDL;
  collections API; backtick keyspace; 250-byte key limit; WaitUntilReady.
- **Redis** — String/Set commands; `StringEqual`/`KeyNotExists` conditions; UNLINK; FCALL_RO; per-key
  `Expiration`; `koan:{tag}` hash-tag prefix; base64url key encoding; RESP result kinds.
- **DynamoDb** — Scan with `ExclusiveStartKey`; BatchWrite 25 / BatchGet 100 with unprocessed retry;
  `attribute_[not_]exists` and rev conditions; `ALL_OLD`; PAY_PER_REQUEST HASH-S table; DescribeTable/ACTIVE;
  SDK config and handler; ListTables probe.
- **Json** — temp file + `File.Move` commit; array-root file; per-id path template, percent encoding, Windows
  device names; directory enumeration; marker file; directory identity.
- **InMemory** — `ConcurrentDictionary` per store; `TryAdd`/`TryUpdate`/`TryRemove`/KeyValuePair `Remove`.

## Candidates

Observations for the consultant, tagged with ARCH-0151 vocabulary. Not decisions.

| # | Tag | Candidate | Adapters |
|---|---|---|---|
| 1 | tool | Key-value layer owns the operation: Redis and DynamoDb onto `KeyValueStore` primitives (with `WriteMany`/`RemoveMany`/`RemoveIf` overrides for MULTI and BatchWrite) | Redis, DynamoDb |
| 2 | tool | One scan-filter-sort-page routine (`KVS.ExecuteQuery`) — today copied in Redis and DynamoDb | Redis, DynamoDb, Json, InMemory |
| 3 | tool | Document layer owning the repository flow (Get/GetMany/Upsert/Delete/batch/count), calling the adapter for native spelling | Mongo, CouchDb, Couchbase |
| 4 | tool | Filter-tree walker that calls the adapter per operator (Mongo BSON, Mango, N1QL each write the walk, null split and throw) | Mongo, CouchDb, Couchbase |
| 5 | tool | Read-then-compare-and-set retry loop with bounded attempts | CouchDb, Couchbase, Redis, DynamoDb |
| 6 | tool | Identity-set chunker / bounded parallel fan-out with order-aligned results | Mongo, Couchbase, DynamoDb, Redis |
| 7 | tool | Batch `Save` composition (validate options, load mutations, classify, write, outcome) | all seven (five own copies) |
| 8 | tool | Cross-scope write guard (`GuardAndSnapshot`) as one framework function | all seven |
| 9 | tool | Bounded route→client cache with failure eviction and disposal | Mongo, CouchDb, Couchbase, DynamoDb |
| 10 | tool | Schema-ensure memo (bounded LRU, failure eviction) | Mongo, Couchbase, CouchDb, DynamoDb |
| 11 | mandate | Insert-only duplicate returns a Conflict outcome | all seven |
| 12 | mandate | `IgnoreCase`, `Ne null` over missing, and sort tie-break mean the same on every adapter | all seven |
| 13 | mandate | Storage-name post-processing (sanitize, hash, truncate) arrives as a framework-issued name; adapter contributes max length and allowed characters (§7) | CouchDb, Couchbase, DynamoDb, Redis, Json |
| 14 | mandate | Delete, DeleteMany and DeleteAll apply the write guard | Mongo |
| 15 | capability | Native bulk upsert / bulk delete with a largest-batch member (25, 1000, unbounded) | Mongo, CouchDb, Redis, DynamoDb, Json Aggregate |
| 16 | capability | Native compare-and-set replace and delete | Mongo, Couchbase, Redis, DynamoDb, InMemory |
| 17 | capability | Native TTL; framework honours or warns when absent (today Couchbase drops it silently) | Mongo, Redis vs the rest |
| 18 | capability | Provider-bounded paging for streams; framework pages itself when absent (§5 supersedes the rejection) | five rejecting adapters |
| 19 | capability | Native count; framework counts otherwise | Mongo, Couchbase |
| 20 | capability | Lexical search, aggregates, projection, registered query binding | Mongo; Couchbase/Redis bindings |
| 21 | contribution point | Discovery `auto` meaning and default credentials | Mongo, CouchDb, Couchbase, Redis, DynamoDb |
| 22 | init step | Container provision + validate through `DataSourceReadinessCoordinator` | Mongo, Couchbase (own) vs CouchDb, DynamoDb |
| 23 | init step | Index ensure with conflict policy (throw / retry / ignore differ) | Mongo, Couchbase |
| 24 | tool | Capability declaration retires `Describe` lists and `DescribeBackend` duplicates (InMemory declares 11, re-adds 6) | all seven |

## Spec adoption

Shared kit: `tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit`. A cell is `✓` when the
adapter's test project references the kit member by name.

| Kit member | Mongo | CouchDb | Couchbase | ‖ | Redis | DynamoDb | Json | InMemory |
|---|---|---|---|---|---|---|---|---|
| `AodbConformanceSpecsBase` (runs `ManagedFieldNoLeak`) | ✓ | ✓ | ✓ | ‖ | ✓ | ✓ | ✓ | ✓ |
| `UniqueIndexTenancySpecsBase` | ✓ | | | ‖ | | | | |
| `FilterConvergence` | ✓ | ✓ | ✓ | ‖ | | ✓ | | |
| `SortPushdownConvergence` | ✓ | ✓ | ✓ | ‖ | | ✓ | ✓ | |
| `PushdownGuard` | | ✓ | | ‖ | | ✓ | ✓ | |
| `ScopedDeleteRace` | ✓ | | | ‖ | | ✓ | ✓ | ✓ |
| `TemporalConvergence` | ✓ | | | ‖ | | ✓ | | ✓ |
| `ManagedFieldNoLeak` (direct) | ✓ | | | ‖ | ✓ | | ✓ | ✓ |
| `FieldTransformRoundTrip`, `IdentitySeek/ValueConvergence`, `LargeIdentitySets` | ✓ | | | ‖ | | | | |
| `Poly*` polymorphism | | | | ‖ | | | ✓ | |
| `CollectionSetConvergence`, `DictionaryKeyConvergence`, `OrdinaryValueConvergence`, `SetMembershipConvergence`, `ConformanceTenancy` | | | | ‖ | | | | |

Five kit members are used by no adapter in these two families. Redis adopts the fewest specs (base + one).

## Confidence

- **Spot-checked: 24 rows**, three per report, from different sections, plus three on the Json redo.
  - Mongo B4, C3, E5 ✓. CouchDb B1, D6, E5 ✓. Couchbase B3, C3, F7 ✓. Redis A2, B3, D1 ✓. DynamoDb B3, D1, F7 ✓.
  - InMemory B2, E5 ✓; E4 content ✓ but cited `InMemoryAdapterFactory.cs:82`, probe is at `:24`.
  - Json (first worker) B1 ✓, E5 ✓, **C4 wrong** (ABSENT; sort is inherited from `KVS:157-167`).
  - Json (redo) B6, D1, F1 ✓.
- **Redone: Json**, on Sonnet, with leave to read `KeyValueStore` for inherited members.
- **Manager-resolved `UNSURE`** (evidence under the C table): InMemory B3, B4-many, B6, C1-many, C3, C4, C6,
  C7; Json C3, C4; Redis C6; CouchDb C6; Couchbase C5, C6; DynamoDb C4/C5 sub-points.
- **Manager correction:** Mongo C6 reported ABSENT; streams are served by the shared coordinator because Mongo
  declares `ProviderBoundedPaging`.
- **Remaining `UNSURE`:** Mongo B7 (who assigns ids — the framework, not in the adapter directory; not
  confirmed); CouchDb C3 sub-point (Mango `$ne` over a missing field); CouchDb F6 sub-point (whether the logged
  discovery `baseUrl` can carry user-info); Couchbase E6 (SDK internal retry not inspected); null placement
  inside `InMemorySorter.ValueComparer` not read.
