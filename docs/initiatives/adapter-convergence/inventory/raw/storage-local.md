Local storage adapter (Koan.Storage.Connector.Local), directory src/Connectors/Storage/Local, 316 .cs lines total (4 files)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(246) | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | Only type over 100 lines. Sealed class, base object. Others: Module 31, Options 16, Constants 23 lines. |
| A2 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | Provider has no base class and overrides nothing. |
| A2 | OWN(31) | src/Connectors/Storage/Local/Initialization/LocalStorageModule.cs:37 | Module: base KoanModule; overrides Register (:39) and Report (:46). |
| A3 | SHARED(IStorageProvider, IStatOperations, IServerSideCopy, IListOperations) | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | All implemented by LocalStorageProvider. Interfaces in Koan.Storage.Abstractions. No I*Repository. |
| A4 | SHARED(StorageCaps.SequentialRead, Seek, ServerSideCopy, Stat, List) | src/Connectors/Storage/Local/LocalStorageProvider.cs:36 | Describe adds these five; no other Supports or Flags values. Placement Local (:34); ProviderPriority(0) (:14). |
| D1 | OWN(12) | src/Connectors/Storage/Local/LocalStorageProvider.cs:129 | Path = base + container (raw, not sanitized) + 2-byte SHA1 shard + sanitized key. Key case kept; hash only picks shard. |
| D2 | OWN(1) | src/Connectors/Storage/Local/LocalStorageProvider.cs:47 | Temp name path + ".tmp-" + Guid v7 (N); renamed over target at :56. List skips names containing ".tmp-" (:193). |
| D3 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:147 | No query language. Only separator normalization (backslash to slash) in SanitizeKey. |
| D4 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | No query text. |
| D5 | OWN(3) | src/Connectors/Storage/Local/LocalStorageProvider.cs:152 | Nested keys are file path segments: split on "/" (:152), rejoined (:163). |
| D6 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:147 | No query text. String trim and Replace at :147-149 act on the input key only. |
| E1 | OWN(2) | src/Connectors/Storage/Local/LocalStorageProvider.cs:30 | Base directory created in constructor (:29-30). Container directories created lazily on Write (:46) and Copy (:123). |
| E2 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | No indexes on a file system. |
| E3 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:23 | Constructor checks only BasePath non-whitespace. No check of an existing directory. |
| E4 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | No health check or readiness probe in any of the four files. |
| E5 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:18 | No cache or memo. The _basePath field is set once at :29. |
| E6 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:66 | No client or connection. A FileStream is opened per call and disposed by the caller or inside the method. No retry. |
| F1 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:132 | Reads no EntityContext, tenant or partition. Container arrives as a finished string and becomes a path segment. |
| F2 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | No managed fields, soft delete or classification in the four files. |
| F3 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | Bytes only, no serializer. contentType parameter is accepted and not used. |
| F4 | OWN(12) | src/Connectors/Storage/Local/LocalStorageProvider.cs:139 | Traversal and invalid keys throw InvalidOperationException (:139, :156, :161, :228). Native FileNotFoundException propagates (:69). No message matching. |
| F5 | SHARED(OptionsExtensions.AddKoanOptions) | src/Connectors/Storage/Local/Initialization/LocalStorageModule.cs:42 | Binds Koan:Storage:Providers:Local with validateOnStart true (OptionsExtensions.cs:21). Default ".koan/storage" with [Required] (LocalStorageOptions.cs:68-69). No connection resolution. |
| F5 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:14 | No "auto" value read anywhere in the adapter. Discovery is only ProviderPriority(0). |
| F6 | MIX | src/Connectors/Storage/Local/Initialization/LocalStorageModule.cs:46 | Shared: Describe(Version) (KoanModule.cs:50). Own (:46-51): publishes BasePath as configured, or "(not set)". No secrets or bodies. |
| F7 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:20 | No IsDevelopment, IsProduction or environment variable reads. Only configuration reads. |
| S1 | OWN(15) | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | put (Write): stream to temp file with 64 KB buffer, flush, File.Move overwrite. |
| S1 | OWN(4) | src/Connectors/Storage/Local/LocalStorageProvider.cs:66 | get (OpenRead): FileStream returned directly. |
| S1 | OWN(18) | src/Connectors/Storage/Local/LocalStorageProvider.cs:73 | ranged get (OpenReadRange): end clamped to length-1; slice buffered in MemoryStream. |
| S1 | OWN(1) | src/Connectors/Storage/Local/LocalStorageProvider.cs:101 | exists (Exists): File.Exists. |
| S1 | OWN(8) | src/Connectors/Storage/Local/LocalStorageProvider.cs:107 | head (Head): length and LastWriteTimeUtc; ETag from them. |
| S1 | OWN(5) | src/Connectors/Storage/Local/LocalStorageProvider.cs:93 | delete (Delete): returns false when the file is absent. |
| S1 | OWN(45) | src/Connectors/Storage/Local/LocalStorageProvider.cs:173 | list (ListObjects): enumerates shard directories; prefix via ordinal-ignore-case StartsWith (:198). |
| S1 | OWN(8) | src/Connectors/Storage/Local/LocalStorageProvider.cs:119 | copy (Copy): File.Copy overwrite. No move operation exposed. |
| S1 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:119 | presigned URL: a local file path has no URL form. |
| S2 | OWN(20) | src/Connectors/Storage/Local/LocalStorageProvider.cs:144 | Key: backslash to slash, trim, strip leading slash, reject empty, "." and "..", reserved and control characters (:17, :158-160). |
| S2 | OWN(12) | src/Connectors/Storage/Local/LocalStorageProvider.cs:129 | Containment: GetPath (:129-142) and GetContainerPath (:220-232) check the full path stays under base. Container is not run through SanitizeKey. |
| S3 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | Content type is accepted and not stored. Head (:115) and ListObjects (:204) return ContentType null. |
| S3 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:15 | No metadata stored or returned. |
| S3 | OWN(2) | src/Connectors/Storage/Local/LocalStorageProvider.cs:114 | ETag = quoted hex of LastWriteTimeUtc ticks and length. No content hash. Same formula at :206. |
| S4 | OWN(10) | src/Connectors/Storage/Local/LocalStorageProvider.cs:50 | Write and OpenRead stream with 64 KB buffers. Ranged read buffers the whole slice in memory (:85-88). No multipart. |
| S5 | OWN(3) | src/Connectors/Storage/Local/LocalStorageProvider.cs:56 | Write overwrites: temp file then File.Move overwrite. Copy overwrites via File.Copy (:125). |
| S5 | ABSENT | src/Connectors/Storage/Local/LocalStorageProvider.cs:43 | No conditional write. ETag is not checked on Write. |
| S5 | OWN(10) | src/Connectors/Storage/Local/LocalStorageProvider.cs:47 | Atomicity is temp-then-rename. FlushAsync at :53 is not a flush-to-disk. |
| S6 | OWN(6) | src/Connectors/Storage/Local/LocalStorageProvider.cs:96 | Delete returns false and Head returns null when absent (:96, :110). Exists returns false. |
| S6 | N/A | src/Connectors/Storage/Local/LocalStorageProvider.cs:69 | OpenRead and Copy: native FileNotFoundException propagates (:69, :125). |
| S6 | OWN(2) | src/Connectors/Storage/Local/LocalStorageProvider.cs:80 | OpenReadRange throws ArgumentOutOfRangeException for start beyond end, including empty files (:80-81). |
| S7 | OWN(3) | src/Connectors/Storage/Local/LocalStorageProvider.cs:30 | Base directory at construction; container created implicitly on Write (:46) and Copy target (:123). No explicit create. |

## G. What is left

G1 (store-specific spelling):
- Shard is the first 2 bytes of SHA1(key) as lowercase hex: src/Connectors/Storage/Local/LocalStorageProvider.cs:166-171.
- Temp suffix ".tmp-" plus Guid.CreateVersion7: src/Connectors/Storage/Local/LocalStorageProvider.cs:47.
- File.Move(temp, path, overwrite: true) as commit: src/Connectors/Storage/Local/LocalStorageProvider.cs:56.
- FileOptions SequentialScan and RandomAccess, FileShare.Read on reads: src/Connectors/Storage/Local/LocalStorageProvider.cs:50, :69.
- ETag built from LastWriteTimeUtc.Ticks and Length in hex: src/Connectors/Storage/Local/LocalStorageProvider.cs:114, :206.
- Invalid name characters from Path.GetInvalidFileNameChars plus a fixed portable set: src/Connectors/Storage/Local/LocalStorageProvider.cs:17, :160.
- Listing reconstructs keys relative to each shard directory with EnumerateFiles AllDirectories: src/Connectors/Storage/Local/LocalStorageProvider.cs:183-195.

G2 (generic logic, approximate lines):
- Key sanitizing and validation: SanitizeKey, about 20 lines (src/Connectors/Storage/Local/LocalStorageProvider.cs:144-164).
- Containment check, repeated for object paths and container paths: GetPath about 14 lines (:129-142), GetContainerPath about 13 lines (:220-232).
- Atomic write by temp file and rename: Write about 22 lines (:43-64).
- Range clamp and slice copy: OpenReadRange about 18 lines (:73-91), CopyRange 11 lines (:234-244).
- Prefix-filtered listing with temp-file skip: ListObjects about 45 lines (:173-218).
- Options presence check in constructor: 5 lines (:23-27).

G3 (surprises):
- Contradiction on relative paths: src/Connectors/Storage/Local/Infrastructure/LocalStorageConstants.cs:11 says process working directory; src/Connectors/Storage/Local/LocalStorageOptions.cs:63 says content root.
- Report shows "(not set)" when empty (src/Connectors/Storage/Local/Initialization/LocalStorageModule.cs:49-50), though the default ".koan/storage" applies (LocalStorageOptions.cs:69).
- contentType parameter of Write is unused: src/Connectors/Storage/Local/LocalStorageProvider.cs:43.
- OpenReadRange disposes its FileStream only on the success path, with no using: src/Connectors/Storage/Local/LocalStorageProvider.cs:84-89.
- Copy creates the target directory before the source is checked, so a missing source leaves an empty directory: src/Connectors/Storage/Local/LocalStorageProvider.cs:123-125.
- Copy returns true when source and target are the same path (ordinal-ignore-case compare): src/Connectors/Storage/Local/LocalStorageProvider.cs:124-126.
- Container string is not sanitized, only containment-checked: src/Connectors/Storage/Local/LocalStorageProvider.cs:131 and :222.
- No TODO, HACK or unread flags in the four files.

UNSURE rows: 0
