Mongo — src/Connectors/Data/Mongo — 3,966 .cs lines (excl. obj/). Path prefix P = src/Connectors/Data/Mongo/

## A. Shape
| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(603) | P MongoRepository.cs:21 | MongoRepository<T,K>; no base class; 13 interfaces (see A3) |
| A1 | OWN(516) | P Runtime/MongoEntityPlan.cs:22 | MongoEntityPlan: BSON write/read, field names, identity filter, order expressions; no base |
| A1 | OWN(411) | P Runtime/MongoQueryCompiler.cs:13 | MongoQueryCompiler: Filter AST to BsonDocument, sort, projection, counterpart $lookup; no base |
| A1 | OWN(395) | P Runtime/MongoSchema.cs:12 | MongoSchema: collection+index ensure, LRU memo; no base |
| A1 | OWN(263) | P MongoRepository.Lexical.cs:17 | partial of MongoRepository: $text and typing-regex search |
| A1 | OWN(232) | P MongoAdapterFactory.cs:25 | MongoAdapterFactory : IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup (INamingProvider via cast, :421) |
| A1 | OWN(220) | P Runtime/MongoValues.cs:10 | static BSON/JSON/neutral value converters |
| A1 | OWN(199) | P Runtime/MongoInspector.cs:230 | MongoInspector : IDataSourceInspectorAdapter, IDataSourceStatusInspector |
| A1 | OWN(151) | P Runtime/MongoClientManager.cs:303 | MongoClientManager : IDisposable; route to MongoClient cache |
| A1 | OWN(142) | P MongoRepository.Aggregates.cs:5 | partial of MongoRepository: IAggregateRepository + scalar conversion |
| A1 | OWN(118) | P Runtime/MongoNeutralReader.cs:6 | MongoNeutralReader : INeutralRecordReader |
| A1 | OWN(106) | P Runtime/MongoSourceIntegration.cs:8 | MongoSourceIntegration : IDataSourceIntegration; pipeline placeholder binding |
| A2 | MIX | P MongoRepository.cs:21 | Repository has no base class; every method is own implementation of an interface member; factory has no base |
| A3 | MIX | P MongoRepository.cs:21-34 | IDataRepository, IQueryRepository, IBoundedQueryRepository, IConditionalWrite/DeleteRepository, IInsertOnlyRepository, ICounterpartQueryRepository, IInstructionExecutor, IDescribesCapabilities, IBulkUpsert, IBulkDelete, ILexicalSearchRepository, IAggregateRepository: all on one type |
| A3 | OWN(48) | P Runtime/MongoBatch.cs:3 | IBatchSet + IConditionalBatchDelete on MongoBatch; ExecutionCapabilities = None (:512) |
| A3 | OWN(37) | P Runtime/MongoFailureClassifier.cs:15 | IDataFailureClassifier |
| A3 | SHARED(DataAdapterHealthContributorBase) | P MongoHealthContributor.cs:9 | health contributor base class |
| A4 | OWN(60) | P Runtime/MongoFeatures.cs:35-47 | DataCaps: Persistency, Query.Linq/ProviderBoundedPaging/Filter/FilterExecution/Lexical/Projection/Aggregate, Write.BulkUpsert/BulkDelete/ConditionalReplace/ConditionalDelete, Retention.TtlIndex, Isolation.Row/Container/DatabaseScoped |
| A4 | OWN(10) | P Runtime/MongoFeatures.cs:11-24 | FilterSupport: 12 scalar ops, 7 collection ops, nestedPaths true, ignoreCase false; FilterExecutionKind.Native (:70) |
| A4 | OWN(3) | P MongoRepository.cs:76 | Write.InsertOnly only when not mapped; Conditional* dropped when mapped (MongoFeatures.cs:66) |
| A4 | OWN(10) | P MongoAdapterFactory.cs:211-223 | Naming: Separator from options, Casing AsIs, PartitionSeparator '#', MaxIdentifierBytes 190 |

## B. Writes
| Q | Code | Where | Note |
|---|---|---|---|
| B1 | OWN(40) | P MongoRepository.cs:500-536 | Native upsert: ReplaceOne IsUpsert (managed) or UpdateOne IsUpsert with $set (mapped); filter = identity AND WriteGuard |
| B2 | OWN(30) | P MongoRepository.cs:167-178 | UpdateOne $setOnInsert upsert; match receipt gives Conflict outcome, no throw; unverifiable receipt throws InvalidOperation |
| B3 | OWN(40) | P MongoRepository.cs:181-190, 548-574 | UpsertMany = one BulkWrite of ReplaceOne/UpdateOne upserts, IsOrdered true, no chunking, not atomic, returns count only |
| B3 | OWN(45) | P MongoRepository.cs:343-384 | Batch Save: one ordered BulkWrite; BatchResult counts only; mutations loaded via GetMany then replaced |
| B4 | OWN(6) | P MongoRepository.cs:192-198 | Delete one: DeleteOne by identity, returns DeletedCount==1; no WriteGuard in filter |
| B4 | OWN(18) | P MongoRepository.cs:200-217 | DeleteMany ids: loops 1000 ids, DeleteMany with $or of identity filters, sums counts |
| B4 | ABSENT | P MongoRepository.cs:21-34 | No delete-by-predicate member besides ConditionalDelete(Many) (guarded by id list) |
| B4 | OWN(6) | P MongoRepository.cs:219-225 | DeleteAll: DeleteMany empty filter; RemoveAll ignores strategy (:227) |
| B5 | OWN(20) | P MongoRepository.cs:278-296 | Native CAS: ReplaceOne with filter identity AND guard AND WriteGuard; returns MatchedCount==1; mapped entities throw |
| B5 | OWN(20) | P MongoRepository.cs:298-340 | ConditionalDelete(Many): DeleteOne/DeleteMany with guard filter; batch DeleteIf folds guard into DeleteOneModel (:378) |
| B6 | ABSENT | P MongoRepository.cs:145,188,382 | Replace/Bulk accept IClientSessionHandle but every caller passes session: null; RequireAtomic throws (:354) |
| B7 | UNSURE | P MongoRepository.cs:152 | Adapter generates none; Insert rejects default Id; mapped provider-generated identity rejected (:506). Who assigns ids not seen in this dir |
| B8 | OWN(3) | P Runtime/MongoSchema.cs:113,144 | Native TTL index via ExpireAfter=TimeSpan.Zero when index.Ttl; no sweeper |

## C. Reads
| Q | Code | Where | Note |
|---|---|---|---|
| C1 | OWN(30) | P MongoRepository.cs:108-139 | Get: Find identity Limit(1). GetMany: 1000-id slices, $or of identity filters, result aligned to input order with nulls |
| C2 | OWN(100) | P Runtime/MongoQueryCompiler.cs:193-266 | Field filter to BsonDocument; unsupported op/node/ClrFilter/IgnoreCase throw NotSupportedException; plan.FilterHandled always true (:72) |
| C3 | OWN(8) | P Runtime/MongoQueryCompiler.cs:232-237 | Eq null = native {path:null} (matches missing); Ne null requires exists and not null; Ne value matches missing; strings case-sensitive regex (:248) |
| C4 | MIX | P Runtime/MongoQueryCompiler.cs:280-347 | Sort pushed down (find or $sort pipeline); all-or-nothing; no _id tie-break unless enveloped (:337); nulls first asc via BSON order |
| C5 | MIX | P Runtime/MongoQueryCompiler.cs:64-65 | Offset Skip/Limit via query.EffectivePageSize/Offset (shared QueryDefinition); no cap in adapter; bounded read uses limit maxCandidates+1 |
| C6 | ABSENT | P MongoRepository.cs:21-34 | No AllStream/QueryStream member; grep "Stream" finds none |
| C7 | OWN(30) | P MongoRepository.cs:487-498 | CountDocuments (find path) or aggregate $count (counterpart); Count always Exact |
| C7 | OWN(60) | P MongoRepository.Aggregates.cs:5-326 | Sum/Avg/Min/Max via $group over filtered pipeline; Exists not a member |
| C8 | OWN(60) | P Runtime/MongoQueryCompiler.cs:83-164 | Native projection document: identity + type field + selected paths + prior (renamed) names; mapping failure returns null (full read) |
| C9 | OWN(60) | P MongoPipeline.cs:5-26 | MongoPipelineBinding: registered read pipeline stages; $out/$merge rejected; executed in MongoSourceIntegration.cs:20 |
| C10 | OWN(263) | P MongoRepository.Lexical.cs:23-80 | $text search with textScore, or regex search with weights when query.Typing set; tie-break _id asc |

## D. Names and text
| Q | Code | Where | Note |
|---|---|---|---|
| D1 | MIX | P MongoRepository.cs:421-424 | Collection name via INamingProvider.ResolveStorage(type, partition) on the factory; mapped container name used verbatim (:419); no case/truncation applied here |
| D2 | MIX | P Runtime/MongoSchema.cs:142,278 | Unique-scoped index name = "{name}_{scopeFields joined _}"; text index "LX_{collection}"; others use declared index.Name |
| D3 | N/A | P Runtime/MongoQueryCompiler.cs:232 | BSON field names are document keys; no quoting function |
| D4 | OWN(15) | P Runtime/MongoQueryCompiler.cs:248-250 | Values are BSON values; only concatenation is Regex.Escape into $regex pattern; lexical regex escapes terms (Lexical.cs:174) |
| D5 | OWN(30) | P Runtime/MongoEntityPlan.cs:197-227 | Field(): dotted path, each segment via JsonNamingPolicy.CamelCase (:339), dynamic (dictionary) segments verbatim; managed fields by StorageName; mapping physical path via MongoValues.Path |
| D6 | OWN(5) | P Runtime/MongoQueryCompiler.cs:365-374 | EnvelopeExpression rewrites "$field" strings in computed expressions to "$__koanRow.field"; Replace of "{{param}}" in pipeline stages (MongoSourceIntegration.cs:81) |

## E. Schema and lifecycle
| Q | Code | Where | Note |
|---|---|---|---|
| E1 | OWN(60) | P Runtime/MongoSchema.cs:74-93 | First use (Collection() calls Ensure, MongoRepository.cs:407) or EnsureCreated; list collections, create if absent; External throws if missing, ReadOnly throws if missing, both skip indexes |
| E2 | OWN(170) | P Runtime/MongoSchema.cs:95-234 | Single/compound/unique/TTL/text indexes via CreateMany; incompatible same-key or same-name index throws; legacy-keyed index warns; never drops |
| E3 | OWN(25) | P Runtime/MongoSchema.cs:186-215 | Equivalent() compares unique, sparse, hidden, partial, collation, TTL, name; mismatch throws InvalidOperationException; text index weights/language compared (:321) |
| E4 | MIX | P MongoHealthContributor.cs:31 | Base DataAdapterHealthContributorBase; ProbeSource calls clients.Ping = {ping:1}; inspector Status maps Timeout/Mongo errors (MongoInspector.cs:15) |
| E5 | OWN(40) | P Runtime/MongoSchema.cs:26-72 | Per-repository LRU of ensured collections, bound 1024 (Constants.cs:12), failure evicts; lexical _lexicalHeld set unbounded (MongoRepository.Lexical.cs:21) |
| E5 | OWN(20) | P Runtime/MongoClientManager.cs:307-344 | Route client cache keyed (connection,database), bound 128 routes; faulted entry removed |
| E6 | OWN(20) | P Runtime/MongoClientManager.cs:374-385 | One MongoClient per route, default driver pooling; no adapter retry policy; disposed with manager |

## F. Cross-cutting
| Q | Code | Where | Note |
|---|---|---|---|
| F1 | MIX | P MongoRepository.cs:416,423 | Reads EntityContext.Current?.Partition for collection name; mapped container rejects a partition |
| F1 | MIX | P MongoRepository.cs:189 | ManagedFieldWriteScope.Current read into WriteGuard filter on writes, conditional ops, lexical search (Lexical.cs:40) |
| F1 | SHARED(DataScopePlan.For) | P Runtime/MongoEntityPlan.cs:43-49 | Scope fields read once per plan; unique indexes and text index lead with them (MongoSchema.cs:133,258); get/query add no scope filter in adapter |
| F2 | MIX | P Runtime/MongoEntityPlan.cs:44-47 | Mapped entity with scope or managed fields throws; managed field paths resolved via ResolvedField.StorageName (:199); soft delete ABSENT here |
| F2 | OWN(10) | P MongoRepository.cs:530-535 | Duplicate-key on write rechecked as cross-scope via guard query, throws InvalidOperation |
| F3 | MIX | P Runtime/MongoEntityPlan.cs:52-79 | System.Text.Json options (CamelCase, ComparableScalarEncoding.Apply, case-insensitive read); document built from JsonTypeInfo by hand (:347-482); native BSON types for dates/decimal/bytes/TimeSpan |
| F3 | OWN(120) | P Runtime/MongoValues.cs:15-183 | JsonNode/JsonElement to BSON and back; Guid as string, enum names, DateOnly/TimeOnly as text, TimeSpan as ticks |
| F4 | OWN(37) | P Runtime/MongoFailureClassifier.cs:15 | DuplicateKey by ServerErrorCategory to UniqueValueConflictException code; bulk gives Unknown outcome; no message-text matching |
| F4 | OWN(5) | P MongoRepository.cs:530 | Also matches error code 11000 (Constants.cs:422) for cross-scope recheck |
| F5 | MIX | P MongoAdapterFactory.cs:181-209 | ResolveRoute via AdapterConnectionResolver.ResolveRoutedConnection/GetSourceSetting + DataSourceRegistry; options configurator reads config keys itself (MongoOptionsConfigurator.cs:10-44) |
| F5 | OWN(45) | P Runtime/MongoClientManager.cs:387-417 | "auto": disabled flag or no coordinator gives mongodb://localhost:27017, else discovery.DiscoverService, fallback localhost; "zen-garden://" prefix required intent, throws if unresolved |
| F5 | OWN(70) | P Discovery/MongoDiscoveryAdapter.cs:15-69 | ServiceDiscoveryAdapterBase subclass: ping validation, env MONGO_URLS/MONGODB_URLS, Aspire keys |
| F6 | MIX | P Initialization/MongoModule.cs:36-59 | Provenance of connection string with sanitizeOverride true; cache/index logs include collection, index names and keys (MongoSchema.cs:177); no credential logged seen |
| F7 | OWN(2) | P Discovery/MongoDiscoveryAdapter.cs:53 | Environment.GetEnvironmentVariable for MONGO_URLS/MONGODB_URLS; no IsDevelopment/IsProduction anywhere (grep) |

## G. What is left
### G1 Store-specific spelling
- Replace/Update upsert and $setOnInsert insert-only receipt logic: P MongoRepository.cs:167-178, 500-536
- Filter AST to $and/$or/$nor/$in/$all/$elemMatch/$size/$regex documents: P Runtime/MongoQueryCompiler.cs:172-266
- Counterpart $lookup pipeline with $__koanRow envelope: P Runtime/MongoQueryCompiler.cs:22-59
- Collection-order $max/$min over $map and enum $switch: P Runtime/MongoEntityPlan.cs:259-326
- BSON type mapping per CLR type: P Runtime/MongoEntityPlan.cs:347-482, Runtime/MongoValues.cs:124-160
- _id rename of the identity member: P Runtime/MongoEntityPlan.cs:109-117, 155-159
- Index model kinds, collation, text weights, TTL, key comparison: P Runtime/MongoSchema.cs:95-383
- $text/textScore search and $regex typing search with $cond/$regexMatch scoring: P MongoRepository.Lexical.cs:49-62, 165-204
- $group aggregate with renamed-member $ifNull chain: P MongoRepository.Aggregates.cs:309-352
- Driver duplicate-key (11000/category) classification: P Runtime/MongoFailureClassifier.cs:20-30
- hello/isWritablePrimary processId proof of distinct deployments: P MongoAdapterFactory.cs:131-142
- __koan_store marker upsert: P MongoAdapterFactory.cs:162-175
- listCollections inspection, view kind, sample via RawBsonDocument: P Runtime/MongoInspector.cs:267-349
- Pipeline binding with $out/$merge ban and {{param}} replace: P MongoPipeline.cs:19-25, Runtime/MongoSourceIntegration.cs:81-105
- ping health and mongodb:// URL parsing for store identity: P Runtime/MongoClientManager.cs:346, MongoAdapterFactory.cs:99

### G2 Logic that reads as generic
- 1000-id slicing for GetMany/DeleteMany/ConditionalDeleteMany: P MongoRepository.cs:122-134, 207-215, 330-338 (~35 lines)
- Insert preconditions (default id, acknowledged) and outcome mapping: P MongoRepository.cs:149-179 (~30)
- Batch option validation (MaxItems, RequireAtomic, IdempotencyKey) and mutation load/apply: P MongoRepository.cs:351-376 (~25)
- Result alignment of GetMany to request order: P MongoRepository.cs:135-138 (~5)
- Mapped-entity rejection guards on conditional/insert ops: P MongoRepository.cs:154,285,304,324 (~12)
- Bounded candidate read (limit+1, exceeded flag): P MongoRepository.cs:258-276 (~18)
- All-or-nothing sort handling and handled-set reporting: P Runtime/MongoQueryCompiler.cs:61-80, 335 (~20)
- LRU memo with lazy-task admission and failure eviction: P Runtime/MongoSchema.cs:20-72 (~50)
- Existing-index equivalence/conflict decision, never-drop policy: P Runtime/MongoSchema.cs:168-226 (~60)
- External/ReadOnly lifecycle gating of create collection/index: P Runtime/MongoSchema.cs:78-89 (~12)
- Route client cache, admission bound, disposal, failure eviction: P Runtime/MongoClientManager.cs:307-372 (~65)
- auto / zen-garden connection resolution: P Runtime/MongoClientManager.cs:387-427 (~40)
- Config key precedence chain in options configurator: P MongoOptionsConfigurator.cs:10-51 (~45)
- Cross-scope duplicate recheck on write: P MongoRepository.cs:576-589 (~15)
- Lexical query tokenising (quotes, negation, words) and offset/limit: P MongoRepository.Lexical.cs:206-262 (~55)
- Aggregate scalar result conversion (enum, Guid, date, TimeSpan, bool): P MongoRepository.Aggregates.cs:354-404 (~50)
- Container listing paging with continuation and provider limit: P Runtime/MongoInspector.cs:267-306 (~40)

### G3 Surprises
- session parameter plumbed through Replace/Bulk but every call passes null; no transaction path: P MongoRepository.cs:145,188,382
- IsCrossScope in the bulk path only inspects ReplaceOneModel, not UpdateOneModel (mapped): P MongoRepository.cs:567
- Delete(id), DeleteMany, DeleteAll do not apply WriteGuard (ConditionalDelete does): P MongoRepository.cs:195,210,222 vs :309
- MongoFeatures.Filters lists Exists in both scalar and collection operator lists: P Runtime/MongoFeatures.cs:11-19
- Count(query) forces CountStrategy.Exact; plan.CountExecution never reports a non-exact kind: P MongoRepository.cs:252, Runtime/MongoQueryCompiler.cs:75
- Constants.StorageStatus/Discovery fields (ManagedDocument, Username, Password, DefaultSourceUsername/Password, WellKnownServiceName, DefaultPort) have no use in this directory: P Infrastructure/Constants.cs:22,32-35,48-53
- MongoProvenanceItems.PagingConsumers feeds EnsureCreatedSupported (name/purpose mismatch): P Infrastructure/ProvenanceItems.cs:275,296
- Legacy index spelling (DATA-0145) and global-unique (DATA-0150) migration code is carried in the schema path: P Runtime/MongoSchema.cs:97-100, 216-224
- MongoPipelineBinding is public and its extension methods live in namespace Koan.Data.Core: P MongoPipeline.cs:29
- RemoveAll ignores RemoveStrategy: P MongoRepository.cs:227
- Replace() Mongo-specific duplicate-key catch uses code 11000 while the classifier uses category: P MongoRepository.cs:530 vs Runtime/MongoFailureClassifier.cs:20
