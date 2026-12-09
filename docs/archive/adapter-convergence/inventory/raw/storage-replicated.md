Replicated storage (ReplicatedStorageProvider): src/Koan.Storage/Replication, total 1082 .cs lines

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(648) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | ReplicatedStorageProvider: sealed class, no base class. Interfaces: IStorageProvider, IStatOperations, IListOperations, IDisposable. |
| A1 | OWN(131) | src/Koan.Storage/Replication/StorageManifest.cs:11 | StorageManifest: sealed class, no base, no interfaces. |
| A1 | OWN(110) | src/Koan.Storage/Replication/SyncJournal.cs:11 | SyncJournal: sealed class, lines 11-120, no base, no interfaces. |
| A2 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | No base class, so no overridden members. |
| A2 | SHARED(StorageRoutingPlan.ComposeReplicated) | src/Koan.Storage/Routing/StorageRoutingPlan.cs:361 | No factory in this directory. Constructed by the routing layer with two providers and a profile. |
| A3 | SHARED(IStorageProvider, IStatOperations, IListOperations) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | Interfaces defined in src/Koan.Storage/Abstractions/Contracts. Implemented by ReplicatedStorageProvider only. |
| A4 | OWN(8) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:68 | Describe adds SequentialRead, Stat, List. Adds Seek only if cache Describe reports Seek (line 74). |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | OWN(2) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:56 | Local state path uses the constructor container raw in a file name. No sanitising. Tiers receive the caller container unchanged. |
| D2 | N/A | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:56 | No secondary names. Manifest and journal files are covered by D1. |
| D3 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:56 | No quoting or escaping function. Paths built only with Path.Combine. |
| D4 | N/A | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:56 | No query text. |
| D5 | N/A | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:296 | No nested field or JSON paths. Prefix filter is StartsWith on the raw key. |
| D6 | ABSENT | src/Koan.Storage/Replication/LocalCacheOptions.cs:69 | No string surgery on query text. The regex parses a size string only. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | ABSENT | src/Koan.Storage/Replication/StorageManifest.cs:113 | Never provisions store containers. Creates only local state directories, on first manifest save or journal append. |
| E2 | N/A | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | No indexes. |
| E3 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:471 | No validation of existing containers. Initialize loads local manifest and journal files only. |
| E4 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | No health probe or readiness base class in this directory. |
| E5 | OWN(131) | src/Koan.Storage/Replication/StorageManifest.cs:13 | Manifest dictionary keyed by Key only, unbounded entries. Byte total bounded by eviction (ReplicatedStorageProvider.cs:423). |
| E5 | OWN(20) | src/Koan.Storage/Replication/SyncJournal.cs:14 | In-memory journal list, cleared on Drain. One-shot flag _manifestPopulated at ReplicatedStorageProvider.cs:35. |
| E6 | OWN(33) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:615 | Dispose cancels sync, waits 3 s, disposes both tiers if IDisposable. Tier-internal retry not assessed here. |
| E6 | OWN(4) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:37 | Failed journal entries requeued every 5 s cycle with no attempt limit or backoff (lines 368-372). |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:25 | Reads no EntityContext or tenant; receives finished container and key. Manifest keyed by key only, so container is not part of the identity. |
| F2 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | No managed fields, soft delete or classification. |
| F3 | OWN(20) | src/Koan.Storage/Replication/StorageManifest.cs:15 | Camel-case JSON, nulls skipped. Journal adds JsonStringEnumConverter (SyncJournal.cs:16-22). Options hard-coded, not injected. |
| F4 | OWN(17) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:595 | IsNotFound matches message text: "not found", "does not exist", "404", "NoSuchKey". Recurses into inner exceptions. Other errors rethrown. |
| F5 | SHARED(StorageRoutingPlan.ComposeReplicated) | src/Koan.Storage/Routing/StorageRoutingPlan.cs:365 | Options arrive as LocalCacheOptions from the profile. Null becomes new LocalCacheOptions (ReplicatedStorageProvider.cs:53). No binding or "auto" here. |
| F6 | OWN(20) | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:119 | Debug and warning logs carry object keys and counts. No credentials or upstream bodies logged. Name exposes provider names only (line 65). |
| F7 | ABSENT | src/Koan.Storage/Replication/ReplicatedStorageProvider.cs:17 | No IsDevelopment, IsProduction or environment variable reads. Environment.NewLine only (SyncJournal.cs:52). |

## G. What is left

G1 (store-specific spelling, filesystem-backed local state):

- Local state under relative `.Koan/` paths, resolved against the process working directory. ReplicatedStorageProvider.cs:56-57.
- Manifest save: temp file, delete target, then move. Not crash-safe between delete and move. StorageManifest.cs:126-129.
- Journal append via File.AppendAllText with Environment.NewLine. SyncJournal.cs:52.
- Journal truncate via File.WriteAllTextAsync, result not awaited. SyncJournal.cs:118.
- Pull-through buffers the whole object in a MemoryStream. ReplicatedStorageProvider.cs:533-535.
- JSONL reads skip lines that fail to parse. StorageManifest.cs:86-101.

G2 (generic logic, approximate lines):

- Write-through plus journal-driven sync loop, about 40 lines. ReplicatedStorageProvider.cs:337-378.
- LRU watermark eviction, about 45 lines. ReplicatedStorageProvider.cs:423-467.
- Pull-through buffer and reopen, about 38 lines. ReplicatedStorageProvider.cs:530-567.
- Read fallthrough cache then durable, about 37 lines. ReplicatedStorageProvider.cs:124-160.
- Head and Exists chains, about 35 lines each. ReplicatedStorageProvider.cs:216-277.
- Size string parser, about 30 lines. LocalCacheOptions.cs:38-67.
- Manifest JSONL load and atomic save, about 50 lines. StorageManifest.cs:81-130.
- Journal load, append and drain, about 80 lines. SyncJournal.cs:34-110.

G3 (surprises):

- Eviction deletes from the cache using the constructor `_container`, not the `container` argument used by every other method. ReplicatedStorageProvider.cs:455.
- Failed journal entries are appended to the file, then the file is truncated after the loop. Only the in-memory copy survives. ReplicatedStorageProvider.cs:372 and 377.
- RequeueEntries uses IndexOf on record value equality, so duplicate entries resolve to the first match. ReplicatedStorageProvider.cs:365.
- Initialize is fire-and-forget (`_ = Initialize()`). ListObjects and Exists can run before the manifest loads. ReplicatedStorageProvider.cs:60.
- Delete returns true unconditionally. Exists after Delete falls through to durable until the next sync cycle removes it. ReplicatedStorageProvider.cs:211 and 226-238.
- Content type is dropped on the durable copy: SyncPut and PullThrough pass null. ReplicatedStorageProvider.cs:396 and 541.
- Empty lock block with comment "Read synchronously under lock". SyncJournal.cs:83-86.
- Provider implements IStatOperations and IListOperations unconditionally. Durable support is checked at runtime. ReplicatedStorageProvider.cs:17.
- ConflictResolutionPolicy and StorageEvent are not referenced anywhere in this directory. ConflictResolution.cs:6, StorageEvent.cs:6.
- Relative `.Koan` paths and Dispose waits up to 3 s synchronously. ReplicatedStorageProvider.cs:625.
