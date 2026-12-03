Cockroach (relational) | src/Connectors/Data/Cockroach | 671 .cs lines across 10 files (bin/obj excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 CockroachAdapterFactory | OWN(241) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:29 | 241 lines; no base class; implements six interfaces (29-35). |
| A1 CockroachInspector | OWN(139) | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:7 | 139 lines; no base class; implements IDataSourceInspectorAdapter. |
| A2 repository | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Repository is constructed here, not declared; base class and overrides are in the shared layer, not read. |
| A2 factory | OWN(241) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:29 | Factory has no base class and overrides no members; only interface members. |
| A3 | OWN(~200) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:29 | Factory: six interfaces. ConnectionFactory and Inspector: one each. Other types subclass shared bases. |
| A4 | OWN(~40) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:64 | Sources: RegisteredRecords and RegisteredScalar; four inspection flags; enforcesReadLanes true. Naming: AsIs, MaxIdentifierBytes 63. |
| B1 | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Upsert is delegated to the constructed repository; no save code in the directory. SupportsXmax=false (125). |
| B2 | UNSURE | src/Connectors/Data/Cockroach/Initialization/CockroachModule.cs:32 | Not in adapter. PostgresFailureClassifier is shared and was not read; duplicate-key behaviour unknown. |
| B3 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Chunk size, atomicity and per-item outcome are not set here; shared repository not read. |
| B4 | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | All delete variants are delegated; no delete code in the directory. |
| B5 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | No ReplaceIf, DeleteIf or version-fence code in the directory; shared repository not read. |
| B6 | MIX | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:37 | SHARED(RelationalTransactionHub) plus OWN(~51) driver at 182-232. Session passed to repository (126); held transactions throw (228). |
| B7 | UNSURE | src/Connectors/Data/Cockroach/Initialization/CockroachModule.cs:40 | No key generation in the directory. Module note claims provider-native identity ordering; not verified. |
| B8 | ABSENT | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:104 | No expiry or TTL code in any of the 10 files. |
| C1 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Get by id is delegated; id-set chunking is not in the directory. |
| C2 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Predicate translation is not in the directory; fallback behaviour unknown. |
| C3 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Null and case semantics are not set in the adapter; shared repository not read. |
| C4 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:25 | Entity sort not in adapter. ORDER BY at 25 covers container listing only. |
| C5 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:26 | Entity paging not in adapter. LIMIT/OFFSET at 26 covers container listing only. |
| C6 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:73 | Source Sample streams via RelationalNeutralReader.Open (83). Entity AllStream and QueryStream not in directory. |
| C7 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:52 | Entity count, exists and aggregates not in adapter. ExecuteScalar at 52 is a table-kind lookup only. |
| C8 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:64 | Entity projection not in adapter. SELECT * LIMIT 0 at 64 serves source shape only. |
| C9 | SHARED(RelationalSourceIntegration) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:74 | Read lanes via sql capability (68); read-only transaction begun (77-93). Raw query path is shared. |
| C10 | ABSENT | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:104 | No search or full-text code in any file; capability not declared. |
| D1 | SHARED(IStorageNameResolver) | src/Connectors/Data/Cockroach/Initialization/CockroachModule.cs:27 | Name resolved by the registered shared resolver. Adapter passes NamingStyle and Separator (118-119) unchanged. |
| D2 | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:114 | Index naming delegated; only flag set here is IndexNamesAreSchemaWide=false. |
| D3 | OWN(3) | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:133 | Double-quote identifier escaping; used by Describe and Sample only. |
| D4 | OWN(~6) | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:81 | Values bound as parameters (28-29, 50-51, 82). Only identifiers are interpolated, through Quote. |
| D5 | UNSURE | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:64 | No JSON or nested-field path code in the directory; nested-field mapping in the shared repository not read. |
| D6 | ABSENT | src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:133 | Only Replace calls are identifier escape (133) and search-path whitespace strip (CockroachAdapterFactory.cs:192). Neither touches query text. |
| E1 | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:120 | DdlPolicy (default AutoCreate, CockroachOptions.cs:16) and AllowProductionDdl passed to shared repository; steps not read. |
| E2 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | Index kinds and failure handling are not set in the adapter; shared repository not read. |
| E3 | SHARED(NpgsqlRepository) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:121 | SchemaMatching passed to repository; default Relaxed (CockroachOptions.cs:17). Validation logic not read. |
| E4 | MIX | src/Connectors/Data/Cockroach/CockroachHealthContributor.cs:26 | SHARED(DataAdapterHealthContributorBase) plus OWN(8). ProbeSource opens a connection and runs SELECT 1 (28-32). |
| E5 | SHARED(RelationalTransactionHub) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:37 | Only held state is the transaction hub. Route is resolved per call (139-163); no memo found. |
| E6 | OWN(~20) | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:206 | Dedicated atomic connections set Pooling=false. Other connections are new per call. No retry code in directory. |
| F1 | MIX | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:145 | SHARED(AdapterConnectionResolver) plus OWN(~20). Reads IConfiguration and DataSourceRegistry per call; defaults source (144). No tenant or partition read. |
| F2 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | No managed-field, soft-delete or classification code in the directory; repository path not read. |
| F3 | UNSURE | src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:111 | No serializer or converter in the directory; location of entity serialization not established. |
| F4 | MIX | src/Connectors/Data/Cockroach/Initialization/CockroachModule.cs:32 | SHARED(PostgresFailureClassifier) plus OWN(2). Discovery matches SQLSTATE 3D000 (CockroachDiscoveryAdapter.cs:60), not message text. |
| F5 | MIX | src/Connectors/Data/Cockroach/CockroachOptionsConfigurator.cs:25 | SHARED(AdapterOptionsConfigurator, ServiceDiscoveryAdapterBase) plus OWN(~60). auto falls back at 40, 52, 57; Probe rejects auto (CockroachAdapterFactory.cs:55-56). |
| F6 | OWN(5) | src/Connectors/Data/Cockroach/Initialization/CockroachModule.cs:39 | Report writes version and one note. Discovery warning logs exception type name only (CockroachOptionsConfigurator.cs:56). |
| F7 | OWN(1) | src/Connectors/Data/Cockroach/CockroachOptionsConfigurator.cs:47 | Reads KoanEnv.OrchestrationMode for discovery. No IsDevelopment, IsProduction or environment-variable reads. |

## G. What is left

### G1. Store-specific spelling

- SQL probes `SELECT 1`: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:59; src/Connectors/Data/Cockroach/CockroachHealthContributor.cs:31; src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:57.
- information_schema queries excluding crdb_internal: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:21-27 and 47-49.
- `SET TRANSACTION READ ONLY` on read lanes: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:84.
- SQLSTATE 3D000 treated as healthy: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:60-65.
- cockroach:// URI parsing, default port 26257: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:72-78.
- SslMode.Disable for URI form: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:79.
- Default user `root` and database `Koan`: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:31-36.
- Container image cockroachdb/cockroach v26.2.3 and data volume: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:23-25.
- Identifier byte limit 63: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:175.
- Double-quote identifier escaping: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:133.
- Pooling disabled on dedicated connections: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:206.
- Held transactions unsupported (NotSupportedException): src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:228.
- Capability `protocol=postgres` and cockroach URI patterns: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:24-28.
- Provider and alias names `cockroach` and `cockroachdb`: src/Connectors/Data/Cockroach/Infrastructure/Constants.cs:5-6.
- Configuration keys under `Koan:Data:Cockroach`: src/Connectors/Data/Cockroach/Infrastructure/Constants.cs:12-17.

### G2. Logic that reads as generic

- Route resolution from configuration, registry and plan, about 25 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:139-163.
- Read-lane dictionary construction, about 7 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:149-155.
- Atomic transaction driver (unit key, dedicated connection, timeout), about 50 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:182-232.
- Read-only transaction with dispose-on-failure, about 17 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:77-93.
- Connection-string normalisation with parameter overlay and config fallback, about 20 lines: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:26-46.
- URI to Npgsql builder, about 18 lines: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:69-86.
- Discovery health validation, about 20 lines: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:48-67.
- Discover-or-auto configuration fallback, about 22 lines: src/Connectors/Data/Cockroach/CockroachOptionsConfigurator.cs:38-59.
- Container paging with lookahead and string continuation, about 28 lines: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:13-40.
- Container descriptor trait and operation mapping, about 21 lines: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:86-106.
- Source Resolve with schema default, about 15 lines: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:42-56.
- Open-or-dispose connection helper, about 14 lines: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:116-129.
- Source reference validation, about 7 lines: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:108-114.
- Naming capability declaration, about 13 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:165-177.
- Probe with auto rejection, about 12 lines: src/Connectors/Data/Cockroach/CockroachAdapterFactory.cs:51-62.

### G3. Surprises

- Sample opens the connection and command with no dispose guard; ownership passes to RelationalNeutralReader.Open: src/Connectors/Data/Cockroach/Runtime/CockroachInspector.cs:80-83.
- CockroachOptions.Readiness is set but not read anywhere in this directory: src/Connectors/Data/Cockroach/CockroachOptions.cs:19.
- Comment explains a SchemaMatchingMode spelling workaround because section binding reads the property name: src/Connectors/Data/Cockroach/Infrastructure/Constants.cs:19-20.
- Comment says the documented spelling wins when both are set: src/Connectors/Data/Cockroach/CockroachOptionsConfigurator.cs:31-32.
- Try-block body in discovery is not indented; formatting only: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:55-58.
- Comment asserts managed lifecycle creates the database before schema DDL; not verified in this directory: src/Connectors/Data/Cockroach/Discovery/CockroachDiscoveryAdapter.cs:62-64.
- No TODO or HACK markers in any of the 10 files.

## Confidence

- UNSURE rows: 16 (B2, B3, B5, B7, C1, C2, C3, C4, C5, C6, C7, C8, D5, E2, F2, F3).
- Read: all 10 `.cs` files under the adapter directory. No other adapter or shared layer read.
