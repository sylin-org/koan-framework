# Cache-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md), the cache layer spec (`docs/initiatives/adapter-convergence/specs/cache.md`, a design record) and the code in `Koan.Cache` and `Koan.Cache.Abstractions`. Package mechanics and gates are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`. Exemplars: **Sqlite** (`src/Koan.Cache.Adapter.Sqlite/`, a `Local` store with persistence), **Redis** (`src/Koan.Cache.Adapter.Redis/`, a `Remote` store, on the shared `Koan.Redis` node) and the in-process memory store.

## What an adapter is

A cache store is an `ICacheStore` (`Koan.Cache.Abstractions.Stores`) and nothing more:

| Member | Rule |
|---|---|
| `Name`, `Placement` (`CacheStorePlacement.Local` or `Remote`) | identity, and whether other nodes' keys live there |
| `Failures` (`FailureMap`), `Declare(id)` | native codes classified by the framework; an optional `NodeDeclaration` when the store has a node of its own |
| `Read(CacheKeyName)` | a `CacheRecord` (the bytes and `RemoveAt`) or null |
| `Write(key, ReadOnlyMemory<byte>, CacheDeadline? removeAt)` | stores exactly the bytes it was given |
| `Expire(key, removeAt)` | moves the expiry of an existing record (the sliding and `Touch` paths) |
| `Remove(key)` | `true` when a record existed |

Optional: `ITagIndex` (`Index`, `Keys`, `Unindex`) where the store can keep a tag index, and `IExpirySweep` (`RemoveExpired(now)` returning a count) where records otherwise stay until read. Without them the layer's in-process tag index serves a `Local` store; on a `Remote` store the framework warns once that tag invalidation reaches only keys this node knows.

## What the layer does so you do not

- **The record.** `CacheRecordCodec` writes a versioned binary header (the expiry plan, tags, content kind) with the payload unchanged; a record the layer cannot decode is logged once per key, removed and served as a miss. A cache may be cold, so nothing is migrated.
- **Expiry arithmetic.** `CacheExpiryPlan` computes fresh-until, stale-until, the sliding window and `RemoveAt` on the host's `TimeProvider`, rechecks `RemoveAt` on every read and treats a passed instant as a miss. The store keeps a record no longer than `RemoveAt`.
- **Tags** are normalised (trimmed, distinct, lower-cased invariant) and **keys** are `CacheKeyName` values issued under the host's namespace particle; compare them ordinally and never build a prefix of your own.
- **A cache failure is never an application failure.** A read is a miss, a write or remove is dropped, the node reports degraded and one warning is raised; the store's job is to classify (`FailureMap`), not to swallow.
- **Sweep scheduling** is an `AdapterWorker`; the store implements only `RemoveExpired`.

## Registration and node

`services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheStore, YourStore>())` in the one `KoanModule`, with `[ProviderPriority]` ordering Local tiers (SQLite outranks the in-process memory store when referenced). A store that needs a server stands on a shared backend node (Redis uses `Koan.Redis` and its `redis` node; the cache adds no probe of its own). A file-backed store resolves its path through `LocalRoute` (`auto` resolved by the graph). Credentials are `Secret`s and appear in no log, fact or health sample.

## Oracle

Derive `CacheAdapterConformanceSpecs` (`tests/Suites/Cache/AdapterSurface/Koan.Cache.AdapterSurface.TestKit/`), as `RedisConformanceSpec` does: name the `Provider`, implement `Configure` and `StartHost` (a real `AddKoan()` host under the application code the kit chooses, with the kit's `FakeTimeProvider` registered before `AddKoan()`). The kit derives `AdapterConformance` on the `cache` node and proves expiry, sliding, `Touch`, tag case, key namespace, record bytes, store failure and tag and sweep capabilities against the store it elects. Hermetic specs elect the store explicitly rather than rely on a default tier.
