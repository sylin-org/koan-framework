---
type: REFERENCE
domain: storage
title: "Media derivatives"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: docs/capabilities/state/media-derivatives.md - cold-executed via accept-and-serve-files on
    the local path: upload, named derivative served twice from equivalent recipe terminals with
    matching fingerprints; updated for MediaRef, MediaDerivationGcContributor post-commit GC, and multi-source /media routing
---

# Media derivatives

Attach images directly to any `Entity` with `MediaRef` (`MediaRef.Upload(...)` + `media.Url(...)`) or keep a dedicated `MediaEntity` original and expose named, reproducible variants over multi-source `/media` routes without creating a second domain record for every size or format.

## You need

| Piece | Package | Note |
|---|---|---|
| Media Entity, `MediaRef`, and recipe runtime | `Sylin.Koan.Media.Core` | owns `MediaRef`, `MediaEntity`, dimension probing, and recipe discovery |
| Multi-source `/media` projection & derivative GC | `Sylin.Koan.Media.Web` | serves `MediaEntity`, `MediaRefSource` (`/media/ref/{key}`), and `?source=` routes; registers `MediaDerivationGcContributor` |
| Somewhere to keep originals | one Storage connector | Media brings Storage, not a concrete byte provider |
| Durable ingest (optional) | `Sylin.Koan.Jobs` | use when upload processing must survive restart |

## The constraint box

> **The constraint:** The original is the record and derivatives are reproducible; transforms must
> never overwrite the original. `MediaDerivationGcContributor` automatically deletes cached
> `MediaDerivation` rows after commit when a `MediaRef` property is replaced/removed or a
> non-soft-deleted `MediaEntity` is removed (triggering `StorageBlobGcContributor` to delete the
> derived blobs, while respecting `[SoftDelete]`). Media Core is in-process, not a durable
> rendering job system, and a recipe alone does not add scheduling, access policy, malware
> scanning, or ingress bounds.

## Choose when work happens

| Shape | Use when | Cost |
|---|---|---|
| Embed `MediaRef` on an existing `Entity` | an `Entity` owns an image/file (`MediaRef.Upload`, `media.Url(recipe)` with `TryPresignRead` or `/media/ref/...`) | probes `Width` × `Height` at upload; `MediaDerivationGcContributor` cleans derivatives after commit |
| Derive on first request (`MediaEntity` or `MediaRef`) | variants may never be viewed and first-view latency is acceptable | request pays CPU once; result is persisted in `MediaDerivation` and served over `/media/{id}/{recipe}?source=...` |
| Process during ingest | the first view must be fast or AI enrichment also runs | stage bytes, return a Job receipt, delete staging only after success |
| Store only unchanged files | no derivative is required | use [Entity-owned files](entity-files.md) (`BlobRef` / `StorageEntity`) without Media |

## Leaves

- **Build and delivery proof:** [accept and serve files](../../recipes/accept-and-serve-files.md)
- **Compound blueprint; choose and prove the AI providers:** [photo pipeline](../../recipes/photo-pipeline.md)
- **Recipe contract:** [media guide](../../guides/media-recipes-howto.md)
- **Package contract:** runtime mechanics:
  [Media Core README](https://github.com/sylin-org/koan-framework/blob/main/src/Koan.Media.Core/README.md)

To make the original searchable by its contents, add the inherited model/index constraint from
[semantic search](../ai/semantic-search.md).
