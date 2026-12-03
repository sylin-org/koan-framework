# Sylin.Koan.Storage.Connector.S3 technical contract

## Activation and dependency boundary

`S3StorageModule` binds `Koan:Storage:Providers:S3`, registers one Remote `IBlobStore`, and registers the
emulator-adoption post-configuration that runs after binding. Its boot facts report `Endpoint` (`(aws-emulator auto)`
when an emulator was adopted), `BucketPrefix`, `Emulator` (endpoint only, never keys), and `Presign`
(`local SigV4` or `moss <endpoint>`). The emulator facts come from the same `S3EmulatorAdoption` check, given the
configured `Endpoint`, `AccessKey`, `SecretKey`, `CaCertificatePath` and `DiscoverEmulator`, so they cannot report an
adoption the options refused. The keys and trust root are inputs to that check only and never reach the facts.

The connector owns S3 protocol mechanics, capability declarations, and the emulator-adoption decision. Storage owns
profile election, replication composition, segmentation, tenant key isolation (STOR-0011), and blob lifecycle
(STOR-0012). Emulator discovery and private-CA trust are source-shared from `src/Connectors/Shared/Aws/`, linked as
internal source rather than packaged (STOR-0013).

## Resolution order

1. `S3EmulatorAdoption` runs after configuration binding. It adopts a running AWS Emulator only when no `Endpoint`
   is configured, no `AccessKey`, `SecretKey` or `CaCertificatePath` is set, `DiscoverEmulator` is on (default), no
   `AWS_*` identity or endpoint environment variable is set, `KoanEnv.Gate` allows the named `KoanMagic` (Production
   refuses unless Koan's magic-in-production consent is set), and `~/.aws/emulator/<port>/` carries both `config` and
   credentials. Adoption sets `Endpoint=https://127.0.0.1:<port>`, the per-run keys, the region, `CaCertificatePath`
   to the emulator's `ca.pem`, and `AutoCreateBuckets=true`.
2. Otherwise the explicit `Endpoint` applies. An absolute URL's scheme decides TLS and wins over `UseSsl`; a bare
   `host:port` keeps its meaning with `UseSsl`.
3. With neither, the first use fails with the configuration key to set and the emulator alternative.

`BucketPrefix` is explicit when configured; otherwise a named application's `AppHost.Identity.Code` namespaces
buckets as `<code>-<container>`, and an unnamed application uses the container as the bucket. A missing bucket is an
error unless `AutoCreateBuckets` is on; the option creates it once per provider lifetime. Concurrent writers share one
creation attempt and send one `CreateBucket`. That attempt belongs to the provider and stops only when the provider is
disposed: a caller's cancellation token abandons that caller's own wait and cancels nothing for the others. A failed
attempt is forgotten before any caller sees it fail, so the next write asks again instead of replaying the failure.

## Capability and IO posture

The provider declares sequential read, seek, stat, list, server-side copy, and presigned read/write capabilities and
implements all matching optional interfaces. Capability means the adapter has the mechanism; endpoint and credential
readiness is reported through configuration and failures, not by changing the compiled capability set.

- **Write.** A seekable stream is uploaded with its remaining length passed to the SDK. The storage layer buffers an
  upload of unknown length before it reaches the store, so through `IStorageService` the store always sees a seekable
  stream.
- **Full read.** Returns the response as a forward-only stream over the SDK callback (`BlobStreams.FromCallback`); it
  is not buffered. A missing object fails from the open, before any byte.
- **Range read.** `OpenReadRange` issues one `GET` with a `Range` header through a short-lived locally query-signed
  URL, with no prior stat. The server clamps the end, reports the length, and decides satisfiability. A store that
  ignores `Range` and returns the whole object is refused with `NotSupportedException`.
- **Stat.** `Head` reports length, content type, last modified and ETag. It reports a
  missing object or bucket as absence (the layer's `Exists` reads it) and surface connectivity and authorization failures.
- **List.** Recursive with a prefix across `ListObjectsV2` pages. Zero-byte directory-marker keys ending in `/` are
  skipped (the SDK leaves `IsDir` false for them, so the provider matches the key itself). Consistency is whatever
  the service guarantees.
- **Delete.** Stats first and returns `false` for a missing object or bucket, because S3 answers `DELETE` with `204`
  either way. The boolean is advisory under concurrent writers.
- **Copy.** One server-side `CopyObject`; `false` when the source is missing.
- **Addressing.** Only path-style addressing is proven. Virtual-host addressing is whatever the SDK chooses for a DNS
  endpoint, and the AWS Emulator rejects it.

## Presign and resources

Presigned GET and PUT URLs are signed locally with Signature Version 4 through the SDK presigner, with no network
call. An expiry outside one second to seven days is refused by name before a URL exists. The content type is not a
signed header. When `MossEndpoint` is configured, presign delegates to `<MossEndpoint>/api/v1/storage/s3/presign`
as before (legacy), posting `application/json` `{"bucket","key","method","expiry_seconds","content_type"}` with an
integer expiry and `content_type` written as `null` when absent. The body is written with `Utf8JsonWriter`, so the
path needs no reflection-based serializer. Without `MossEndpoint` the provider never throws `NotSupportedException`
for presign.

`CaCertificatePath` names a PEM file whose roots are trusted in addition to the system store. Only an untrusted-chain
error is repairable this way; a name mismatch stays a failure and validation is never disabled. The file is read at
handshake time, so a path survives an emulator restart that reissues the certificate. .NET does not read
`AWS_CA_BUNDLE`.

The singleton provider resolves and memoizes its SDK client once, plus the clients for ranged reads and optional Moss
presign; Storage configuration is a composition-time input, not a hidden live-reload contract. Retained clients are
disposed with the host. Secrets, emulator keys and full response bodies are not part of composition facts or logs.

## Failure semantics

Wrong credentials and unreachable endpoints surface as failures and are never reported as absence. The provider throws
its native failures; its `FailureMap` classifies the SDK's object- and bucket-not-found exceptions and an HTTP 404 as
`NotFound`, and an HTTP 416 as `StorageFailureKind.RangeNotSatisfiable`, so the layer reports absence and range
meaning as for every store. Bucket names come from the provider's `StorageNames`: the namespace (`BucketPrefix`, else
the application code) joined to the container, lowercased, 3 to 63 letters, digits and hyphens, read once when the
layer first names a container. Emulator
adoption in Production is refused by the gate and the remedy names `Koan:Storage:Providers:S3:Endpoint` and
`DiscoverEmulator=false`.

## Evidence

Two suites run the same abstract conformance base (STOR-0013):

- `tests/Suites/Storage/Koan.Storage.Connector.S3.Tests` — 117 passed on 2026-11-29. An in-process S3 wire oracle
  independently verifies Signature Version 4 for header and presigned-query authentication, answers with S3 status
  codes and XML, and journals every request so a spec can assert what crossed the wire (a range read sent `Range`, a
  copy was one `CopyObject`, a listing took more than one page). It runs on every Docker-free ratchet and answers a
  ranged `HEAD` with `206`, as AWS does. It cannot prove anything about a real server's behavior beyond what its
  author modeled; its first draft answered `200` and let a defect pass.
- `tests/Suites/Storage/Koan.Storage.Connector.S3.AwsEmulator.Tests` — 35 passed on 2026-11-28 against the official AWS
  Emulator container built by `AwsEmulatorFixture`. This lane, sharing no author with the client, caught the SDK's
  ranged-read defect (a ranged `HEAD` answered `206` makes the SDK throw `PartialContentException`), the zero-byte
  directory-marker listing defect, and, with the host-level spec, a byte-array upload that disposed its stream before
  the upload read it (fixed in `BlobRef.Store`, `MediaRef.Upload`, their owner-typed overloads, and
  `IStorageService.Create(key, bytes)`).

Covered: write, full and ranged reads, stat, exists, recursive listing, delete, copy, local SigV4 presign, credential
failure, private-CA trust, tenant key isolation, and `BlobRef` store/read/presign/post-commit GC through a real
`AddKoan()` host with S3 elected.

Not proven: Amazon S3 itself. The emulator is AWS's own local implementation of its API model, not Amazon S3;
durability, consistency, throttling and IAM policy behavior are unproven, as is virtual-host addressing.
