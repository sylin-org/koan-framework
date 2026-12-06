---
type: REFERENCE
domain: storage
title: "Entity-owned files"
audience: [ai-agents, developers]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: passed
  scope: cold-executed by an external agent on the Local + SQLite path against published packages - bytes written through the configured profile and returned unchanged via StorageEntity, metadata row saved through the elected Data connector, and the absent-connector correction observed verbatim before adding it; updated for BlobRef, StorageBlobGcContributor post-commit GC, and TryPresignRead
---

# Entity-owned files

Attach files directly to any `Entity` with a `BlobRef` value object (`BlobRef.Store(...)`) or derive from `StorageEntity` with `[StorageBinding(...)]` so bytes, metadata, presigned reads (`TryPresignRead`), and post-commit garbage collection stay attached to the business object that owns them.

## You need

| Piece | Package | Note |
|---|---|---|
| Entity-owned storage runtime (`BlobRef`, `StorageEntity`, `TryPresignRead`, `StorageBlobGcContributor`) | `Sylin.Koan.Storage` | embed `BlobRef` on any `Entity` or use `[StorageBinding(...)]` on `StorageEntity` |
| Local provider | `Sylin.Koan.Storage.Connector.Local` | supported single-node filesystem path |
| Durable metadata row for the owning Entity | a Koan Data connector, e.g. `Sylin.Koan.Data.Connector.Sqlite` | without one, `.Save()` fails: `Koan Data has no provider candidates. Reference a Data connector and call AddKoan().` |
| Remote S3 provider | `Sylin.Koan.Storage.Connector.S3` | `supported-extension`; set `Koan:Storage:Profiles:<name>:Provider` to `s3` and `Koan:Storage:Providers:S3:Endpoint`, `AccessKey`, `SecretKey`, `Region`; presigned URLs are signed locally; with an AWS Emulator running and none of those keys set, it is adopted outside Production (`DiscoverEmulator`) |

## The constraint box

> **The constraint:** `StorageBlobGcContributor` automatically deletes orphaned physical blobs
> after transaction commit when a `BlobRef` property (or collection element) is replaced or removed,
> or when a non-soft-deleted `StorageEntity` row is removed (respecting `[SoftDelete]` so soft-deleted
> rows retain their bytes until physical purge). Shared blobs referenced by another `StorageEntity`
> sibling are retained, and best-effort GC logs failures without rolling back an already-committed
> row. Local Storage remains single-node and does not add shared coordination, encryption, backup,
> replication durability, or malware scanning.

## Choose the byte path

| Need | Shape | Boundary |
|---|---|---|
| Attach one or more files directly to an existing `Entity` | `BlobRef` / `List<BlobRef>` + `BlobRef.Store<TOwner>(...)` | post-commit GC cleans up replaced or removed `BlobRef` blobs; `Size`, `ContentHash`, and `Provider` mark `readOnly` in OpenAPI 3.1 |
| Dedicated file-backed Entity row | `StorageEntity` with `[StorageBinding(...)]` and Local connector | filesystem durability and backup remain yours |
| Direct signed read URL when supported | `IStorageService.TryPresignRead(profile, container, key, expiry)` | returns `null` when the elected connector lacks presign capability |
| Resize, convert, or negotiate image variants | continue to [media derivatives](media-derivatives.md) (`MediaRef` / `MediaEntity`) | Storage keeps the original; Media derives |
| Shared remote object storage | `Sylin.Koan.Storage.Connector.S3` | proven against a signature-verifying oracle and the AWS Emulator, not against Amazon S3 itself; a missing bucket is created on first write, in Production only with `AllowProductionProvisioning` |

## Leaves

- **Build and ownership decisions:**
  [accept and serve files](../../recipes/accept-and-serve-files.md)
- **Runtime contract:** [Storage reference](../../reference/storage/index.md)
- **Connector contract:** local filesystem mechanics and limits:
  [Local connector README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Storage/Local/README.md)
- **S3 connector contract:** configuration, emulator adoption, and limits:
  [S3 connector README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Storage/S3/README.md)

If access matters, govern file delivery like any Entity read. An unguessable URL is not
authorization.
