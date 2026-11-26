# Sylin.Koan.Data.Vector.SearchEngine

Shared Lucene search-engine vector repository, native filter projection, and HTTP transport mechanics for Koan's
Elasticsearch and OpenSearch vector connectors.

## Install

Application developers should install a concrete provider instead:

```powershell
dotnet add package Sylin.Koan.Data.Vector.Connector.ElasticSearch
```

```powershell
dotnet add package Sylin.Koan.Data.Vector.Connector.OpenSearch
```

Provider authors building a compatible Lucene search-engine vector connector can reference the mechanism directly:

```powershell
dotnet add package Sylin.Koan.Data.Vector.SearchEngine
```

## Meaningful result

A concrete connector supplies an `ISearchEngineVectorDialect`, maps its configuration section into a subclass of
`SearchEngineVectorOptions`, and delegates repository execution to `SearchEngineVectorRepository<TEntity, TKey>` via
`SearchEngineVectorAdapterFactoryBase<TOptions>`.

The shared mechanism owns:

- bounded HTTP/JSON and NDJSON transport (`SearchEngineClient`) with narrow read-only transient retries;
- source-aware endpoint, credential, and `DataSourcePlan` policy resolution (`SearchEngineRoute`);
- constant-cardinality nested metadata projection and native filter compilation (`SearchEngineFilter`);
- alias/backing-index lifecycle validation, complete vector point CRUD, ordered bulk receipts, tie-breaking search,
  and normalized similarity conversion (`SearchEngineVectorRepository<TEntity, TKey>`).

## Guarantees and limits

- This package contains no `KoanModule`, discovery adapter, provider election, health contributor, or startup report.
- Referencing it alone activates no vector provider and opens no connection.
- Concrete providers retain ownership of configuration keys, `[KoanService]` orchestration metadata, discovery, health
  participation, and native index/kNN dialect shapes (`dense_vector`/top-level `knn` vs `knn_vector`/`query.knn`).
- Managed, External, and ReadOnly source policies remain enforced before provider I/O.
- Requests, responses, metadata bytes, batches, candidates, retries, and tie expansion remain bounded.

See [TECHNICAL.md](TECHNICAL.md) for the ownership boundary.
