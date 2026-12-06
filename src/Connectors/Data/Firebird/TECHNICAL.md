# Firebird adapter — provider contract and operations

Technical reference for maintainers. Status: **supported** (`firebird-data-provider`); conformance proven against
`firebirdsql/firebird:5.0.4` with `FirebirdSql.Data.FirebirdClient` 10.3.4, .NET 10, Windows host. The adapter rides
`Koan.Data.Relational` (`RelationalStore`, mapping compilation, filter spelling, schema orchestration,
`RelationalTransactionManager`, `RelationalReadOnlySession`, `AdoCommands`/`SqlParameters`) and owns only Firebird
translation, connection management (`FirebirdConnector`), set packing (`FirebirdSetParameter`), and `RDB$` DDL.

## Verified provider facts (probe log)

| Fact | Value |
|---|---|
| Wire auth | Srp plugin required on the client; server default is Srp256-only -> set `AuthServer="Srp256, Srp"` |
| Wire encryption | FirebirdClient cannot do `Required` -> `WireCrypt=Enabled` |
| Admin password env | `FIREBIRD_ROOT_PASSWORD` (image ignores `ISC_PASSWORD`) |
| Config env | `FIREBIRD_CONF_<Key>` with the conf file's exact casing |
| Identifiers | double-quoted, case-exact, 63-byte cap; dots legal inside quotes |
| Upsert | `UPDATE OR INSERT INTO ... VALUES ... MATCHING (id)` + optional `RETURNING col` (singleton) |
| Paging | `OFFSET n ROWS FETCH NEXT m ROWS ONLY` (requires the ORDER BY every query already carries) |
| NULLS ordering | `NULLS FIRST/LAST` supported (4.0+); placement always stated explicitly |
| JSON functions | none — drives the shadow-column design below (`MaxDepth = 1`) |
| Native binds | Guid <-> `CHAR(16) OCTETS`, `bool`, `DateTime`, `DateOnly`, `TimeOnly`, `TimeSpan`; **no** `DateTimeOffset` (encoded text) |
| Missing database | connect fails `FbException` code `335544344` (`isc_io_error`), SQLSTATE 08001 -> `CreateDatabase` under managed consent |
| Failure mapping | `FailureMap` strictly by ISC code (`335544665`/`335544349` -> `UniqueConflict`, `335544336`/`335544345`/`335544451` -> `Transient`, `335544472` -> `Unauthenticated`, `335544352` -> `Forbidden`, `335544344` -> `NotFound`, `335544721`/`335544726`/`335544727`/`335544421`/`335544856` -> `Unreachable`) |
| Read-only lane | `FbTransactionBehavior.Concurrency \| Read` — engine-enforced via `FirebirdConnector.BeginReadOnlyTransaction` |
| TRUNCATE | absent — fast clear lowers to `DELETE FROM` |
| Oversize strings | "string right truncation" corrective error, never clipped |
| DDL concurrency | transactional DDL; concurrent `CREATE TABLE`s deadlock -> `FirebirdDdlExecutor` serializes behind one gate and clears idle pools before index drops |

## Runtime map

| Concern | Owner |
|---|---|
| Provider entry, node graph registration, DDL & dialect | `FirebirdProvider` (`IDataStoreFactory`, `IDataSourceNodeFactory`, `IRelationalDialect`, `IRelationalDdl`, `IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalDatabaseCreation`) |
| Store runtime, statement compilation, read-only fence, bulk writes | `RelationalStore<TEntity, TKey>` + `RelationalTransactionManager` + `RelationalReadOnlySession` |
| Connection lifecycle, pooling, URI normalization, probe | `FirebirdConnector` (`IRelationalConnector`) |
| Large set packing (`IN` / `NOT IN` past 1,500 parameters) | `FirebirdSetParameter` |
| Schema DDL & serialized DDL gate | `FirebirdDdlExecutor` |
| Inspection (list/resolve/describe/sample) | `FirebirdInspector` |
| Discovery & options | `FirebirdDiscoveryAdapter`, `FirebirdOptions(Configurator)` |

## Shadow columns (the design decision)

The shared mapping stores each entity as `(Id, Json)`. With no JSON functions, nothing inside the
document is reachable by SQL, so `RelationalSchemaOrchestrator` (`MaxDepth == 1`) enumerates every top-level
scalar document path plus the registered managed discriminators as non-projected shadow columns;
`RelationalStatementCompiler`, `RelationalGuardedWrite`, and `RelationalBulkWriter` write them from the same
bindings encoded by `FirebirdProvider.EncodeScalar`; `FirebirdProvider.Read` answers a single-segment nested path
with the quoted column. Consequences:

- scalar filters, sorts, declared indexes and managed-isolation predicates are store-enforced;
- deeper paths (`Segments.Count > 1`) refuse (`NestedPaths=false` declared; the coordinator routes them to the floor);
- `IN`/`NOT IN` lists stay inline up to `StoreProfile.MaxParameters` (1,500), then overflow cleanly via `FirebirdSetParameter`;
- document collection operators (`Has`/`HasAny`/`HasAll`/`HasNone`/`Size`/`HasContains`) ride the declared framework floor on `Document` layout and emit visible fallback facts, while `Columns` layout refuses collection filters explicitly (`SchemaInvestigationCodes.CollectionFilterUnsupported`).
