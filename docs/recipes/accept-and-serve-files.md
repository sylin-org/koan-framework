---
type: RECIPE
recipe: accept-and-serve-files
title: "Let people upload files and serve them back"
domain: media
status: current
last_updated: 2026-11-28
audience: [ai-agents, developers]
framework_version: v2.0.0
validation:
  date_last_tested: 2026-08-24
  status: passed
  scope: docs/recipes/accept-and-serve-files.md - cold-executed on the local path (profile
    configuration, upload, named derivative over HTTP); the profile block and symbol origins in this
    revision came out of that run
gets_you: "Files owned by an Entity, stored once, and served back — including resized or converted versions."
works_if: "Users need to send you a file, or the application produces one worth keeping."
costs: "The local path needs disk you must back up. Derivatives cost CPU on first request or on ingest."
ingredients:
  - "one | Entity-owned files | Sylin.Koan.Storage"
  - "one | somewhere to put the bytes, user's choice | Sylin.Koan.Storage.Connector.Local, Sylin.Koan.Storage.Connector.S3"
  - "one | durable metadata row for the owning Entity | any Koan Data connector (e.g. Sylin.Koan.Data.Connector.Sqlite)"
  - "optional | recipes and derivatives over HTTP | Sylin.Koan.Media.Core+Sylin.Koan.Media.Web"
  - "optional | durable ingest and processing | Sylin.Koan.Jobs"
---

# Let people upload files and serve them back

Storage holds bytes an Entity owns. Media adds named recipes — a thumbnail, a converted format — as
derivatives of an original that is never overwritten.

## When this is the answer

"Users upload a profile photo." "Attach a PDF to the invoice." "We need thumbnails."

Two separations decide the design, and both are easy to get wrong:

- **Storage versus media.** If files only need to go in and come back out unchanged, storage alone is
  the answer and media is unnecessary machinery. Add media when *derived* versions are wanted.
- **Original versus derivative.** The original is the record; derivatives are reproducible. Never let a
  transform overwrite the thing a user sent you.

Then the questions that actually change the build:

- **How large, and how often?** Size bounds are a security control, not a nicety. Decide them now.
- **Who may fetch it?** A file behind an unguessable URL is public. If access matters, delivery must be
  governed like any other read.
- **Derive on upload or on first request?** Ingest cost versus first-view latency — and on-upload work
  belongs in [background work](run-work-in-background.md).
- **How long do you keep it?** Retention and deletion are policy. Koan runs automatic post-commit
  garbage collection (`StorageBlobGcContributor` and `MediaDerivationGcContributor`) when a
  `StorageEntity` or `MediaEntity` is hard-deleted, or when `BlobRef` / `MediaRef` properties on an
  ordinary `Entity` are replaced or removed (soft-deleted rows retain their blobs until permanent
  removal).

The local connector is the honest default for one node whose disk you back up. Choose
`Sylin.Koan.Storage.Connector.S3` when files must outlive one host or be fetched through time-limited
URLs: set `Koan:Storage:Profiles:<name>:Provider` to `s3` and `Koan:Storage:Providers:S3:Endpoint`,
`AccessKey`, `SecretKey` and `Region`. With none of those set, outside Production, a running AWS Emulator
is adopted (`DiscoverEmulator`) and its buckets are created on first write, so the same code runs on a laptop; the emulator is
AWS's own implementation, not proof of Amazon S3 behavior.

## Assembly

```powershell
dotnet add package Sylin.Koan.Storage
dotnet add package Sylin.Koan.Storage.Connector.Local
dotnet add package Sylin.Koan.Data.Connector.Sqlite
```

Storage needs a connector; without one it has nowhere to put anything. The owning Entity's metadata
row is an ordinary Entity, so it also needs a Data connector and `Koan:Data:Sources:Default`
configuration — without it, `.Save()` fails with `Koan Data has no provider candidates. Reference a
Data connector and call AddKoan().` Media brings Storage transitively, so adding media does *not*
remove the need to choose where bytes live.

Configure one profile and the provider's physical settings. A sole profile is the implicit default.
Without at least one profile the first upload fails with "Koan Storage has no profiles":

```json
{
  "Koan": {
    "Storage": {
      "Profiles": {
        "cold": { "Provider": "local", "Container": "photos" }
      }
    }
  }
}
```

The local provider needs nothing else — bytes land under `.koan/storage` unless
`Koan:Storage:Providers:Local:BasePath` says otherwise.

An Entity that owns files either derives from `MediaEntity` (or `StorageEntity` for raw blobs) or
embeds `BlobRef` / `MediaRef` value-object properties directly on an ordinary `Entity`:

```csharp
using Koan.Data.Core;
using Koan.Storage;
using Koan.Storage.Model; // BlobRef
using Koan.Media;         // MediaEntity, MediaRef

[StorageBinding(Profile = "cold", Container = "photos")]
public class PhotoAsset : MediaEntity
{
    public string OriginalFileName { get; set; } = "";
}

public class Invoice : Entity
{
    public BlobRef? ReceiptPdf { get; set; }
    public MediaRef? CoverPhoto { get; set; } // probes Width/Height and serves via /media/ref/{key}
    public List<BlobRef> Attachments { get; set; } = [];
    public List<MediaRef> Gallery { get; set; } = []; // removing/replacing items triggers post-commit blob & derivation GC
}
```

Use `BlobRef.Store<TOwner>(stream, fileName, contentType, ct: ct)` or
`MediaRef.Upload<TOwner>(stream, fileName, contentType, ct: ct)` to attach owned files to any
Entity (both single properties and `List<BlobRef>` / `List<MediaRef>` collections are tracked for
automatic post-commit GC whenever items are removed or replaced). Call
`await invoice.CoverPhoto.Url("masonry", TimeSpan.FromMinutes(15), ct)` to generate a presigned URL
when the storage provider supports `TryPresignRead` (with no recipe), falling back automatically to
`/media/ref/{key}` (or `/media/ref/{key}/{recipe}`).

Named derivatives are declared once, discovered automatically, and served by `Koan.Media.Web` at
`GET /media/{id}/{name}` (single `MediaEntity` source), `GET /media/source/{source}/{id}/{name}`
(when multiple media sources are registered), and `GET /media/ref/{key}/{name}` (for `MediaRef`
properties) — the seedless route returns the original:

```csharp
// Register multiple MediaEntity sources when one app serves more than one media type:
builder.Services.AddMediaSource<Avatar>(); // -> GET /media/source/avatar/{id}/{name}
builder.Services.AddMediaSource<Banner>(); // -> GET /media/source/banner/{id}/{name}
```

```csharp
[MediaRecipe("masonry", Description = "300px masonry grid tile, JPEG")]
public static MediaRecipe Masonry() => MediaRecipe.New().ResizeFit(300, 300).EncodeAs("jpeg");
```

Recipe names are global slugs and must avoid the reserved format shortcuts (`jpeg`, `png`, `webp`,
`gif`). The engine auto-orients by default, so no orient step is needed.

Arriving bytes are ordinary ASP.NET Core - an `IFormFile` in a controller action, then the stream
belongs to the Entity:

```csharp
[HttpPost("upload")]
public async Task<IActionResult> Upload(IFormFile file, [FromForm] string album, CancellationToken ct)
{
    await using var stream = file.OpenReadStream();
    var photo = await PhotoAsset.Upload(stream, file.FileName, file.ContentType, ct: ct);
    photo.AlbumId = album;
    await photo.Save(ct);
    return Created($"/media/{photo.Id}/original", photo);
}
```

Depth: [media recipes how-to](../guides/media-recipes-howto.md).

## Prove it

1. **Behavior** — upload, retrieve, and if media is in play, request a derivative and get the expected
   variant.
2. **Composition** — assert the storage profile and provider you intended are the ones in use.
3. **Correction** — an oversized upload, an unsupported type, and a failed transform each fail
   explicitly. Assert an unauthorized fetch is refused, not merely undiscoverable.

## Boundaries

- Koan does not provision a bucket, back up your disk, or scan uploads for malware.
- A derivative is not a new original, and re-deriving must be safe.
- Public delivery is a decision, never a default to drift into.

## Interacts with

**Tenancy.** File paths and delivery URLs must be tenant-scoped. Predictable keys across tenants are a
cross-customer read waiting to happen.

**AI.** Describing or reading uploaded images is [read an image](read-an-image.md); this recipe gives
those files somewhere to live.

**Security and sensitive metadata.** Protect confidential metadata fields alongside uploaded files
with `[Secret]`, `[Pii]`, or `[Privileged]` — see
[protect sensitive fields](protect-sensitive-fields.md).
