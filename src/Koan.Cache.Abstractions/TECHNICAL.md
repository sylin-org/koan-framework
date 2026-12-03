# Sylin.Koan.Cache.Abstractions technical notes

## Contract ownership

`ICacheStore` is the provider SPI: identity, placement, and four members over values the cache layer builds —
`Read`, `Write`, `Expire`, `Remove`. `ITagIndex` is the one capability a store may add. `ICacheClient` and `ICacheEntryBuilder<T>` are application-facing contracts;
providers do not implement them.

`CacheEntryOptions` is the developer aggregate. It projects into the stricter `CacheReadOptions` and
`CacheWriteOptions` the cache layer reads; stores never see them. `CacheTier` is consumed by the runtime topology and therefore does not appear
on the store contract.

## Provider laws

- `Name` is stable and unique within one host, compared case-insensitively.
- `Placement` is either Local or Remote and must agree with the host-wide pin it satisfies.
- A store keeps the bytes it is given and returns them unchanged with the instant it was given
  (`CacheRecord.RemoveAt`). It never reads a clock: `CacheDeadline.At` is the instant to keep and return,
  `CacheDeadline.After` the same instant as a duration for a backend that expires by duration.
- After that instant no reader may see the record; a store may drop it then or later, since the layer checks.
- `Expire` moves the instant of an existing record and does nothing when there is none.
- `ITagIndex` lists keys under exact, ordinal tags; the layer normalises them first. An index may keep a key a little
  longer than its record: the layer checks each key against its record's header.
- Cancellation and provider errors propagate; stores do not silently weaken an explicit operation.

The layer owns the record format, freshness, the stale window (bounded by both writer and reader), sliding (never past
the absolute TTL), touch, tags and the unreadable record (removed, served as a miss).

Cache owns provider election, layering, physical segmentation, serialization, coherence meaning, health, and facts.
Adapters own backend mechanics and the capability interfaces they implement.
