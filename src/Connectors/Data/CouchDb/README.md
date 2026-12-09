# Sylin.Koan.Data.Connector.CouchDb

Apache CouchDB document storage for Koan. Reference the package, call `AddKoan()`, and `Entity<T>`
persistence runs against CouchDB over plain HTTP — no driver package, no vendor client, built on
`IDataStore` and core's `AdapterHttp`.

> **Supported provider** (`couchdb-data-provider`): the record-plane conformance suite passes against a
> real CouchDB 3.5 server — conformance (including `SecretRedaction`, `FailureClassification`, `ScopedDeleteRace`,
> and `LargeIdentitySets`), the full filter-convergence corpus plus its pushdown guard, paging windows,
> capability truth — and the connector is verified under NativeAOT (`aot-lint`). The Limits below are part
> of the claim.

## Install

```powershell
dotnet add package Sylin.Koan.Data.Connector.CouchDb
```

```json
{ "Koan": { "Data": { "Sources": { "Default": {
  "Adapter": "couchdb",
  "ConnectionString": "http://localhost:5984",
  "CouchDb": { "UserId": "admin", "Password": "..." } } } } } }
```

## Endpoint & Credentials

Endpoints default to `auto` (resolved through discovery when available, or explicit `http(s)` /
`couchdb://user:password@host:port`). Credentials resolve most-specific-first: source/provider
configuration (`Koan:Data:CouchDb:UserId` / `Password`, or user-info in the URI), then the official
image's own environment convention (`COUCHDB_USER` / `COUCHDB_PASSWORD`, read from the host's
configuration, where the standard hosts' environment provider places them), or remain empty when
unconfigured — there are no hardcoded default credentials.

```powershell
docker run -d -p 5984:5984 -e COUCHDB_USER=admin -e COUCHDB_PASSWORD=password couchdb:3.5
```

The database prefix defaults to `koan`. Under managed lifecycle policy the variant step asks
`ProvisioningGate` and creates each entity's database on first use; under `StorageLifecycle: External`
it never creates databases and an absent database reports as `MissingDependency`.

## Shape

CouchDB has no collections — one entity container resolves to one **database** mapped injectively from
`(container, prefix)` (`CouchDbEndpoint.DatabaseFor`, lowercase sanitized stem + SHA-256 hash suffix).
Container-scoped partitions resolve to distinct physical databases; database-scoped routing selects the
prefix per source.

## What it adds

| Capability | State |
|---|---|
| Scalar filters + collection operators (`Has`/`HasAny`/`HasAll`/`HasNone`/`Size`) | declared and store-executed (Mango `_find`, bookmark-paginated) |
| Element-LIKE inside arrays (`HasContains`) | **not declared** — Mango `$regex` does not cross array elements; `PrimitivePath` answers it and records a runtime fallback fact |
| Sort lowering & bounded paging | **not declared** — CouchDB gates `_find` sort on a matching index, so the store judges no window (`Window => WindowSupport.None`); Koan sorts, seeks and pages |
| Atomic multi-doc batch | **not declared** — `_bulk_docs` commits per document (`ReportsItemOutcomes = true`, chunked at 2,000) |
| Dictionary keys with literal backslashes (`\`) | Mango `parse_field` cannot address object keys containing `\`; evaluated locally in `CouchDbStore` so all keys converge |

## Limits and store notes

- Top-level `_`-prefixed members other than `_id`, `_rev`, and `_deleted` are rejected by CouchDB
  ("Bad special document member"). Framework-managed fields (e.g. `_tenant` or conformance scope fields)
  are hoisted into a legal `koan` subdocument on write, lifted back on decode, and targeted via `koan.<name>`
  selectors so row-isolation predicates remain store-enforced.
- Writes use MVCC `_rev` optimistic concurrency (`IRevisionedWrite` + `IInsertOnly`); conflicts retry with
  bounded backoff or surface cleanly through `CouchDbClient.Failures`.
- JSON `null` and missing fields align cleanly with `InMemoryFilterEvaluator` via explicit `$exists`/`$ne: null`
  and `$or` guards around Erlang term ordering and `$size: 0`.
- CouchDB 3.x disables the admin party by default; provide credentials via configuration or environment.

The container fixture in the test project wires a working single-node instance; it is the reference.
