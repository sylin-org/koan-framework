Koan.Cache.Adapter.Sqlite | src/Koan.Cache.Adapter.Sqlite | 508 .cs lines

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(423) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:22 | SqliteCacheStore, lines 22-444. Base none. Interfaces ICacheStore, IDisposable. Only type over 100 lines. |
| A2 | SHARED(KoanModule.Register, KoanModule.Report) | src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:24 | Module base KoanModule; overrides Register (3 lines) and Report (12 lines). Store has no base class and no overrides. |
| A3 | SHARED(ICacheStore) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:22 | SqliteCacheStore implements ICacheStore directly. Module registers it with TryAddEnumerable at line 27. |
| A4 | OWN(6) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:66 | Describe adds CacheCaps Tags, SlidingExpiration, BoundedStaleServing, BinaryPayload, Persistent. Placement Local (line 64). No Supports* properties, no Flags values. |
| D1 | OWN(1) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:25 | Table cache_entries, literal. Key stored as key.Value unchanged: no prefix, case change or hashing. |
| D2 | OWN(4) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:44 | Indexes idx_cache_expiration and idx_cache_entry_tags_tag, IF NOT EXISTS. PK and FK inline in literal SQL. |
| D3 | N/A | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:24 | No runtime identifier building; all table and column names are literals. |
| D4 | OWN(0) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:96 | Every value bound through AddWithValue. No value concatenation found in the directory. |
| D5 | N/A | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:202 | No nested members. Tags are serialized to a JSON string value, not a path. |
| D6 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:221 | No Replace, regex or string surgery on SQL text. Trim applies to tag values only. |
| E1 | OWN(~70) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:301 | Runs on first use from EnsureInitialized, called by every public method. Steps: create directory, foreign_keys pragma, add sliding column, schema, legacy tag migration, WAL pragma. |
| E2 | OWN(4) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:44 | Two indexes in the schema literal with IF NOT EXISTS. No try block; a failure propagates out of EnsureInitialized. |
| E3 | OWN(19) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:333 | Checks only that sliding_ttl_ms exists via PRAGMA table_info; adds it if missing. No validation of other columns or indexes. |
| E4 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:22 | No health check or readiness probe in the directory. Module only registers and reports. |
| E5 | OWN(3) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:53 | One init flag, set once under _initLock (lines 54, 304, 329). Holds no data memo. |
| E6 | OWN(5) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:373 | New SqliteConnection per operation, closed by await using. No retry policy. Pooling left to library default; no pooling key set (lines 397-404). |
| F1 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:73 | Reads no EntityContext, tenant or partition. Receives a finished CacheKey and uses it verbatim. |
| F2 | OWN(~35) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:127 | Sets created_utc (line 199). Recomputes sliding expiry and stale windows on read (127-137) and write (165-169). No soft delete or classification. |
| F3 | MIX | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:196 | Shared: CacheValue.ToBytes and CacheValue From* decoders. Own: content kind as int (197); tags as JSON via System.Text.Json default options (202, 436). No custom converters. |
| F4 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:438 | No native-to-Koan mapping; SqliteException propagates raw. Only JsonException is caught, in ParseTags, and swallowed. No message matching. |
| F5 | MIX | src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:26 | Shared: AddKoanOptions, TryAddEnumerable. Own: default path .Koan/cache/cache.db (Infrastructure/Constants.cs:12) and Path.GetFullPath resolution (SqliteCacheStore.cs:400). No auto value. |
| F6 | MIX | src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:30 | Shared: ProvenanceModuleWriter Describe and AddSetting. Own: 12-line Report body. Reports DatabasePath. Debug log (SqliteCacheStore.cs:328) includes DatabasePath. No connection string or credential logged. |
| F7 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:30 | No IsDevelopment, IsProduction or environment variable reads. Report takes an env parameter and does not use it. |
| K1 | OWN(~220) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:73 | Single-key ops: Fetch (73-157), Set (159-226), Remove (228-235), Touch (237-245), Exists (247-270), EnumerateByTag (272-293). No bulk get, set or remove. |
| K2 | OWN(~45) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:165 | Absolute, sliding (sliding_ttl_ms column) and stale-until expiry, computed at write. Removal is lazy on access (115-125, 264-268). No sweeper. Touch with null TTL clears expiry (241). |
| K3 | OWN(~25) | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:272 | Tags in cache_entry_tags with NOCASE. EnumerateByTag only lists keys. No removal by tag and no change notification; coherence is the shared SQLite file. |
| K4 | MIX | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:196 | Shared: CacheValue.ToBytes and From* decoders. Own: content kind int (197); runtime type stored as AssemblyQualifiedName and resolved by Type.GetType (198, 105), null if unresolvable. |
| K5 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:53 | No single flight or stampede lock. _initLock guards only EnsureInitialized (lines 304-330). |
| K6 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:96 | No prefix, scope or hashing. key.Value is passed verbatim to every statement. |
| K7 | ABSENT | src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:76 | No catch around store calls; SQLite errors propagate. A missing key returns Miss (line 100), not an error. |

G1 (store-specific spelling):
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:178-194: INSERT ... ON CONFLICT(key) DO UPDATE with excluded.* columns.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:219 and :366: INSERT OR IGNORE for tag rows.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:39, :47, :283: COLLATE NOCASE on tag column, its index and the query predicate.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:41 and :313: FOREIGN KEY ON DELETE CASCADE; PRAGMA foreign_keys=ON.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:325: PRAGMA journal_mode=WAL.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:336, :340, :349: sqlite_master lookup, PRAGMA table_info, ALTER TABLE ADD COLUMN.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:397-404: SqliteConnectionStringBuilder with ReadWriteCreate, Shared cache, ForeignKeys.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:298: SqliteConnection.ClearPool in Dispose.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:102 and :196: byte[] BLOB read by reader[0] cast and written as bytes.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:415-425: DateTimeOffset stored as "O" round-trip text, parsed with RoundtripKind.

G2 (generic logic):
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:115-125: expiry check and lazy removal on fetch (~11 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:127-137: sliding expiry recompute, preserving stale window (~11 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:164-169: absolute and stale expiry computed at write (~6 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:171-225: upsert, tag clear and re-insert in one transaction (~55 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:215-223: skip blank tags, trim, insert (~9 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:301-331: init under lock: directory, pragmas, schema, migration (~31 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:333-371: column presence check and legacy tag migration (~39 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:139-156: content-kind switch and hit options assembly (~18 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:430-443: tag parsing, JSON array or comma split fallback (~14 lines).
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:264-268: Exists performs expiry check and removal (~5 lines).

G3 (surprises):
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:297-299: Dispose opens a new connection only to call ClearPool on it.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:105: Type.GetType on stored runtime type; null if unresolvable, no log.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:241: Touch with null TTL clears the expiry, so the entry no longer expires.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:100, :118, :124: Miss results use a new CacheEntryOptions(), discarding stored options.
- src/Koan.Cache.Adapter.Sqlite/Stores/SqliteCacheStore.cs:435-441: JsonException swallowed; comma-split fallback kept on the read path, comment at line 440 cites pre-1.0 rows.
- src/Koan.Cache.Adapter.Sqlite/Initialization/SqliteCacheModule.cs:30: env parameter of Report is unused.
- No TODO, HACK or dead code found in the directory.
