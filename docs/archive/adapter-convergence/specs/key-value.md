---
type: GUIDE
domain: data
title: "Layer spec: (key-value) — no layer"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: proposal under ARCH-0151, the data spec and the core spec; nothing is implemented; facts cite the
    document and key-value inventory (DK), which cites source
---

# Layer spec: (key-value) — no layer

Method: [README](README.md). Parents: [data](data.md), [core](core.md). Evidence:
[DK](../inventory/document-keyvalue.md) and `raw/dockv-*.md`. `KVS` = `src/Koan.Data.Core/KeyValue/KeyValueStore.cs`.
Sibling: [document](document.md).

## 1. Scope and chain

Redis, DynamoDB, Json (two repositories: Aggregate, IndividualFiles) and InMemory sit directly beneath data.
There is no key-value layer (data §1): the five `IDataStore` primitives (data §4) are `KeyValueStore`'s, and
everything `KeyValueStore` does above them becomes the pipeline's primitive path. Today two of four adapters use
the base; Redis (462-line repository) and DynamoDB (639) re-implement it (DK "Offered and not used").

## 2. What an adapter is, after

```csharp
sealed class RedisStore<TEntity,TKey> : IDataStore<TEntity,TKey>,          // five primitives (data §4)
    IBulkRead<TKey>, IBulkWrite<TEntity>, IBulkRemove<TKey>,               // limits as members (data §5)
    IInsertOnlyRepository<TEntity,TKey>, IRevisionedWrite<TEntity,TKey>,   // guarantees (data §5)
    INativeExpiry, IFastClear;                                             // WriteExpiring, fast clear
// factory: StoreProfile (data §4); AdapterProfile, probe, failure map (core §2); keys arrive as RecordKey<TKey>
```

| Adapter | Primitives today | Capabilities after (limit members; all from data §5) |
|---|---|---|
| **InMemory** | all five, on `KVS` (`InMemoryRepository.cs:78-131`) | `IInsertOnlyRepository` (`TryAdd`); `IConditionalWriteRepository`, `IConditionalDeleteRepository` (native `TryUpdate`, KeyValuePair `Remove`) |
| **Json** Aggregate | all five, on `KVS` | `IBulkWrite`, `IBulkRemove` (`MaxItems` none, `ReportsItemOutcomes` false: one file commit) |
| **Json** IndividualFiles | all five, on `KVS` | none |
| **Redis** | own: `StringGet`; MULTI `SET`+`SADD`; MULTI `DEL`+`SREM`; `SMEMBERS` of `prefix:members`; Clear over the members set (`RedisRepository.cs:57-136, 204-226, 310-327`) | `IBulkRead` (`MaxKeys` 1,000); `IBulkWrite`, `IBulkRemove` (`MaxItems` 1,000, outcomes false); `IInsertOnlyRepository` (`KeyNotExists`); `IRevisionedWrite` (value equality, `StringEqual`); `INativeExpiry` (`Expiration` on the write); `IFastClear` (`UNLINK`) |
| **DynamoDB** | own: `GetItem` consistent; `PutItem`; `DeleteItem`; `Scan` with `ExclusiveStartKey`; Clear = identity scan + `BatchWriteItem` | `IBulkRead` (`MaxKeys` 100); `IBulkWrite`, `IBulkRemove` (`MaxItems` 25, outcomes true); `IInsertOnlyRepository` (`attribute_not_exists`); `IRevisionedWrite` (`rev` attribute) |

The primitives follow data §4: `Scan` is lazy and the pipeline stops it at its bound; `ScanRequest` carries a
batch size hint and a keys-only flag, which Redis answers from `SMEMBERS` alone (no value reads) and DynamoDB
with a `ProjectionExpression` of the identity (`DynamoDbRepository.cs:346`). `Clear` has no bound and returns
`Task<long?>` (InMemory, Json and Redis know the count; DynamoDB counts its batch deletes);
`StoredRecord` carries the expiry instant, which Redis honours through `INativeExpiry.WriteExpiring` and the
others leave to the sweep. Redis's members set stays inside `Write`, `Remove`, `Scan` and `Clear`.

Isolation (data §5): InMemory and Json declare one writer process in `StoreProfile`, so their in-process gates
are real guards; Redis (`StringEqual`) and DynamoDB (`rev`) satisfy it by a revisioned write.

### What each keeps

| Adapter | Keeps (DK "Irreducible") | Lines today → kept |
|---|---|---|
| **InMemory** | `ConcurrentDictionary` per container; `TryAdd`, `TryUpdate`, `TryRemove`, KeyValuePair `Remove` | 393 → ~150 |
| **Json** | array-root file; temp file + `File.Move` commit; load validation (size, root, duplicate ids); its own per-file gate (data §14); per-id path template, percent encoding, Windows device names; directory enumeration | 1,679 → ~780 |
| **Redis** | String and Set commands; `StringEqual` / `KeyNotExists`; `UNLINK`; `prefix:record:` key composition over the issued key text; members set; RESP result kinds; FCALL_RO registered binding | 1,249 → ~400 |
| **DynamoDB** | table DDL and key-schema check; wait for ACTIVE; unprocessed-item retry; attribute conditions; `ALL_OLD`; SDK config | 2,238 → ~650 |

Kept counts remove: repository control flow, query shaping, guard, batch class, capability lists, naming
post-processing, chunk arithmetic, client and route code that core now owns (section 5).

## 3. Mandates

From data §4. None added.

## 4. Capabilities

From data §5. No key-value-only interface remains.

## 5. From core

| Concern | Core part | Each adapter still supplies |
|---|---|---|
| Route and client | Redis: the multiplexer from `Koan.Redis`, a published driver tool (core §5.4). DynamoDB: `AmazonDynamoDBClient` from core's per-route `BoundedMemo` (core §5.1, §5.4), with `Shared/Aws` as its driver tool. Json: a `LocalRoute` for its directory (core §5.4). InMemory: none. | Redis: database number. DynamoDB: `AmazonDynamoDBConfig` construction. Json: file and template rules under the route. |
| `auto`, discovery, credentials | core §5.4, §5.6 | DynamoDB: with `auto`, the AWS SDK's own resolution chain is discovery and is reported as the source (core §5.4); emulator adoption as a credential and route source; AWS environment variable names |
| Probe | `IAdapterProbe` (core §3) | Redis `PING` on the held connection; DynamoDB `ListTables` limit 1; Json directory check; InMemory always reachable |
| Failure | `FailureMap` (core §5.8) | DynamoDB: `ConditionalCheckFailed`, `ResourceNotFound`, `ResourceInUse`; Redis: StackExchange exception types; Json: `JsonException` → corrupt |

## 6. Tools: what moves from `KeyValueStore`

| `KeyValueStore` member | Goes to (data §6) |
|---|---|
| `Get`, `GetMany` loop (`KVS:96-115`) | Operations; batching over `IBulkRead` or `Read` |
| `Query`, `ExecuteQuery`, `QueryBoundedCandidates`, `Count` (`KVS:117-200`) | Query path, scan case; copies in Redis `:329-361` and DynamoDB `:258-291` go |
| `KvFilterEvaluator` | Query path; `RedisFilter.cs` and `DynamoDbFilter.cs` go |
| `Upsert`, `UpsertMany`, `GuardAndSnapshot` (`KVS:219-305`) | Scope tool; copies in Redis `:396-416` and DynamoDB `:544-554` go |
| `WriteMany`, `RemoveMany`, `RemoveIf` (`KVS:279-330`) | Batching over the bulk and conditional interfaces |
| `DeleteAll`, `RemoveAll` (`KVS:332-344`) | Operations: `Clear`, or `IFastClear` for `RemoveStrategy.Fast` |
| `KvBatch` (`KVS:350`) | Operations (batch); Redis and DynamoDB batch classes go |
| `Execute` (EnsureCreated, Clear) | Init steps and operations |
| `Describe`, `DescribeBackend` | Interface binding (core §4) |
| `Exclusive` (`KVS:208-217`) | The shared gate for guarantees, "this process only" (data §14) |
| `KvRecord<TEntity>` | `StoredRecord<TEntity>` (data §3) |

## 7. Initialization steps

Tiers from data §8 and core §5.3.

| Tier | Redis | DynamoDB | Json | InMemory |
|---|---|---|---|---|
| Validate | — | key schema is one HASH `id` of type S (`DynamoDbTables.cs:57-72`) | file root is an array, ids unique (Aggregate) | — |
| Provision | — | `CreateTable` PAY_PER_REQUEST, wait ACTIVE | create directory; write `[]` | — |

## 8. Catalog slot and profile

No slot. `StoreProfile` (data §4): InMemory and Json one writer process; Json 64 MiB per file and 1,024 files
per host; InMemory 4,096 stores per host. `AdapterProfile` name grammar (core §5.7): Redis key prefix in hash-tag
form; DynamoDB table name 255 characters of `[A-Za-z0-9_.-]`; Json path characters.

## 9. Specs

From data §9. Today Redis runs only the conformance base and `ManagedFieldNoLeak` (DK "Spec adoption"); every
mandate spec becomes owed. Capability specs: `LargeIdentitySets` on Redis and DynamoDB; fallback specs for
`IBulkWrite` (Json Aggregate, Redis, DynamoDB) and `INativeExpiry` (Redis).

## 10. Removed

`KeyValueStore`, `KvFilterEvaluator` as a family type, `KvRecord`; `RedisFilter`, `DynamoDbFilter`; `RedisBatch`
and DynamoDB's nested `Batch`; `RedisFeatures`, `DynamoDbFeatures`, `JsonFeatures`, `InMemoryFeatures`;
`DynamoDbTableNaming` and Redis's prefix hash as naming; `DynamoDbBatching` chunking (the unprocessed-item retry
stays); `DynamoDbClientManager`; `DynamoDbConnection` parsing; `JsonRoute` resolution; Redis's throwaway probe
connection.

## 11. Order of work

1. Data steps 1–5 (data §11): the primitive path, proved on **InMemory** and **Json**, which implement the
   primitives today, so the proof isolates the pipeline from adapter change.
2. Batching, `IBulkRead`, `IBulkWrite`, `IBulkRemove`, `INativeExpiry`; then **Redis** (core proves on it too,
   core §11).
3. `IRevisionedWrite` and the revision retry tool, at most five attempts (data §6; shared with CouchDB and
   Couchbase); then **DynamoDB**.

## 12. Open questions

| # | Question | Options | Recommendation |
|---|---|---|---|
| 1 | DynamoDB has native TTL and does not use it | Implement `INativeExpiry` through the table TTL attribute; or leave to the sweep | Leave to the sweep in the first rebuild; it needs table DDL and DynamoDB deletes expired items late |
