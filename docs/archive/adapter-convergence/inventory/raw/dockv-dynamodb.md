# DynamoDB adapter: src/Connectors/Data/DynamoDb, 2238 .cs lines total (Shared Aws calls marked SHARED)

Paths below are repo-relative under `src/Connectors/Data/DynamoDb/`, written in full. Family: key-value.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(639) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:31 | DynamoDbRepository<TEntity,TKey>; no base class; nested Batch (about 90 lines) not counted |
| A1 | OWN(141) | src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:23 | DynamoDbAdapterFactory; no base class; implements IDataAdapterFactory, IDataAdapterSetup |
| A1 | OWN(135) | src/Connectors/Data/DynamoDb/DynamoDbConnection.cs:16 | sealed record DynamoDbConnection; no base beyond record; no interfaces |
| A1 | OWN(144) | src/Connectors/Data/DynamoDb/Infrastructure/Constants.cs:3 | static class Constants with nested static classes; no base |
| A1 | OWN(146) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbEmulatorAdoption.cs:22 | sealed class; no base; no interfaces |
| A1 | OWN(105) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:13 | static class; no base |
| A1 | OWN(103) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:14 | static class; no base |
| A2 | OWN(639) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:31 | No base class and no overridden members; implements its interfaces directly |
| A2 | OWN(141) | src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:23 | No base class and no overridden members; Create, Probe, DescribeSetup, DescribeClaims implemented directly |
| A3 | SHARED(IDataRepository, IQueryRepository, IConditionalWriteRepository, IInstructionExecutor, IDescribesCapabilities, IBulkUpsert, IBulkDelete) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:32 | All implemented by DynamoDbRepository; Koan.Data.Abstractions usings only, not read |
| A3 | SHARED(IDataAdapterFactory, IDataAdapterSetup) | src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:23 | Both implemented by DynamoDbAdapterFactory |
| A3 | SHARED(DataAdapterHealthContributorBase) | src/Connectors/Data/DynamoDb/DynamoDbHealthContributor.cs:15 | Base of DynamoDbHealthContributor; Koan.Data.Core, not read |
| A3 | SHARED(IAdapterOptions) | src/Connectors/Data/DynamoDb/DynamoDbOptions.cs:14 | Implemented by DynamoDbOptions |
| A4 | MIX | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFeatures.cs:21 | Shared DataCaps values chosen by adapter (10 values, lines 21-33); Describe adds Filter Full and Scan profile (:45-47); own selection about 28 lines |
| A4 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:587 | Batch: SHARED BatchExecutionCapabilities.CompleteItemOutcomes (:587); BatchAtomicity.NotGuaranteed and HasCompleteItemOutcomes set (:663-665) |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:116 | Unmanaged: unconditional PutItem. Managed scope: read then fenced put (GuardedPut :362-373); scope read from SHARED ManagedFieldWriteScope |
| B2 | ABSENT | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:116 | No insert-only method; PutItem overwrites. attribute_not_exists fence used only inside managed scope (Runtime/DynamoDbItems.cs:36) |
| B3 | OWN(45) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:43 | BatchWriteItem, 25 per call; duplicates last-wins (:25); unprocessed retried up to 8 times. Not atomic (Repository.cs:663). Scoped: item by item (Repository.cs:447-457) |
| B4 | OWN(20) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:139 | Delete one: DeleteItem with ReturnValues ALL_OLD; true when old attributes returned. Managed scope: GuardedDelete (:430-440) |
| B4 | OWN(25) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:471 | Delete many by id: BatchGetItem to find keys, then BatchWriteItem deletes; managed scope: fenced delete per item |
| B4 | ABSENT | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:151 | Delete by predicate: no such method; DeleteMany takes ids only |
| B4 | OWN(25) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:162 | Delete all: identity scan (no MaxScanItems bound, :335-360), then BatchWriteItem deletes; managed scope fenced per row |
| B5 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:192 | Guard evaluated in memory on the read (SHARED InMemoryFilterEvaluator.CompileConditional); write is PutItem conditioned on rev equality (Items.cs:43-52); 2 attempts (Constants.cs:93) |
| B6 | ABSENT | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:602 | No transaction or unit of work; RequireAtomic and IdempotencyKey throw NotSupportedException (:602-606) |
| B7 | OWN(14) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:60 | Id stringified: string as-is, Guid "D", other IFormattable invariant. Framework supplies the id; adapter generates no keys |
| B8 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:23 | CreateTable sets no TTL attribute; no sweep code in directory |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 | OWN(10) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:297 | GetItem with ConsistentRead true |
| C1 | OWN(48) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:66 | GetMany: BatchGetItem, 100 keys per call (Constants.cs:90), distinct keys, consistent; unprocessed retried; results re-ordered with nulls (Repository.cs:84-101) |
| C2 | MIX | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFilter.cs:24 | No FilterExpression pushed; full scan then in-memory predicate. Entity paths SHARED InMemoryFilterEvaluator; managed fields OWN via DictionaryFilterEvaluator. Never throws or partial (Features.cs:16) |
| C3 | SHARED(InMemoryFilterEvaluator.Compile) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFilter.cs:50 | Null and case semantics come from the shared evaluator, not read. Guard null rule own at Repository.cs:550 |
| C4 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:273 | Sorted in memory by SHARED InMemorySorter.Apply; own base order by identity, ordinal (:264). Null placement not established (shared sorter not read) |
| C5 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:278 | Offset and take applied in memory over the full result. SHARED QueryDefinition paging helpers set defaults and limits (not read). No keyset or cursor |
| C6 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFeatures.cs:16 | No stream method on the repository; streams deliberately not announced |
| C7 | OWN(9) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:228 | Count: full consistent scan, exact count of matches (CountResult.Exact). Exists and aggregates: no method, ABSENT |
| C8 | OWN(8) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:346 | ProjectionExpression of identity only, in DeleteAll identity scan; queries read whole items |
| C9 | ABSENT | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:249 | IInstructionExecutor accepts EnsureCreated and Clear only; other instructions throw NotSupportedException |
| C10 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFeatures.cs:21 | No text or lexical search declared or implemented |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:536 | SHARED INamingProvider.ResolveStorage composes the partition. OWN DynamoDbTableNaming.cs:17-40 sanitizes to [A-Za-z0-9_.-], caps stems at 64/160 chars, appends 6-byte SHA-256 digest |
| D2 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:27 | One HASH key, no sort key; no secondary indexes or other names |
| D3 | N/A | src/Connectors/Data/DynamoDb/Infrastructure/Constants.cs:63 | Attribute names go through placeholders (#id, #rev); no quoting function exists |
| D4 | OWN(10) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbItems.cs:32 | Condition text is fixed names and the :rev placeholder; values bound in a map; no concatenated values found |
| D5 | SHARED(FieldPathResolver.Resolve) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbFilter.cs:58 | No store-side path; paths resolved by shared resolver and evaluated in memory |
| D6 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbItems.cs:32 | No string surgery on query text found in the directory |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:509 | Triggered by first use per table (ReadyTable). SHARED DataSourceReadinessCoordinator gates; OWN DynamoDbTables.cs:16-48 describes, creates PAY_PER_REQUEST HASH id S, tolerates ResourceInUse, waits ACTIVE |
| E2 | ABSENT | src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:27 | No index kinds; table created with key schema only |
| E3 | OWN(25) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:50 | DescribeTable, wait for ACTIVE, require exactly HASH id of type S with no sort key; otherwise InvalidOperationException (:68) |
| E4 | MIX | src/Connectors/Data/DynamoDb/DynamoDbHealthContributor.cs:36 | Probe is ListTables with Limit 1. SHARED DataAdapterHealthContributorBase (:15) supplies the contributor shape |
| E5 | OWN(30) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:49 | Ready-table set per repository instance, never invalidated (:523-526); client map bounded at 8 (Runtime/DynamoDbClientManager.cs:18,26); emulator decision Lazy per host (Runtime/DynamoDbEmulatorAdoption.cs:24); TLS handler Lazy (Runtime/DynamoDbHttpClientFactory.cs:16) |
| E6 | OWN(40) | src/Connectors/Data/DynamoDb/Runtime/DynamoDbClientManager.cs:20 | One AmazonDynamoDBClient per distinct connection, max 8, disposed with host. SDK default retry; adapter retries only unprocessed batch items (Batching.cs:49-61) |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:69 | Reads SHARED EntityContext.Current partition (:69) and ManagedFieldWriteScope.Current (:110,137,166,450,473,546). OWN guard match (:544-554) and partition-based naming (:536) |
| F2 | MIX | src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:82 | SHARED ManagedFieldJsonInjector injects and extracts managed fields (:82, :105). OWN guard on read (Repository.cs:206, :435) and ManagedPredicate (DynamoDbFilter.cs:42). Soft delete ABSENT |
| F3 | MIX | src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:38 | System.Text.Json camelCase with own options (:38-48) plus SHARED ComparableScalarEncoding.Apply; materialize via SHARED EntityJsonSerialization (:106). No own converters |
| F4 | OWN(20) | src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:395 | ConditionalCheckFailedException becomes false (fence lost). ResourceNotFound and ResourceInUse caught in Tables.cs:41, :82. Probe maps AWS/HTTP errors to Unavailable with type name only (DynamoDbAdapterFactory.cs:53-59). No message matching |
| F5 | MIX | src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:102 | SHARED AdapterConnectionResolver and GetSourceSetting (:102, :136). OWN precedence (:110-134): parsed connection, typed options, emulator, else SDK chain. OWN normalization (DynamoDbOptionsConfigurator.cs:28-38). "auto" or blank is Empty (DynamoDbConnection.cs:39-41) |
| F6 | OWN(25) | src/Connectors/Data/DynamoDb/Initialization/DynamoDbModule.cs:35 | Report settings: table prefix and emulator decision, endpoint only. Log via KoanLog.BootInfo with redacted Describe (Runtime/DynamoDbEmulatorAdoption.cs:45). ToString redacts keys (DynamoDbConnection.cs:122-123). No credentials or upstream bodies |
| F7 | MIX | src/Connectors/Data/DynamoDb/Initialization/DynamoDbModule.cs:51 | Direct Environment.GetEnvironmentVariable (also Runtime/DynamoDbEmulatorAdoption.cs:30). Posture via SHARED KoanEnv.Gate (DynamoDbEmulatorAdoption.cs:44, :119). No IsDevelopment or IsProduction read |

## G. What is left

Shared Aws calls (all in Koan.Aws.Shared, directory not surveyed): AwsEmulatorDiscovery.DefaultRegion (Runtime/DynamoDbClientManager.cs:55); AwsEmulatorDiscovery.ExplicitAwsEnvironmentVariable and DiscoverAll (Runtime/DynamoDbEmulatorAdoption.cs:79, :87); AwsEmulatorEndpoint type (Runtime/DynamoDbEmulatorDecision.cs:11); AwsPrivateTrust.CreateHandler (Runtime/DynamoDbHttpClientFactory.cs:23).

### G1. Store-specific spelling

- Scan with ConsistentRead and ExclusiveStartKey paging to exhaustion: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:307-333.
- BatchWriteItem and BatchGetItem chunk sizes, UnprocessedItems and UnprocessedKeys retry: src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:43-113.
- Conditions attribute_not_exists and attribute_exists, rev equality: src/Connectors/Data/DynamoDb/Runtime/DynamoDbItems.cs:36, :44, :54.
- DeleteItem ReturnValues ALL_OLD: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:143.
- CreateTable with PAY_PER_REQUEST and HASH id of type S: src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:23-39.
- DescribeTable, ResourceNotFoundException, ResourceInUseException, TableStatus ACTIVE: src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:41, :74-86, :114-115.
- ListTables with Limit 1 as probe: src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:51.
- AmazonDynamoDBConfig ServiceURL, AuthenticationRegion, RegionEndpoint, BasicAWSCredentials: src/Connectors/Data/DynamoDb/Runtime/DynamoDbClientManager.cs:44-64.
- SDK HttpClientFactory override returning shared handler: src/Connectors/Data/DynamoDb/Runtime/DynamoDbHttpClientFactory.cs:29-34.
- Item attributes as AttributeValue S strings, Guid.CreateVersion7 fence token: src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:83-88.
- Key-schema shape check (one HASH, S, no sort key): src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:57-72.

### G2. Logic that reads as generic

- Chunking with size assertion and LastWins de-duplication: src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:16-33 (about 18 lines).
- Bounded exponential backoff: src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:35-40 (about 6 lines).
- Unprocessed-item retry loops: src/Connectors/Data/DynamoDb/Runtime/DynamoDbBatching.cs:49-61 and :82-109 (about 30 lines).
- Optimistic write retry loops with bounded attempts: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:201-213, :365-372, :432-439 (about 30 lines).
- In-memory filter, sort and page pipeline: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:258-291 (about 34 lines).
- Ensure-ready with lock-guarded cache and readiness branch: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:501-529 (about 29 lines).
- Table name sanitize, truncate, hash: src/Connectors/Data/DynamoDb/Runtime/DynamoDbTableNaming.cs:17-59 (about 43 lines).
- Connection string parsing and validation: src/Connectors/Data/DynamoDb/DynamoDbConnection.cs:62-99 (about 38 lines).
- Emulator adoption decision ladder: src/Connectors/Data/DynamoDb/Runtime/DynamoDbEmulatorAdoption.cs:65-104 (about 40 lines).
- Route resolution precedence: src/Connectors/Data/DynamoDb/DynamoDbAdapterFactory.cs:95-148 (about 54 lines).
- Table wait-for-ACTIVE polling with timeout: src/Connectors/Data/DynamoDb/Runtime/DynamoDbTables.cs:88-112 (about 25 lines).
- Entity identity stringification: src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:60-73 (about 14 lines).

### G3. Surprises

- ScanIdentities (used by DeleteAll off-scope) has no MaxScanItems bound, unlike Scan: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:323 versus :335-360.
- DemandNoMappingPlan refuses explicit mapping plans, with a comment admitting the gap: src/Connectors/Data/DynamoDb/Runtime/DynamoDbEntityPlan.cs:51-57.
- DynamoDbOptions.Readiness is not read in this directory; consumed elsewhere, not checked: src/Connectors/Data/DynamoDb/DynamoDbOptions.cs:52.
- Count and every query scan the whole table per call, bounded by MaxScanItems: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:223-235.
- Fast RemoveAll is the same item delete as DeleteAll; the code comment states this: src/Connectors/Data/DynamoDb/DynamoDbRepository.cs:184-185.
- No TODO, HACK or FIXME markers found in the directory.

UNSURE rows: 0 (two MIX rows, C4 and C5, leave null placement and default page size to shared code not read).
