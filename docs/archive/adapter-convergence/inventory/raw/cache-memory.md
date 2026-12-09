Memory (ICacheStore) + Coherence (CoherenceCoordinator, NodeIdProvider) | src/Koan.Cache/Adapters/Memory, src/Koan.Cache/Coherence | 369 .cs lines (4 files: 233 + 10 + 112 + 14)

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(233) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:25 | Over 100 lines. Sealed, no base class. Nested CacheEnvelope record :226-232 (7 lines). |
| A1 | OWN(112) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:16 | Over 100 lines. No base class. Also declares record struct CacheInvalidationSignal :106-112 (7 lines). |
| A1 | OWN(10) | src/Koan.Cache/Adapters/Memory/MemoryCacheAdapterOptions.cs:6 | Options class, under 100 lines. |
| A1 | OWN(14) | src/Koan.Cache/Coherence/NodeIdProvider.cs:11 | Under 100 lines. Holds one Guid per process. |
| A2 | OWN(~200) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:25 | No base class. Implements Name, Placement, Describe, Fetch, Set, Remove, Touch, Exists, EnumerateByTag. |
| A2 | SHARED(CacheServices.Register) | src/Koan.Cache/Initialization/CacheServices.cs:74 | No factory type. Registered by TryAddEnumerable(ICacheStore) in shared CacheServices. |
| A2 | OWN(112) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:16 | Coordinator: no base class; overrides StartAsync, StopAsync, Handle, BroadcastEvict. |
| A3 | SHARED(ICacheStore, IDescribesCapabilities) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:25 | Memory store is the ICacheStore implementation. Describe comes from IDescribesCapabilities. |
| A3 | SHARED(IHostedService, IHandleFrameworkBroadcast) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:22 | Coordinator implements IHostedService (Microsoft) and Communication's IHandleFrameworkBroadcast<CacheInvalidationSignal>. |
| A4 | SHARED(CacheCaps.Tags, CacheCaps.SlidingExpiration, CacheCaps.BoundedStaleServing, CacheCaps.BinaryPayload) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:43-47 | Describe sets four capabilities. CacheCaps.Persistent not set. Placement=CacheStorePlacement.Local (:41). |
| A4 | N/A | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:26-29 | Coordinator declares no capabilities. |

## D. Names and text

| Q | Code | Where | Note |
|---|---|---|---|
| D1 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:52 | Uses CacheKey.Value verbatim as IMemoryCache key. No prefix, case change or hash. Name="memory" at :39. |
| D2 | OWN(~50) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:30 | In-process tag index `_tagIndex`, OrdinalIgnoreCase comparer. No native secondary name. |
| D3 | N/A | - | No identifier quoting; no query text. |
| D4 | N/A | - | No query text. |
| D5 | N/A | - | No field or JSON paths. |
| D6 | N/A | - | No query text. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 | N/A | src/Koan.Cache/Initialization/CacheServices.cs:72 | No container. IMemoryCache from shared services.AddMemoryCache(). |
| E2 | N/A | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:131 | No indexes. Tag index is populated on Set. |
| E3 | N/A | - | Nothing exists to validate. |
| E4 | ABSENT | - | No health check, probe or base class in either directory. |
| E5 | OWN(~50) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:30 | Tag index bounded only by distinct tag count (TagIndexCapacity 2048, MemoryCacheAdapterOptions.cs:9; check at :198). Per-tag key sets unbounded. IMemoryCache has no SizeLimit (CacheServices.cs:72). |
| E6 | N/A | src/Koan.Cache/Initialization/CacheServices.cs:74 | Process-local. No connection, pooling or retry. Singleton via DI. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:84-104 | Store reads no ambient context. CacheWriteOptions Region and ScopeId are not read. Key arrives pre-scoped. |
| F1 | OWN(1) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:26 | Coordinator reads NodeId for the origin filter only (:90), not for scoping. |
| F2 | ABSENT | - | No managed fields, soft delete or classification. |
| F3 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:105 | No serializer. Stores the CacheValue object by reference. Serialization is upstream in shared ICacheSerializer (CacheServices.cs:67-69). |
| F4 (memory) | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:51 | No native errors to map. Only explicit ct.ThrowIfCancellationRequested calls. |
| F4 (coherence) | OWN(~10) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:96-102 | Catch-all in Handle logs a warning, does not rethrow. Startup throws InvalidOperationException for Required with built-in broadcast (:49-55). |
| F5 | SHARED(AddKoanOptions) | src/Koan.Cache/Initialization/CacheServices.cs:73 | Binds MemoryCacheAdapterOptions to Cache:Memory. The options class is OWN(10) with [Range(1, int.MaxValue)] on TagIndexCapacity. |
| F5 (coherence) | SHARED(CacheOptions.CoherenceMode) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:33 | AutoDetect is resolved at StartAsync (:31-63) against the layered topology. |
| F6 (memory) | OWN(~15) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:75 | Debug logs carry cache key and tag names only. No connection data. |
| F6 (coherence) | OWN(~10) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:58-62 | Logs provider id, assurance and mode values. Logs keys at :80 and :98. No bodies. |
| F7 | ABSENT | - | No IsDevelopment, IsProduction or environment variable reads in either directory. |

## K. Cache only

| Q | Code | Where | Note |
|---|---|---|---|
| K1 | OWN(~113) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:49 | Single-key Fetch, Set, Remove, Exists. Bulk forms absent: ICacheStore has single-key members only (ICacheStore.cs:30-39). |
| K2 | OWN(~30) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:110-117 | Absolute: native AbsoluteExpiration set to the stale ceiling (:110-114), and re-checked in Fetch (:66-72). Sliding: native SlidingExpiration (:116-117). |
| K3 (memory tags) | OWN(~50) | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:177-224 | Tag index is in-process only. EnumerateByTag yields from the index. Nothing persisted. |
| K3 (memory replace) | UNSURE | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:93-94, :120-131 | Searched for whether the Replaced eviction callback (:120-128) runs before or after IndexTags (:131). Callback timing in Microsoft.Extensions.Caching.Memory is not shown in source here. |
| K3 (coherence) | MIX: SHARED(IFrameworkSignalPublisher.TryBroadcast, LayeredCache.EvictLocal) + OWN(112) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:72-103 | One best-effort signal per write. Receiver evicts its own L1 only. L1 TTL is the staleness bound. |
| K4 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:105 | No serialization. CacheValue kept as the object reference. |
| K5 | ABSENT | src/Koan.Cache/Initialization/CacheServices.cs:49 | No single-flight or lock in the store. Keyed lease gate is registered in shared layer. |
| K6 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:52 | Uses CacheKey.Value verbatim. No prefix, scope or hash. |
| K7 | ABSENT | src/Koan.Cache/Adapters/Memory/MemoryCacheStore.cs:49-175 | No try/catch in the store. Failures are not mapped to a miss here. |
| K7 (coherence) | OWN(~10) | src/Koan.Cache/Coherence/CoherenceCoordinator.cs:96-102 | Apply failure is logged and treated as best-effort. L1 TTL stays the bound. |

## G. What is left

G1 (store-specific spelling):

- MemoryCacheStore.cs:52, :130, :138-139: IMemoryCache TryGetValue, Set, Remove.
- MemoryCacheStore.cs:110-117: MemoryCacheEntryOptions AbsoluteExpiration and SlidingExpiration.
- MemoryCacheStore.cs:119: CacheItemPriority.Normal.
- MemoryCacheStore.cs:120-128: PostEvictionCallbacks; the callback drives RemoveTags.
- MemoryCacheStore.cs:30: ConcurrentDictionary with OrdinalIgnoreCase comparer.
- MemoryCacheStore.cs:176-182: IAsyncEnumerable with EnumeratorCancellation and Task.Yield.
- MemoryCacheStore.cs:226-232: nested CacheEnvelope record.
- NodeIdProvider.cs:13: Guid.NewGuid per process.
- CoherenceCoordinator.cs:76-78: signals.TryBroadcast with CacheInvalidationSignal.
- CoherenceCoordinator.cs:28-29, :49: BroadcastProviderId, BroadcastAssurance, BroadcastIsBuiltIn.
- CoherenceCoordinator.cs:33: IOptionsMonitor CurrentValue.CoherenceMode.
- CoherenceCoordinator.cs:106-112: record struct signal with ContractId string.

G2 (generic logic):

- MemoryCacheStore.cs:55-81 (~27 lines): Fetch expiry decision: stale ceiling, absolute TTL, AllowStaleFor opt-in.
- MemoryCacheStore.cs:84-133 (~50 lines): Set: derive absolute and stale expiry; replace old tags; normalise tags; build envelope and entry options.
- MemoryCacheStore.cs:96-102 (~7 lines): tag normalisation: drop blanks, trim, distinct case-insensitive.
- MemoryCacheStore.cs:146-155 (~10 lines): Touch re-enters Set with refreshed TTL.
- MemoryCacheStore.cs:163-172 (~10 lines): Exists staleness check.
- MemoryCacheStore.cs:192-209 (~18 lines): tag index capacity guard.
- MemoryCacheStore.cs:211-224 (~14 lines): RemoveTags, dropping empty tag sets.
- CoherenceCoordinator.cs:31-64 (~34 lines): StartAsync gates: Disabled, not layered, Required with built-in broadcast.
- CoherenceCoordinator.cs:72-86 (~15 lines): BroadcastEvict best-effort publish.
- CoherenceCoordinator.cs:88-103 (~16 lines): Handle: origin filter, then L1-only eviction.

G3 (surprises):

- CoherenceCoordinator.cs:49-55 throws at startup when Required meets the built-in FrameworkBroadcasts provider. Intended by design text; listed for completeness.
- MemoryCacheStore.cs:182: Task.Yield at the start of EnumerateByTag. No stated reason in source.
