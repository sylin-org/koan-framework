# Data-adapter playbook (record stores; relational first)

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md), [adding a connector](../../../../docs/engineering/adding-a-connector.md) and the code. This file is the executable sequence for a record store. A relational store follows it whole; a document store adds [document.md](document.md); a key-value store adds [key-value.md](key-value.md). Where this file and the code disagree, the code wins and this file is fixed in the same change.

Worked exemplars, newest first: **Firebird** (`src/Connectors/Data/Firebird/`, a JSON-less server engine and the shortest full port), **MySql**, **SqlServer**, **DuckDb** (+ `DuckDb.Native`, embedded, dockerless tests), **Postgres** and **Cockroach** (over `Koan.Data.Relational.Npgsql`), **Sqlite** (the AOT floor, raw ADO, no runtime IL emit).

## What an adapter is

A relational adapter does not write a repository. `RelationalStore<TEntity, TKey>` (`Koan.Data.Relational`) is the one store class; it implements the five primitives of `IDataStore<TEntity, TKey>` and the capability interfaces over a compiled statement plan. Above it `PrimitivePath` runs operations, scope, batching and streaming, and the one read executor runs every read. The adapter supplies what its store alone can say:

| File | Holds |
|---|---|
| `<Name>Provider.cs` | the factory: `IDataStoreFactory` (a `StoreProfile`: `MaxKeyBytes`, `MaxParameters`, `SingleWriterProcess`, `ColumnsLayout`, `SchemaInvestigation`, the `FailureMap`), `IDataSourceNodeFactory`, `IDataAdapterSetup`, optional `IDataSourceIntegrationFactory` and `IHeldTransactionProvider` |
| `<Name>Provider.Dialect.cs` | `IRelationalDialect`: quoting, the type map, `UpsertShape`, the locking read, `EscapeLike`, scalar encoding (`ComparableScalarEncoding.EncodeComparand`), the `FailureMap` of native error codes, the `WindowSupport` null placement |
| `<Name>Provider.Ddl.cs` | `IRelationalDdl`: `Describe` (presence, `RelationalColumnFamily`, nullability, key membership), create and drop, `IsMissingStoreError` |
| `<Name>Connector.cs` | `IRelationalConnector`: open and pool connections per route, the source probe, `OnOpen` initializers |
| `<Name>ConnectionFactory.cs`, `<Name>Options.cs`, `<Name>OptionsConfigurator.cs` | native connection construction, typed options, `AdapterOptionsConfigurator<TOptions>` |
| `Runtime/<Name>Inspector.cs` | a `RelationalInspector` for listing, describing and sampling containers |
| `Discovery/<Name>DiscoveryAdapter.cs` | `ServiceDiscoveryAdapterBase` filling connection parameters (server engines) |
| `Initialization/<Name>Module.cs` | the one `KoanModule`; registers the provider as `IDataStoreFactory` |
| `Infrastructure/Constants.cs` | provider id, aliases, priority, limits |

The capability interfaces the provider may add: `IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalFullText`, `IRelationalFastCount`, `IRelationalFastClear`, `IRelationalDatabaseCreation`, `IRelationalMutationOutcome`. Declare one only when a real-store spec proves it; an undeclared capability is supplied by the framework or warned once.

## The oracle

`RelationalConformance<TFixture>` (`tests/Suites/Data/Relational/Koan.Data.Relational.TestKit/`) derives `DataAdapterConformance<TFixture>` and `AdapterConformance`. One derived class per adapter test project runs the mandate and capability specs (probe, secret redaction, clock, isolation in row, container and database modes, filter and sort convergence with the in-memory oracle, temporal convergence, schema validation, generated identity, failure classification, name limits, stream and window behaviour). Zero skips for a missing capability: the spec asserts the declared capability is real, or that the framework supplied it.

```csharp
public sealed class FirebirdConformance(FirebirdFixture fixture, ITestOutputHelper output)
    : RelationalConformance<FirebirdFixture>(fixture, output)
{
    protected override IReadOnlyList<string> ConnectorSourcePaths => ["src/Connectors/Data/Firebird"];
    protected override RelationalFailureSamples FailureSamples => new(["335544665"], ["335544349"], ["335544336"]);
    protected override IEnumerable<KeyValuePair<string, string?>> RoutedSourceSettings() => /* two routed sources on distinct stores */;
    protected override void Point(KoanIntegrationHost.Builder host, int port, string credential) => /* the fixture's endpoint and secret */;
}
```

`FailureSamples` are native codes for a unique conflict, a missing object and a transient failure; the kit proves the dialect's `FailureMap` classifies them. The fixture lives in `src/Koan.Testing.Containers/Fixtures/` (Testcontainers) or is a temp-file fixture for embedded engines, and carries `[assembly: AssemblyFixture(...)]`. Run it with `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane record`. A skip for absent infrastructure is inconclusive, never a pass.

## Authoring sequence

1. **Reuse check.** Search `docs/reference/connector-matrix.md`, `docs/reference/product-surface.md`, NuGet and the repo. Check near-names against the real provider (Couchbase is not CouchDB). Record the gap.
2. **Probe the real provider before code.** Official driver docs and a live instance. Capture identity and key encodings; null, numeric, temporal, binary and JSON behaviour; identifier quoting, case, length and reserved words; filter, sort order (null placement), paging and count; transaction and atomic-batch limits; the parameter-count limit; generated-identity mechanics; native error codes for unique conflict, missing object, deadlock and unreachable. Every surprise becomes a focused test.
3. **Write the user contract.** Zero-configuration outcome (only if honest), explicit source configuration, managed and external storage lifecycle, what Entity operations work, and the exact corrective failure for each unsupported claim. A smaller truthful profile is conformant. The connector ships **not assessed**.
4. **Dialect first.** Fill `IRelationalDialect` and the `FailureMap`; the type map decides the column layout. The default layout is a JSON document column plus identity, read by the dialect's JSON-path spelling. A store without JSON functions declares `ColumnsLayout` and mirrors top-level scalars into plain columns (the Firebird exemplar); deeper paths refuse by name and collection operators are answered by the framework residual, visibly.
5. **Encoded comparands are the contract.** Override scalar encoding once with `ComparableScalarEncoding.EncodeComparand` so writes and filters agree byte for byte; column types match the encoded form (DateTimeOffset to UTC ISO text, TimeSpan to ticks, DateOnly and TimeOnly to fixed text). The store's native order then equals the CLR order.
6. **DDL.** `IRelationalDdl.Describe` returns the one depth `RelationalSchemaOrchestrator` compares; index names come from the variant's plan and drift from `RelationalStampStore`. A store whose DDL is transactional and deadlocks on concurrent first use serialises schema work behind one `SerializationGate`.
7. **Connector and source node.** Open connections per physical route through `IRelationalConnector`; the probe returns `ProbeResult` and never throws; a missing database is `AdapterReason.NotConfigured` or `Unreachable` with a correction, never a thrown driver exception, and creation passes `ProvisioningGate` under the source's consent.
8. **Failure by code.** The dialect's `FailureMap` maps native codes (`.For<TDriverException>(readCodes, entries)`); a deadlock is `Transient`, a unique violation is `AdapterFailureKind.Conflict` with `DataFailureKind.UniqueConflict`, and an unreachable server is `Unreachable`. Never classify by message text, and never treat an arbitrary driver exception as "table absent".
9. **Window declaration.** `RelationalStore` declares `WindowSupport` with the null placement the store sorts by (`NullPlacement.Low` or `High`); the dialect states it once. Do not page, seek or order in the adapter.
10. **Module, package and test.** One `KoanModule`; package mechanics from `docs/engineering/adding-a-connector.md`; the conformance class above; a README and TECHNICAL stating honest limits.

## Failure modes this family has already paid for

- **Corrective rejection, not silent degradation.** An unsupported filter, order or isolation mode rejects before provider I/O with a named capability and remedy.
- **Probe before you write.** Driver and auth negotiation failures read as login errors; wire encryption requirements; which environment variable actually sets the admin password; a missing `TRUNCATE`; native types the driver refuses to bind.
- **The upsert verb differs per store.** `ON DUPLICATE KEY` (MySQL), `ON CONFLICT` (SQLite, PostgreSQL, DuckDB), `UPDATE OR INSERT ... MATCHING` (Firebird), `MERGE` (SQL Server); the dialect declares an `UpsertShape` and the store compiles one statement from it. A bare INSERT passes the first save and fails the second.
- **A failure that is a driver family is not "absent".** A provider that treats every `DbException` of its driver as "the table is missing" turns an auth or network failure into a `CREATE` attempt; `IsMissingStoreError` answers only the specific absent-database code.
- **Parameter-count and batching.** `StoreProfile.MaxParameters` bounds identity slices; assert the arithmetic.
- **Hydration is store-authoritative.** `ObjectCreationHandling.Replace` at every deserialize site.
- **NativeAOT.** No `dynamic`, no `Reflection.Emit`; run the `MakeGenericType` sweep on every changed generic contract.
- **One build at a time.** The repo builds into one shared output path; serialise builds and tests.
- **A suite that stalls with no output.** Stack the process (`dotnet-stack report -p <pid>`); a container image with no `HEALTHCHECK` hangs a health wait. A test that can fail to end needs a timeout in the test.
- **Read the declaration before believing claims.** A green suite with a silent in-memory fallback proves nothing; `IStoreQuery.Window.Judges(order)` and the receipt's window axis are the proof the store ordered, sought and took the page.
