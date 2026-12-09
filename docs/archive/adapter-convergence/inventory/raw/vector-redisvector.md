RedisVector | src/Connectors/Data/Vector/RedisVector | 1867 .cs lines (8 files)

### A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(1109) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:19 | RedisVectorRepository<TEntity,TKey>. No base class. Implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable. |
| A1 | OWN(437) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:9 | RedisVectorFilter, static class. No base, no interfaces. Holds filter capabilities, projection and compile entry points. |
| A1 | OWN(141) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:271 | Nested Compiler class, lines 271-411. No base, no interfaces. Writes FT.SEARCH filter text. |
| A2 | ABSENT | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:19 | Repository has no base class and overrides nothing. Public members implement interface contracts: Save, Get, Delete, Search, Clear, Sync, Flush, VectorEnsureCreated. |
| A2 | ABSENT | src/Connectors/Data/Vector/RedisVector/RedisVectorVectorAdapterFactory.cs:14 | Factory has no base class and overrides nothing. Implements Provider, Aliases, GetNamingCapability, Create of IVectorAdapterFactory. |
| A3 | SHARED(IVectorSearchRepository) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:19 | Repository implements IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable (lines 19-23). |
| A3 | SHARED(IVectorAdapterFactory) | src/Connectors/Data/Vector/RedisVector/RedisVectorVectorAdapterFactory.cs:14 | Factory implements IVectorAdapterFactory; carries [ProviderPriority] (line 13). |
| A3 | SHARED(VectorAdapterHealthContributorBase) | src/Connectors/Data/Vector/RedisVector/RedisVectorHealthContributor.cs:9 | Health contributor derives from the shared base. Module is a KoanModule (Initialization/RedisVectorModule.cs:16). |
| A4 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:50 | Shared VectorCaps values Knn, Filters, BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections, added by Add(). Own: the Describe body, 7 lines. |
| A4 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:11 | Shared FilterSupport.Uniform with own flags nestedPaths true, ignoreCase false, and 14 listed operators. |

### D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:812 | Shared VectorAdapterNaming.GetOrCompute gives the physical name; adapter prefixes koan_vector_ (813). Factory NameOverride adds _vector (Fac:25-35). |
| D2 | OWN(8) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:816 | Index koan_vector_ plus physical name. Key prefix koan:v:{digest}:point:. Marker koan:v:shape:digest. Lock marker plus :schema-lock. Digest is SHA256 of index name, 24 hex. |
| D3 | OWN(4) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:836 | Stable ids use own unpadded base64url Encode. Query tokens are SHA256 hex, so tag braces need no escaping. |
| D4 | OWN(12) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:402 | Filter values become SHA256 tokens, numbers use invariant R format, query vector is a PARAMS BLOB (Repository.cs:243). Concatenated text is only digests, numbers, and limits. |
| D5 | OWN(9) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:95 | PathHash: SHA256 of length-prefixed segments. Numeric fields n_hash, size fields z_hash. Metadata JSON paths are not used in queries. |
| D6 | ABSENT | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:308 | No regex or Replace on query text. Query text is built by interpolation and parentheses only. Replace at Repository.cs:838-839 acts on base64 ids. |

### E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(90) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:509 | Triggered by Save (64, 83) and VectorEnsureCreated (309). Get, Search and Delete never create. Steps: FT.CREATE (593), FT.ALTER ADD NUMERIC (557), marker write (621). |
| E2 | OWN(30) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:593 | FLAT FLOAT32 vector plus TAG fields; no HNSW. Ignores "Index already exists" (617) and FT.ALTER "already exists" (562). Other errors throw. |
| E3 | OWN(70) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:624 | LoadShape and ValidateShape (713-747): HASH key, one prefix, TAG separators, NUMERIC fields, FLAT FLOAT32 dim and metric. Marker version and plan checked at 644-652. |
| E4 | MIX | src/Connectors/Data/Vector/RedisVector/RedisVectorHealthContributor.cs:15 | Shared VectorAdapterHealthContributorBase. Own probe: FT.INFO on the health index (20-22); a missing index counts as healthy (26-31). |
| E5 | OWN(25) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:32 | Per-repository _shapes keyed by index name, plus _shapeGates. Never evicted. Reloaded only when a filter needs an absent attribute (467-489). |
| E6 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRoute.cs:45 | Connection from shared IRedisConnectionProvider.GetConnection; route resolved on every Create (Fac:52). No retry or pool setting. Dispose only sets a flag (Repository.cs:314). |

### F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(20) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:826 | Receives a finished VectorScope. Builds scope token from Identity and Values (826-831); applies it as key segment (823-824) and filter (443). Reads no tenant or EntityContext. |
| F2 | OWN(15) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:119 | Rejects reserved __koan metadata keys except managed fields. Managed scope values are excluded from projection (Filt:27-29). No soft delete or classification. |
| F3 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:326 | Metadata JSON via shared VectorMetadata.ToJson and FromJson. Own embedding bytes, little-endian float32 (841-847). Marker uses System.Text.Json. |
| F4 | OWN(25) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:793 | Execute maps "unknown command" to InvalidOperationException. Message text matched at Repository.cs:562, 617, 677-679, 801. Other errors pass through. |
| F5 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRoute.cs:33 | Connection via shared AdapterConnectionResolver.ResolveRoutedConnection. Options via shared AddKoanOptions (Mod:20). Own: Database must be 0 (Route:41-44), positive-limit checks (Fac:59-67). |
| F6 | SHARED(Redaction.DeIdentify) | src/Connectors/Data/Vector/RedisVector/Initialization/RedisVectorModule.cs:34 | Report reads ConnectionStrings:Redis, not the resolved source route, and de-identifies it. Health logs only source name at debug level (Health:37). |
| F7 | ABSENT | src/Connectors/Data/Vector/RedisVector/Initialization/RedisVectorModule.cs:31 | No environment reads in the 8 files. Report receives IHostEnvironment and does not use it (33-37). |

### V. Vector only

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | OWN(15) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:1048 | Batch rejected above MaxBatchPoints (default 1024, Infrastructure/Constants.cs:25). No chunking. Batch Save pipelines one script per point (88-98). |
| V2 | OWN(55) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:219 | FT.SEARCH KNN with K = MaxSearchCandidates (236), LIMIT same (249), then Take(Top) (261). Metrics Cosine, Euclidean, DotProduct. Similarity: cosine 1-d/2; L2 1/(1+sqrt d); IP logistic(1-d); clamped to [0,1] (966-976). |
| V3 | OWN(140) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:271 | Eq, Ne, Gt/Gte/Lt/Lte, In, Nin, Has, HasAny, HasAll, HasNone, Size, Exists translated (315-331). Eq null means missing or null (338). IgnoreCase or unknown operator throws (312, 332). Attributes refreshed before compile (Repo:230). |
| V4 | OWN(46) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorFilter.cs:170 | Same TryCanonical used on write (Filt:128-149) and filter (405-407). Type-tagged tokens; numbers via G29 decimal; non-finite floats not scalar-indexed. |
| V5 | OWN(30) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:1010 | ValidateEmbedding: exact dimension, finite values, non-zero for cosine (1010-1024). Index FLAT, FLOAT32, DIM from plan, metric COSINE, L2 or IP (593-615, 982-988). No build parameters. |
| V6 | ABSENT | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:1000 | Validate throws NotSupported for Text or SemanticWeight. No lexical or hybrid search. |
| V7 | OWN(55) | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:160 | Delete by id (160-173) and batch (175-217). Delete by filter via Clear loop (269-296). Flush is Clear of the Unscoped token only (312). |
| V8 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRoute.cs:48 | Client from shared IRedisConnectionProvider; IDatabase per access (Route:16). No timeout or verb retry set. Lock acquire retries in a loop (Repository.cs:586-589). |
| V9 | OWN(3) | src/Connectors/Data/Vector/RedisVector/RedisVectorVectorAdapterFactory.cs:45 | Accepts only Session visibility (45-47). Writes are awaited; no FT.WAIT or refresh call in adapter. Read-after-write relies on Redis Search indexing, not shown in repo. |
| V10 | MIX | src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRoute.cs:33 | Reuses shared connection and resolver. Duplicates sibling route shape, Database lookup, key encoding and SHA256 digest prefix. Detail below. |

V10 detail. Sibling files listed: src/Connectors/Data/Redis/ Infrastructure/Constants.cs, Initialization/RedisModule.cs, RedisAdapterFactory.cs, RedisHealthContributor.cs, RedisOptions.cs, Runtime/RedisEntityPlan.cs, Runtime/RedisFeatures.cs, Runtime/RedisFilter.cs, Runtime/RedisNeutralReader.cs, Runtime/RedisRepository.cs, Runtime/RedisSourceIntegration.cs. Read: RedisAdapterFactory.cs, Infrastructure/Constants.cs, RedisOptions.cs, RedisHealthContributor.cs, and Runtime/RedisEntityPlan.cs lines 185-206 only.

- Reuse: IRedisConnectionProvider.GetConnection (vector Route:48; sibling RedisAdapterFactory.cs:114). AdapterConnectionResolver.ResolveRoutedConnection (vector Route:33; sibling RedisAdapterFactory.cs:98).
- Duplicate: database setting lookup. Vector RedisVectorRoute.cs:52-71 hand-reads configuration and Settings; sibling RedisAdapterFactory.cs:139-140 uses AdapterConnectionResolver.GetSourceSetting. Vector also refuses non-zero (41-44).
- Duplicate: route record. Vector RedisVectorRoute.cs:10-16 versus sibling RedisRoute, RedisAdapterFactory.cs:149-163 (Source, ConnectionString, Connection, Data getter).
- Duplicate: key encoding. Vector Repository.cs:836-839 always base64url. Sibling RedisEntityPlan.cs:191-198 passes safe ASCII ids through, otherwise b64- prefix.
- Duplicate: digest prefix. Vector Repository.cs:814-818 SHA256 of index name, 24 hex. Sibling RedisEntityPlan.cs:200-205 SHA256 of source, database and container, 12 bytes as 24 hex, koan:{tag}.
- Duplicate: naming capability. Vector RedisVectorVectorAdapterFactory.cs:25-35 and sibling RedisAdapterFactory.cs:125-137 both build StorageNamingCapability with '#' partition separator and AsIs casing.
- Duplicate: Readiness property and Database default 0. RedisVectorOptions.cs:23 and RedisOptions.cs:14; Infrastructure/Constants.cs:23 and RedisOptions.cs:9.
- Duplicate in shape only: health probe. Vector ProbeSource (Health:15-38) runs FT.INFO; sibling RedisHealthContributor.cs:24-28 runs PingAsync.
- Own, not in sibling reads: Redis Search commands, the ReplaceHash Lua script (Infrastructure/Constants.cs:64-65), embedding bytes (Repository.cs:841), schema marker and lock. No claim is made about sibling RedisRepository.cs, RedisFilter.cs or RedisEntityPlan.cs beyond lines 185-206.

### G. What is left

G1. Store-specific spelling
- FT.CREATE: HASH prefix, TAG fields with pipe separator, VECTOR FLAT FLOAT32 DIM DISTANCE_METRIC (src/Connectors/Data/Vector/RedisVector/Runtime/RedisVectorRepository.cs:593-615).
- FT.ALTER SCHEMA ADD NUMERIC for dynamic paths (RedisVectorRepository.cs:557-560).
- FT.SEARCH KNN query with PARAMS BLOB, SORTBY, RETURN, DIALECT 2 (RedisVectorRepository.cs:236-252).
- FT.SEARCH NOCONTENT count probes and delete loops (RedisVectorRepository.cs:428-431, 285-288, 501-504).
- RESP2 array and RESP3 map parsing of FT.SEARCH envelopes (RedisVectorRepository.cs:849-882, 922-950).
- FT.INFO parsing of index_definition, attributes, identifier and attribute keys (RedisVectorRepository.cs:685-711).
- Lua EXISTS, DEL, HSET replace script (src/Connectors/Data/Vector/RedisVector/Infrastructure/Constants.cs:64-65).
- Tag syntax @field:{token} and negation -(...) (RedisVectorFilter.cs:402-403, 308).
- Numeric range [lo hi] with exclusive parenthesis (RedisVectorFilter.cs:319-322, 346).
- Size as NUMERIC z_ field equality (RedisVectorFilter.cs:391-393).
- Schema lock via LockTakeAsync and LockReleaseAsync (RedisVectorRepository.cs:586, 577).
- Marker StringSet with When.NotExists (RedisVectorRepository.cs:666).
- Database 0 only check (RedisVectorRoute.cs:41-44).
- "unknown command" and "Unknown Index name" text (RedisVectorRepository.cs:801, 677-679).
- Health FT.INFO on the probe index (RedisVectorHealthContributor.cs:20-22).

G2. Generic logic (approximate lines)
- EnsureShape: lock, path cap, alter loop (RedisVectorRepository.cs:509-581, about 73 lines).
- LoadShape: marker claim and plan match (RedisVectorRepository.cs:624-654, about 31 lines).
- ValidateShape: native shape checks (RedisVectorRepository.cs:713-747, about 35 lines).
- ParseSearch and ParseSearchFields: dual protocol parsing (RedisVectorRepository.cs:849-920, about 72 lines).
- Filter compile boolean algebra with true and false short-circuit (RedisVectorFilter.cs:282-308, about 27 lines).
- Canonical tokenization by value type (RedisVectorFilter.cs:170-215, about 46 lines).
- Metadata projection walk and path cap (RedisVectorFilter.cs:20-45 and 105-158, about 65 lines).
- Batch write and delete pipelines with per-item outcomes (RedisVectorRepository.cs:68-106 and 175-217, about 70 lines).
- Clear loop until no keys remain (RedisVectorRepository.cs:269-296, about 28 lines).
- Similarity normalization by metric (RedisVectorRepository.cs:966-980, about 15 lines).
- Shape cache and gate refresh (RedisVectorRepository.cs:447-489, about 43 lines).
- Schema lock spin acquire (RedisVectorRepository.cs:583-591, about 9 lines).
- Factory option validation (RedisVectorVectorAdapterFactory.cs:59-67, about 9 lines).
- Route database check and setting lookup (RedisVectorRoute.cs:52-71, about 20 lines).
- Error mapping in Execute (RedisVectorRepository.cs:793-807, about 15 lines).

G3. Surprises
- Aliases returns "redis" (Infrastructure/Constants.cs:8, 10), the sibling KV provider name (src/Connectors/Data/Redis/Infrastructure/Constants.cs:5). Route then uses a paired redis source (RedisVectorRoute.cs:27-32).
- Module Report reads ConnectionStrings:Redis, not the resolved route (RedisVectorModule.cs:34).
- IHostEnvironment parameter of Report is unused (RedisVectorModule.cs:31-37).
- MaxSearchCandidates is both KNN K and the maximum Top (RedisVectorRepository.cs:236, 994-995).
- Save(batch) returns before the write policy demand when empty (RedisVectorRepository.cs:79 before 81).
- Flush clears only the Unscoped token "0" (RedisVectorRepository.cs:312, 829), not the whole index.
- AcquireSchemaLock spins with no attempt cap and a 25 ms delay; lock TTL 2 minutes (RedisVectorRepository.cs:583-591).
- Get(ids) with a predicate runs serially per id (RedisVectorRepository.cs:139-146); the no-predicate path batches (149-157).
- Repository Dispose only sets a flag; the adapter never disposes the connection (RedisVectorRepository.cs:314).
- ProbeSource repeats the unknown-command mapping that Execute also does (RedisVectorHealthContributor.cs:32-36 and RedisVectorRepository.cs:801-806).
- Sync validates its argument and returns a completed task; it is a no-op (RedisVectorRepository.cs:298-304).

UNSURE rows: 0.
