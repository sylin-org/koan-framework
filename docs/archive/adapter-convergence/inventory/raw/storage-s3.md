Storage S3 - directory src/Connectors/Storage/S3 - 1214 .cs lines (bin and obj excluded; includes Properties/AssemblyInfo.cs). Shared Aws code is linked into the project (csproj:14) and is cited as SHARED only.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(889) | src/Connectors/Storage/S3/S3StorageProvider.cs:30 | S3StorageProvider, sealed, no base class. Implements IStorageProvider, IStatOperations, IServerSideCopy, IListOperations, IPresignOperations, IDisposable. |
| A1 | OWN(139) | src/Connectors/Storage/S3/S3StorageProvider.cs:751 | S3DiagnosticHandler, internal, base DelegatingHandler. Nested PrefixedReadStream is about 50 lines. Other types are under 100 lines. |
| A2 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:30 | Provider has no base class and overrides nothing. Describe is an interface implementation. |
| A2 | SHARED(KoanModule.Register, KoanModule.Report) | src/Connectors/Storage/S3/Initialization/S3StorageModule.cs:16 | Module overrides Register and Report, and reads Version from the base. |
| A3 | SHARED(IStorageProvider, IStatOperations, IServerSideCopy, IListOperations, IPresignOperations) | src/Connectors/Storage/S3/S3StorageProvider.cs:30 | All implemented by S3StorageProvider only. IDisposable is BCL. |
| A4 | MIX | src/Connectors/Storage/S3/S3StorageProvider.cs:60 | SHARED(StorageCaps.*) names; OWN(8) selects SequentialRead, Seek, PresignedRead, PresignedWrite, ServerSideCopy, Stat, List. Placement Remote at :58. No Supports* properties. |
| D1 | OWN(20) | src/Connectors/Storage/S3/S3StorageProvider.cs:580 | Bucket is BucketPrefix-container, prefix from AppHost identity. Object key is passed unchanged. No case change, hashing or truncation. |
| D2 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:580 | S3 has no secondary names. |
| D3 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:85 | No identifier quoting. Keys go to the SDK as given. |
| D4 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:657 | No query text. The only concatenation is the Moss presign URL path (:657). |
| D5 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:698 | No field or JSON path. Moss body uses fixed property-name constants (:717-724). |
| D6 | OWN(9) | src/Connectors/Storage/S3/S3StorageProvider.cs:569 | Endpoint is trimmed, split on "://", parsed by Uri, and TrimEnd('/'). No replace on query text. |
| E1 | OWN(47) | src/Connectors/Storage/S3/S3StorageProvider.cs:425 | Runs on first Write or Copy to a bucket, only when AutoCreateBuckets is on. Steps: BucketExists, then MakeBucket. |
| E2 | N/A | src/Connectors/Storage/S3/S3StorageProvider.cs:425 | S3 has no indexes. |
| E3 | ABSENT | src/Connectors/Storage/S3/S3StorageProvider.cs:427 | Existing buckets are never validated. With AutoCreateBuckets off, EnsureBucket returns at once. |
| E4 | ABSENT | src/Connectors/Storage/S3/S3StorageProvider.cs:30 | No health check or probe in the adapter directory. No base class. |
| E5 | OWN(45) | src/Connectors/Storage/S3/S3StorageProvider.cs:36 | Bucket-attempt cache, unbounded per name, evicted only on failure. Also _client and _dataClient (:41-42) and BucketPrefix write-back (:592). |
| E6 | OWN(60) | src/Connectors/Storage/S3/S3StorageProvider.cs:504 | One lazily built MinIO client under a lock, a second HttpClient for ranged reads, a 10 s presign client; disposed in Dispose (:726). No adapter retry; SDK-internal retry not examined. |
| F1 | MIX | src/Connectors/Storage/S3/S3StorageProvider.cs:588 | SHARED(AppHost.Identity) read at request time. OWN(12) builds the prefix-container name (:580-599). |
| F2 | ABSENT | src/Connectors/Storage/S3/S3StorageProvider.cs:88 | No managed fields, transforms, soft delete or classification. Default content type is application/octet-stream (Infrastructure/S3StorageConstants.cs:29). |
| F3 | OWN(27) | src/Connectors/Storage/S3/S3StorageProvider.cs:665 | No entity serializer. Moss response parsed with JsonDocument, request written with Utf8JsonWriter. No converters. |
| F4 | OWN(70) | src/Connectors/Storage/S3/S3StorageProvider.cs:133 | Maps SDK exception types and HTTP status to FileNotFound, ArgumentOutOfRange or HttpRequestException. No message-text matching. BCL exceptions, not Koan exceptions. |
| F5 | MIX | src/Connectors/Storage/S3/Discovery/S3EmulatorAdoption.cs:16 | SHARED(AwsEmulatorDiscovery.Discover, AwsEmulatorDiscovery.ExplicitAwsEnvironmentVariable); SHARED(AddKoanOptions) at S3StorageModule.cs:19. OWN(37) decides adoption. |
| F6 | OWN(70) | src/Connectors/Storage/S3/S3StorageProvider.cs:763 | Logs request URI per call. On failure logs up to 4096 bytes of upstream body (:772-776). Ranged-read client skips this handler (:559). Facts at Module:32-49. |
| F7 | SHARED(KoanEnv.Gate.Allows) | src/Connectors/Storage/S3/Discovery/S3EmulatorDiscoveryConfigurator.cs:52 | No IsDevelopment, IsProduction or direct environment reads. Gate uses S3EmulatorDiscoveryConfigurator.Magic (:41). |
| S1 put | OWN(22) | src/Connectors/Storage/S3/S3StorageProvider.cs:69 | One PutObject with stream; size passed when seekable; content type defaulted. |
| S1 get | OWN(75) | src/Connectors/Storage/S3/S3StorageProvider.cs:93 | Streamed GET. Callback feeds a Pipe via a producer task; disposal cancels the producer (:178-327). |
| S1 ranged get | OWN(68) | src/Connectors/Storage/S3/S3StorageProvider.cs:109 | Local presign, then one HTTP GET with a Range header. Avoids SDK ranged call (:118-121). |
| S1 exists | OWN(6) | src/Connectors/Storage/S3/S3StorageProvider.cs:354 | Head is not null. |
| S1 head | OWN(25) | src/Connectors/Storage/S3/S3StorageProvider.cs:361 | StatObject. Missing object or bucket returns null. Reports length, content type, last modified, ETag. |
| S1 delete | OWN(24) | src/Connectors/Storage/S3/S3StorageProvider.cs:329 | Head first, then RemoveObject. Returns false when absent. |
| S1 list | OWN(30) | src/Connectors/Storage/S3/S3StorageProvider.cs:473 | Recursive listing; skips folder markers (directory or trailing slash). Content type always null. |
| S1 copy | OWN(28) | src/Connectors/Storage/S3/S3StorageProvider.cs:387 | CopyObject within or across buckets. Ensures destination bucket. False on missing source. |
| S1 presign | OWN(60) | src/Connectors/Storage/S3/S3StorageProvider.cs:601 | Local SigV4 via SDK presign, or POST to Moss endpoint when MossEndpoint is set. Write URLs do not sign content type. |
| S2 | ABSENT | src/Connectors/Storage/S3/S3StorageProvider.cs:85 | Keys reach the SDK unchanged. No normalisation, leading-slash or traversal check. |
| S3 | OWN(12) | src/Connectors/Storage/S3/S3StorageProvider.cs:88 | Content type set on write. Head returns length, content type, last modified, ETag. No custom metadata. List returns ETag only. |
| S4 | OWN(8) | src/Connectors/Storage/S3/S3StorageProvider.cs:74 | Stream and size passed to PutObject; no adapter chunking. Multipart is inside the MinIO SDK, not examined. |
| S5 | ABSENT | src/Connectors/Storage/S3/S3StorageProvider.cs:90 | Overwrites unconditionally. No If-None-Match or ETag precondition set. |
| S6 | OWN(55) | src/Connectors/Storage/S3/S3StorageProvider.cs:133 | Not-found maps to null, false or FileNotFoundException by type or status. Range 416 maps to ArgumentOutOfRange. Auth and connectivity surface. |
| S7 | OWN(47) | src/Connectors/Storage/S3/S3StorageProvider.cs:425 | Bucket created only when AutoCreateBuckets is on (S3StorageOptions.cs:63). Emulator adoption forces it on (S3EmulatorAdoption.cs:50). |

## G. What is left

G1 (store-specific):
- MinIO SDK calls for put, get, stat, remove, copy and bucket ops: src/Connectors/Storage/S3/S3StorageProvider.cs:83, 340, 368, 393, 460.
- SDK presign: PresignedGetObjectAsync and PresignedPutObjectAsync: src/Connectors/Storage/S3/S3StorageProvider.cs:122, 606, 620.
- Raw Range header via RangeHeaderValue on a plain HttpRequestMessage: src/Connectors/Storage/S3/S3StorageProvider.cs:127-128.
- HTTP status vocabulary 206, 404, 416 for ranged reads: src/Connectors/Storage/S3/S3StorageProvider.cs:135-151.
- SDK exception types ObjectNotFoundException and BucketNotFoundException: src/Connectors/Storage/S3/S3StorageProvider.cs:239-250, 344-351.
- SDK listing through a MinioClient cast, and folder-marker rule: src/Connectors/Storage/S3/S3StorageProvider.cs:488, 492.
- SDK copy source args CopySourceObjectArgs and CopyObjectArgs: src/Connectors/Storage/S3/S3StorageProvider.cs:393-397.
- SigV4 presign limits of one second to seven days: src/Connectors/Storage/S3/Infrastructure/S3StorageConstants.cs:35-36; src/Connectors/Storage/S3/S3StorageProvider.cs:631.
- Moss presign contract, POST path and JSON field names: src/Connectors/Storage/S3/S3StorageProvider.cs:657, 717-723.
- Endpoint authority and TLS choice for the MinIO builder: src/Connectors/Storage/S3/S3StorageProvider.cs:534, 541-553.
- Default region us-east-1: src/Connectors/Storage/S3/S3StorageOptions.cs:38.
- AWS emulator file layout and CA trust: src/Connectors/Storage/S3/Discovery/S3EmulatorAdoption.cs:43-50.
- Emulator gate Magic text naming ~/.aws/emulator: src/Connectors/Storage/S3/Discovery/S3EmulatorDiscoveryConfigurator.cs:41-46.
- Second client without diagnostic handler, because presigned query signature is in the URL: src/Connectors/Storage/S3/S3StorageProvider.cs:557-559.

G2 (generic logic, approximate lines):
- Pipe-based streaming reader with producer task, cancellation and disposal: src/Connectors/Storage/S3/S3StorageProvider.cs:178-327 (about 150 lines).
- Diagnostic HTTP handler with bounded error-body capture and buffered replacement: src/Connectors/Storage/S3/S3StorageProvider.cs:751-889 (about 139 lines).
- Range-read status switch with empty-object special case: src/Connectors/Storage/S3/S3StorageProvider.cs:109-176 (about 68 lines).
- Once-per-bucket creation with failure eviction and compare-remove: src/Connectors/Storage/S3/S3StorageProvider.cs:416-471 (about 56 lines).
- Moss presign HTTP call and response parsing: src/Connectors/Storage/S3/S3StorageProvider.cs:645-691 (about 47 lines).
- Lazy client build under lock, and disposal: src/Connectors/Storage/S3/S3StorageProvider.cs:504-560, 726-745 (about 80 lines).
- Emulator adoption precedence rules: src/Connectors/Storage/S3/Discovery/S3EmulatorAdoption.cs:16-52 (about 37 lines).
- Module options binding and facts report: src/Connectors/Storage/S3/Initialization/S3StorageModule.cs:16-82 (about 67 lines).
- Recursive listing with folder-marker filter: src/Connectors/Storage/S3/S3StorageProvider.cs:473-502 (about 30 lines).
- Copy with destination bucket ensure: src/Connectors/Storage/S3/S3StorageProvider.cs:387-414 (about 28 lines).
- Delete as head-then-remove existence check: src/Connectors/Storage/S3/S3StorageProvider.cs:329-352 (about 24 lines).
- Presign expiry validation: src/Connectors/Storage/S3/S3StorageProvider.cs:627-643 (about 17 lines).
- Bucket name resolution with lazy prefix and write-back: src/Connectors/Storage/S3/S3StorageProvider.cs:580-599 (about 20 lines).
- Endpoint parsing: src/Connectors/Storage/S3/S3StorageProvider.cs:567-578 (about 12 lines).
- Seekable-stream size detection: src/Connectors/Storage/S3/S3StorageProvider.cs:74-79 (about 6 lines).

G3 (surprises):
- Option ReplicaSet is declared and never read: src/Connectors/Storage/S3/S3StorageOptions.cs:49; src/Connectors/Storage/S3/Infrastructure/S3StorageConstants.cs:20.
- Constant Logging.Configuration ("storage.s3.config") is never referenced: src/Connectors/Storage/S3/Infrastructure/S3StorageConstants.cs:50.
- Comment records a workaround measured against the AWS Emulator, where SDK ranged GET throws on 206: src/Connectors/Storage/S3/S3StorageProvider.cs:118-121.
- Range read on 416 issues an extra HEAD to decide empty object: src/Connectors/Storage/S3/S3StorageProvider.cs:153-154.
- Presign expiry is rounded up with Math.Ceiling for local SigV4, but the Moss body truncates with (int) TotalSeconds and has no range check: src/Connectors/Storage/S3/S3StorageProvider.cs:633 and :707.
- ResolveBucket writes the discovered prefix back into the shared options singleton at request time: src/Connectors/Storage/S3/S3StorageProvider.cs:592.
- Broad catch on any non-cancelled exception during the bucket race check: src/Connectors/Storage/S3/S3StorageProvider.cs:466.
- No TODO, HACK or FIXME markers in the directory (grep).
