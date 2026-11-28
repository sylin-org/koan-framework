---
type: REFERENCE
domain: storage
title: "State and content"
audience: [developers, operators, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-07-22
  status: verified
  scope: cache, storage, and media capability entry points
---

# State and content

Use this pillar when Entity-backed application state needs faster reads, durable byte storage, or
named media derivatives. Cache, Storage, and Media have distinct semantics; sharing this navigation
does not make them interchangeable.

## Capability map

| Need | First expression | Canonical contract |
|---|---|---|
| Cache Entity reads while preserving ordinary Entity verbs | `[Cacheable(...)]` | [Cache](../data/cache.md) |
| Bind an Entity to durable byte storage | `[StorageBinding(...)]` on a `StorageEntity` | [Storage](../storage/index.md) |
| Attach inline or collection file blobs with post-commit GC | `BlobRef` properties (`BlobRef.Store`, `StorageBlobGcContributor`) | [Storage](../storage/index.md#embed-blobref-properties-and-automatic-post-commit-gc) |
| Render and serve named image transformations | `[MediaRecipe(...)]` with a `MediaEntity` (`AddMediaSource<T>()`) | [Media](../media/index.md) |
| Attach probed images with presign/route URLs and derivative GC | `MediaRef` properties (`MediaRef.Upload`, `.Url()`, `MediaDerivationGcContributor`) | [Media](../media/index.md#entity-backed-originals-and-owned-mediaref-properties) |

References make providers available and `AddKoan()` compiles their plans. Configuration selects
profiles and explicit provider intent. An unavailable required provider, unsupported topology, or
invalid recipe rejects with a correction; Koan does not silently downgrade durability, replication,
or media behavior.

## Inspect and operate

- Startup reports available providers, selected cache/storage topology, and media recipes.
- `/health/ready` reflects participating dependencies rather than every referenced package.
- Runtime facts expose redacted provider, profile, and recipe decisions.
- Package READMEs own provider-specific durability, consistency, streaming, range, and deployment
  limits.

Local Storage is a supported foundation and Media a supported extension. The S3 connector carries no
product claim; check the [generated product surface](../product-surface.md) before choosing it.

## Deeper contracts

- [Cache package](../../../src/Koan.Cache/README.md)
- [Storage package](../../../src/Koan.Storage/README.md)
- [Media package](../../../src/Koan.Media.Core/README.md)
- [Product and package surface](../product-surface.md)
