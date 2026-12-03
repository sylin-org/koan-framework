# Sylin.Koan.Cache.Adapter.Sqlite technical notes

## Activation and election

`SqliteCacheModule` appends `SqliteCacheStore` through standard `IEnumerable<ICacheStore>` DI. Priority 50 wins
automatic Local election over Memory priority 10. `Koan:Cache:LocalProvider=sqlite` is an optional fail-closed host pin,
not a required setup step.

## Storage model

`cache_records (key, record BLOB, remove_at)` keeps the bytes the cache layer built and the instant it gave, as UTC
ticks. `cache_record_tags (entry_key, tag)` is the store's `ITagIndex`: exact ordinal tags (the layer normalises
them), cascading with the record. Lookup is by tag equality; it never uses `LIKE`.

Initialization is idempotent: it creates the schema if missing, enables foreign keys and selects WAL mode. A
database from before this layout keeps its old `cache_entries` tables, unused: the cache starts cold.

The store never reads a clock. The layer judges each record on the host clock, moves its instant on a sliding read
(`Expire`), and removes a record past its instant when it meets it on a read or a tag walk. There is no background
sweeper yet.

## Limits

SQLite persistence is process-local infrastructure, not distributed durability or coherence. File placement,
backup, encryption, and filesystem durability remain operator responsibilities.
