# Koan.Data.VectorAdapterSurface

Cross-adapter conformance suite for Koan vector adapters (`ARCH-0151`, vector §9).

## What it is

One shared TestKit (`Koan.Data.VectorAdapterSurface.TestKit`) providing `VectorConformance<TFactory>` (deriving core's `AdapterConformance`), plus one test project per vector adapter. Each adapter project implements `IVectorAdapterTestFactory` (lifecycle and reset only — no capability flags) and derives `VectorConformance<TFactory>` once, supplying only its boot settings and `Point` / `PointUnreachable` hooks.

- **Zero capability skips:** Every mandate, isolation, and surface spec runs unconditionally against every adapter, so an unsupported operator is proven by its corrective behavior or by the layer's residual evaluation rather than skipped.
- **Core probe & redaction contracts:** Because `VectorConformance<TFactory>` derives `AdapterConformance`, `ProbeContract`, `SecretRedaction`, and `HostClock` run against every vector adapter automatically.
- **Migration status (V16 complete):**
  - All 11 vector test suites (`Chroma`, `ElasticSearch`, `InMemory`, `Milvus`, `MongoAtlasVector`, `OpenSearch`, `PgVector`, `Qdrant`, `RedisVector`, `SqliteVec`, `Weaviate`) derive `VectorConformance<TFactory>` with the same method count.
  - The old matrix bases, capability shims, `VectorCaps`, `VectorAdapterNaming`, and the legacy vector adapter bridge are deleted. Every adapter is `IVectorStore<TKey>` (+ `IVectorSpaceShape`, `VectorProfile`, and `IFilteredNearest<TNode>` where it pushes filters).

## Running

```powershell
# Docker-free vector conformance
pwsh -NoProfile -File scripts/forge-verify.ps1 -DockerFree -Plane vector -Tier verify -NoBuild

# Single vector adapter
pwsh -NoProfile -File scripts/forge-verify.ps1 -Adapter InMemory -Plane vector -Tier verify -NoBuild
```

Each adapter test assembly disables cross-class parallelization via `[assembly: CollectionBehavior(DisableTestParallelization = true)]` so spec classes share `AppHost.Current` deterministically.
