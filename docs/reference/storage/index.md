---
type: REFERENCE
domain: storage
title: "Store Entity-owned bytes"
audience: [developers, architects, ai-agents]
last_updated: 2026-12-03
framework_version: v2.0.0
status: current
validation:
  date_last_tested: 2026-07-17
  status: verified
  scope: Storage runtime, contracts, Local provider, routing tests, and tenant-isolation proof
---

# Store Entity-owned bytes

Use Storage when an Entity owns or describes bytes that must live behind a logical profile rather than a vendor API.
The common path is model-first; `IStorageService` remains the deliberate infrastructure escape hatch.

## Start with local storage

```powershell
dotnet add package Sylin.Koan.Storage.Connector.Local
```

```json
{
  "Koan": {
    "Storage": {
      "Profiles": {
        "main": { "Container": "files" }
      },
      "Providers": {
        "Local": { "BasePath": ".koan/storage" }
      }
    }
  }
}
```

```csharp
using Koan.Storage;
using Koan.Storage.Model;

[StorageBinding("main")]
public class Document : StorageEntity;

var document = await Document.CreateTextFile("readme.txt", "Hello");
var text = await document.ReadAllText();
```

The application still boots through its existing `builder.Services.AddKoan()` call. The connector reference supplies
both the provider and the Storage runtime, so that reference is the whole registration.

## Entity operations

`StorageEntity` supplies the common lifecycle:

```csharp
var binary = await Document.Create("report.pdf", bytes, "application/pdf");
var streamed = await Document.Onboard("video.mp4", upload, "video/mp4");

await using var full = await streamed.OpenRead();
var (range, length) = await streamed.OpenReadRange(0, 1023);
var stat = await streamed.Head();
var exists = await Document.Head("video.mp4") is not null;
await streamed.Delete();
```

Persist the returned Entity with `.Save()` when the application needs a durable metadata row. Blob bytes and Entity
metadata are separate resources; Koan does not claim one transaction across both.

Tiering remains business-readable when the target is another bound model:

```csharp
[StorageBinding("archive", "documents")]
public class ArchivedDocument : StorageEntity;

var copy = await document.CopyTo<ArchivedDocument>();
var moved = await document.MoveTo<ArchivedDocument>();
```

## Embed `BlobRef` properties and automatic post-commit GC

When an ordinary `Entity` needs one or more attached files without modelling each attachment as its own
`StorageEntity` table, declare `BlobRef` properties (singular or collection) directly on the `Entity`:

```csharp
using Koan.Storage.Model;

public class Claim : Entity
{
    public BlobRef? Receipt { get; set; }
    public List<BlobRef> SupportingDocs { get; set; } = [];
}

var receipt = await BlobRef.Store(stream, "receipt.pdf", "application/pdf", ct: ct);
await using var body = await receipt.OpenRead(ct);
byte[] bytes = await receipt.ReadAllBytes(ct);
ObjectStat? stat = await receipt.Head(ct);
```

`BlobRef.Store(stream|bytes, fileName, contentType?, container?, ct)` and `BlobRef.Store<TOwner>(...)`
generate a UUIDv7-prefixed logical key with a sanitized filename, onboard the bytes, and populate
`Key`, `Name`, `ContentType`, `Size`, `ContentHash`, `Provider`, and `Container`. Instance helpers on
`BlobRef` expose `.OpenRead()`, `.ReadAllBytes()`, `.Head()`, and `.Delete()` (plus `.Url(recipe?, ttl?)`
on `MediaRef : BlobRef`).

`StorageBlobGcContributor` hooks into the Entity lifecycle to reclaim physical blobs automatically after
commit (deferred through `EntityContext.UncommittedScope` when inside a hold or transaction):

- **On `StorageEntity` removal:** deletes the backing physical blob after commit only when no sibling
  `StorageEntity` row still shares the deduplicated `Key`.
- **On `BlobRef` replacement or owner removal:** compares prior and current `BlobRef` /
  `IEnumerable<BlobRef>` values on upsert and deletes orphaned blobs after commit; deletes all referenced
  blobs when the owning `Entity` is removed.
- **`[SoftDelete]` preservation:** soft-deleted `StorageEntity` and `BlobRef`-owning entities preserve
  their physical blobs until physical purge.

See [STOR-0012](../../decisions/STOR-0012-owned-blobref-mediaref-auto-gc-and-multisource-media-routing.md).

## Configure profiles

Each profile accepts:

| Setting | Meaning |
|---|---|
| `Container` | Required logical backend container/bucket. |
| `Provider` | Optional exact provider identity. Exact means required. |
| `Mode` | Optional topology requirement. `Local` needs the Local provider; remote and replicated modes require a Remote provider such as S3. |
| `LocalCache` | Cache quota/watermark settings for a replicated route, and `StatePath`, where its manifest and journal live (default `.koan/storage-replica/<profile>`). |

At the Storage root, `DefaultProfile` selects the implicit route when several profiles exist. A sole profile becomes
the default automatically. With several profiles and no default, explicit bindings and service calls work; an
unqualified operation fails with the available correction.

Provider settings live under `Koan:Storage:Providers:<Provider>` rather than inside every profile. One provider can
serve several logical profiles/containers.

## Understand provider election

Storage compiles one route per profile during host composition:

1. An exact `Provider` pin is selected or rejected.
2. Otherwise `Mode` filters candidates by their declared `StorageProviderPlacement`.
3. Higher `[ProviderPriority]` wins within a placement; stable identity breaks ties.
4. `Mode: Replicated` requires both Local and Remote.
5. With no mode, one placement is used directly; Local + Remote composes the replicated provider.

This decision does not run again for every blob operation. Startup facts and the lockfile project the resulting
election and the capability interfaces each store implements.

## S3 provider

`Sylin.Koan.Storage.Connector.S3` is a Remote provider carrying the `supported-extension` claim
`s3-object-storage`; the [product surface](../product-surface.md) is the authority on evidence. Elect it on a
profile and configure it under `Koan:Storage:Providers:S3`:

```json
{
  "Koan": {
    "Storage": {
      "Profiles": { "main": { "Provider": "s3", "Container": "files" } },
      "Providers": {
        "S3": { "Endpoint": "https://s3.us-east-1.amazonaws.com", "AccessKey": "<key>", "SecretKey": "<secret>" }
      }
    }
  }
}
```

| Option | Meaning |
|---|---|
| `Endpoint` | Absolute URL (its scheme decides TLS) or bare `host:port` with `UseSsl`. |
| `AccessKey`, `SecretKey`, `Region` | Signature Version 4 identity; `Region` defaults to `us-east-1`. |
| `BucketPrefix` | Bucket is `<prefix>-<container>`; unset, a named application's code namespaces buckets as `<code>-<container>`, and an unnamed application uses the container. The bucket name is lowercased and must be 3 to 63 letters, digits and hyphens; any other is refused before a request is sent. |
| `CaCertificatePath` | PEM of extra trusted roots for a private authority; validation is never disabled. |
| `AllowProductionProvisioning` | Consent to create a missing bucket in Production. Default `false`. |
| `KeyCasing` | `Lower` (default): keys are case-insensitive. `AsGiven`: keys kept as given, for a bucket with existing mixed-case objects. |
| `DiscoverEmulator` | Adopt a running AWS Emulator when nothing else is configured. Default `true`. |
| `MossEndpoint` | Legacy Zen Garden presign delegation. |

Capabilities: sequential read, seek, stat, list, server-side copy, and presigned read and write. Presigned URLs
are signed locally (one second to seven days) with no network call. Range reads are one `GET` with a `Range`
header and need a store that honors it. An upload of unknown length reaches the store already buffered by the
storage layer (memory up to 4 MiB, then a temporary file).

Emulator adoption: with no `Endpoint`, `AccessKey`, `SecretKey` or `CaCertificatePath`, no `AWS_*` identity or
endpoint variable, and outside Production, a running AWS Emulator's files under `~/.aws/emulator/<port>/` are
adopted (endpoint `https://127.0.0.1:<port>`, per-run keys, `ca.pem`). The boot facts
report it without keys.

Boundaries: the emulator is AWS's own local implementation, not Amazon S3, so durability, consistency, throttling
and IAM policy behavior are not proven, and only path-style addressing is. `Delete`'s boolean is advisory under
concurrent writers. A missing bucket is created on its first write by the storage layer's provisioning step, once however many writers arrive; in Production only with `AllowProductionProvisioning` (or Koan's magic-in-production consent), and a bucket that already exists is served without either. See
[STOR-0013](../../decisions/STOR-0013-aws-emulator-conformance-and-local-discovery-for-s3.md) and the
[connector README](https://github.com/sylin-org/koan-framework/blob/main/src/Connectors/Storage/S3/README.md).

## Use the service boundary

Inject `IStorageService` for multi-model workflows:

```csharp
public class ExportWriter(IStorageService storage)
{
    public Task<StorageObject> Write(string key, Stream content, CancellationToken ct)
        => storage.Put("exports", "exports", key, content, "application/zip", ct);
}
```

The service exposes put/read/range/delete/exists/stat, cross-profile transfer, presign (`PresignRead` and
non-throwing `TryPresignRead` returning `Uri?` when unsupported), and listing. Optional operations
require the provider's compiled capability; unsupported intent throws the standard capability correction.

The same answers come back from every store:

- A key is `/`-separated segments: no leading `/`, no empty, `.` or `..` segment, no control character, and none of
  the characters the elected store refuses. Any other key fails with `ArgumentException` before a store is called.
- Keys are case-insensitive by default on every store: a key and a listing prefix are lower-cased (invariant culture)
  before a store sees them, so `Acme.pdf` and `acme.pdf` are one object and listings return `acme.pdf`. The name as
  given is kept as metadata where the store has a place for it (S3 user metadata `koan-name`). S3's `KeyCasing =
  AsGiven` keeps keys as given, for a bucket that already holds mixed-case objects Koan did not write.
- A missing object or container fails a read with `AdapterFailureException` whose `Kind` is `NotFound`; `Head` and
  `Exists` report absence, `Delete` returns `false`, and listing a missing container yields nothing.
- A range is inclusive and its end clamps to the last byte. A range that starts past the end fails with
  `AdapterFailureException` whose `Meaning.FamilyKind` is `StorageFailureKind.RangeNotSatisfiable`; any range of an
  empty object is empty.
- Keys are lower case by default on every store, so a listing prefix is cased the way keys are and then matched
  ordinally (S3 `KeyCasing = AsGiven` keeps both as given).
- `Head` returns the content type written. Each item of `ListObjects` carries it too, on every store: from the store
  where its listing states it (Local), otherwise from a `Head` per item asked as the listing is read, a few ahead, so
  a caller that stops early pays only for what it read. `ListObjects(..., StorageListing.Fast)` skips that and leaves
  `ContentType` null.
- `Put` returns a `StorageObject` whose `ETag` is the entity tag the store stated for what it wrote, the one `Head`
  reports; no second read is made for it.
- With a data adapter active, the layer keeps a catalogue of what each store holds, written with every put, delete and
  transfer through `IStorageService`. Once a container's catalogue is current, `ListObjects` answers from it, with the
  content type and `ContentHash` (the SHA-256 the layer computed on write, or the store stated; null when unknown);
  until then the store answers while the catalogue is rebuilt in the background, and the store's node says so. An
  object changed outside Koan is not seen until its container is rebuilt. A store that cannot be listed still cannot.

## Operational boundaries

- Segmentation is applied at `IStorageService`, covering Entity, Media, raw service, listing, presign, and transfer
  paths. Tenant values never appear in general composition facts. A segmentation value becomes a key particle in an
  injective lower-case form (`Acme` is `!acme`, `a!b` is `a!!b`), so tenants differing only in case stay apart on
  lower-case keys; a value with a leading dot, `/`, `\`, `..` or a control character is refused.
- Cross-provider copy streams through the process. Same-provider copy uses the backend only when declared.
- Whole-object text/byte helpers buffer. Range reads stream the requested bytes; a store without native ranges is
  sliced by the layer with the same meaning.
- Local is single-node filesystem storage and has no presigned URLs. It is content-addressed within a container
  (the same bytes under two keys are stored once), keeps a record per key that stat and list read, and sweeps what a
  crash leaves when it comes up and every `SweepInterval`. One process per base directory.
  Remote object storage and presigned URLs are the S3 provider's, within its boundaries above.
- A replicated profile is eventually consistent: a write is in the cache at once and in the durable tier once the
  background push takes it (every 5 s; a refused change is retried with backoff and shows on the node as Degraded,
  "Behind by n"). The manifest and journal under `LocalCache:StatePath` survive a restart. One process per state path.
- Configuration is a host-composition input; live profile/provider reload is not a supported implicit contract.

For provider-author contracts, reference `Sylin.Koan.Storage` and implement `IBlobStore` (name, placement, `Write`,
`OpenRead`, `Head`, `Delete`) and only the capability interfaces the store can honor (`IRangedRead`,
`IServerSideCopy`, `IListOperations`, `ITypedListing`, `IPresignOperations`). A store's listing item (`ListedBlob`)
states key, length, last change and entity tag only; a store whose listing can state the content type natively says
so by implementing `ITypedListing`. Implementing an interface is the claim; there is no
separate declaration. A store declares what it refuses in a name (`Names`) and what its native failures mean
(`Failures`, a `FailureMap`); it throws its native failure and the layer classifies it.
