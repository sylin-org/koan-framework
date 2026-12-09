CouchDb | src/Connectors/Data/CouchDb | 1878 .cs lines (15 files, bin and obj excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 `CouchDbRepository<TEntity,TKey>` | OWN(669) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:25 | Class 25-693, no base class; seven interfaces (26-32) |
| A1 nested `Batch` | OWN(182) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:511 | Implements `IBatchSet`; no base class |
| A1 `CouchDbClient` | OWN(207) | src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:14 | IDisposable; no base class; HTTP driver |
| A1 `CouchDbEntityPlan<TEntity,TKey>` | OWN(183) | src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:25 | No base class or interface; document serialization |
| A1 `CouchDbQueryCompiler<TEntity,TKey>` | OWN(164) | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:16 | No base class; Filter tree to Mango selector |
| A1 `CouchDbAdapterFactory` | OWN(121) | src/Connectors/Data/CouchDb/CouchDbAdapterFactory.cs:24 | Sealed; implements IDataAdapterFactory and IDataAdapterSetup |
| A2 repository and factory base and overrides | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:25 | Neither type has a base class, so nothing is overridden |
| A3 capability interfaces | SHARED(IDataRepository, IQueryRepository, IConditionalWriteRepository, IInstructionExecutor, IBulkUpsert, IBulkDelete, IDescribesCapabilities) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:26 | All on the repository (26-32). Factory: IDataAdapterFactory, IDataAdapterSetup. Health, discovery, configurator: shared bases |
| A4 declared capabilities | OWN(62) | src/Connectors/Data/CouchDb/Runtime/CouchDbFeatures.cs:18 | Eleven `DataCaps` (18-31); `MangoFilterSupport` (33-48, IgnoreCase false); Describe (55-61). No Supports property |
| B1 save one | OWN(28) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:289 | Read then write: GET for `_rev` (296), then PUT with `_rev` (306). No native upsert |
| B2 insert-only and duplicate key | OWN(8) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:308 | Create with no known rev: 409 rethrown by name (314), or InvalidOperationException under a write scope (312-313) |
| B3 save many | OWN(44) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:318 | One keyed read (322), one `_bulk_docs` POST, no chunking. Per-document commit. Conflicts retried singly (348-353); other errors throw (357) |
| B4 delete one | OWN(13) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:116 | GET for rev (122), scope check (124), DELETE with `?rev=` (client 118). Missing returns false |
| B4 delete many by id | OWN(26) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:130 | Keyed read (139), tombstones in one `_bulk_docs` (153). Missing rows skipped (143); ok rows counted (154) |
| B4 delete by predicate | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:25 | No predicate delete member on the repository |
| B4 delete all | OWN(16) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:157 | `AllRevisions` read (162), tombstones via `_bulk_docs` (170). `RemoveAll` fast path reuses it (181) |
| B5 conditional write | MIX | src/Connectors/Data/CouchDb/CouchDbRepository.cs:234 | SHARED(InMemoryFilterEvaluator.CompileConditional) at 241. Own: read, in-memory guard, PUT with `_rev`, one retry on 409 (247, 260) |
| B6 transaction or unit of work | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:533 | `RequireAtomic` throws (533-535); `_bulk_docs` commits per document (client 160). No session carried |
| B7 key generation | OWN(8) | src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:144 | Caller supplies the key; adapter generates none. Empty key rejected (148-149). Guid as "D", others invariant (212-219) |
| B8 expiry or TTL | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:25 | No TTL or expiry code in the directory |
| C1 get by id | OWN(7) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:65 | GET `/{db}/{id}` (client 92-93); 404 returns null (client 94). No document cache |
| C1 get many by ids | OWN(22) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:73 | One `_all_docs?include_docs=true` POST with all keys (client 131-133). No chunking; results matched by id (82-93) |
| C2 filter translation | OWN(98) | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:29 | Visit and Field (29-126). Undeclared operator throws (81-83, 121-123); unknown node throws (39-40). FilterHandled always true with a filter (repository 213) |
| C3 filter meaning | OWN(39) | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:88 | Eq null gives `$eq: null` (93). Ne null gives `$ne` and `$exists` true (100-101). Case-sensitive regex (CouchDbFeatures.cs:48). Missing-field `$ne` semantics not established |
| C4 sort | OWN(22) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:478 | Only a single `_id` sort pushes down (491-494); any other key leaves all sorts unhandled (497). Nulls: N/A for `_id` |
| C5 paging | MIX | src/Connectors/Data/CouchDb/CouchDbRepository.cs:195 | SHARED(QueryDefinition.EffectivePageSize, QueryDefinition.EffectiveOffset) at 205-206. Own: limit and skip pushed only when sort is handled (195). Defaults and maximum not read |
| C6 streaming | UNSURE | src/Connectors/Data/CouchDb/CouchDbRepository.cs:25 | No stream member on the repository. CouchDbFeatures.cs:12 says streams are not announced. Rejection site is outside this directory and was not read |
| C7 count, exists, aggregates | OWN(10) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:221 | Count is a Mango find with no limit; every match is materialized (231-232). No exists member in this class; no aggregates |
| C8 projection | OWN(1) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:232 | Projection only for count: empty `fields` (232). Query passes null (207), so entity reads are whole documents |
| C9 raw query escape hatch | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:270 | `Execute` accepts only EnsureCreated and Clear (275-279). No raw query member |
| C10 text or lexical search | ABSENT | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:117 | `Contains` lowers to `$regex` (119), not a text index. No `_search` call in the directory |
| D1 storage name | MIX | src/Connectors/Data/CouchDb/CouchDbRepository.cs:425 | SHARED(AdapterNaming.GetOrCompute) at 429. Own `DatabaseFor` (433-460): prefix, collection, 6-byte SHA-256 suffix, lowercased, 48/60/115 caps |
| D2 secondary names | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:481 | No index, sequence or alias is built; sort comment says no Mango index is created |
| D3 identifier escaping | OWN(1) | src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:197 | `Uri.EscapeDataString` on database, id and the `rev` query value (118) |
| D4 values in query text | OWN(3) | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:22 | Values travel as JSON nodes (22-27). Only text concatenation: regex operand `"^" +` (117), after Regex.Escape |
| D5 field or JSON path | MIX | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:141 | SHARED(FieldPathResolver.Resolve) at 55. Own `FieldName` (141-148): managed fields to `koan.<name>`, others camelCase dotted |
| D6 string surgery on query text | OWN(2) | src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:139 | Two Replace calls fold `\%` and `\_` back. Regex.Escape does not escape those, so they match nothing (see G3) |
| E1 container provisioning | MIX | src/Connectors/Data/CouchDb/CouchDbRepository.cs:381 | SHARED(DataSourceReadinessCoordinator.Provision, .ValidateShape) at 391, 397. Own `Provision` (406-411): exists check, then create (409-410). Runs on first use per container (385-402) |
| E2 index creation | ABSENT | src/Connectors/Data/CouchDb/CouchDbRepository.cs:406 | Provisioning creates only the database. No Mango index is built (481-482) |
| E3 validation of existing container | OWN(4) | src/Connectors/Data/CouchDb/CouchDbRepository.cs:413 | Validate returns a completed task (416). Shape check is database existence, and only the provision path checks it (409) |
| E4 readiness and health | MIX | src/Connectors/Data/CouchDb/CouchDbHealthContributor.cs:26 | SHARED(DataAdapterHealthContributorBase) base (9-19). Own `ProbeSource` (26-31) calls `Ping`, a GET of `_up` (CouchDbClient.cs:62) |
| E5 caches and memos | OWN(24) | src/Connectors/Data/CouchDb/Runtime/CouchDbClientManager.cs:19 | Client map keyed by endpoint, bounded at 8 (24, 40-42), released on dispose (49-56). Repository `_validatedContainers` (repository 43) grows per container, never cleared (402) |
| E6 client lifetime, pooling, retry | OWN(10) | src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:25 | One SocketsHttpHandler per client, 64 connections per server (28), 30 s timeout (30). No retry policy: ABSENT. Probe builds and disposes its own client (factory 49-52) |
| F1 scoping | MIX | src/Connectors/Data/CouchDb/CouchDbRepository.cs:429 | SHARED(AdapterNaming.GetOrCompute) composes the ambient partition (comment 427-428). Own: write guard on `ManagedFieldWriteScope.Current` (EntityPlan 165, 163-184) and `DemandScope` (repository 363-367). Read scope arrives in the query (repository 192) |
| F2 managed fields, soft delete, classification | OWN(19) | src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:101 | Underscore members hoisted under `koan` on write (101-119), unwrapped on read (131-139). Managed names at `koan.<name>` (73-75). Hard delete only (repository 116-128). No classification handling |
| F3 serialization | MIX | src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:40 | SHARED(ComparableScalarEncoding.Apply, EntityJsonSerialization.Materialize at 140). Own options (40-48): camelCase, case-insensitive read. No own converters. Client JsonOptions (client 17-20) |
| F4 failure mapping | OWN(13) | src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:205 | `Error` parses CouchDB `error` and `reason` into CouchDbException (223-230), an InvalidOperationException. Conflict matched by status 409 or error code (repository 501-502), not text. Transport errors pass through |
| F5 options, connection, discovery, auto | MIX | src/Connectors/Data/CouchDb/CouchDbOptionsConfigurator.cs:24 | SHARED(AdapterOptionsConfigurator, AdapterConnectionResolver.ResolveRoutedConnection at factory 97-98, IServiceDiscoveryCoordinator). Own config (24-45) and Discover (50-71). `auto` rejected at route (factory 99-101) and normalized only in client (client 54) |
| F6 logs, facts, secrets | OWN(14) | src/Connectors/Data/CouchDb/CouchDbOptionsConfigurator.cs:68 | Discovery fallback logs exception type only. Store error and reason text reach exception messages (client 223-224). Discovery logs `baseUrl` (discovery 35); whether it can carry user-info is not established |
| F7 direct environment reads | MIX | src/Connectors/Data/CouchDb/CouchDbOptionsConfigurator.cs:39 | SHARED(KoanEnv.OrchestrationMode) at 59. Own: `COUCHDB_USER` (39) and `COUCHDB_PASSWORD` (43) env reads. No IsDevelopment or IsProduction read |

G1. Store-specific spelling (12 of at most 15)
- Mango operators `$and $or $not $eq $ne $in $nin $exists $regex $all $size`: src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:29-126.
- Keyed batch read as POST `_all_docs?include_docs=true`: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:131-133.
- `_bulk_docs` tombstones with `_deleted: true`: src/Connectors/Data/CouchDb/CouchDbRepository.cs:145-150, 164-169.
- Mango `_find` body with selector, sort, limit, skip, fields: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:177-183.
- Sort on `_id` as "asc" or "desc": src/Connectors/Data/CouchDb/CouchDbRepository.cs:493.
- Reserved `_id` and `_rev` names: src/Connectors/Data/CouchDb/Infrastructure/Constants.cs:28-32.
- `koan` subdocument for underscore members: src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:73, 101-119.
- Basic auth header: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:31-33.
- Readiness GET `_up`: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:62.
- Database PUT, with 412 accepted as already existing: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:76-77.
- Revision-bearing DELETE query `?rev=`: src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:118.
- Container metadata (image, port, `/_up` health): src/Connectors/Data/CouchDb/CouchDbAdapterFactory.cs:16-23.
- Default port 5984 for couchdb URIs: src/Connectors/Data/CouchDb/CouchDbEndpoint.cs:19.
- Default admin/password credentials: src/Connectors/Data/CouchDb/Infrastructure/Constants.cs:19-20.

G2. Generic logic (largest first)
- Batch.Save: fetch, mutate, classify, bulk write, delete outcomes. src/Connectors/Data/CouchDb/CouchDbRepository.cs:526-691, about 166 lines.
- Filter tree walk and operator switch. src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:29-126, about 98 lines.
- Entity serialize, hoist, read, guard. src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:78-184, about 64 to 107 lines (guard included).
- Discovery fallback and credential defaults. src/Connectors/Data/CouchDb/CouchDbOptionsConfigurator.cs:24-71, about 48 lines.
- Bulk write outcome loop with conflict fallback. src/Connectors/Data/CouchDb/CouchDbRepository.cs:318-361, about 44 lines.
- Readiness, provision and container memo. src/Connectors/Data/CouchDb/CouchDbRepository.cs:374-417, about 44 lines.
- Database name derivation: sanitize, hash, truncate. src/Connectors/Data/CouchDb/CouchDbRepository.cs:433-476, about 44 lines.
- Route resolution and credential layering. src/Connectors/Data/CouchDb/CouchDbAdapterFactory.cs:88-129, about 42 lines.
- Read then write with retry; conditional replace loop. src/Connectors/Data/CouchDb/CouchDbRepository.cs:289-316 and 234-266, about 28 and 33 lines.
- Sort identity rule. src/Connectors/Data/CouchDb/CouchDbRepository.cs:478-499, about 22 lines.
- Keyed batch read and result matching. src/Connectors/Data/CouchDb/CouchDbRepository.cs:73-94, about 22 lines.
- Connection string parse. src/Connectors/Data/CouchDb/CouchDbEndpoint.cs:11-28, about 18 lines.
- Status-to-exception translation. src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:205-217, about 13 lines.

G3. Surprises
- `_hasManaged` is assigned at src/Connectors/Data/CouchDb/Runtime/CouchDbEntityPlan.cs:37 and never read (declared 53). Dead field.
- `ListDatabases` (src/Connectors/Data/CouchDb/Runtime/CouchDbClient.cs:81-86) has no caller in this directory.
- `Regex.Escape` does not escape `%` or `_`, so the two Replace calls at src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:139 match nothing.
- Empty OR lowers to `_id > null AND _id < null` (src/Connectors/Data/CouchDb/Runtime/CouchDbQueryCompiler.cs:44-49). The sentinel relies on CouchDB null collation, which the comment does not state.
- Missing mutation target throws (src/Connectors/Data/CouchDb/CouchDbRepository.cs:553-556); missing delete target reports Missing (661, 677).
- `_validatedContainers` is never cleared (src/Connectors/Data/CouchDb/CouchDbRepository.cs:43, 402).
- No TODO or HACK in the files read.

UNSURE rows: 1 (C6). C3 and F6 each carry one unestablished sub-point in their note.
