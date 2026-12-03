# Sylin.Koan.Storage.Connector.S3

Remote object-storage provider for Koan Storage over the S3 API. Referencing it adds one Remote placement
candidate; `AddKoan()` activates the provider and the Storage runtime without a provider-specific registration
call. The same code targets a bucket on Amazon S3 or a local AWS Emulator on a development machine; what is proven, and
against what, is stated under Limits.

Evidence and maturity are owned by the generated [product surface](../../../../docs/reference/product-surface.md)
(claim `s3-object-storage`). The Storage runtime contract is in the
[storage reference](../../../../docs/reference/storage/index.md); the decision record is
[STOR-0013](../../../../docs/decisions/STOR-0013-aws-emulator-conformance-and-local-discovery-for-s3.md); mechanics,
failure semantics and evidence are in [TECHNICAL.md](TECHNICAL.md).

## Install

```powershell
dotnet add package Sylin.Koan.Storage.Connector.S3
```

## What it adds

- Write (known or unknown length), full read as a forward-only stream, inclusive range reads, stat, exists,
  recursive prefix listing, delete, and server-side copy.
- Presigned GET and PUT URLs signed locally with Signature Version 4 (one second to seven days), so
  `IStorageService.TryPresignRead` and `PresignWrite` need no network call and no Zen Garden.
- Tenant key isolation and `BlobRef` store, read, presign and post-commit garbage collection through the
  ordinary Storage runtime, with S3 elected.
- Zero-configuration adoption of a running AWS Emulator outside Production.

## Configure

Name the provider on a profile and give it an endpoint and keys. On a real account the AWS SDK region and
bucket naming apply. A missing bucket is created on its first write by the storage layer's provisioning step, once however many writers arrive; in Production only with `AllowProductionProvisioning` (or Koan's magic-in-production consent), and a bucket that already exists is served without either.

```json
{
  "Koan": {
    "Storage": {
      "Profiles": {
        "main": { "Provider": "s3", "Container": "files" }
      },
      "Providers": {
        "S3": {
          "Endpoint": "https://s3.us-east-1.amazonaws.com",
          "AccessKey": "<access key>",
          "SecretKey": "<secret key>",
          "Region": "us-east-1"
        }
      }
    }
  }
}
```

| Key (`Koan:Storage:Providers:S3:`) | Meaning |
|---|---|
| `Endpoint` | Absolute URL (its scheme decides TLS) or a bare `host:port` combined with `UseSsl`. |
| `AccessKey`, `SecretKey` | Signature Version 4 credentials. |
| `Region` | Signing region. Default `us-east-1`. |
| `BucketPrefix` | Bucket is `<prefix>-<container>`. Unset: a named application's code namespaces buckets as `<code>-<container>`; an unnamed application uses the container as the bucket. |
| `UseSsl` | TLS for an `Endpoint` that has no scheme. |
| `CaCertificatePath` | PEM file of extra trusted roots for a private authority. Validation is never disabled. |
| `AllowProductionProvisioning` | Consent to create a missing bucket in Production. Default `false`. Outside Production a missing bucket is created on first write. |
| `KeyCasing` | `Lower` (default): object keys are lower-cased, so they are case-insensitive as on every store, and the name as given is sent as user metadata `x-amz-meta-koan-name` (URI-escaped). `AsGiven`: keys kept as given, for a bucket that already holds mixed-case objects Koan did not write. |
| `DiscoverEmulator` | Adopt a running AWS Emulator when nothing else is configured. Default `true`. |
| `MossEndpoint` | Optional Zen Garden presign delegation (legacy). Unset: presign locally. |

```csharp
using Koan.Data.Core;
using Koan.Storage.Model;

public class Invoice : Entity
{
    public BlobRef? Pdf { get; set; }
}

var invoice = new Invoice { Pdf = await BlobRef.Store(stream, "invoice.pdf", "application/pdf") };
await invoice.Save();
await using var body = await invoice.Pdf!.OpenRead();
```

## Local development with the AWS Emulator

With no `Endpoint`, `AccessKey`, `SecretKey` or `CaCertificatePath`, `DiscoverEmulator` on, no `AWS_*` identity or
endpoint environment variable, and outside Production, a running AWS Emulator is adopted from
`~/.aws/emulator/<port>/`: endpoint `https://127.0.0.1:<port>`, its per-run keys and its `ca.pem`. Production refuses adoption unless Koan's magic-in-production consent is set. The boot
facts report `Endpoint` as `(aws-emulator auto)`, `Emulator` (endpoint only, never keys), `BucketPrefix` and
`Presign` (`local SigV4` or `moss <endpoint>`). Set `Endpoint` or `DiscoverEmulator=false` to opt out.

The emulator listens on HTTPS `127.0.0.1:9297` by default, keeps state in memory, and AWS publishes no prebuilt
container image.

## Limits

- The emulator is AWS's own local implementation of its API model, not Amazon S3. Durability, consistency,
  throttling and IAM policy behavior are not proven; only path-style addressing is proven.
- A ranged read needs a store that honors `Range`; one that ignores it is refused with `NotSupportedException`.
- An upload of unknown length is buffered by the storage layer before it reaches the store (memory up to 4 MiB,
  then a temporary file).
- `Delete` stats first and returns `false` for a missing object or bucket; the boolean is advisory under
  concurrent writers.
- Wrong credentials and unreachable endpoints surface as failures and are never reported as absence.
- In Production a missing bucket is refused (`AdapterFailureKind.NotFound`, naming the consent) unless
  `AllowProductionProvisioning` is set.

Configuration decides participation; unsupported requests reject before provider work with a named capability and
a correction. Provider-specific limits and evidence live in [TECHNICAL.md](TECHNICAL.md).
