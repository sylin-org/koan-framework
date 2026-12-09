Json | src/Connectors/Data/Json | 1679 .cs lines (excluding obj) | family key-value | redo; inherited behaviour read from src/Koan.Data.Core/KeyValue/KeyValueStore.cs (KVS below; 439 lines). KvFilterEvaluator, InMemorySorter, QueryDefinition not read.

Two repositories, chosen per source by JsonRoute.Layout (JsonAdapterFactory.cs:79): Aggregate = JsonRepository (one array file per entity set), IndividualFiles = JsonIndividualFilesRepository (one object file per entity).

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(480) | Runtime/JsonRepository.cs:19 | JsonRepository<,>; base KeyValueStore<,>; IConditionalWriteRepository<,> |
| A1 | OWN(376) | Runtime/JsonIndividualFilesRepository.cs:17 | JsonIndividualFilesRepository<,>; base KeyValueStore<,>; no extra interfaces |
| A1 | OWN(215) | Runtime/JsonIndividualFileLocator.cs:8 | Sealed class; no base, no interfaces; path template compiler and percent-encoder |
| A1 | OWN(180) | JsonAdapterFactory.cs:14 | JsonAdapterFactory; IDataAdapterFactory, IDataAdapterSetup |
| A1 | OWN(105) | Runtime/JsonRoute.cs:9 | Sealed record; no base; source/directory/layout resolution, FileFor |
| A2 | MIX | JsonRepository.cs:47-208 | Overrides Read, Scan, ScanBounded, Write, Remove, WriteMany, RemoveMany, Clear, DescribeBackend, Execute; adds ConditionalReplace |
| A2 | MIX | JsonIndividualFilesRepository.cs:55-204 | Overrides Read, Scan, ScanBounded, Write, Remove, Clear, DescribeBackend, Execute; WriteMany and RemoveMany stay in base |
| A2 | OWN(180) | JsonAdapterFactory.cs:14 | Factory has no base class; passes itself as INamingProvider to repositories (:85,:91) |
| A3 | SHARED(KeyValueStore) | src/Koan.Data.Core/KeyValue/KeyValueStore.cs:32-37 | Base implements IDataRepository, IQueryRepository, IBoundedQueryRepository, IDescribesCapabilities, IInstructionExecutor |
| A3 | SHARED(KeyValueStore.KvBatch) | KeyValueStore.cs:350 | IBatchSet, IConditionalBatchDelete from base; CreateBatch :348 |
| A3 | OWN(1) | JsonRepository.cs:20 | IConditionalWriteRepository on the aggregate repository only |
| A4 | MIX | Runtime/JsonFeatures.cs:10-21 | Factory claims Persistency, Query.Linq, Query.Filter, FilterExecution, BulkUpsert, BulkDelete, RowScoped, ContainerScoped, DatabaseScoped |
| A4 | SHARED(KeyValueStore.Describe) | KeyValueStore.cs:76-84 | Base adds Query.Linq, Query.Filter=Full, RowScoped, ContainerScoped, DatabaseScoped |
| A4 | OWN(6) | Runtime/JsonFeatures.cs:28-33 | Aggregate adds BulkUpsert, BulkDelete, FilterExecution(Scan, SupportsBoundedCandidates=true) |
| A4 | OWN(1) | JsonRepository.cs:177 | Aggregate adds Write.ConditionalReplace; not in the factory claims list |
| A4 | OWN(4) | Runtime/JsonFeatures.cs:35-38 | IndividualFiles adds only FilterExecution(Scan, bounded=true); no BulkUpsert/BulkDelete/AtomicBatch |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | MIX | KeyValueStore.cs:219-228 | Base Upsert under write gate, guard+stamp, then Write. Aggregate: copy dictionary, replace, rewrite whole file. Individual: temp file then move |
| B2 | ABSENT | KeyValueStore.cs:219 | No insert-only verb in adapter or base; Write replaces by id; no duplicate-key error on save |
| B3 | MIX | JsonRepository.cs:124-142 | Base UpsertMany :230 guards each row, then WriteMany. Aggregate: one Commit, one file rewrite, no chunks; returns count only |
| B3 | SHARED(KeyValueStore.WriteMany) | KeyValueStore.cs:310-317 | Individual files: base loops Write per record; one file each, not atomic, no chunking, returns count only |
| B4 | MIX | JsonRepository.cs:119 | Delete one: base Delete :251 then own Remove; aggregate removes from candidate dictionary and rewrites file |
| B4 | MIX | JsonIndividualFilesRepository.cs:112-137 | Delete one: deletes the id file under striped gate; false if file missing |
| B4 | MIX | JsonRepository.cs:144-160 | Delete many: base DeleteMany :257; aggregate one Commit, persists only if any removed. Individual: base loop :321-330 |
| B4 | SHARED(KeyValueStore.RemoveIf) | KeyValueStore.cs:269-284 | Delete by predicate exists only as id + guard filter; no delete-by-filter-over-many in adapter or base |
| B4 | MIX | JsonRepository.cs:162-170 | Delete all: base DeleteAll :332 / RemoveAll :340 call Clear; aggregate clears dictionary and rewrites file |
| B4 | OWN(43) | JsonIndividualFilesRepository.cs:139-182 | Individual Clear: reads every file first to reject corrupt data, then deletes each |
| B5 | OWN(21) | JsonRepository.cs:96-117 | ConditionalReplace: guard compiled with InMemoryFilterEvaluator, checked on stored row inside file commit, under write gate and file gate |
| B5 | SHARED(KeyValueStore.RemoveIf) | KeyValueStore.cs:279-284 | Conditional delete: read then remove under in-process write gate; no native compare-and-set |
| B5 | ABSENT | JsonRepository.cs:175-177 | Individual layout has no ConditionalReplace; comment states it does not commit a guarded replacement atomically |
| B6 | ABSENT | KeyValueStore.cs:380 | No transaction or unit of work; AtomicBatch not declared; RequireAtomic batch throws NotSupportedException |
| B7 | ABSENT | Runtime/JsonRepository.cs:78 | Adapter and base generate no keys; Write takes entity Id as given. Framework key generation not examined |
| B8 | ABSENT | Runtime/JsonFeatures.cs:10-21 | No TTL capability, no sweep, no expiry field handling |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 | MIX | KeyValueStore.cs:96-102 | Get is base, calls own Read. Aggregate: dictionary lookup in cached snapshot, then JSON parse of that row (JsonRepository.cs:47-55) |
| C1 | SHARED(KeyValueStore.GetMany) | KeyValueStore.cs:104-115 | GetMany loops Read per id in order; returns null for missing; no chunking |
| C1 | OWN(25) | JsonIndividualFilesRepository.cs:55-71 | Individual Read: one file read under striped gate; validates stored Id equals requested Id |
| C2 | SHARED(KeyValueStore.ExecuteQuery) | KeyValueStore.cs:146-148 | Scan all records, then KvFilterEvaluator.Compile in memory; FilterHandled=true; no store pushdown |
| C3 | UNSURE | KeyValueStore.cs:148 | Meaning of null, not-equal, string case lives in KvFilterEvaluator/InMemoryFilterEvaluator; not read per instructions |
| C4 | SHARED(KeyValueStore.ExecuteQuery) | KeyValueStore.cs:157-167 | Sorted by InMemorySorter.Apply when HasSort; else OrderBy(Id) with Comparer<TKey>.Default; reports SortHandled |
| C4 | UNSURE | KeyValueStore.cs:159 | Null ordering and any Id tie-break inside a sort are in InMemorySorter; not read |
| C5 | SHARED(KeyValueStore.ExecuteQuery) | KeyValueStore.cs:170-175 | Skip(EffectiveOffset).Take(EffectivePageSize) after sort, in memory; PaginationHandled=true; defaults/maximum live in QueryDefinition, not read |
| C5 | SHARED(KeyValueStore.QueryBoundedCandidates) | KeyValueStore.cs:125-139 | Reads maxCandidates+1 via ScanBounded; over limit returns CandidateLimitExceeded and no items |
| C6 | ABSENT | KeyValueStore.cs:117-123 | No AllStream/QueryStream/cursor in adapter or base; Query materializes whole scan |
| C7 | SHARED(KeyValueStore.Count) | KeyValueStore.cs:193-200 | Scans all, counts filtered rows; exact (isEstimate false). Query total only if CountStrategy set :153 |
| C7 | ABSENT | KeyValueStore.cs:193 | No exists, no aggregates in adapter or base |
| C8 | ABSENT | Runtime/JsonRepository.cs:400-420 | Every read materializes the whole entity; no projection or partial read |
| C9 | ABSENT | KeyValueStore.cs:406-420 | Execute supports only EnsureCreated and Clear; any other instruction throws NotSupportedException |
| C10 | ABSENT | Runtime/JsonFeatures.cs:10-21 | No text or lexical search capability or code |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | Runtime/JsonRepository.cs:458-461 | INamingProvider.ResolveStorage(root, partition, services) via the factory; JsonRoute.FileFor replaces ':' with '.' and appends ".json" |
| D1 | OWN(10) | JsonAdapterFactory.cs:173-179 | Naming capability: Style EntityType, Casing AsIs, partition separator '#', PartitionTokenPolicy.Default |
| D1 | OWN(15) | Runtime/JsonIndividualFileLocator.cs:176-197 | Individual: id and storage tokens percent-encoded per byte, only a-z 0-9 - _ kept; Windows device names re-encoded |
| D2 | N/A | Runtime/JsonRoute.cs:83 | No index, sequence, constraint or alias; template "{storage}/{id}.json" (Constants.cs:31) is the only secondary path |
| D3 | OWN(35) | Runtime/JsonRoute.cs:83-103 | File-name safety check: invalid chars, "." / "..", directory containment; locator adds segment checks (JsonIndividualFileLocator.cs:104-118) |
| D4 | N/A | KeyValueStore.cs:148 | No query text; filters run as compiled in-memory delegates |
| D5 | N/A | KeyValueStore.cs:148 | No path built by adapter; nested members are read by the in-memory evaluator |
| D6 | N/A | Runtime/JsonIndividualFileLocator.cs:31 | No query text; string Replace only on file path template tokens (:31, :44, :70) |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(40) | Runtime/JsonRepository.cs:180-208 | EnsureCreated: External only reads; else demands SchemaOrAdmin, loads snapshot, writes file. Non-Ensure instructions go to base Execute |
| E1 | OWN(15) | JsonIndividualFilesRepository.cs:187-204 | EnsureCreated: Managed ReadWrite creates directory; otherwise checks directory is readable |
| E1 | OWN(8) | Runtime/JsonRepository.cs:346-347 | Managed writes also create the directory on first Persist, so first write provisions without EnsureCreated |
| E2 | N/A | Runtime/JsonFeatures.cs:10-21 | No indexes in a file store |
| E3 | OWN(45) | Runtime/JsonRepository.cs:284-326 | Load: 64 MiB bound, root must be an array, items must be objects, duplicate Ids throw; corrupt never treated as empty |
| E3 | OWN(8) | Runtime/JsonRepository.cs:378-388 | DemandCompatible: one file cannot be shared by two entity roots or key types |
| E4 | SHARED(DataAdapterHealthContributorBase) | JsonHealthContributor.cs:13 | ProbeSource: non-managed/non-readwrite checks directory exists and enumerates; else creates directory, writes and deletes a temp file |
| E4 | OWN(35) | JsonAdapterFactory.cs:29-54 | Probe for setup: directory or its parent must exist; temp file create-and-delete |
| E5 | OWN(40) | Runtime/JsonFileRegistry.cs:8-47 | Per-path slot with live snapshot of id to JSON string; cap 1024 files (Constants.cs:11); snapshot replaced on own write, never reloaded from disk |
| E5 | OWN(20) | Runtime/JsonIndividualFileRegistry.cs:11-35 | 64 striped gates (Constants.cs:13); dictionary of unqualified template owners, unbounded, never invalidated |
| E5 | SHARED(KeyValueStore.Capabilities) | KeyValueStore.cs:91-92 | Lazy capability set per repository instance; static WriteGate semaphore per closed type :208 |
| E6 | N/A | Runtime/JsonRepository.cs:349-355 | No connection or client; no retry; write via temp file and File.Move overwrite; cleanup swallows IO errors |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(4) | Runtime/JsonRepository.cs:460 | Reads EntityContext.Current?.Partition to pick the file; same in JsonIndividualFilesRepository.cs:360 |
| F1 | OWN(6) | JsonIndividualFilesRepository.cs:363-368 | Throws when the path template omits {storage} and a partition is set |
| F1 | SHARED(DataScopePlan) | Runtime/JsonRepository.cs:42 | Scope fields for the root passed to ExtractManaged on every read (:406); row-scope stamping and guard are base GuardAndSnapshot :289 |
| F2 | SHARED(ManagedFieldJsonInjector) | Runtime/JsonRepository.cs:396 | InjectManaged on write, ExtractManaged on read (:406); same in individual repository (:305, :268) |
| F2 | ABSENT | Runtime/JsonRepository.cs:393-420 | No soft delete, field transform or classification handling in adapter |
| F3 | SHARED(EntityJsonSerialization) | Runtime/JsonRepository.cs:395 | SerializeDocumentObject and MaterializeStored; System.Text.Json nodes; no own converters or options |
| F4 | OWN(8) | Runtime/JsonRepository.cs:476-479 | JsonException wrapped into InvalidDataException "Corrupt"; IO errors and FileNotFound propagate raw; no message-text matching |
| F5 | MIX | Runtime/JsonRoute.cs:26-33 | AdapterConnectionResolver.GetSourceSetting for DirectoryPath, Layout, IndividualFilePath; defaults from JsonDataOptions; DataSourceRegistry.GetPlan |
| F5 | OWN(2) | JsonAdapterFactory.cs:17 | IsAutomaticFloor=true, ProviderPriority 0; no "auto" string handled in adapter |
| F6 | ABSENT | Initialization/JsonModule.cs:24-64 | No logger in adapter. Provenance reports directory, layout, template and AODB note; no credentials |
| F7 | ABSENT | Runtime/JsonRoute.cs:16-81 | No IsDevelopment/IsProduction or environment variable reads |

## G. What is left

G1 Store-specific spelling:
- Whole-file atomic persist: temp file + File.Move overwrite, Runtime/JsonRepository.cs:349-355
- Array payload built by string concatenation of row JSON, Runtime/JsonRepository.cs:463-474
- Per-id file path rendering, containment and device-name rules, Runtime/JsonIndividualFileLocator.cs:55-61, :88-118, :199-209
- Directory enumeration and prefix/suffix matching to find owned files, Runtime/JsonIndividualFileLocator.cs:63-86
- Reserved store marker file with CreateNew race handling, JsonAdapterFactory.cs:138-171
- Store identity from upper-cased directory path, JsonAdapterFactory.cs:102-111
- Distinct-store proof: true only when a directory is missing, JsonAdapterFactory.cs:118-131
- Storage-name to file stem, ':' replaced by '.', Runtime/JsonRoute.cs:86

G2 Logic that reads as generic:
- Snapshot publish / copy-on-write commit with gate, ~30 lines, Runtime/JsonRepository.cs:222-254
- Slot admission bound and per-path gate registry, ~35 lines, Runtime/JsonFileRegistry.cs:18-47
- Striped lock gates by path hash, ~8 lines, Runtime/JsonIndividualFileRegistry.cs:18-22
- 64 MiB size bound on read and write, ~12 lines, JsonRepository.cs:289-295, :338-344; JsonIndividualFilesRepository.cs:255-261, :334-341
- Policy.Demand and External/Managed/ReadOnly existence checks, ~20 lines, JsonRepository.cs:437-456, :227-235
- Duplicate-identity detection on load and scan, ~10 lines, JsonRepository.cs:309-314; JsonIndividualFilesRepository.cs:230-235
- Bounded scan with early stop, ~10 lines, JsonRepository.cs:422-435; JsonIndividualFilesRepository.cs:214-218
- Guarded replace over a snapshot (compare-and-set shape), ~21 lines, JsonRepository.cs:96-117
- Validate-all-then-delete clear, ~43 lines, JsonIndividualFilesRepository.cs:139-182
- Directory setup probe and health probe (create/delete temp file), ~25 lines, JsonAdapterFactory.cs:46-53; JsonHealthContributor.cs:52-55
- Source/layout/template setting resolution, ~65 lines, Runtime/JsonRoute.cs:16-81
- Corrupt-store exception wrapper, ~4 lines each, JsonRepository.cs:476; JsonIndividualFilesRepository.cs:372

G3 Surprises:
- Factory claims BulkUpsert and BulkDelete for both layouts (JsonFeatures.cs:16-17), but the individual repository does not declare them (JsonFeatures.cs:35-38) and loops in the base.
- Factory claims omit ConditionalReplace; only the aggregate repository adds it (JsonRepository.cs:177).
- Aggregate snapshot is loaded once and never reloaded from disk (JsonRepository.cs:274-282); edits by another process are invisible after first load.
- Base WriteGate is one semaphore per closed generic type, shared by every source and file (KeyValueStore.cs:208); the comment says it does not reach other processes.
- Query always scans everything: QueryBoundedCandidates still calls ScanBounded then filters in memory (KeyValueStore.cs:133-137).
- Remove on aggregate persists only when something was removed (JsonRepository.cs:121); Clear always persists (:169).
- Individual layout validates path-to-identity mapping on every read (JsonIndividualFilesRepository.cs:282-288).
- Template without {storage} claims the layout for one root and key type per host (JsonIndividualFilesRepository.cs:45-52).
