# Sylin.Koan.Storage.Connector.Local

Local-filesystem provider for Koan Storage. Referencing it adds one Local placement candidate; `AddKoan()` activates
the provider and the Storage runtime without a provider-specific registration call.

## Install

```powershell
dotnet add package Sylin.Koan.Storage.Connector.Local
```

Configure a profile and a writable base directory:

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

With one profile and one provider, the profile and Local provider are inferred. Add `Provider: "local"` when an exact
pin communicates useful intent.

## Smallest meaningful use

```csharp
using Koan.Storage;
using Koan.Storage.Model;

[StorageBinding("main")]
public sealed class Document : StorageEntity<Document>;

var document = await Document.CreateTextFile("terms.txt", "Current terms");
var text = await document.ReadAllText();
```

## Guarantees and boundaries

- Keys and containers are lower case: `Acme.pdf` and `acme.pdf` are one object, listed as `acme.pdf`.
- Keys are normalized below `BasePath/container`; traversal segments and rooted escapes are rejected. Key segments
  use one portable filename floor on every host: control characters and `< > : " | ? *` are invalid, along with any
  additional character rejected by the current filesystem.
- Writes use a temporary file followed by same-filesystem replacement. Cross-platform crash durability and atomic
  replacement semantics are filesystem guarantees, not stronger Koan guarantees.
- Full reads return a seekable file stream. Range reads stream the requested bytes from the file.
- Stat, listing, and same-provider copy are supported. Presigned URLs are not.
- Content-addressed within a container: the same bytes under two keys are stored once; stat, list and the ETag
  come from each key's record, the ETag being the content's SHA-256. A key segment may not end in `.koan.json`.
- Listing is a weakly consistent filesystem snapshot; concurrent removals are skipped. The content type a write
  carries is kept with the key and returned by stat and list.
- A sweep, when the store comes up and every `SweepInterval` (1 h), repairs what a crash leaves; an object found
  without its bytes is removed, logged, and shows the store's node Degraded until a sweep finds none.
- This provider is single-node storage. Shared folders, network filesystems, multi-writer coordination, encryption,
  backup, and replication durability require the corresponding infrastructure or another provider.

See [TECHNICAL.md](./TECHNICAL.md) for layout, capability, and failure details.
