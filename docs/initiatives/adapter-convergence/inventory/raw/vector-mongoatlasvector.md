MongoAtlasVector | src/Connectors/Data/Vector/MongoAtlasVector | 2036 .cs lines (9 files)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(965) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:18 | MongoAtlasVectorRepository<TEntity,TKey>; base object; IVectorSearchRepository, IDescribesCapabilities, IDisposable, IAsyncDisposable |
| A1 | OWN(506) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:16 | MongoAtlasVectorFilter, static class; no base; no interfaces |
| A1 | OWN(187) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:11 | MongoAtlasVectorClientManager; base object; IDisposable |
| A1 | OWN(124) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRoute.cs:8 | MongoAtlasVectorRoute, sealed record; no base; no interfaces |
| A2 | OWN(76) | src/Connectors/Data/Vector/MongoAtlasVector/MongoAtlasVectorAdapterFactory.cs:14 | Repository: base object, overrides nothing (Describe is interface impl). Factory: base object, implements IVectorAdapterFactory; members Provider, Aliases, GetNamingCapability, Create |
| A3 | SHARED(IVectorSearchRepository<TEntity,TKey>) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:19 | Repository also: IDescribesCapabilities (repo:20). Factory: IVectorAdapterFactory (factory:17). Health: VectorAdapterHealthContributorBase (health:13). Module: KoanModule (module:16) |
| A4 | OWN(7) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:58 | Describe: Knn, Filters(MongoAtlasVectorFilter.Capabilities), BulkUpsert, BulkDelete, ScoreNormalization, DynamicCollections |
| A4 | OWN(7) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:18 | FilterSupport: nestedPaths true, ignoreCase false, Eq..Exists operator set |

## B. Writes

| Q | Code | Where | Note |
|---|---|---|---|
| B1 | OWN(8) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:75 | ReplaceOne with IsUpsert on _id; no read first; then AwaitVisible (repo:81) |
| B2 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:66 | No insert-only operation; Save is always upsert |
| B3 | OWN(40) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:111 | Pre-read ExistingIds (repo:105); one ordered BulkWriteAsync; per-item Inserted/Updated (repo:114-121); NotGuaranteed atomicity (repo:122); cap MaxBatchPoints 1024 (Options:24) |
| B4 (one) | OWN(17) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:160 | Find then DeleteOne with scope filter; AwaitVisible(visible:false) |
| B4 (many by id) | OWN(41) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:178 | Find in $in, bulk DeleteOne models, per-item Deleted/Missing outcome; not atomic |
| B4 (by predicate) | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:265 | No predicate delete; Clear applies scope predicate only |
| B4 (all) | OWN(20) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:265 | Clear(scope): loads all matching docs, bound MaxSearchCandidates (repo:275), DeleteMany, awaits each |
| B5 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:683 | No conditional write; Generation is a random GUID per write, not a version fence |
| B6 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:66 | No transaction or session parameter on any write signature |
| B7 | OWN(13) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:892 | Key: string as-is, Guid "D", IFormattable invariant, else ToString. Store generates nothing; caller supplies id |
| B8 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:703 | Document shape has no expiry field |

## C. Reads

| Q | Code | Where | Note |
|---|---|---|---|
| C1 (one) | OWN(10) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:125 | Find on _id plus scope identity and predicate |
| C1 (many) | OWN(23) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:136 | One $in query; no chunking; size bounded by MaxBatchPoints (repo:142) |
| C2 | OWN(180) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:115 | Search lowering (filter:115-245) for vector search, Match lowering (filter:251-368) for scoped reads; unsupported throws VectorFilterUnsupportedException (filter:491) |
| C3 | OWN(6) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:154 | Eq null matches not-present (missing or null); Ne null matches present; string compare case-sensitive, IgnoreCase throws (filter:373) |
| C4 | OWN(5) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:241 | In memory: similarity desc, then StableId ordinal. No field sort. Nulls: not applicable |
| C5 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:746 | No offset, keyset or cursor; continuation throws NotSupported; Top bounded by MaxSearchCandidates 100000 (repo:737-740) |
| C6 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:220 | No streaming read API |
| C7 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:265 | No count or aggregate; Clear counts loaded documents (repo:274-275) |
| C8 | OWN(6) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:573 | Search $project keeps id, metadata, score only; Get returns full document |
| C9 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:220 | No raw query surface |
| C10 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:744 | Hybrid or text search rejected NotSupported; SearchText is exact token match (filter:47) |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:868 | Shared VectorAdapterNaming.GetOrCompute. Own: EntityType style, "_" separator, AsIs casing, "_vector" suffix (factory:24-31). MaxIdentifierBytes 120 (factory:34) consumed by shared StorageNameGenerator.cs:111 |
| D2 | OWN(5) | src/Connectors/Data/Vector/MongoAtlasVector/Infrastructure/Constants.cs:55 | Index "koan_vector"; marker id "__koan_shape" (Constants:56); health collection (Constants:69) |
| D3 | N/A | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:403 | Driver BSON command documents; no identifier text. Field names are hashed |
| D4 | N/A | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:418 | No query text. Values are BSON values or hashed tokens, never concatenated |
| D5 | OWN(10) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:53 | Path = "f_" + SHA256 of segments joined by U+001F (filter:403-407) |
| D6 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:403 | No string surgery on finished query text |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(72) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:312 | First use per collection, or VectorEnsureCreated (repo:293). Steps: create collection (repo:333), create search index (repo:349), wait READY (repo:367), marker (repo:375) |
| E2 | OWN(30) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:349 | Only Atlas Search index type, dynamic mappings. Codes 68/85/86 or "already exists" ignored (repo:357-362); other errors throw AtlasRequired |
| E3 | OWN(45) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:478 | ValidateIndex: analyzer, dynamic, dimensions, similarity, type. ValidateMarker: version, space, dims, metric, model (repo:507). Mismatch throws WrongShape |
| E4 | MIX | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:56 | Shared VectorAdapterHealthContributorBase (health:13). Own probe: ping plus $listSearchIndexes on health collection; code 26 tolerated (manager:72) |
| E5 | OWN(20) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:16 | _clients route cache bounded to 128 (manager:32); faulted entries removed (manager:48). Repo _ready set keyed by collection name, unbounded, never invalidated (repo:38) |
| E6 | OWN(24) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:107 | One MongoClient per route; selection and connect timeout = CommandTimeoutSeconds (manager:121-122); disposed in Dispose (manager:82) |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | OWN(30) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:229 | Receives finished VectorScope. Adapter merges scope predicate into search filter (repo:229-233), $match scope identity (repo:813), hashes identity into _id (repo:886) |
| F2 | OWN(20) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:778 | Reserved "__koan" metadata keys rejected (repo:782-785); Koan fields written (repo:703). Soft delete and classification: ABSENT |
| F3 | MIX | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:674 | Metadata JSON via shared VectorMetadata.ToJson/FromJson (repo:603, 728). Embedding as BsonArray of doubles (repo:879). No own converters; options not used |
| F4 | OWN(15) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:357 | Matches on codes 26, 48, 68/85/86 and on message text "already exists" (repo:359); DuplicateKey category (repo:404); AtlasRequired wrap (manager:102) |
| F5 | OWN(60) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRoute.cs:15 | AddKoanOptions (Module:20); validation in factory (factory:60). Route: source, paired Mongo, options, ConnectionStrings, auto (route:15-58). auto with DisableAutoDetection or no discovery throws (manager:152) |
| F6 | OWN(4) | src/Connectors/Data/Vector/MongoAtlasVector/MongoAtlasVectorHealthContributor.cs:17 | Log carries source name only (health:18). Module Report shows DeIdentify(endpoint) (Module:42) |
| F7 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Initialization/MongoAtlasVectorModule.cs:29 | No IsDevelopment, IsProduction or env var read; Report takes IHostEnvironment and does not use it |

## V. Vector only

| Q | Code | Where | Note |
|---|---|---|---|
| V1 | OWN(25) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:84 | Batch cap MaxBatchPoints 1024; one ordered BulkWrite of ReplaceOne upserts; no chunking (repo:111) |
| V2 | OWN(110) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:220 | $search vectorSearch exact:true, limit min(MaxSearchCandidates, Top+1) (repo:235, 558-572); tie loop doubles to bound (repo:237-254). Cosine and dotProduct clamp to [0,1]; euclidean 1/(1+sqrt(1/s-1)) (repo:614-621) |
| V3 | OWN(190) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:18 | Same translator as C2. Eq/Ne/In/Nin/Has*/Size/Exists/range. Eq null matches absent. Object equality throws (filter:439). Unsupported operator throws (filter:172) |
| V4 | OWN(45) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorFilter.cs:427 | Same Canonical/Token on write (filter:107) and filter (filter:288); numbers canonical as decimal G29 and double range value (filter:440, 457) |
| V5 | OWN(40) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:753 | Dimension and finite checks on write and query (repo:736, 753-768); cosine zero-norm rejected (repo:766); index numDimensions and similarity validated (repo:497-501); type "vector" with exact search, no index parameters |
| V6 | ABSENT | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:744 | Text or semantic weight throws NotSupported; no lexical index |
| V7 | OWN(20) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:160 | Delete by id: DeleteOne with scope filter. Delete by filter: only through Clear(scope), which uses the scope predicate (repo:265) |
| V8 | UNSURE | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:123 | Client built at manager:123 with 30 s selection and connect timeouts; no per-command timeout; no retry set in this directory. Retried verbs depend on driver defaults, not established here |
| V9 | OWN(45) | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorRepository.cs:624 | Session visibility only (factory:45). Save, Delete and Clear poll a search query until visible or hidden, bounded by MutationVisibilityTimeoutSeconds (15), 10 ms poll (Constants:48-50) |
| V10 | MIX | src/Connectors/Data/Vector/MongoAtlasVector/Runtime/MongoAtlasVectorClientManager.cs:11 | Reuse: none in code; no ProjectReference to the Mongo connector. Shared by name only: service "mongo" (Constants:8), paired key Koan:Data:Mongo:ConnectionString (Constants:21). Duplicates: route-cache client manager (see detail below) |

V10 detail. Sibling files, src/Connectors/Data/Mongo: Discovery/MongoDiscoveryAdapter.cs; Infrastructure/Constants.cs; Infrastructure/ProvenanceItems.cs; Initialization/MongoModule.cs; MongoAdapterFactory.cs; MongoHealthContributor.cs; MongoOptions.cs; MongoOptionsConfigurator.cs; MongoPipeline.cs; MongoRepository.cs; MongoRepository.Aggregates.cs; MongoRepository.Lexical.cs; Runtime/MongoBatch.cs; Runtime/MongoClientManager.cs; Runtime/MongoEntityPlan.cs; Runtime/MongoFailureClassifier.cs; Runtime/MongoFeatures.cs; Runtime/MongoInspector.cs; Runtime/MongoNeutralReader.cs; Runtime/MongoQueryCompiler.cs; Runtime/MongoSchema.cs; Runtime/MongoSourceIntegration.cs; Runtime/MongoValues.cs.

- Duplicated: Runtime/MongoClientManager.cs:11-151 has the same shape as the vector MongoAtlasVectorClientManager.cs:11-187: lazy route cache with admission lock, MaximumRoutes bound, Remove on fault, deferred Dispose, zen-garden and auto Resolve, DiscoveryContext builder. About 110 lines copied.
- Differs: vector builds MongoClientSettings with timeouts (manager:114-122); sibling uses new MongoClient(string) (sibling manager:86). Vector auto with discovery disabled throws (manager:152); sibling falls back to localhost (sibling manager:115-116).
- Duplicated: MongoAtlasVectorRoute.Resolve (route:15-58) and ProviderScoped (route:102-117) re-implement layered connection and database resolution. Sibling delegates to shared AdapterConnectionResolver (sibling MongoAdapterFactory.cs:187-194).
- Naming: sibling reads NamingStyle, Separator, NameOverride, MaxIdentifierBytes 190 from options (sibling MongoAdapterFactory.cs:211-225). Vector hardcodes its naming (factory:24-35, max 120).
- Serialization: not shared. Sibling MongoValues.cs (220 lines) is unused by vector; vector uses shared VectorMetadata.

## G. What is left

G1. Store-specific spelling (at most 15):
- $search vectorSearch stage with exact:true and limit (repo:558-572)
- $meta searchScore projection (repo:577)
- SearchIndexes.CreateOne and ListAsync with SearchIndexType.Search (repo:349-353, 421-424)
- Search index definition: lucene.keyword analyzers, dynamic mappings, vector numDimensions and similarity (repo:532-549)
- $listSearchIndexes health stage (manager:67)
- Server error codes 26, 48, 68, 85, 86 (repo:335, 357, 427)
- DuplicateKey write category and $setOnInsert marker (repo:399, 404)
- compound, should, mustNot, minimumShouldMatch operators (filter:128-144, 203-207)
- range operator on Numeric.<path> (filter:237-241)
- exists operator (filter:244-245)
- $nor, $or, $and, $in, $ne, $exists in ordinary Mongo predicates (filter:264-275, 371)
- BulkWriteAsync with ReplaceOneModel upsert and DeleteOneModel (repo:108-111, 200-204)
- MongoClientSettings ServerSelectionTimeout and ConnectTimeout (manager:121-122)
- CreateCollectionAsync and ListCollectionNames filter (repo:333, 854-855)
- Mongo ping command (manager:59)

G2. Generic logic (at most 15, approximate lines):
- EnsureShape create, validate and wait sequence (repo:312-383, ~70)
- WaitForIndex polling loop with timeout (repo:437-476, ~40)
- AwaitVisible polling loop with timeout (repo:624-667, ~44)
- Stable-identity tie resolution with doubling bound (repo:237-254, ~18)
- Route client cache: admission lock, lazy create, fault removal, host bound (manager:21-54, ~34)
- Deferred client Dispose (manager:82-100, ~19)
- Discovery intent for zen-garden and auto (manager:132-162, ~30)
- Route layering source, paired, options, ConnectionStrings (route:15-58, ~44) and ProviderScoped (route:102-117, ~16)
- Filter Walk and ProjectValue projection (filter:61-113, ~53)
- Search and Match lowering per operator (filter:115-368, ~250)
- Canonical value encoding and hashed tokens (filter:418-442, ~25)
- Embedding validation (repo:753-768, ~16)
- Metadata reserved-key recursion (repo:778-797, ~20)
- Batch and uniqueness guards (repo:918-932, ~15)
- Score normalization (repo:614-622, ~9)

G3. Surprises:
- ResolveDefault (route:60-74) has no caller under src. Dead code.
- Sync (repo:286-291) is a no-op returning CompletedTask.
- Constants PairedStandardConnectionString (Constants:22) is unused in this directory.
- Options Readiness (options:38) is not read in this directory; consumer not established. (Not a table row.)
- Factory MaxIdentifierBytes 120 (factory:34) differs from sibling 190 with no stated reason.
- Clear loads every matching document before DeleteMany (repo:274-279), bounded by MaxSearchCandidates.
- No TODO, HACK or FIXME in this directory.
