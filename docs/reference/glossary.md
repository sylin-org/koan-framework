---
type: REFERENCE
domain: framework
title: "Glossary"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-07-15
  status: verified
  scope: docs/reference/glossary.md
---

# Glossary

The vocabulary you meet across Koan's docs and source, each pinned to the type that
defines it. When a term and its code drift, the code wins — every entry below links the
defining type so you can confirm the contract for yourself.

## Core model

**Entity** — A domain object that *is* your data-access surface. You inherit
`Entity` (string id, GUID v7 generated on first read) or `Entity<TKey>` solely for an explicit,
non-string key type (such as `Entity<int>` or `Entity<Guid>`), and you get static conveniences
(`Get` / `All` / `Query`) and instance verbs (`Save` / `Remove`) without writing a repository. The
entity, not a service layer, is the unit of persistence. Defined by
[`Entity` / `Entity<TKey>`](../../src/Koan.Data.Core/Model/Entity.cs).

**Environment snapshot** — The immutable process/runtime snapshot Koan exposes statically so code can
read environment, container/CI/orchestration mode, session id, and application identity without
threading configuration through call sites. It is configuration, not logical-flow context. Defined by
[`KoanEnv`](../../src/Koan.Core/KoanEnv.cs).

**Logical-flow context** — Exact-type, immutable-snapshot state attached to the current async execution
flow. Module-owned values flow through `await`; nested scopes restore their predecessor; host services
and disposable resources do not belong here. Defined by
[`KoanContext`](../../src/Koan.Core/Context/KoanContext.cs).

**Context carrier** — A module-owned, versioned serializer for one logical-flow axis. The Core registry
captures opaque values for durable work, restores or suppresses them as a scope, and refuses unknown
axes or insufficient ingress trust before user code. Defined by
[`IKoanContextCarrier`](../../src/Koan.Core/Context/IKoanContextCarrier.cs) and
[`KoanContextCarrierRegistry`](../../src/Koan.Core/Context/KoanContextCarrierRegistry.cs).

**Ingress trust** — Provenance claimed by the mechanism delivering a carried context bag:
`Unverified`, `Authenticated`, or `HostTrusted`. It says nothing about authorization,
confidentiality, delivery, or payload correctness. Defined by
[`ContextIngressTrust`](../../src/Koan.Core/Context/ContextIngressTrust.cs).

## Data routing

**Source** — A *named* configuration profile (e.g. `"analytics"`, `"backup"`) that selects
which backing store an operation runs against; a source defines its own adapter, so it is
mutually exclusive with an explicit adapter override. You scope to one with
`EntityContext.With(source: …)`. Defined by the routing context in
[`EntityContext`](../../src/Koan.Data.Core/EntityContext.cs).

**Partition** — A storage-suffix that splits one entity's data into logically distinct
physical stores (e.g. `"archive"`, `"cold"`, a tenant id) while keeping the same entity
type. Partition names are validated at `EntityContext.With(partition: …)` so two
distinct names can never collapse onto one store after identifier sanitization. Defined by
the routing context in [`EntityContext`](../../src/Koan.Data.Core/EntityContext.cs) and
enforced by
[`PartitionNameValidator`](../../src/Koan.Data.Core/PartitionNameValidator.cs).

**Set** — The historical name for what is now called a **partition** — a logical
data subset selected at routing time. The current canonical concept and routing parameter
is `partition`; treat any "set" you see in older docs or samples as "partition". Defined by
the routing context in [`EntityContext`](../../src/Koan.Data.Core/EntityContext.cs)
(see the `partition` parameter) and
[`PartitionNameValidator`](../../src/Koan.Data.Core/PartitionNameValidator.cs).

## Storage providers

**Adapter** — A provider's implementation of the data contract: the write/CRUD surface
(`Get` / `Upsert` / `Delete` / batch verbs) that every backing store implements, with
querying and counting on the sibling query contract. An adapter is "a translator and an
executor"; the framework, not the adapter, owns fallback logic. Defined by
[`IDataRepository<TEntity, TKey>`](../../src/Koan.Data.Abstractions/IDataRepository.cs).

**Connector** — A referenceable package (e.g. `Koan.Data.Connector.Postgres`) that ships an
adapter plus its storage-naming and repository-creation factory. Referencing a connector is
what makes its provider available for election (see *Reference = Intent*). The contract a
connector implements is the adapter factory. Defined by
[`IDataAdapterFactory`](../../src/Koan.Data.Abstractions/IDataAdapterFactory.cs).

## Query negotiation

**Capability / CapabilitySet** — The single negotiation surface for "what can this provider
do". A provider declares its support once into a `CapabilitySet` (one type that replaced
~40 ad-hoc capability enums and marker interfaces); callers then check it with `Has` /
`Require` against named capability tokens such as `DataCaps.Query.Linq`. Defined by
[`CapabilitySet`](../../src/Koan.Core/Capabilities/CapabilitySet.cs), with the data tokens
in [`DataCaps`](../../src/Koan.Data.Abstractions/Capabilities/DataCaps.cs).

**Pushdown** — Executing the part of a query the adapter natively supports *in the store*
(translated to SQL/N1QL/etc.) rather than in process. The coordinator splits a caller's
filter against the adapter's declared support and hands the adapter only the pushable
portion. Defined and orchestrated by
[`FilterPushdownCoordinator`](../../src/Koan.Data.Core/Querying/FilterPushdownCoordinator.cs).

**Residual** — The remainder of a query that the adapter could *not* push down, evaluated
in process after the store returns rows. Pagination is applied after the residual filter —
structurally eliminating the "paginate the unfiltered set, then filter" bug — and this
lives in exactly one place so no adapter carries fallback logic. Defined alongside pushdown
in
[`FilterPushdownCoordinator`](../../src/Koan.Data.Core/Querying/FilterPushdownCoordinator.cs).

## Bootstrap and provenance

**KoanModule** — The boot-time module primitive: one self-describing unit an
assembly author writes to register services (`Register`), declare ordered one-time startup
(`Start`), and self-report (`Report`). Source generation discovers the single concrete module
in each implementation assembly; `[Before]`/`[After]` provide exceptional type-safe ordering.
Defined by [`KoanModule`](../../src/Koan.Core/KoanModule.cs).

**Reference = Intent** — The principle that adding a package reference *is* the
configuration: each referenced module contributes through compiled composition, so `Program.cs`
stays at four lines (`AddKoan()`) regardless of how many capabilities are wired. The
mechanism is the generated module descriptor compiled into the host constitution. The principle
is written up in [architecture/principles.md](../architecture/principles.md#references-declare-availability-pillars-resolve-behavior).

**Provenance** — The structured record of *who configured what and from where*: every module
publishes settings, tools, and notes (with their source — app settings, environment,
defaults) into a registry that holds the current snapshot. Provenance is the data behind the
boot report. Defined by
[`ProvenanceRegistry`](../../src/Koan.Core/Provenance/ProvenanceRegistry.cs)
(contract: [`IProvenanceRegistry`](../../src/Koan.Core/Provenance/IProvenanceRegistry.cs)).

**Boot report** — The human-readable block Koan prints to the console at startup, rendering
the provenance snapshot: every discovered module, the elected adapters, configuration
sources, and boot phases. It is the framework's primary debugging surface — most "why isn't
X registered" questions are answered by reading it. Rendered by
[`KoanConsoleBlocks`](../../src/Koan.Core/Logging/KoanConsoleBlocks.cs) from the provenance
snapshot.

## Background jobs

**Lane** — A named concurrency pool for job actions. Each job action runs in a lane
(defaulting to the action name, so each action is its own pool), and a lane's
`MaxConcurrency` caps how many of its work-items run at once; the dispatcher skips a job
whose lane is saturated. Defined by
[`JobActionAttribute`](../../src/Koan.Jobs/JobAttributes.cs).

**Gate (jobs)** — A shared-resource lock a job declares so the orchestrator can check
contention *at dispatch, without running the handler*. The attribute names a work-item
property whose value becomes the gate key; only one job per gate key runs at a time. Defined by
[`JobGateAttribute`](../../src/Koan.Jobs/JobAttributes.cs).

**Ledger** — The single source of truth and single writer for jobs: the ledger *is* the
queue. Dispatch claims the next ready row by atomic compare-and-set (claim, never a move);
there is no separate volatile queue to reconcile, and the physical layout (in-memory,
data-backed, hot/cold) hides behind the interface. Defined by
[`IJobLedger`](../../src/Koan.Jobs/IJobLedger.cs).

## Cache

**Coherence** — The Cache-owned guarantee that a key removed or replaced on one active node is
evicted from peer L1 caches. Cache owns the invalidation contract and local eviction; the internal
Communication `FrameworkBroadcasts` route owns every-node carriage and provider election. The
built-in provider is process-local. Layered or directly intended Communication adapters extend the
same contract across nodes without exposing a cache-specific transport SPI to applications.

**Fresh-or-null** — The default cache read contract: a read past the entry's absolute TTL
returns `null` (a cache miss), never stale data. Bounded stale serving is an explicit
per-call opt-in via an `AllowStaleFor` window; it does not claim background revalidation.
There is no global toggle, so staleness is never a surprise. Defined by `CacheReadOptions.Default` in
[`CacheReadOptions`](../../src/Koan.Cache.Abstractions/Primitives/CacheReadOptions.cs).

## Wave 9–18 primitives

**EntityScope\<T\>** — A zero-allocation fluent query/command builder returned by `Entity.Where(...)`,
`Entity.Sort(...)`, `Entity.InPartition(...)`, and `Entity.Include(...)`. Accumulates filters, sort
order, partition, and relationship edges and executes on await, `.ToList()`, `.First()`, `.Page()`,
`.Stream()`, `.Count`, `.Select<TResult>(...)` (`EntityProjectionScope<T, TResult>`), inline scalar
aggregates (`.Exists()`, `.Sum(...)`, `.Avg(...)`, `.Min(...)`, `.Max(...)` via `IAggregateRepository`
or O(1) streaming fallback), `.Relatives()`, `.Search()`, `.SearchScored()`, or bounded `.Remove()`. Defined by
[`EntityScope<TEntity>`](../../src/Koan.Data.Core/Querying/EntityScope.cs).

**EntityDescriptor / EntityCatalog** — The static description of one Entity: a dense process-wide
number, key, root and variant types, one member table (name, CLR type, getter, setter, flags, JSON
name, parent edge, prior names) and the type's attributes. `RegistrySourceGenerator` emits each table
through `EntityDescriptor.Register<TEntity, TKey>` at `[ModuleInitializer]`, so NativeAOT builds
descriptors without reflection; a type the generator did not see is described once by reflection.
`EntityCatalog` is the host's array of descriptors, indexed by number. Defined by
[`EntityDescriptor`](../../src/Koan.Data.Core/Model/EntityDescriptor.cs) and
[`EntityCatalog`](../../src/Koan.Data.Core/Model/EntityCatalog.cs).

**Privileged / WirePolicy** — The root field-sensitivity attribute (`[Privileged]`, inherited by
`[Classified]`, `[Pii]`, `[Phi]`, `[Pci]`, and `[Secret]`) and its REST wire-visibility policy
(`WirePolicy.Authorized`, `WirePolicy.WriteOnly`, `WirePolicy.Redact`). Strips sensitive fields from
ambient surfaces (MCP, SSE, AI, Vector, Canon) while keeping `[Privileged]` plaintext/indexable unless
`[Classified]` (`EncryptAtRest = true`) is applied. Defined by
[`PrivilegedAttribute` / `WirePolicy`](../../src/Koan.Data.Abstractions/Annotations/PrivilegedAttribute.cs).

**BlobRef / MediaRef** — Owned value-object references (`BlobRef` and `MediaRef : BlobRef`) embedded
directly as singular or collection properties on any `Entity`, with automatic post-commit orphan garbage
collection (`StorageBlobGcContributor` and `MediaDerivationGcContributor`), `SKCodec` dimension probing
on `MediaRef.Upload`, and presign-or-`/media/ref/{key}` URL resolution via `.Url()`. Defined by
[`BlobRef`](../../src/Koan.Storage/Model/BlobRef.cs) and
[`MediaRef`](../../src/Koan.Media.Core/Model/MediaRef.cs).

**Lifecycle.States** — Declarative entity state-machine builder (`Entity.Lifecycle.States(...)`) with
`.Initial(...)`, `.Word(...)`, and `.On(verb, from, to, access, guard, stamp)` rules, runtime inspection
via `TEntity.States` (`IsDeclared`, `All`, `AllowedFrom`, `AllowedFor`, `Find`), commit-safe
`.Emits(...)`/`.Enqueue(...)` bridges, and auto-projected `POST /{id}/{verb}` HTTP endpoints and
`{entity}_{verb}` MCP tools. Defined in
[`EntityStateMachine`](../../src/Koan.Data.Core/Lifecycle/EntityStateMachine.cs).

**Command / IPortableCommand** — Value-typed write operations implementing `ICommand<TResult>` (run
inside a single-store hold via `.Send()`) or `IPortableCommand<TResult>` (coordinated across multiple
stores via `.SendPortable()`), returning `Outcome<TResult>` (`Done`, `Refused`, `Failed`) and directly
projectable over HTTP and MCP via `[Command("POST /api/...")]`. Defined by
[`IPortableCommand<TResult>`](../../src/Koan.Data.Core/Commands/ICommand.cs) and
[`CommandAttribute`](../../src/Koan.Web/Attributes/CommandAttribute.cs).

**KoanOutboxEntry / OutboxOptions** — Entity-backed transactional outbox record and configuration
(`Koan:Data:Outbox`) enlisting `Lifecycle.Emits(...)`, `Lifecycle.EmitsOnRemove(...)`, and
`Lifecycle.Enqueue<TJob>(...)` inside the active durable database transaction, dispatched post-commit
and recovered via `IKoanOutboxProcessor.FlushPending`. Defined by
[`KoanOutboxEntry`](../../src/Koan.Data.Core/Outbox/KoanOutboxEntry.cs) and
[`OutboxOptions`](../../src/Koan.Data.Core/Outbox/OutboxOptions.cs).

**RenamedFromAttribute / TEntity.Schema** — Zero-ceremony schema evolution attribute (`[RenamedFrom("OldName")]`,
checked by `KOAN016`), batch backfill helper (`TEntity.Schema.Backfill(batchSize, ct)`), and runtime
facts (`koan.data.schema.aliases`, `koan.data.schema.drift`, `koan.data.schema.backfill`). Defined by
[`RenamedFromAttribute`](../../src/Koan.Data.Abstractions/Annotations/RenamedFromAttribute.cs) and
[`EntitySchemaStatics<TEntity>`](../../src/Koan.Data.Core/Model/EntitySchemaStatics.cs).

**KoanEntityClient\<TEntity\> / `/_koan/client.mjs`** — Zero-build live typed ES module (`GET /_koan/client.mjs`
and `GET /_koan/client.d.ts`, exporting `createKoanClient`, `koan`, auto `ETag`/`If-Match`,
`Idempotency-Key`, `KoanApiError` `Problem` errors, and `live()` SSE sync; `Koan:Web:ExposeTypedClient`)
plus typed C# client `KoanEntityClient<TEntity>` (`AddKoanEntityClient<TEntity>`). Defined by
[`KoanClientSurfaceBuilder`](../../src/Koan.Web/Client/KoanClientSurfaceBuilder.cs) and
[`KoanEntityClient<TEntity>`](../../src/Koan.Web/Client/KoanEntityClient.cs).
