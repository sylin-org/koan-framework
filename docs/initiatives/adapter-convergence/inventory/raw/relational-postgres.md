Postgres | src/Connectors/Data/Postgres | 758 .cs lines (bin and obj excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(279) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:33 | PostgresAdapterFactory, lines 33-311; base object; implements seven interfaces (A3). No other type exceeds 100 lines; largest other is PostgresDiscoveryAdapter, 78. |
| A1 | OWN(142) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:7 | PostgresInspector, lines 7-148; base object; implements IDataSourceInspectorAdapter and IDataSourceStatusInspector. |
| A2 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Repository built here with NpgsqlRepositoryOptions. Defined in src/Koan.Data.Relational.Npgsql; base class not read. |
| A2 | N/A | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:33 | Factory has no base class and overrides nothing; implements interface members only. |
| A2 | SHARED(ServiceDiscoveryAdapterBase) | src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:11 | Overrides ServiceName (:15), Aliases (:16), GetFactoryType (:18), ReadExplicitConfiguration (:20), ApplyConnectionParameters (:25), ValidateServiceHealth (:48). |
| A3 | OWN(279) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:34 | IDataAdapterFactory, IDataSourceIntegrationFactory, IDataAdapterSetup, IAtomicCommitProvider, IHeldTransactionProvider, IDisposable, IAsyncDisposable. |
| A3 | OWN(142) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:8 | IDataSourceInspectorAdapter, IDataSourceStatusInspector. |
| A3 | OWN(8) | src/Connectors/Data/Postgres/PostgresConnectionFactory.cs:7 | IDataProviderConnectionFactory. |
| A3 | SHARED(DataAdapterHealthContributorBase) | src/Connectors/Data/Postgres/PostgresHealthContributor.cs:9 | Health contributor base; registered as IHealthContributor at PostgresModule.cs:31. |
| A3 | SHARED(IAdapterOptions) | src/Connectors/Data/Postgres/PostgresOptions.cs:9 | PostgresOptions implements IAdapterOptions from Koan.Core.Adapters; interface not read. |
| A3 | SHARED(AdapterOptionsConfigurator) | src/Connectors/Data/Postgres/PostgresOptionsConfigurator.cs:13 | Subclass; base defined in src/Koan.Data.Core/Adapters/Configuration. |
| A4 | SHARED(NpgsqlFeatures.Declare) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:48 | Called with lexical: true and heldTransaction: true. |
| A4 | OWN(4) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:133 | SupportsLexicalIndex, SupportsHeldTransaction and SupportsXmax all set to true on NpgsqlRepositoryOptions. |
| A4 | OWN(6) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:69 | DescribeSource: RegisteredRecords and RegisteredScalar; ListContainers, ResolveAddress, DescribeContainer, SampleRecords; lane sql; enforcesReadLanes true. |
| A4 | OWN(3) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:11 | Capabilities: ListContainers, ResolveAddress, DescribeContainer, SampleRecords. |
| A4 | OWN(12) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:114 | Descriptor: Records; Virtual and ReadOnly for views, else Physical; Write operation unless view. |
| A4 | OWN(13) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:219 | StorageNamingCapability: Casing AsIs; PartitionSeparator '#'; GUID format N, lowercase; MaxIdentifierBytes 63. |
| B1 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Adapter only constructs the repository. Upsert or read-then-write is in shared code, not read. |
| B2 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Duplicate-key result is not decided in this directory. |
| B3 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | No batch or chunk setting here; PostgresOptions has none. |
| B4 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Delete variants are not in this directory. |
| B5 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:135 | Version fence declared by SupportsXmax = true; compare-and-set mechanism in shared code. |
| B6 | MIX | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:102 | Shared RelationalTransactionHub (:42); own PostgresTransactionDriver, 75 lines (:236-310). Session passed to repository at :136. |
| B7 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:116 | Searched directory for key generation; none. TKey is generic and passed through. Generator not established. |
| B8 | N/A | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:33 | Postgres has no native row TTL; no expiry code in directory. |
| C1 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Get by id and many-by-ids chunking are not in this directory. |
| C2 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Predicate translation and fallback are not in this directory; adapter has no filter code. |
| C3 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Null and case semantics are not in this directory. |
| C4 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Sort, tie-break and null order are not in this directory. |
| C5 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Entity paging not in this directory. Own container listing uses LIMIT and OFFSET (Runtime/PostgresInspector.cs:52-76). |
| C6 | SHARED(RelationalNeutralReader.Open) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:104 | Source sample streams through the reader. Entity AllStream and QueryStream are not in this directory. |
| C7 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Count, exists and aggregates are not in this directory. |
| C8 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | Entity projection not in this directory. Describe reads SELECT * LIMIT 0 for shape only (PostgresInspector.cs:98). |
| C9 | MIX | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:79 | Shared RelationalSourceIntegration; own read-only transaction hook, 17 lines (:82-98). Inspector exposes Native (PostgresInspector.cs:15). |
| C10 | SHARED(NpgsqlRepository) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:133 | Adapter declares lexical support (:133, :48); search implementation not in this directory. |
| D1 | MIX | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:219 | Own capability values, lines 219-231. Name computed by shared DefaultStorageNameResolver (PostgresModule.cs:27). Default NamingStyle HashedNamespace (PostgresOptions.cs:14). |
| D2 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:227 | Searched for index, sequence and constraint names; none found. Only PartitionSeparator '#' appears. |
| D3 | OWN(3) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:142 | Quoted() wraps in double quotes and doubles embedded quotes. Repository quoting is in shared code, not read. |
| D4 | OWN(5) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:290 | Values are parameters (PostgresInspector.cs:64-66, 87-88, 110). Concatenated: quoted identifiers (PostgresInspector.cs:98, 109) and integer lock timeout in SET LOCAL (:290). |
| D5 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | No JSON path or dictionary-key path code in this directory. Path building not established. |
| D6 | OWN(1) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:144 | Only string surgery on query text: identifier quote doubling. Replace at PostgresAdapterFactory.cs:146 and :246 acts on search path, not query text. |
| E1 | MIX | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:181 | Own ReadStoreMarker, 11 lines. Shared RelationalDdlGate.MayCreate and NpgsqlStoreMarker.Read (:188-190). Table creation not in this directory. |
| E2 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:133 | No index DDL in directory; only the SupportsLexicalIndex flag. Creation and failure behaviour not established. |
| E3 | MIX | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:78 | Own existence lookup in information_schema (:78-92). Schema matching is shared; SchemaMatching passed at PostgresAdapterFactory.cs:130. |
| E4 | MIX | src/Connectors/Data/Postgres/PostgresHealthContributor.cs:26 | Shared DataAdapterHealthContributorBase; own ProbeSource, 8 lines (:26-33). Own Status() readiness mapping, 34 lines (PostgresInspector.cs:17-50). |
| E5 | ABSENT | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:42 | No adapter cache. Factory holds one RelationalTransactionHub; its state is in shared code. |
| E6 | OWN(6) | src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:135 | New connection per call, disposed on failure; no retry. Held connections use Pooling = false (PostgresAdapterFactory.cs:260). |
| F1 | OWN(25) | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:193 | Reads IConfiguration, DataSourceRegistry and options; default source "Default" (Infrastructure/Constants.cs:6). SearchPath applied as schema (:126). No tenant or partition read here. |
| F2 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:135 | No managed-field, soft-delete or classification code here. SupportsXmax set at :135; meaning not established. |
| F3 | UNSURE | src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:121 | No serializer or converter in this directory. Serializer and its options owner not established. |
| F4 | SHARED(PostgresFailureClassifier) | src/Connectors/Data/Postgres/PostgresModule.cs:33 | Registered here; defined in src/Koan.Data.Relational.Npgsql. Own status mapping by exception type (PostgresInspector.cs:28-49). SQLSTATE 3D000 check at PostgresDiscoveryAdapter.cs:60. |
| F5 | MIX | src/Connectors/Data/Postgres/PostgresOptionsConfigurator.cs:25 | Shared AdapterOptionsConfigurator; own ConfigureProviderSpecific and Discover, 34 lines (:25-59). Discover returns "auto" when no discovery service or on failure (:40, :52). |
| F6 | OWN(4) | src/Connectors/Data/Postgres/PostgresOptionsConfigurator.cs:56 | Discovery fallback logs exception type name only. PostgresDiscoveryAdapter.cs:43 passes raw baseUrl to shared reporter; its output not read. |
| F7 | ABSENT | src/Connectors/Data/Postgres/PostgresOptionsConfigurator.cs:47 | No direct environment reads found. KoanEnv.OrchestrationMode read at :47 is a framework accessor. |

G. What is left

G1. Store-specific spelling
- Npgsql types and SELECT 1 probe: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:62-65; src/Connectors/Data/Postgres/PostgresHealthContributor.cs:29-32
- SET TRANSACTION READ ONLY on read lanes: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:89
- Advisory transaction lock with SET LOCAL lock_timeout: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:290
- SHA-256 first eight bytes as advisory lock key: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:305-308
- information_schema.tables queries: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:57-63, 85-86
- LIMIT and OFFSET paging: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:62
- Double-quote identifier escaping: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:144
- SQLSTATE 3D000 treated as healthy: src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:60
- postgres:// URI parsed to NpgsqlConnectionStringBuilder, default port 5432: src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:69-81
- Default database Koan, user and password postgres: src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:30-38
- Container image, env, ports and volumes declaration: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:24-32
- Identifier length limit 63 bytes: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:229
- Default search path public: src/Connectors/Data/Postgres/Infrastructure/Constants.cs:7
- Pooling disabled for held connections: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:260
- Reserved store marker table __koan_store: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:177

G2. Generic logic
- Held transaction driver with lock wait and timeout, 75 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:236-310
- Provider connection resolution order (config, ConnectionStrings, discovery, auto), 34 lines: src/Connectors/Data/Postgres/PostgresOptionsConfigurator.cs:25-59
- Route resolution (connection, search path, read lanes), 25 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:193-217
- Store identity from server, port, database and schema, 17 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:143-159
- Read-only transaction wrapper per lane, 17 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:82-98
- Exception-to-state status mapping, 34 lines: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:17-50
- Container paging with take+1 lookahead, 25 lines: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:52-76
- Continuation parsing, 3 lines: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:145-147
- Probe rejects auto connection string, 6 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:56-61
- Discovery URI normalisation with fallback to base URL, 22 lines: src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:25-46
- Discovery health accepts a missing database, 20 lines: src/Connectors/Data/Postgres/Discovery/PostgresDiscoveryAdapter.cs:48-67
- Store marker creation delegated to DDL gate, 11 lines: src/Connectors/Data/Postgres/PostgresAdapterFactory.cs:181-191
- Container existence lookup, 15 lines: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:78-92
- Connection open with dispose on failure, 6 lines: src/Connectors/Data/Postgres/Runtime/PostgresInspector.cs:135-140

G3. Surprises
- PostgresInspector.cs:108 opens the connection with no guard around command setup at :109-111.
- PostgresDiscoveryAdapter.cs:53-59 body indentation differs from the surrounding try block.
- Alias list "postgresql", "npgsql" is written twice: PostgresDiscoveryAdapter.cs:16 and PostgresAdapterFactory.cs:45.
- PostgresAdapterFactory.cs:135 sets SupportsXmax = true; no xmax code exists in this directory.
- PostgresOptions.cs:19 Readiness option; not read in this directory.
- PostgresOptionsConfigurator.cs:31-35 comment states the SchemaMatchingMode spelling wins over section binding.
- No TODO or HACK comments in the .cs files of this directory.
