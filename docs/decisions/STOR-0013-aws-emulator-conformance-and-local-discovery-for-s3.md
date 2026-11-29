---
id: STOR-0013
slug: aws-emulator-conformance-and-local-discovery-for-s3
domain: Storage
status: Accepted
date: 2026-11-28
title: Prove the S3 connector against a signature-verifying wire oracle and the AWS Emulator, sign presigned URLs locally, and adopt a running local emulator outside Production
related:
  - STOR-0001
  - STOR-0009
  - STOR-0011
  - STOR-0012
  - ARCH-0091
  - ARCH-0120
  - ARCH-0128
---

# STOR-0013: Prove the S3 connector against a signature-verifying wire oracle and the AWS Emulator, sign presigned URLs locally, and adopt a running local emulator outside Production

## Context

`Sylin.Koan.Storage.Connector.S3` was the one package on the shelf with no product claim. Its README called
it shelved, and reading it showed why the label was honest:

1. **No executable evidence.** No test project referenced the connector. Every S3 behavior Koan described
   was a description.
2. **Presigned URLs only worked through Zen Garden.** `PresignRead` and `PresignWrite` posted to a Moss
   endpoint and threw `NotSupportedException` without one, while the provider declared
   `StorageCaps.PresignedRead` and `PresignedWrite` unconditionally. `IStorageService.TryPresignRead` and
   `MediaRef.Url()` (STOR-0012) therefore failed on Amazon S3 itself, the store the capability is named
   after.
3. **A missing bucket was assumed away.** The write path relied on Moss creating bucket directories on
   demand. Amazon S3 does not.
4. **`Delete` could not report absence.** S3 answers `DELETE` with `204` whether or not the key existed, so
   the provider returned `true` for an object that was never there.
5. **Private certificate authorities were unreachable.** The HTTP handler was a bare `HttpClientHandler`,
   and .NET does not read `AWS_CA_BUNDLE`.

On 2026-11-11 AWS released the AWS Emulator: a local process that serves the AWS APIs, S3 and DynamoDB
included, over HTTPS on `127.0.0.1:9297`. Facts read from its user guide, each of which shaped a decision
below:

- AWS publishes **no prebuilt container image**. On Windows and macOS the supported path is an image built
  from a documented Dockerfile that installs the Linux package.
- It serves **HTTPS only**, with a certificate it generates on every start.
- It **requires Signature Version 4** by default and generates a key pair per run.
- It writes `config`, `emulator_credentials`, and `ca.pem` to `~/.aws/emulator/<port>/` and deletes them on
  a clean stop.
- S3 is **path-style only**; a bucket name in the host is rejected.
- State is in memory. A bucket never pre-exists.

Independent reviewers report that roughly two thirds of the emulator's own published S3 tests pass. It is a
strong second witness. It is not Amazon S3.

**The business sentence:** reference the S3 connector, name it as the storage provider, and store, read,
list, copy, delete, and hand out time-limited links to files on Amazon S3, with the same code running
against a local emulator on a laptop. Time-limited links are `IStorageService.TryPresignRead` for a
`BlobRef` and `.Url()` for a `MediaRef`.

```csharp
public class Invoice : Entity
{
    public BlobRef? Pdf { get; set; }
}

invoice.Pdf = await BlobRef.Store(stream, "invoice.pdf");
await using var pdf = await invoice.Pdf.OpenRead();
```

The complete action surface beyond that expression is one package reference and the storage profile's
provider and container. On a development machine with an emulator running, no endpoint or key is typed.

## Decision

1. **Presigned URLs are signed locally with Signature Version 4.** The provider mints them through the
   SDK's presigner with no network call. `MossEndpoint`, when configured, keeps its previous delegated
   behavior. An expiry outside one second to seven days is refused by name before a URL exists. The
   content type is not a signed header.
2. **Bucket creation is an explicit option, off by default.** `AutoCreateBuckets` creates a missing bucket
   once per provider lifetime. On a real account a missing bucket is a deployment error worth seeing;
   emulator adoption turns the option on because an emulator always starts empty.
3. **Absence is asked, not inferred.** `Delete` stats first and returns `false` for a missing object or
   bucket. `Head` and `Exists` report a missing bucket as absence. `Copy` returns `false` for a missing
   source. Connectivity and authorization failures surface; they are never reported as "not there".
4. **A private root can be trusted, and validation is never disabled.** `CaCertificatePath` names a PEM file
   whose roots are trusted in addition to the system store. Only an untrusted-chain error is repairable
   this way; a name mismatch stays a failure. The file is read at handshake time, so a path survives an
   emulator restart that reissues the certificate.
5. **The endpoint accepts a URL.** A scheme in `Endpoint` decides TLS and wins over `UseSsl`; a bare
   `host:port` keeps its previous meaning.
6. **A running local emulator is adopted only when nothing else was said, and never silently in
   Production.** `S3EmulatorAdoption` is the single decision point. It adopts when all of the following
   hold: no `Endpoint` is configured; `DiscoverEmulator` is on (the default); no `AWS_*` identity or
   endpoint variable is set; `KoanEnv.Gate` allows the named `KoanMagic` (Production refuses it unless
   Koan's magic-in-production consent is given, per ARCH-0128); and the emulator's directory carries both a
   `config` and credentials. The module reports the adoption through the same decision, so the facts cannot
   disagree with the endpoint in use. Keys never reach provenance or logs.
7. **Emulator discovery and private trust are source-shared, not packaged.** `AwsEmulatorDiscovery` and
   `AwsPrivateTrust` live in `src/Connectors/Shared/Aws/` and are linked as internal source into each AWS
   connector. Reading three files and building one handler is mechanics with no contract another module
   consumes, so a package would add an identity, a version, and a README to carry forty lines.
8. **Two witnesses, one contract.**
   - `Koan.Storage.Connector.S3.Tests` runs on every ratchet against an in-process S3 wire oracle. The
     oracle verifies Signature Version 4 independently, for header and query authentication, answers with
     S3 status codes and XML, and journals every request so a spec can assert what crossed the wire: that
     a range read sent `Range`, that a copy was one `CopyObject`, that a listing took more than one page.
   - `Koan.Storage.Connector.S3.AwsEmulator.Tests` runs the same abstract conformance base against the real
     emulator through `AwsEmulatorFixture`.
9. **`AwsEmulatorFixture` builds its image.** It writes the documented Dockerfile to a temporary directory,
   builds through Testcontainers, waits on the emulator's startup log line, and reads the per-run keys and
   certificate out of the container. It fails closed like every other container fixture.
10. **The container lane is named, not trait-filtered.** The ratchet's Docker-free lane excludes projects by
    file name; `DynamoDb` and `AwsEmulator` join that pattern.

## What the witnesses found

Three defects existed before either suite ran. Each is the reason the witness that caught it is kept.

- **Ranged reads failed against AWS semantics.** The SDK's ranged `GetObject` sends a ranged `HEAD` first
  and throws `PartialContentException` on a `206`. The AWS Emulator answers that `HEAD` with `206`. The
  first draft of the hermetic oracle answered `200`, because that is what the client accepted, and every
  range spec passed against it while six failed against the emulator. `OpenReadRange` is now one `GET`
  through a short-lived locally signed URL with a `Range` header: the server clamps the end, reports the
  length, and decides satisfiability, with no prior stat. The oracle was corrected to answer `206`, so it
  now fails the old implementation too. A second witness that shares no author with the client is what
  made this visible.
- **A byte-array upload disposed its stream before the upload read it.** `BlobRef.Store(bytes)`,
  `MediaRef.Upload(bytes)`, their owner-typed overloads, and `IStorageService.Create(key, bytes)` returned
  the storage task from inside a `using` block. On a provider that completes synchronously up to its first
  read, as local disk does, the read won the race every time. On a provider that yields first, the stream
  was already closed. The host-level S3 spec failed on the first bucket creation. All five now await.
- **Directory markers were listed as objects.** The SDK leaves `IsDir` false for a zero-byte key ending in
  `/`, so the provider's skip never matched.

## Guarantee and correction

- A capability the provider declares is one it performs against Amazon S3's wire contract without Zen
  Garden.
- An unresolvable endpoint fails on first use with the configuration key to set and the emulator
  alternative.
- A presign expiry S3 would reject is refused before a URL is produced.
- Emulator adoption in Production is refused by the gate, and the remedy names both configuration keys.

## Consequences

- **Positive:** The connector carries executable evidence at two altitudes, and `MediaRef.Url()` returns a
  link the S3 wire contract accepts, without Zen Garden.
- **Positive:** A developer with an emulator running gets object storage with no configuration, and the
  facts say that is what happened.
- **Negative:** A ranged read needs a store that honors `Range`. One that ignores it and returns the whole
  object is refused with `NotSupportedException` rather than served as if it were the range.
- **Negative:** `Delete` costs a `HEAD` before the `DELETE`. The boolean is advisory under concurrent
  writers, as it is on any store.
- **Negative:** The first emulator fixture run downloads the AWS package while building the image.
- **Boundary:** The emulator proves the wire against AWS's own implementation of its API model. It does not
  prove Amazon S3's durability, consistency, throttling, or IAM policy behavior, and no Koan document may
  say it does.
- **Boundary:** Virtual-host addressing is whatever the SDK chooses for a DNS endpoint. The emulator
  rejects it, so only path-style is proven here.
- **Boundary:** An upload of unknown length is buffered by the SDK into multipart parts. A caller that
  knows the length should pass a seekable stream.

## Coalescence

- **Closest pattern:** `OllamaAdapterContributor` for gated local discovery; `CouchDbFixture` and
  `KoanContainerFixture` for a fail-closed container fixture; `LocalStorageProviderTests` for provider
  specs.
- **Disposition:** `absorb`. Presign moves from a Zen Garden dependency into the provider. No second S3
  provider is introduced, and the Moss path stays as one branch instead of a parallel adapter.
- **Owners:** the S3 connector owns protocol mechanics, capability declarations, and the adoption decision.
  `Koan.Storage` owns profile election, key isolation (STOR-0011), and blob lifecycle (STOR-0012), all
  unchanged. `Koan.Testing.Containers` owns the emulator fixture.
- **Why not wider:** emulator discovery is not a Storage pillar concern. The pillar does not know what AWS
  is.
- **Why not narrower:** DynamoDB needs the same three files, so the reader cannot live inside the S3
  provider.
- **Deleted:** the `NotSupportedException` presign path without Moss, the bare `HttpClientHandler`, and the
  reliance on implicit bucket creation.

## Ergonomics

One new concept is visible to an application author, and only if they need it: `AutoCreateBuckets`.
`CaCertificatePath` and `DiscoverEmulator` are discovered through IntelliSense on the options type and
named in the corrective messages. Nothing was added to `Program.cs` or to the Entity surface.
