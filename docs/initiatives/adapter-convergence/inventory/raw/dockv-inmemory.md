InMemory (key-value) | src/Connectors/Data/InMemory | 393 .cs lines (7 files)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(151) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | Only type over 100 lines. Base KeyValueStore (SHARED). Next largest: factory 94 lines. |
| A2 repo | SHARED(KeyValueStore) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:13 | Overrides RemoveIf:66, Read:78, Scan:86, ScanBounded:94, Write:106, Remove:116, Clear:122, DescribeBackend:131. |
| A2 factory | OWN(94) | src/Connectors/Data/InMemory/InMemoryAdapterFactory.cs:72 | No base class; overrides nothing. Its interfaces are the shared ones in A3. |
| A3 repo | OWN(5) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:14 | Declares IConditionalWriteRepository, IConditionalDeleteRepository, IInsertOnlyRepository. |
| A3 factory | OWN(3) | src/Connectors/Data/InMemory/InMemoryAdapterFactory.cs:72 | Declares IDataAdapterFactory (extends IAdapterFactory) and IDataAdapterSetup. |
| A4 | OWN(28) | src/Connectors/Data/InMemory/Runtime/InMemoryFeatures.cs:162 | DescribeClaims sets 11 capabilities; DescribeBackend adds FilterExecutionProfile(InMemory, bounded) and 6 write capabilities. No Supports* property. |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | MIX | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:106 | Own Write is one ConcurrentDictionary indexer set, no read (9 lines). Save orchestration inherited from KeyValueStore, not read. |
| B2 | OWN(18) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:33 | TryAdd; duplicate returns MutationOutcome.Conflict with null entity (35-37). Default id throws NotSupportedException (27). |
| B3 | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryFeatures.cs:170 | BulkUpsert claimed, but no bulk member in the adapter. Base loop, chunk size and atomicity not read. |
| B4 one | OWN(5) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:116 | TryRemove by id. |
| B4 many by id | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryFeatures.cs:171 | BulkDelete claimed; no many-by-id member in the adapter. Base not read. |
| B4 by predicate | OWN(11) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:66 | RemoveIf(match) removes only if the predicate holds on the observed record. Reached from ConditionalDelete:61. |
| B4 all | OWN(8) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:122 | Clear reads Count, then Clear(); returns the pre-clear count in two steps. |
| B5 replace | OWN(15) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:43 | Reads observed record, evaluates guard, then TryUpdate against observed value (56). Compare on immutable record; no version field. |
| B5 delete | OWN(11) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:66 | Re-checks predicate, then ICollection Remove(KeyValuePair) on the observed record (73-74). |
| B6 | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:31 | No transaction or unit-of-work member here. Insert uses inherited Exclusive gate (31, 38); base not read. |
| B7 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:26 | Adapter never generates keys. Caller assigns id; Insert rejects default id. |
| B8 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:42 | Record holds JSON and managed values only. No expiry field, no sweep. |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 one | OWN(7) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:78 | TryGetValue, then Materialize (deserializes per read). |
| C1 many | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:78 | No batch-by-ids member here. Base not read; chunking unknown. |
| C2 | SHARED(InMemoryFilterEvaluator.CompileConditional) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:48 | Adapter compiles guards in-process for conditional writes only. Query predicate path not in adapter. |
| C3 | UNSURE | src/Koan.Data.Abstractions/Filtering/InMemoryFilterEvaluator.cs:19 | Null and case semantics live in the shared evaluator, not read. Adapter adds no rule. |
| C4 | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:86 | Scan returns dictionary enumeration order (89-91). No sort or tie-break in adapter. |
| C5 | OWN(11) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:94 | ScanBounded takes first N in enumeration order; throws on N <= 0 (98). No offset or cursor. |
| C6 | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:86 | Scan and ScanBounded materialize full arrays (89-91, 100-103). Base stream methods not read. |
| C7 | UNSURE | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:122 | Clear returns a count; no count, exists or aggregate member here. Base not read. |
| C8 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:139 | Materialize always deserializes the full entity (141). No projection. |
| C9 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | No raw query member. |
| C10 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryFeatures.cs:162 | No lexical search claim or member. |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | OWN(4) | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:13 | No name string. Key is (source, root type, partition); partition from EntityContext (Repository.cs:134-137). |
| D2 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:37 | No index, sequence or constraint names. StoreMarker.NewId (39) is an identity, not a name. |
| D3 | N/A | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | No identifier text; store is in-process. |
| D4 | N/A | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | No query text, so no parameters or concatenation. |
| D5 | N/A | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | Adapter builds no field or JSON path. |
| D6 | N/A | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:12 | No query text to rewrite. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(20) | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:10 | Store created lazily on first Current() under a creation lock, host bound 4096. No schema step. |
| E2 | ABSENT | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:10 | No index concept; none created. |
| E3 | OWN(4) | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:46 | Cast throws InvalidOperationException on conflicting key types. No other validation. |
| E4 | OWN(9) | src/Connectors/Data/InMemory/InMemoryAdapterFactory.cs:82 | Probe returns static Ready for the host lifetime. No health base class; state not checked. |
| E5 | OWN(25) | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:7 | _stores bounded per host (4096, Constants.cs:12). _markers (31) unbounded, never invalidated. |
| E6 | N/A | src/Connectors/Data/InMemory/Initialization/InMemoryDataModule.cs:43 | No connection or client. Singleton InMemoryState registered. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(4) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:134 | Reads EntityContext.Current?.Partition, defaults to "default" (Constants.cs:17), and uses it as a store key. |
| F2 | OWN(4) | src/Connectors/Data/InMemory/Runtime/InMemoryState.cs:42 | Stores Managed dictionary beside the JSON, copied on read and write (Repository.cs:147-150). No soft delete or classification logic. |
| F3 | SHARED(EntityJsonSerialization.SerializeDocument) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:29 | Serialize and Deserialize from src/Koan.Data.Core/Polymorphism/EntityJsonSerialization.cs. No own converters. |
| F4 | OWN(6) | src/Connectors/Data/InMemory/Runtime/InMemoryRepository.cs:27 | Throws NotSupportedException, InvalidOperationException, InvalidDataException directly. No native errors; no message matching. |
| F5 | OWN(6) | src/Connectors/Data/InMemory/InMemoryAdapterFactory.cs:71 | Priority -100 (Constants.cs:11), aliases "memory", default source "Default". No options or connection resolution; no "auto" value. |
| F6 | OWN(10) | src/Connectors/Data/InMemory/Initialization/InMemoryDataModule.cs:47 | Report emits storage label, priority and two notes. No connection string or upstream body. |
| F7 | ABSENT | src/Connectors/Data/InMemory/Initialization/InMemoryDataModule.cs:50 | No environment reads. IHostEnvironment parameter is unused in Report. |

## G. What is left

G1, store-specific spelling:
- ConcurrentDictionary per store, Store<TKey> (InMemoryState.cs:10-29).
- TryAdd, indexer set, TryUpdate, TryRemove (InMemoryRepository.cs:33, 112, 56, 119).
- Immutable Record struct; TryUpdate compares observed value (InMemoryState.cs:42-44; Repository.cs:56).
- ICollection KeyValuePair Remove for compare-and-remove (InMemoryRepository.cs:73-74).
- Take(maxCandidates) over enumeration (InMemoryRepository.cs:101).
- Marker via GetOrAdd and StoreMarker.NewId (InMemoryState.cs:37-40).

G2, generic logic:
- Insert default-id check and conflict outcome (InMemoryRepository.cs:26-37, about 12 lines).
- Conditional replace and delete control flow (InMemoryRepository.cs:43-76, about 34 lines).
- Lazy store creation under lock with host bound (InMemoryState.cs:14-28, about 15 lines).
- Create rejects mapping plans and External lifecycle (InMemoryAdapterFactory.cs:100-109, about 10 lines).
- Default-source fallback and store identity (InMemoryAdapterFactory.cs:99, 117-119, about 6 lines).
- Marker gating by access and lifecycle (InMemoryAdapterFactory.cs:132-135, about 4 lines).
- Managed dictionary copy (InMemoryRepository.cs:147-150, about 4 lines).

G3, surprises:
- ProveDistinctStores returns true without checking anything (InMemoryAdapterFactory.cs:139-143).
- Capability list duplicated: Declare lists 11 claims, DescribeBackend re-adds 6 (InMemoryFeatures.cs:162-189).
- Ticket references in comments: NK-095 (InMemoryRepository.cs:30), DATA-0156 (59-60, 61), DATA-0148 (InMemoryAdapterFactory.cs:122).
- No TODO, HACK or dead code found in the directory.

## Confidence

- Rows answered: 48. Rows with UNSURE: 8 (B3, B4 many by id, B6, C1 many, C3, C4, C6, C7).
- Shared base KeyValueStore not read, per the rules; base-owned answers are UNSURE or SHARED by name only.
- Spot checks: not performed by the worker; manager checks pending.
