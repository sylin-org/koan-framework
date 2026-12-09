Koan.Cache.Adapter.Redis | directory src/Koan.Cache.Adapter.Redis | 945 .cs lines (9 files)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 RedisCacheStore | OWN(417) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | Sealed class, 417 lines, implements ICacheStore, no base class |
| A1 RedisCacheCommunicationAdapter | OWN(243) | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:23 | Internal sealed, 243 lines, implements ICommunicationAdapter, no base class |
| A1 other types | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheEnvelope.cs:7 | Envelope 9 lines, CacheValueModel 44, CacheEntryOptionsModel 60; none over 100 |
| A2 repository base | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | No base class; overrides nothing |
| A2 adapter base | N/A | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:23 | No base class; overrides nothing |
| A2 module base | SHARED(KoanModule) | src/Koan.Cache.Adapter.Redis/Initialization/RedisCacheModule.cs:148 | Overrides Register (150) and Report (170) only |
| A3 store | SHARED(ICacheStore) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | Implemented by RedisCacheStore; interface in Koan.Cache.Abstractions |
| A3 adapter | SHARED(ICommunicationAdapter) | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:23 | Implemented by RedisCacheCommunicationAdapter; interface in Koan.Communication |
| A3 other | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | No I*Repository type; no other Koan capability interface |
| A4 Describe | SHARED(CacheCaps.Tags, SlidingExpiration, BoundedStaleServing, BinaryPayload) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:56 | Four flags added in Describe |
| A4 Placement | SHARED(CacheStorePlacement.Remote) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:54 | Placement is Remote |
| A4 priority | OWN(1) | src/Koan.Cache.Adapter.Redis/Infrastructure/Constants.cs:193 | ProviderPriority 100 on store and coherence adapter |
| A4 comm lanes | OWN(5) | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:49 | FrameworkBroadcasts lane only when store is RedisCacheStore and coherence not Disabled |
| A4 comm assurance | SHARED(CommunicationDeliveryAssurance.BestEffort, CommunicationAdapterCapabilities flags) | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:54 | BestEffort; five capability flags; IsLayered true |
| D1 storage name | OWN(8) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:403 | KeyPrefix plus instance prefix plus CacheKey.Value; no case change, hashing or truncation |
| D2 secondary names | OWN(4) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:405 | Tag set key is TagPrefix plus instance prefix plus tag; no other secondary names |
| D3 quoting | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:403 | Redis keys are binary-safe; no quoting function |
| D4 values in text | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:353 | No query text; Lua script receives values only as KEYS and ARGV |
| D5 field path | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheEnvelope.cs:74 | No nested paths; Metadata dictionary stored whole in envelope |
| D6 text surgery | ABSENT | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:407 | No Replace or regex on query text; NormalizePrefix trims colons on config prefixes only |
| E1 provisioning | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:46 | Redis has no container; keys and tag sets are created by writes |
| E2 index creation | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:46 | No index kinds; tags are sets created on write |
| E3 validation | N/A | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:46 | No container to validate |
| E4 readiness | ABSENT | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | No health check or probe in adapter; base class none |
| E5 memos | OWN(15) | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:29 | Holds subscriptions, inboxes and workers sized by route count; no data memo |
| E6 connection | SHARED(IConnectionMultiplexer) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:29 | Multiplexer injected; module note says Koan.Redis owns lifetime; no retry or pooling here |
| F1 scoping | OWN(10) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:403 | Applies instance prefix to keys and tags; reads no EntityContext; Region and ScopeId copied, not keyed |
| F2 managed fields | OWN(30) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:275 | Builds envelope timestamps and expiry ticks; sliding refresh rewrites CreatedUtcTicks (310) |
| F3 serialization | MIX | src/Koan.Cache.Adapter.Redis/Serialization/RedisCacheJsonConverter.cs:50 | Shared JsonDefaults.Options; own envelope models; no own converters; source-gen context unused |
| F4 failure mapping | MIX | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:156 | Publish maps to shared CommunicationAdapterException Unavailable; store lets Redis exceptions propagate (store:67); no message matching |
| F5 options | MIX | src/Koan.Cache.Adapter.Redis/Initialization/RedisCacheModule.cs:153 | Shared AddKoanOptions binding; own PostConfigure defaults for prefixes and channel; Database -1 passed to GetDatabase; no auto value |
| F6 logs | OWN(8) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:78 | Warnings log CacheKey value and exception object; coherence logs mesh id and contract count; no connection string or body |
| F7 env reads | ABSENT | src/Koan.Cache.Adapter.Redis/Initialization/RedisCacheModule.cs:170 | No IsDevelopment, IsProduction or environment variable reads |
| K1 get set remove exists | OWN(200) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:62 | Fetch, Set, Remove, Touch and Exists implemented in store |
| K1 bulk forms | ABSENT | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:27 | No multi-key get, set or remove |
| K2 expiry | OWN(70) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:386 | Absolute and sliding; native key TTL from stale-until if set else absolute; lazy eviction on read; no sweep |
| K3 tags | OWN(120) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:333 | Tags are Redis sets indexed by Lua script with TTL alignment; enumerated by SetScan; invalidation meaning owned by Cache (store:23) |
| K3 coherence | MIX | src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:116 | Own pub/sub transport behind shared ICommunicationAdapter; best-effort; ingress drops newest when full (96) |
| K4 serialization | MIX | src/Koan.Cache.Adapter.Redis/Serialization/RedisCacheJsonConverter.cs:50 | Shared JsonDefaults.Options serializes own envelope; binary content is a byte array property inside the JSON |
| K5 stampede | ABSENT | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheEnvelope.cs:68 | No single flight or locks; SingleflightTimeout persisted but never read by adapter |
| K6 key building | OWN(25) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:403 | Key prefix plus instance prefix plus value; NormalizePrefix trims colons; channel name uses SHA256 (coherence:241) |
| K7 failure policy | OWN(25) | src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:67 | Redis errors propagate; corrupt entry logs, deletes key, returns Miss (76-81); EnumerateByTag drops bad members silently (234) |

G1. Store-specific spelling
- StringGetDeleteAsync for atomic get-and-remove: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:125
- StringSetAsync with computed Expiration: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:294
- Lua IndexTagScript using PTTL, SADD, PEXPIRE, PERSIST: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:321
- ScriptEvaluateAsync with RedisKey and RedisValue arrays, one call per tag: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:353
- SetScan tag enumeration: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:209
- SetRemoveAsync and KeyDeleteAsync per tag member: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:376
- GetDatabase with database index: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:46
- GetSubscriber and SubscribeAsync returning ChannelMessageQueue: src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:47
- PublishAsync with CommandFlags.None: src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:133
- RedisChannel with PatternMode.Literal: src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:236
- Expiration struct conversion: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:361

G2. Generic logic
- Fetch resolves stale-until, absolute expiry and per-read AllowStaleFor opt-in (about 20 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:92
- SetCore removes prior tags by read then write, not atomic (about 15 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:251
- DetermineExpiry clamps to zero (about 16 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:386
- Sliding TTL refresh on read (about 22 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:298
- Tag normalization: trim, drop blanks, dedupe case-insensitive (about 4 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:335
- Lazy eviction helper on read, exists and remove (about 5 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:380
- Prefix normalization trimming trailing colons (about 10 lines): src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:407
- Bounded ingress channel, drop newest on full (about 13 lines): src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:86
- Pump loop dispatching each payload to every binding (about 29 lines): src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:191
- Publish timeout and exception mapping (about 34 lines): src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:129
- Start and Stop state machine via Interlocked (about 50 lines): src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:67
- Channel name hashing with SHA256 truncated to 24 hex (about 10 lines): src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:233
- Envelope deserialization guard for empty payloads (about 20 lines): src/Koan.Cache.Adapter.Redis/Serialization/RedisCacheJsonConverter.cs:45

G3. Surprises
- TagIndexCapacity (default 8192) is declared and read nowhere in the adapter: src/Koan.Cache.Adapter.Redis/Options/RedisCacheAdapterOptions.cs:21
- RedisCacheSerializerContext is declared and never referenced; JsonDefaults.Options is used instead: src/Koan.Cache.Adapter.Redis/Serialization/RedisCacheSerializerContext.cs:8
- L1AbsoluteTtl, SingleflightTimeout and ForceCoherenceBroadcast are persisted in the envelope and round-tripped, but no adapter code acts on them: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheEnvelope.cs:65
- Synchronous SetScan iterated inside an async iterator: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:209
- EnumerateByTag removes a bad or missing tag member without logging, unlike other paths: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:234
- IndexTags issues one Lua script call per tag on every write: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:350
- Touch rewrites the whole value through SetCore: src/Koan.Cache.Adapter.Redis/Stores/RedisCacheStore.cs:161
- Pump failure sets state to 2 permanently; a second Start throws; no restart path: src/Koan.Cache.Adapter.Redis/Coherence/RedisCacheCommunicationAdapter.cs:214
- No TODO, HACK or workaround comment found in the adapter directory (grep)
