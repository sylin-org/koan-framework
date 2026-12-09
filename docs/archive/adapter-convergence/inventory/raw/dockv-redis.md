Redis | src/Connectors/Data/Redis | 1249 .cs lines (excluding obj and bin)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(462) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:19 | RedisRepository<TEntity,TKey>: no base class; 7 interfaces (lines 19-26) |
| A1 | OWN(133) | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:15 | RedisEntityPlan<TEntity,TKey>: no base class, no interfaces |
| A1 | OWN(131) | src/Connectors/Data/Redis/RedisAdapterFactory.cs:17 | RedisAdapterFactory: no base class; 3 interfaces |
| A1 | OWN(114) | src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:10 | RedisSourceIntegration: no base class; IDataSourceIntegration |
| A2 | OWN(462) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:19 | No base class; overrides no members; every interface member implemented directly |
| A2 | OWN(131) | src/Connectors/Data/Redis/RedisAdapterFactory.cs:17 | No base class; overrides no members; factory and setup members implemented directly |
| A3 | SHARED(IDataRepository, IQueryRepository, IBoundedQueryRepository, IConditionalWriteRepository, IBulkUpsert, IBulkDelete, IDescribesCapabilities) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:19 | All implemented by RedisRepository; CreateBatch returns nested RedisBatch (line 263) |
| A3 | SHARED(IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup) | src/Connectors/Data/Redis/RedisAdapterFactory.cs:17 | Implemented by RedisAdapterFactory |
| A3 | SHARED(IDataSourceIntegration) | src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:10 | Implemented by RedisSourceIntegration |
| A3 | SHARED(INeutralRecordReader) | src/Connectors/Data/Redis/Runtime/RedisNeutralReader.cs:7 | Implemented by RedisNeutralReader (under 100 lines) |
| A4 | MIX | src/Connectors/Data/Redis/Runtime/RedisFeatures.cs:25 | Declare claims 11 DataCaps values (lines 27-37): Query Linq/Filter/FilterExecution, Write x4, TtlIndex, Isolation x3 |
| A4 | MIX | src/Connectors/Data/Redis/Runtime/RedisFeatures.cs:15 | Describe drops Query caps when not queryable; adds Filter FilterSupport.Full and Scan profile when queryable (19-22) |
| A4 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:266 | Describe passes queryable = (StorageLifecycle == Managed) |
| A4 | MIX | src/Connectors/Data/Redis/RedisAdapterFactory.cs:48 | DescribeSource: RegisteredRecords and RegisteredScalar, Inspection None, ["function"], enforcesReadLanes true |
| A4 | MIX | src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:12 | Capabilities: RegisteredRecords and RegisteredScalar; Inspector is null (line 15) |
| A4 | MIX | src/Connectors/Data/Redis/RedisAdapterFactory.cs:125 | Naming capability: Casing AsIs, PartitionSeparator '#', EncodePartitionInName true; Separator from RedisOptions |
| B1 | OWN(38) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:105 | Unmapped managed: one MULTI with SET and SADD, no read (300-303). Mapped: read, apply, fenced retry (279-293). Scoped write reads first (398-400) |
| B2 | ABSENT | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:268 | No insert-only path; duplicate key overwrites. Mapped write fences KeyNotExists only when the record is missing (287) |
| B3 | OWN(45) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:115 | Fast path (no mapping, no write scope): one unchunked MULTI, atomic. Over MaxBulkEntries (default 1000) throws. Returns input count; no per-item outcome |
| B4 | OWN(20) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:160 | Delete one: scoped guard read, then MULTI with StringEqual condition and SREM when managed; external sources KEYDEL only |
| B4 | OWN(27) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:176 | Delete many by id: one unchunked MULTI of KEYDEL and SREM, bounded by MaxBulkEntries; scoped writes loop Delete |
| B4 | ABSENT | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:176 | No delete-by-predicate member in this adapter |
| B4 | OWN(22) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:204 | Delete all = RemoveAll(Safe): managed only; bounded by MaxQueryEntries; Fast strategy uses UNLINK (222) |
| B5 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:230 | Read, predicate in memory via SHARED InMemoryFilterEvaluator.CompileConditional (241), native StringEqual compare-and-set in MULTI; 5 attempts (244) |
| B6 | OWN(20) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:458 | No session object; each call opens its own MULTI via CreateTransaction. Batch rejects RequireAtomic and IdempotencyKey (458-461) |
| B7 | OWN(18) | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:86 | Application-assigned; Generated identity refused (25-27). Identity renders string, Guid "D", invariant number, else JSON (94-100) |
| B8 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:425 | Native per-key TTL from [Ttl] property (SHARED IndexMetadata.GetIndexes, 420), passed as Expiration (441). Past instant deletes immediately (272-276) |
| C1 | OWN(12) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:53 | Get: one StringGet. GetMany: one StringGet over all keys, unchunked; more ids than MaxBulkEntries throws (DemandBulk, 385-390) |
| C2 | MIX | src/Connectors/Data/Redis/Runtime/RedisFilter.cs:14 | No store translation. Filter runs in memory over the bounded managed set (RedisRepository.cs:314). Managed one-segment fields use SHARED DictionaryFilterEvaluator |
| C3 | SHARED(InMemoryFilterEvaluator.Compile) | src/Connectors/Data/Redis/Runtime/RedisFilter.cs:40 | Null, missing and case semantics live in the shared evaluator (not read). Missing managed record fields read as empty dictionary (35) |
| C4 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:338 | Sorted in memory by SHARED InMemorySorter.Apply when sort present. Unsorted results ordered by Id (345). Null order and tie-break inside sorter, not read |
| C5 | SHARED(QueryDefinition.EffectiveOffset, EffectivePageSize) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:348 | Offset and take applied in memory after the full bounded read (349). Default and maximum page size come from shared QueryDefinition, not read |
| C6 | UNSURE | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:73 | No stream member in this directory. Query materializes the bounded set (73-79). Whether shared interface defaults supply a stream was not checked |
| C7 | OWN(8) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:81 | Count: bounded managed read, in-memory filter, CountResult.Exact. No exists member; aggregates absent |
| C8 | OWN(8) | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:79 | Whole value fetched and parsed; mapped entities bind only listed JSON paths (79-83). No store-side projection |
| C9 | MIX | src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:80 | No raw query on the repository. Registered read-only Functions run via FCALL_RO on a read lane (81); base interface SHARED(IDataSourceIntegration) |
| C10 | ABSENT | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:53 | No text or lexical search member |
| D1 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:363 | Container from SHARED INamingProvider.ResolveStorage (372) or mapped container (365). Key prefix is a 12-byte SHA-256 tag of source, database, container (RedisEntityPlan.cs:200-205) |
| D2 | OWN(6) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:482 | Members key "prefix:members" (484); record key "prefix:record:encoded identity" (485). No index or constraint names |
| D3 | OWN(8) | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:191 | No SQL quoting applies. Key escaping: safe ASCII kept, else "b64-" base64url; over 256 chars also encoded |
| D4 | N/A | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:485 | No query text. Keys concatenate prefix and encoded identity; FCALL_RO takes arguments as an array (RedisSourceIntegration.cs:73-81) |
| D5 | MIX | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:103 | Path walk over SHARED PhysicalPath from mapping bindings (103-136); managed fields via SHARED ManagedFieldJsonInjector (46, 70) |
| D6 | OWN(2) | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:196 | No surgery on query text. Base64 key output has '+' and '/' replaced and '=' trimmed (196-197) |
| E1 | N/A | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:47 | No containers to provision; keys are created on write. EnsureReady is a no-op (47-51) |
| E2 | N/A | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:47 | No indexes; expiry is native per key (see B8) |
| E3 | ABSENT | src/Connectors/Data/Redis/RedisAdapterFactory.cs:142 | No check of an existing store. Validate covers option values only (142-146); ResolveRoute repeats them (103-105) |
| E4 | MIX | src/Connectors/Data/Redis/RedisHealthContributor.cs:7 | Probe is PING on the resolved route (27). Base SHARED DataAdapterHealthContributorBase. Factory Probe opens its own multiplexer (RedisAdapterFactory.cs:42-44) |
| E5 | OWN(4) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:418 | Static TtlProperty per entity type (418-423), never invalidated. Static empty dictionary in RedisFilter.cs:8. Static capability lists in RedisFeatures.cs:25, 40 |
| E6 | MIX | src/Connectors/Data/Redis/RedisAdapterFactory.cs:114 | Route holds multiplexer from SHARED IRedisConnectionProvider.GetConnection. Probe disposes its own connection (42). Retry: optimistic CAS loops only (244, 279); no network retry |
| F1 | MIX | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:56 | Reads SHARED EntityContext.Current and ManagedFieldWriteScope.Current (56, 123, 398). Applies partition through naming (372) and managed guard (396-416) |
| F2 | MIX | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:46 | Managed fields injected and extracted by SHARED ManagedFieldJsonInjector (46, 70). Own cross-scope guard (RedisRepository.cs:396-416). No soft delete or classification |
| F3 | MIX | src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:45 | SHARED EntityJsonSerialization for document object and materialize. Own converters: Json (138-146), RedisJson (149-185). Serializes with default options (145) |
| F4 | OWN(12) | src/Connectors/Data/Redis/Runtime/RedisRepository.cs:147 | Own InvalidOperationException, NotSupportedException, InvalidDataException. No catch blocks; native StackExchange errors pass through; no message matching |
| F5 | MIX | src/Connectors/Data/Redis/RedisAdapterFactory.cs:83 | Options via SHARED AddKoanOptions (RedisModule.cs:19); connection and setting resolution SHARED AdapterConnectionResolver (83, 98, 139). Own: literal "auto" rejected in Probe (38-39) |
| F6 | OWN(8) | src/Connectors/Data/Redis/RedisAdapterFactory.cs:87 | No logger used. Provenance notes hold no connection string (RedisModule.cs:29-31). Routed connection is hashed into store identity (87), not logged |
| F7 | ABSENT | src/Connectors/Data/Redis/Initialization/RedisModule.cs:27 | No environment reads; Report takes IHostEnvironment and does not use it |

G1. Store-specific spelling
- StringGet, StringSet, KeyDelete, SetAdd, SetRemove, SetLength, SetMembers calls: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:57, 136, 98, 226, 302.
- Transaction conditions StringEqual and KeyNotExists: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:169, 255, 287.
- UNLINK via ExecuteAsync: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:222.
- FCALL_RO function call: src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:81.
- Expiration and ValueCondition.Always: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:297, 442.
- ConnectAsync and PING probe: src/Connectors/Data/Redis/RedisAdapterFactory.cs:42-44.
- GetDatabase(Database) selection: src/Connectors/Data/Redis/RedisAdapterFactory.cs:162.
- Resp2Type result handling: src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:49, 106-122.
- Hash-tag key prefix "koan:{tag}": src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:204.
- Base64url key encoding: src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:196-197.
- Composite identity as JSON key: src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:92.
- JSON element kinds to neutral values: src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:160-183.

G2. Generic logic
- Bounded managed-set read with stale-member cleanup: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:310-327 (about 18 lines).
- Optimistic compare-and-set retry loops: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:244-261 and 279-293 (about 30 lines).
- Bulk-size guard: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:385-390 (about 6 lines).
- In-memory query shaping: filter, sort, paging, count: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:329-361 (about 33 lines).
- Filter combinator compile: src/Connectors/Data/Redis/Runtime/RedisFilter.cs:14-42 (about 30 lines).
- Expiry derivation and clamping: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:425-439 (about 15 lines).
- Managed write guard: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:396-416 (about 21 lines).
- Route resolution, setting merge, validation: src/Connectors/Data/Redis/RedisAdapterFactory.cs:90-123 (about 34 lines).
- Neutral reader shape inference: src/Connectors/Data/Redis/Runtime/RedisNeutralReader.cs:40-61 (about 22 lines).
- Bounded row read with byte limit: src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:28-39 (about 12 lines).
- Batch save composition: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:456-478 (about 23 lines).
- Path walk over bindings for set and get: src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:103-136 (about 34 lines).
- Argument conversion for Function calls: src/Connectors/Data/Redis/Runtime/RedisSourceIntegration.cs:95-104 (about 10 lines).

G3. Surprises
- Write's preserveMapped parameter is always true at both call sites, so its false path is never reached: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:111, 155, 268, 277.
- Infrastructure.Constants.Configuration keys are not referenced in this directory: src/Connectors/Data/Redis/Infrastructure/Constants.cs:13-19.
- RedisOptions.Readiness is declared but not read in this directory: src/Connectors/Data/Redis/RedisOptions.cs:14.
- Non-string, non-Guid, non-formattable identities fall back to JSON serialization: src/Connectors/Data/Redis/Runtime/RedisEntityPlan.cs:99.
- Zero expiry: ConditionalReplace throws, while Write deletes the key: src/Connectors/Data/Redis/Runtime/RedisRepository.cs:238-240 and 272-276.
- Options are validated twice in route resolution: src/Connectors/Data/Redis/RedisAdapterFactory.cs:95 and 104.
- No TODO, HACK or workaround comments in this directory.
