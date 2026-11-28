---
id: STOR-0012
slug: owned-blobref-mediaref-auto-gc-and-multisource-media-routing
domain: Storage
status: Accepted
date: 2026-11-27
title: Introduce owned BlobRef and MediaRef value-object properties, post-commit blob and derivation garbage collection, presign-or-route URL fallback, and multi-source /media routing
related:
  - STOR-0001
  - STOR-0011
  - MEDIA-0001
  - MEDIA-0010
  - DATA-0172
---

# STOR-0012: Introduce owned BlobRef and MediaRef value-object properties, post-commit blob and derivation garbage collection, presign-or-route URL fallback, and multi-source /media routing

## Context

Previously, `StorageEntity` and `MediaEntity` modeled file ownership exclusively via class inheritance (`PhotoAsset : MediaEntity : StorageEntity`), creating four recurring limitations:

1. **Single-blob inheritance ceiling:** A domain `Entity` (`User` with both `Avatar` and `Banner`, or `Invoice` with `ContractPdf`) could not own multiple typed attachments inline without separate `StorageEntity` tables and manual foreign-key synchronization.
2. **Orphaned blobs and derivations on update/remove:** Calling `.Remove()` on a `StorageEntity` or `MediaEntity` deleted only the database record, leaking physical blobs and `MediaDerivation` cache rows unless applications wrote ~40 lines of `Lifecycle.AfterRemove` cleanup (`SnapVault`).
3. **Presign-only `.Url()` failures on local disk:** `MediaEntityExtensions.Url()` called `PresignRead` unconditionally, throwing `NotSupportedException` on `LocalStorageProvider`.
4. **Single-`IMediaSource` clobbering:** `AddMediaSource<TEntity>()` called `services.Replace(Singleton<IMediaSource, ...>)`, restricting `/media/{id}` to a single `MediaEntity` type per host.

**The business sentence:** add `BlobRef` or `MediaRef` properties directly to any `Entity` (or inherit `MediaEntity` when the entity *is* the asset), call `.Url(recipe)` on either local disk or S3, and let Koan garbage-collect replaced or removed blobs and cached derivations automatically after commit.

```csharp
public class UserProfile : Entity
{
    public string DisplayName { get; set; } = "";
    public MediaRef? Avatar { get; set; }
    public BlobRef? ResumePdf { get; set; }
}
```

## Decision

1. **Introduce `BlobRef` (`Koan.Storage.Model`) and `MediaRef : BlobRef` (`Koan.Media`).** `BlobRef.Store(...)` and `MediaRef.Upload(...)` mint collision-free owned logical keys (`{guidV7}/{fileName}`), probe image dimensions (`SKCodec`) on `MediaRef`, and expose `.OpenRead()`, `.ReadAllBytes()`, `.Head()`, `.Delete()`, and `.Url(recipe?, ttl?)`.
2. **Add `IEntityLifecycleContributor` (`Koan.Data.Core`) and register post-commit GC in `StorageModule` and `MediaWebModule`.**
   - `StorageBlobGcContributor` automatically deletes orphaned physical blobs after transaction commit (`UncommittedScope.AfterCommit` with restored `KoanContextCarrierRegistry` and `StorageScope`) when a non-soft-deleted `StorageEntity` is removed (if no sibling row shares the deduplicated `Key`) or when `BlobRef` / `IEnumerable<BlobRef>` properties on an `Entity` are replaced or removed.
   - `MediaDerivationGcContributor` automatically removes associated `MediaDerivation` rows (which in turn clean up their derived blobs) when a `MediaEntity` or `MediaRef` is replaced or removed.
3. **Add `IStorageService.TryPresignRead` and route fallback in `.Url(...)`.** When no transform recipe is requested and the provider supports `StorageCaps.PresignedRead` (e.g., S3/MinIO), `.Url()` returns the presigned `Uri`; otherwise (local disk or recipe transform), it returns `/media/{id}[/{recipe}]` or `/media/ref/{encodedKey}[/{recipe}]`.
4. **Support multi-source `/media` routing (`IMediaSourceResolver`, `MediaController`).** `AddMediaSource<TEntity>()` accumulates `MediaSourceRegistration` entries alongside `MediaRefSource`, serving `/media/{id}[/{seed}]`, `/media/source/{source}/{id}[/{seed}]`, and `/media/ref/{key}[/{seed}]` without clobbering.

## Consequences

- **Positive:** Any `Entity` can hold zero, one, or many typed file/media references with automatic orphan cleanup and zero manual `AfterRemove` boilerplate.
- **Positive:** `.Url()` works portably across local development disk storage and cloud S3 buckets.

## Coalescence

- **Owners:** `Koan.Data.Core` (`IEntityLifecycleContributor`, `DataService`), `Koan.Storage` (`BlobRef`, `IStorageService.TryPresignRead`, `StorageBlobGcContributor`), `Koan.Media.Core` (`MediaRef`, `MediaEntityExtensions.Url`), and `Koan.Media.Web` (`MediaSourceRegistration`, `IMediaSourceResolver`, `MediaRefSource`, `MediaDerivationGcContributor`, `MediaController`).
