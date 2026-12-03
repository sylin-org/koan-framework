# Sylin.Koan.Cache.Abstractions

Contracts for Koan Cache policies, entry builders, values, stores, and capability negotiation. Reference this
package when implementing a Cache provider or a module that describes cache intent without activating the Cache
runtime.

## Install

```powershell
dotnet add package Sylin.Koan.Cache.Abstractions
```

Applications normally install `Sylin.Koan.Cache` or a functional adapter instead.

## Meaningful result

```csharp
public sealed class AcmeCacheStore : ICacheStore
{
    public string Name => "acme";
    public CacheStorePlacement Placement => CacheStorePlacement.Remote;

    // Read, Write, Expire and Remove: keep the bytes you are given with the CacheDeadline's instant,
    // return them unchanged, and never read a clock. Implement ITagIndex too if the backend can index tags.
}
```

Register the provider through standard .NET DI as `IEnumerable<ICacheStore>`:

```csharp
services.TryAddEnumerable(
    ServiceDescriptor.Singleton<ICacheStore, AcmeCacheStore>());
```

Use `[ProviderPriority]` only when automatic election should prefer this store over another candidate in the same
placement. Cache compiles election once; registration order never decides.

## Guarantees and boundaries

- This package contains no `KoanModule`; referencing it alone performs no registration or I/O.
- `CacheStorePlacement` describes topology. A capability is an interface the store implements (`ITagIndex`); a
  provider name implies neither.
- Expiry, sliding, staleness and tags mean the same on every store: the cache layer owns them, not the store.
- `AllowStaleFor` means bounded stale serving; it does not imply background revalidation.
- Policy tier is application intent. Host-wide provider election belongs to `Sylin.Koan.Cache`.

See [TECHNICAL.md](TECHNICAL.md) for provider-author rules.
