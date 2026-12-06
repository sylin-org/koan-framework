# CouchDB adapter — provider contract and operations

Technical reference for maintainers. Status: **supported** (`couchdb-data-provider`); rebuilt in X1 onto
`IDataStore` / `IRevisionedWrite` / `IStoreQuery` / `IDataSourceNodeFactory` / `AdapterHttp`, verified against
`couchdb:3.5` on Windows / .NET 10. No driver dependency.

## Verified provider facts

| Fact | Value |
|---|---|
| Revisions | Updates/deletes require `_rev`; missing/stale returns `409 conflict` → `AdapterFailureKind.Conflict`. |
| Create/update | `PUT /{db}/{id}` (insert = `rev: null`, upsert = read rev + PUT, conditional CAS = `PUT` / `DELETE` with `_rev`); bulk writes/deletes chunk `POST /{db}/_bulk_docs` in batches of `2,000`. |
| Keyed batch read | `POST /{db}/_all_docs?include_docs=true` chunked in batches of `2,000` keys. |
| Mango queries | `_find` bookmark-paginated up to `2,000` docs/page; Erlang `null < number` guarded by explicit `$exists: true` + `$ne: null`; `$size: 0` includes missing/null arrays; `Enum` inequalities expand numerically into `$in`. |
| Mango dictionary key limit | Dotted paths escape `.` as `\.`; CouchDB 3 `mango_util:parse_field` cannot address object keys containing a literal backslash (`\`), so predicates referencing backslash segments evaluate locally in `CouchDbStore` while all other conjuncts push down. |
| Element-LIKE (`HasContains`) | Undeclared in `CouchDbMangoSpelling.MangoSupport` → `FilterWalker` leaves residual for `PrimitivePath` + records fallback fact. |
| Reserved members | Top-level `_`-prefixed members (except `_id`, `_rev`, `_deleted`) hoist into `doc["koan"]` on write and restore into `StoredRecord.Managed` on decode (including unregistered bag entries for isolated tests). |
| Count | `_find` with `"fields": ["_id"]` when no residual exists; evaluates residual predicate when partial pushdown applies. |
| Database lifecycle | `HEAD /{db}` checks existence; `PUT /{db}` provisions under `ProvisioningGate` (`External` sources validate only). |
| Auth & probe | Raw `Secret` password held in `AdapterProfile.Credential` (`SecretRedaction`); `CouchDbSourceProbe` probes `GET _up` once per host `TimeProvider` with `RetryScope.Never`. |

## Runtime map

| Concern | Owner |
|---|---|
| Route resolution, source node declaration, health probe, naming capability | `CouchDbAdapterFactory`, `CouchDbSourceProbe` |
| Endpoint parsing, Basic token helper, SHA-256 bounded `DatabaseFor` | `CouchDbEndpoint` |
| HTTP wire client (`FailureMap`, `HttpProfile`, `ProbeUp`, `_all_docs`, `_bulk_docs`, `_find`) | `Runtime/CouchDbClient` |
| Mango selector translation over `FilterWalker` + `FieldPathResolver` | `Runtime/CouchDbMangoSpelling` |
| Primitive store (`IDataStore`, `IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IInsertOnly`, `IRevisionedWrite`, `IStoreQuery`, `IDataTargetLifecycle`, `IStoreInstructionExecutor`) | `Runtime/CouchDbStore` |
| Options & configurator (`COUCHDB_USER`/`COUCHDB_PASSWORD` fallback, zero hardcoded creds) | `CouchDbOptions`, `CouchDbOptionsConfigurator`, `Initialization/CouchDbModule` |

## Design decisions

- **One database per entity container.** `CouchDbEndpoint.DatabaseFor(collection, prefix)` combines a sanitized
  lowercase stem with an 8-byte SHA-256 hex digest (`^[a-z][a-z0-9_$()+/-]*$`, max 77 bytes), guaranteeing
  collision-free injective names under arbitrary prefixes, partitions, punctuation, casing, and Unicode.
- **Managed discriminators in `koan`.** `CouchDbStore.Encode` hoists underscore-prefixed properties into
  `doc["koan"]`; `Decode` restores them and merges unregistered underscore entries into `StoredRecord.Managed`.
- **`IRevisionedWrite` + `IInsertOnly`.** Enables `PrimitivePath` CAS, `WriteScoped`, and `ScopedDeleteRace`
  without reimplementing retry or guard logic in the connector.
- **No explicit `SortHandled` / `SupportsBoundedPaging`.** `_find` sorts require explicit Mango indexes; `PrimitivePath`
  handles residual sorting and paging visibly.

## Evidence

- `Koan.Data.Connector.CouchDb.Tests` (`--filter "Tier!=Scale"`): **51/51** passed.
- `forge-verify -Adapter CouchDb -Plane record -Tier verify`: **27/27 GREEN**.
- `forge-verify -Adapter CouchDb -Plane record -Tier scale`: **3/3 GREEN**.
- `Koan.Core.Probe.Tests`: **9/9** passed (CouchDB row removed after migration into `CouchDbDiscoveryHealthSpec`).
