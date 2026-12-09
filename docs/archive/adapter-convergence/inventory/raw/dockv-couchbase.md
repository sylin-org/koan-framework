# Couchbase: src/Connectors/Data/Couchbase, 19 .cs files, about 2257 lines total (family: document; sections A-G)

Paths are repo-relative. `Runtime/...` and `Discovery/...` are under `src/Connectors/Data/Couchbase/`.

## A. Shape

A1, one row per type over 100 lines (span in parentheses):

| Type (file:line) | Lines | Base | Interfaces |
|---|---|---|---|
| CouchbaseAdapterFactory (CouchbaseAdapterFactory.cs:29-214) | ~186 | none | IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup |
| CouchbaseRepository<TEntity,TKey> (Runtime/CouchbaseRepository.cs:20-439) | ~420 | none, sealed | IDataRepository, IQueryRepository, IBoundedQueryRepository, IConditionalWriteRepository, IInstructionExecutor<TEntity>, IDescribesCapabilities |
| CouchbaseDocumentPlan<TEntity,TKey> (Runtime/CouchbaseDocumentPlan.cs:20-314) | ~295 | none | none |
| CouchbaseQueryCompiler<TEntity,TKey> (Runtime/CouchbaseQueryCompiler.cs:7-204) | ~198 | none | none |
| CouchbaseResourcePool (Runtime/CouchbaseResourcePool.cs:11-182) | ~172 | none | IAsyncDisposable, IDisposable |
| CouchbaseSchema (Runtime/CouchbaseSchema.cs:9-150) | ~142 | none | none |
| CouchbaseInspector (Runtime/CouchbaseInspector.cs:8-120) | ~113 | none | IDataSourceInspectorAdapter |
| CouchbaseNeutralReader (Runtime/CouchbaseNeutralReader.cs:7-119) | ~113 | none | INeutralRecordReader |

| Q | Code | Where | Note |
|---|---|---|---|
| A2 | OWN(0) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:20 | Repository has no base and overrides nothing; it implements interface members. Factory has no base; implements members at CouchbaseAdapterFactory.cs:31-94. |
| A3 | OWN(0) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:21 | Repository implements six interfaces (L21-26). Factory implements three (L29). Source integration, inspector and reader one each. CouchbaseBatch (L402) implements IBatchSet. |
| A4 | OWN(40) | src/Connectors/Data/Couchbase/Runtime/CouchbaseFeatures.cs:24 | 11 DataCaps in All (L24-37); native filter profile, nested paths, ignoreCase false (L10-22); FilterExecutionKind.Native (L49). Also DescribeSource (CouchbaseAdapterFactory.cs:81-86). |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | OWN(48) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:254 | Unmapped and unguarded: native UpsertAsync (L260). Mapped or guarded: GetAsync, then CAS ReplaceAsync; insert on not-found. |
| B2 | OWN(5) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:289 | No insert-only API. Insert runs only on not-found. DocumentExists retried; after 5 attempts InvalidOperationException (L300). |
| B3 | OWN(13) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:142 | Per-item writes in Parallel.ForEachAsync, degree 16 (L32). No chunking. Not atomic. Returns item count, no per-item outcome. |
| B4 | OWN(50) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:156 | One: native RemoveAsync (L165); guarded path CAS-fenced (L170-174). Many: parallel Delete (L180). All: read ids, then delete (L191-199). By predicate: absent. |
| B5 | MIX: SHARED(InMemoryFilterEvaluator.CompileConditional) + OWN(~25) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:201 | Read, evaluate guard in memory, then ReplaceAsync with Cas fence (L220-223). CAS mismatch or not-found returns false. DeleteIf: absent. |
| B6 | ABSENT | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:416 | No unit of work and no session carried. Batch RequireAtomic throws NotSupported (L416-418); IdempotencyKey throws (L422-423). |
| B7 | OWN(14) | src/Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs:115 | Store generates no keys. Adapter formats string, Guid, invariant formattable, else JSON. Over 250 UTF-8 bytes becomes koan:SHA256 hex. Generated() rejected (L62). |
| B8 | ABSENT | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:260 | No expiry option on any write. TTL indexes filtered out (CouchbaseDocumentPlan.cs:159,168). No sweep. |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 | OWN(11) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:60 | Get: KV GetAsync; not-found returns null. GetMany: parallel per-id Get, degree 16 (L72-82). No chunking of the id set. |
| C2 | MIX: SHARED(FieldPathResolver.Resolve) + OWN(~96) | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:27 | Filter tree to N1QL with bound parameters. CLR residual, unknown node or operator throws NotSupportedException (L36-37, L121). IgnoreCase throws (L72-73). |
| C3 | OWN(20) | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:98 | Eq null matches null or missing (L98). Ne matches missing too (L101). Nin keeps nulls (L53-68). Comparisons and LIKE are case-sensitive; ignoreCase unsupported. |
| C4 | MIX: SHARED(TypeClassification.IsSimple) + OWN(~76) | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:137 | Pushed to ORDER BY with META(doc).id tie-break (L165). Any unsupported key declines the whole sort; framework sorts (L146,154,159). NULL first per comment at DocumentPlan.cs:191. |
| C5 | UNSURE | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:22 | OFFSET and LIMIT pushed only when ordered (Repository.cs:313-314). Default and maximum page size come from shared EffectivePageSize, not read. |
| C6 | UNSURE | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:303 | Adapter defines no stream member; Read materializes a list (L318-321). Whether shared interfaces supply a stream default was not checked. |
| C7 | OWN(10) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:106 | Count: SELECT RAW COUNT(1) with filter, RequestPlus (L329-333). Query total via CountStrategy (L90-91). Exists and aggregates: absent. |
| C8 | ABSENT | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:310 | Always SELECT RAW doc, the whole document. No projection. |
| C9 | OWN(30) | src/Connectors/Data/Couchbase/Runtime/CouchbaseSourceIntegration.cs:31 | No repository raw query. Registered SQL++ binding runs read-only, RequestPlus, parameters bound by name (L94-98). |
| C10 | ABSENT | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:107 | No full-text search. Contains and StartsWith use LIKE over the field (L107-109). |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX: SHARED(naming provider ResolveStorage, NamingUtils) + OWN(~14) | src/Connectors/Data/Couchbase/CouchbaseAdapterFactory.cs:188 | Collection = naming provider name, then non-[A-Za-z0-9_-%] to "_"; over 251 bytes gets 8-char hash suffix. Scope from partition, 30-byte limit (L185-186). |
| D2 | MIX: SHARED(IndexMetadata.GetIndexes) + OWN(~30) | src/Connectors/Data/Couchbase/Runtime/CouchbaseSchema.cs:82 | Primary index unnamed: CREATE PRIMARY INDEX IF NOT EXISTS ... USING GSI. Declared index: entity index name, quoted, UNIQUE optional (L105-108). |
| D3 | OWN(8) | src/Connectors/Data/Couchbase/Runtime/CouchbasePath.cs:12 | Backtick quoting with doubled backticks (CouchbasePath.cs:12-16). Bucket, scope, collection escaped separately (QueryCompiler.cs:218-221). |
| D4 | OWN(5) | src/Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs:230 | Values are parameters $pN (QueryCompiler.cs:197-202). Concatenated: enum names and ordinals in CASE (DocumentPlan.cs:230-231); integer LIMIT and OFFSET (Repository.cs:313-314). |
| D5 | MIX: SHARED(FieldPathResolver.Resolve) + OWN(~16) | src/Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs:130 | Managed fields by storage name; mapped by physical path; identity as `id`; else camelCase segments through CouchbasePath.Quote (L145). |
| D6 | OWN(4) | src/Connectors/Data/Couchbase/Runtime/CouchbaseQueryCompiler.cs:187 | String Replace on LIKE values only (L187-190), escaping backslash, % and _ before binding. No regex; no replacement on query text. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(~60) | src/Connectors/Data/Couchbase/Runtime/CouchbaseSchema.cs:50 | Runs at first use per container: Collection, Read, Count, EnsureReady. Creates missing scope and collection (L63-77). Queryable adds primary and declared GSI (L79-84). External lifecycle throws if missing. |
| E2 | OWN(~30) | src/Connectors/Data/Couchbase/Runtime/CouchbaseSchema.cs:125 | Primary and secondary GSI, unique flag. IndexFailureException retried for 30 s (L131-148); other errors throw. TTL indexes skipped. |
| E3 | OWN(~10) | src/Connectors/Data/Couchbase/Runtime/CouchbaseSchema.cs:52 | Existence check only (L52-56). External missing throws (L58). Index statements use IF NOT EXISTS, so definitions are not compared. |
| E4 | MIX: SHARED(DataAdapterHealthContributorBase) + OWN(~12) | src/Connectors/Data/Couchbase/CouchbaseHealthContributor.cs:28 | Probe: resolved route, then pool Probe: KV and Query ready, PingAsync (Runtime/CouchbaseResourcePool.cs:28-33). Factory Probe at CouchbaseAdapterFactory.cs:47-79. |
| E5 | OWN(~80) | src/Connectors/Data/Couchbase/Runtime/CouchbaseResourcePool.cs:14 | Cluster map keyed by (connection, user, password), bound 128, failed entries dropped (L35-62). Per-cluster bucket map unbounded (L154). Schema map bound 2048, failed entries dropped (CouchbaseSchema.cs:15,26,38-48). |
| E6 | OWN(~25) | src/Connectors/Data/Couchbase/Runtime/CouchbaseResourcePool.cs:97 | Singleton pool, one cluster per key, disposed on DisposeAsync (L123-134). Query readiness polled to BootstrapTimeout (L97-121). CAS retries 5 (Repository.cs:31). SDK internal retry not inspected. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX: SHARED(EntityContext, ManagedFieldWriteScope) + OWN(~25) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:62 | Reads EntityContext.Current.Partition in Get, writes, Count, Query (L86). Partition becomes scope via FormatScope (Factory.cs:185). Guard fields compared; cross-scope write rejected (L274-276). |
| F2 | MIX: SHARED(ManagedFieldJsonInjector, ManagedFieldRegistry) + OWN(~10) | src/Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs:81 | Managed fields injected on write by shared injector (L81). Explicit map refused when logical or managed fields exist (L65-68). Soft delete and classification: absent. |
| F3 | MIX: SHARED(ComparableScalarEncoding.Apply, EntityJsonSerialization.Materialize) + OWN(~20) | src/Connectors/Data/Couchbase/Runtime/CouchbaseDocumentPlan.cs:37 | Own System.Text.Json options: camelCase, case-insensitive, comparable scalar encoding (L37-52). Not read from configuration. SDK serializer uses default options (CouchbaseAdapterFactory.cs:56). |
| F4 | OWN(~45) | src/Connectors/Data/Couchbase/Runtime/CouchbaseRepository.cs:69 | DocumentNotFound maps to null or false (L69,177,226). CAS and exists conflicts retried, then InvalidOperationException (L300). Type-based catches only; no message matching found. |
| F5 | MIX: SHARED(AdapterOptionsConfigurator.ReadProviderConfiguration, AdapterConnectionResolver) + OWN(~60) | src/Connectors/Data/Couchbase/CouchbaseOptionsConfigurator.cs:25 | Config keys, then ConnectionStrings:Couchbase. Discovery fallback to "auto" (L39-60). Unset credentials default to Administrator/password (CouchbaseAdapterFactory.cs:135,137). Resolver meaning of auto not read. |
| F6 | OWN(~8) | src/Connectors/Data/Couchbase/Initialization/CouchbaseModule.cs:34 | Report writes version and one note (L36-37). Discovery failure logs exception type name only (CouchbaseOptionsConfigurator.cs:57). No connection string, credential or body logged. |
| F7 | OWN(~6) | src/Connectors/Data/Couchbase/CouchbaseAdapterFactory.cs:135 | Reads COUCHBASE_USERNAME and COUCHBASE_PASSWORD (L135,137) and COUCHBASE_URLS, CB_URLS (Discovery/CouchbaseDiscoveryAdapter.cs:30-31). No IsDevelopment or IsProduction read. |

## G. What is left

G1, store-specific spelling:
- N1QL shapes: SELECT RAW doc, ORDER BY, LIMIT/OFFSET, COUNT(1) (Runtime/CouchbaseRepository.cs:310-314, 329).
- KV calls GetAsync, UpsertAsync, InsertAsync, ReplaceAsync, RemoveAsync with Cas and Durability (Runtime/CouchbaseRepository.cs:65, 165, 220, 260, 289).
- DurabilityLevel parsed from text (CouchbaseAdapterFactory.cs:206-213).
- RequestPlus scan consistency and Readonly flag (Runtime/CouchbaseRepository.cs:341; Runtime/CouchbaseSourceIntegration.cs:95).
- CREATE PRIMARY INDEX ... USING GSI (Runtime/CouchbaseSchema.cs:82); CREATE UNIQUE INDEX (CouchbaseSchema.cs:105-108).
- Collections API: GetAllScopesAsync, CreateScopeAsync, CreateCollectionAsync (Runtime/CouchbaseSchema.cs:53-74).
- ARRAY_MAX and ARRAY_MIN over ARRAY ... FOR ... END (Runtime/CouchbaseDocumentPlan.cs:221).
- IFMISSINGORNULL, IS VALUED, IS NOT VALUED (Runtime/CouchbaseQueryCompiler.cs:34, 98).
- ANY and EVERY ... SATISFIES over arrays (Runtime/CouchbaseQueryCompiler.cs:111-119).
- META(doc).id tie-break (Runtime/CouchbaseQueryCompiler.cs:165).
- LIKE with backslash escape (Runtime/CouchbaseQueryCompiler.cs:187-190).
- Backtick bucket.scope.collection addressing (Runtime/CouchbaseQueryCompiler.cs:218-219).
- Connection-string normalization and 8091 console-port drop (Discovery/CouchbaseDiscoveryAdapter.cs:63-81).
- 250-byte key limit with koan: SHA-256 form (Runtime/CouchbaseDocumentPlan.cs:124-127).
- WaitUntilReady for ServiceType KeyValue and Query; PingAsync (CouchbaseAdapterFactory.cs:66-72; Runtime/CouchbaseResourcePool.cs:80-82).

G2, generic logic:
- Read-then-CAS write loop with insert fallback, 5 attempts (Runtime/CouchbaseRepository.cs:268-300, ~33 lines).
- Bounded parallel fan-out at degree 16 for GetMany, UpsertMany, DeleteMany (Runtime/CouchbaseRepository.cs:72-82, 142-154, 180-189, ~30 lines).
- Batch Save composition, non-atomic, MaxItems check (Runtime/CouchbaseRepository.cs:414-437, ~24 lines).
- Filter tree to SQL++ with parameter binding (Runtime/CouchbaseQueryCompiler.cs:27-49, ~23 lines).
- Null-splitting membership for In and Nin (Runtime/CouchbaseQueryCompiler.cs:53-68, ~16 lines).
- Order build with all-or-nothing decline to META id (Runtime/CouchbaseQueryCompiler.cs:137-167, ~31 lines).
- Per-key Lazy memo with failure eviction (Runtime/CouchbaseSchema.cs:17-48, ~32 lines).
- Keyspace-visibility retry, 30 s window (Runtime/CouchbaseSchema.cs:125-146, ~22 lines).
- Cluster memo with failure eviction and route bound (Runtime/CouchbaseResourcePool.cs:35-62, ~28 lines).
- Query readiness polling loop (Runtime/CouchbaseResourcePool.cs:97-121, ~25 lines).
- Identifier sanitize with hash suffix (CouchbaseAdapterFactory.cs:188-200, ~13 lines).
- Route resolution and credential layering (CouchbaseAdapterFactory.cs:120-159, ~40 lines).
- Neutral record shape inference (Runtime/CouchbaseNeutralReader.cs:79-105, ~27 lines).
- Container paging with continuation offset (Runtime/CouchbaseInspector.cs:14-40, ~27 lines).
- JSON deep-equality guard matching (Runtime/CouchbaseRepository.cs:383-397, ~15 lines).

G3, surprises:
- RemoveAll takes a RemoveStrategy and never reads it (Runtime/CouchbaseRepository.cs:194-199). DeleteAll always passes Safe (L192).
- TTL declarations are filtered out and no expiry is written. The comment at Runtime/CouchbaseDocumentPlan.cs:151-153 says TTL is document expiry (CouchbaseDocumentPlan.cs:159, 168; CouchbaseRepository.cs:260-263).
- Default credentials Administrator and password when unset (CouchbaseAdapterFactory.cs:135,137; Discovery/CouchbaseDiscoveryAdapter.cs:49-50).
- Index helper takes a container parameter it never uses (Runtime/CouchbaseSchema.cs:125-130).
- Shared Lazy captures the first caller's CancellationToken (Runtime/CouchbaseSchema.cs:30).
- Factory Probe builds and disposes its own cluster per call, outside the pool (CouchbaseAdapterFactory.cs:62-78).

UNSURE rows: 2 (C5, C6)
