---
id: ARCH-0151
slug: adapter-layers-publish-tools-and-specs
type: ARCHITECTURE
domain: architecture
audience: [developers, architects, ai-agents]
status: Implemented
date: 2026-12-02
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: reviewed
  scope: decision record of the adapter convergence; implemented across phases 0 to 5 (ledger docs/initiatives/adapter-convergence/LEDGER.md); the rebuilt read path is proved once, in card C2
title: Adapter layers publish tools and specs; a capability is an implemented interface; the framework honours intent, warns when it cannot guarantee, and fails only on what the user marked required
related:
  - DATA-0119
  - DATA-0107
  - DATA-0113
  - DATA-0150
  - DATA-0183
  - DATA-0187
  - ARCH-0128
---

# ARCH-0151: Adapter layers publish tools and specs; a capability is an implemented interface; the framework honours intent, warns when it cannot guarantee, and fails only on what the user marked required

> **Status: accepted on 2026-12-02 as the direction for every adapter family. Not implemented.**
> Today's behaviour, DATA-0107's stream rejection and the `CLAUDE.md` law "Required guarantees negotiate
> or reject correctively" stay in force until the part of this record that replaces each one lands.
> This record generalizes [DATA-0119](DATA-0119-adapters-express-grammar-the-framework-owns-guarantees.md)
> ("an adapter expresses grammar, not decisions") from relational queries to every adapter layer.
>
> **Amended on 2026-12-02 by the owner, before any implementation.** The record as first accepted kept two
> governance parts: a structural guard spec for flows an adapter owns (§4) and a fleet check for an adapter
> missing a spec (§12). Both are removed. A rule is held by a shape, and spec adoption by inheritance. §4, §12,
> the enforcement summary, the implementation order and one alternative read as amended.

## Context

On 2026-12-02 three defects were fixed the same way. Dictionary-key escaping written in four SQL dialects was
wrong in all four and moved to one owner (DATA-0187). A nullability rule only the MySQL adapter enforced
refused legacy tables the other stores accepted, and moved to the schema orchestrator. A solution-wide rename
then exposed a reflection lookup by string name that no compiler checked.

An audit of every adapter family followed
([findings](../initiatives/adapter-convergence/FINDINGS.md)). It found about 45 items, and they are not
45 problems. They are five:

1. **Shared tools exist and are optional.** The AI failure and redaction layer is used by 4 adapters and
   bypassed by 7. `RelationalIndexNames` is bypassed by 3 of 6 relational adapters. Redis and DynamoDB copy the
   key-value base instead of using it.
2. **Shared specs exist and are opt-in.** The data test kit holds about 20 oracles. One runs on all 14 stores.
   `DictionaryKeyConvergence` runs on 5, `UniqueIndexTenancy` on 3, `ConformanceTenancy` on 1.
3. **Capabilities are declared twice.** About a dozen interfaces the core dispatches on
   (`IInsertOnlyRepository`, `IAggregateRepository`, `ILexicalSearchRepository`) sit beside seven `Supports*`
   booleans, a hand-written `Describe(ICapabilities)` list per adapter and several `[Flags]` enums. A flag and
   an implementation drift: SQL Server and DuckDB set `SupportsJsonFunctions = true`, the flag never reaches
   the code that reads it, and projection pushdown is silently off on both.
4. **Policy is decided wherever it was first written.** Which key types a store can generate is decided six
   ways. What a vector metadata filter means for a null, a missing key or an array differs per adapter and from
   the oracle. Finish reasons are returned in each vendor's vocabulary.
5. **Adapters build text and names themselves.** SQL literals, sequence names, index names and document field
   paths are concatenated in the adapter, and finished SQL is patched with `Replace`.

Where the intended shape is already applied, adapters are thin: Elasticsearch and OpenSearch are about 330
lines each over a shared search-engine layer; LM Studio and llama.cpp are about 175 over the
OpenAI-compatible base; PostgreSQL and CockroachDB are about 700 over the shared Npgsql layer. Vector
adapters with no shared layer run 1,000 to 2,000 lines each, and the hosted AI adapters 2,600 to 3,500.

The conclusion of the conversation: fixing the rows one by one would leave the shape that produced them. The
missing piece is the word *must*, and it should be supplied by architecture, not by review.

## Decision

### 1. Layers form a chain; each layer publishes tools and specs

An adapter sits at the end of an implementation chain: data → relational → Npgsql → PostgreSQL; data →
vector → search engine → Elasticsearch; AI → OpenAI wire → LM Studio. The same holds for storage, messaging
and auth.

- A **tool** is a shared implementation a layer owns: an operation, a function, a type.
- A **spec** is behaviour a layer requires, expressed as a shared test.

An adapter **must use the tools and pass the specs of every layer in its chain.** A tool or a rule belongs to
the highest layer at which every adapter beneath needs it.

Data splits four ways, not two: relational, document, key-value and vector. Relational has a layer that is
incomplete; key-value has one that is partly internal; document and vector have none and need one. A
sub-layer exists wherever a wire or a driver is shared.

### 2. Specs have two tiers: mandates and capabilities

- A **mandate** is meaning: how a filter treats null, how a key is escaped, what a conflict returns, how a
  name is formed. It is identical on every adapter in the layer.
- A **capability** is something a given store can do and another cannot.

A mandate is a required member of the layer's contract. An adapter that omits one does not compile.

### 3. A capability is an implemented interface

An adapter declares a capability by implementing its interface. There is no flag, no registry and no
validation machinery: a capability cannot be claimed without being implemented. The layer checks for the
interface and chooses the path.

- **Interfaces are small**, one mechanism each. A single "bulk operations" interface would lump insert,
  upsert and delete, and a store may have only one.
- **A partial limit is a member of the interface**, not a separate flag: which key types can be indexed, the
  largest batch, the longest identifier.
- **Everything else is derived from the types.** The capability list in startup facts and `koan.lock.json` is
  read from the implemented interfaces.

This retires the `Supports*` booleans, the per-adapter `Describe(ICapabilities)` lists and the capability
`[Flags]` enums.

### 4. The layer owns the operation; the adapter supplies the store's spelling

Wherever an operation has the same shape across a chain, the layer implements it once and calls the adapter
for what differs. The adapter never holds the control flow, so it cannot skip a rule. This is the shape the
Elasticsearch and LM Studio adapters already have.

Where an adapter must own a flow, the tool is a function it calls, and the tool arrives already holding what
the flow needs: the route, the credential, the clock, the issued name. Writing its own gains the adapter
nothing and loses it what the tool holds. The outcome is shown by a spec on the running adapter. No spec reads
source text to find a bypass, and there is no list of exceptions to keep.

### 5. When a store lacks a capability

Capabilities are of two kinds, distinguished by who asked for them.

**A mechanism** is how work gets done: bulk, streaming, pushing a filter, a sort or a projection down, native
TTL. The user asked for an outcome, not a mechanism. **The framework always honours the request**: natively
when the adapter implements the interface, otherwise by doing the work itself. It does not refuse.

- Internally the framework passes data around without materializing it, in bounded batches.
- What the user wrote is honoured as written. `Todo.GetAll().ToList().Save()` runs without complaint. The
  framework is not in the business of protecting the user from themselves.
- A bulk write is not all-or-nothing. "Save whatever you can" is a legitimate pattern. Atomicity is a separate
  thing the user asks for with a transaction.
- The result says what happened as far as the path can tell: a framework loop knows per item; a native bulk
  call sometimes cannot.

This supersedes DATA-0107's rule that `AllStream` and `QueryStream` throw on InMemory, JSON and Redis.
[DATA-0113](DATA-0113-bulk-reads-use-the-strongest-strategy.md) already moved bulk readers to "select and
record the strongest supported strategy"; direct calls follow.

**A guarantee** is something the user asked for by name: a transaction, a unique index, `ReplaceIf`, a
`[Version]` fence.

1. If the adapter implements it, it is pushed down.
2. If not, a **pipeline contributor** supplies it where one can (unique-per-tenant indexing, DATA-0150).
3. If nothing can, the framework **does the work and warns that it could not guarantee it.** It does not
   prevent the user's intent. "I want to save data." "I'll do it, but I can't guarantee."

The warning is not only a log line:

- the result of the call carries it;
- startup facts list every route on which a declared guarantee is degraded;
- it is raised once per route and guarantee, not once per call.

A rollback on a store with no transactions states what it could not undo ("3 writes were applied and cannot
be undone"). A contributor that supplies a guarantee reports the strength it gives: a framework-level
uniqueness check is check-then-write, and across replicas it needs the store or a lease behind it.

### 6. `Required` is the user's stated intent

A user who marks a guarantee required has said "fail if you cannot". That is the only failure in this model
that comes from a missing capability.

| The store cannot provide it, and the user... | Result |
|---|---|
| did not mark it required | A contributor supplies it if one can; otherwise warn once, record a fact, continue |
| marked a **declared** guarantee required (an index) | The entity is **unavailable** on that source |
| marked a **per-call** guarantee required (a transaction) | That call fails with the same corrective error |

For an unavailable entity:

- Unavailability is per entity and source. The same entity may be available on another source.
- Every method, reads included, throws one specific exception without a store round trip. It names the
  requirement, the reason and the remedy.
- **Diagnostics always work.** `Schema.Investigate()`, health and the recheck verb are never blocked.
- A store that **can never** do it stays unavailable until code or configuration changes. A store that
  **could not right now** (unreachable, permission not yet granted, lock timeout) is retried in the background
  with backoff and recovers on its own.
- A recheck verb (`Todo.Schema.Recheck()`, beside `Investigate()`) covers the gap, for example after an
  operator grants a permission.
- `/health/ready` reports unhealthy and names the entity. `/health/live` stays healthy, so an orchestrator
  does not restart-loop a problem a restart will not fix.

`Required` stays a property of the capability it applies to (`[Index(Required = true)]`). A bare `[Required]`
attribute is not used: `System.ComponentModel.DataAnnotations.RequiredAttribute` already means "must not be
null".

### 7. What an adapter must not invent arrives as a type it cannot construct

Anything an adapter places in a store's namespace is issued by the framework: table, index, sequence,
constraint, collection, key prefix.

- The framework computes the complete name once, through a naming function that **consumes the contributor
  pipeline**. Table and collection names already work this way (`StorageNameGenerator` and its particle
  contributors); index and sequence names do not.
- The adapter contributes only data: its longest identifier and its allowed characters.
- The name reaches the adapter as a type only the framework can construct. The adapter's quoting function
  accepts that type and nothing else.

The same shape applies to text placed in a query: a literal type only the shared escaper produces. An adapter
then cannot write a mangled name or an unescaped literal, because it has no way to make the value.

### 8. Contributors declare what they read

A cross-cutting capability (tenancy, partitioning, access, classification) takes part in a layer through a
contributor.

- **A contributor declares its inputs**, and the framework hands it only those. It has no other way to reach
  ambient state.
- **Active is a static fact.** Whether a module is enabled is decided once at composition, from
  configuration, in dependency order. A module that is referenced but not enabled is not in the chain and
  contributes nothing. Enabling it later is a different host shape, so a restart.
- **An active module's contribution is mandatory.** Each layer publishes its contribution points: names,
  keys, read filters, write guards. An active scoping module answers at every contribution point of every
  layer present in the host: it contributes, or it states "not applicable here" with a reason. **Silence is
  not an answer; composition fails closed.** This is the framework refusing to run with a hole in its own
  isolation, not the user's intent being blocked.
- **"None" is a value.** Host-scoped rows are legitimate, so a tenancy contributor always runs and keys on
  "no tenant". An absent input is never a reason to skip a contributor.
- The sealed chain per entity is recorded in startup facts and `koan.lock.json`, so a contributor dropping
  out between deployments shows as drift.

### 9. Resolved values are memoized per contributor chain

- The chain is resolved once per entity type at composition.
- The framework builds the memo key from the contributors' declared inputs, so a contributor cannot depend on
  something the key lacks. The set of active contributors is fixed per host and is not part of the key.
- A chain that reads no ambient input is a constant and sits on the entity's compiled plan, with no lookup.
  Otherwise the key is a small struct, not a concatenated string.
- The chain's final result is memoized, not each contributor's.
- The cache is bounded and single-flight: a hundred requests for a new tenant compute once.
- **Values and verdicts age differently.** A name is a pure function of its inputs and never goes stale. An
  initialization verdict reflects store state and is invalidated by the recheck verb, the background retry
  and the expiry of a "could not right now" result.
- One public, bounded, single-flight, async memo primitive is a framework tool. `BoundedSingleFlightCache`
  exists today but is internal and synchronous, which is why four adapters wrote their own.

### 10. One dependency graph with one set of states

"Ready" is a real state and gets one model. It replaces three partial ones: `AdapterReadinessState`, the
three stages of `DataSourceReadinessCoordinator`, and the per-adapter health contributors.

- **Nodes:** source, adapter, contributor, entity route.
- **Edges:** "needs". An entity route needs its source and every active contributor in its chain; a
  contributor needs whatever it loads from.
- **States, the same for every node:** inactive, pending, ready, degraded, unavailable (for now, or
  permanently).
- **Only the pipeline moves a node between states.** A node reports a verdict; it does not set its own state.

Rules:

- A node is not ready until everything it needs is ready.
- Resolving through a node that is not ready waits for a bounded time or fails with the reason. **It never
  skips the node.**
- State propagates: if a source drops, its dependents become unavailable for now and recover when it returns.
- A new partition or tenant adds a leaf node at runtime under an existing entity and inherits its edges.
- Cycles are detected at composition (tenancy's own registry entity being tenant-scoped) and fail with a
  clear message.
- Facts explain a wait: "Todo is waiting on Tenancy, which is waiting on source `main`."
- `/health/ready` is a fold over the graph; an adapter supplies only its probe.
- The hot path does not walk the graph. A ready route holds an immutable plan and the check is a single read;
  a state change invalidates that handle.
- Every wait is bounded and names what it is waiting for.

### 11. Entity initialization is a pipeline of tiers with several triggers

Initialization is not bespoke code per check. It is how a node moves from pending to ready.

**Tiers, in order:** compose, reach, validate shape, provision, verify guarantees. Each tier holds
contributed steps.

- **Compose does no I/O.** Checks that need no store run here and surface at `AddKoan()` time identically on
  every store: a non-integral key declared store-generated, a name longer than the store's identifier limit,
  a capability the adapter does not implement, an unanswered contribution point, a dependency cycle.
- **Steps are contributed by the chain**: the data layer contributes reachability, the relational layer
  shape and provisioning, a tenancy module its scoped-index check. Later checks join a tier the same way
  (an embedding model is present, a media bucket exists, a lexical index is built).
- **A step returns a verdict and does not throw**: fine, degraded, or could not do it (permanently or for
  now), each with a reason and a remedy.
- **The pipeline applies the rule once**: "could not" on something marked required makes the route
  unavailable; otherwise it is a warning and a fact. No step re-implements the policy.

**Triggers for the same pipeline:**

| Trigger | Runs for |
|---|---|
| Startup | every entity and source known at composition |
| First use | any route not yet initialized, such as a partition created by `EntityContext.Partition("x")` |
| Recheck | one entity, on demand |
| Background retry | a route whose last verdict was "could not right now" |

Startup is the pipeline run early for the routes already known, not a separate code path, because partitions
and tenants are dynamic. The startup trigger runs in the host's starting phase, in parallel with a bound.
`/health/ready` reports "initializing" until it finishes. A step that times out is a transient failure and
goes to background retry; it does not stop the host from starting or change liveness.

### 12. How specs are enforced

- A **mandate spec** runs on every adapter in the layer. There is no opt-in.
- A **capability spec** is bound to its interface: implementing the interface means owing the spec.
- An adapter without the interface runs the **fallback spec**, which proves the framework path or the
  contributor.
- The layer can hide the interface on a store that has it and check that the framework path gives the same
  answer as the native one.
- Adoption is by inheritance. A layer's specs are the test methods of one conformance class; a layer's class
  derives from its parent's; an adapter's test project derives the deepest class in its chain once. Every spec
  then runs on every adapter, and the capability binding the runtime uses decides which of the cases above a
  spec asserts. Nothing is opted into, so nothing checks adoption.

With an active scoping module, every layer's mandate specs include isolation: two tenants never share a name
or see each other's rows.

### 13. The entity catalog is the one place these are read

Sections 9, 10 and 11 describe one object from three sides: the compiled plan, the entity-route node and the
initialization verdict. The data layer holds all three in one catalog of entity descriptors. This is a
break-and-rebuild of how the per-entity model is kept, not a wrapper over what exists.

| Level | Keyed by | Holds | Changes |
|---|---|---|---|
| Descriptor | entity type | Members, flags, key, indexes, relationships, the sealed contributor chains, every name that needs no ambient input | Never, once composed |
| Source binding | descriptor and source | The adapter, the capability interfaces it implements, the layer's plan, status on that source | On recheck, or when the source changes state |
| Variant | binding and the contributors' declared inputs (partition, tenant) | Issued names and the resolved plan for that route, and its status | Created on first use |

- **One catalog per host.** Facts about a type may be static. Anything that depends on the host shape (active
  contributors, sources, names, status) belongs to the host's catalog, because several hosts can run in one
  process.
- **It is the entity-facing view of the dependency graph**, not a second structure. Only the pipeline moves
  status; the catalog is where status is read.
- **Status sits on the binding and the variant.** A store that can never provide a required guarantee is
  recorded once on the binding and is not rediscovered per partition.
- **Layers attach to it.** Each layer has a typed slot for its own plan. No layer and no adapter keeps its own
  per-entity cache or its own entity plan.
- **Reads are cheap by construction.** A descriptor is an array read by a dense entity number assigned at
  registration. The default variant is pinned on the binding, so an application with no partitions or tenants
  never does a keyed lookup. Other variants live in the bounded single-flight memo. A state change swaps an
  immutable snapshot, so readers never lock.
- **Variants are bounded and evictable.** Their values can be recomputed; the durable verdicts are one level up.
- **It describes; it does not execute.** Operations stay in the layers.

Startup facts, `koan.lock.json`, `Schema.Investigate()` and `/health/ready` are projections of the catalog.

## Enforcement summary

| Rule | Held by |
|---|---|
| An adapter implements every mandate | The layer's contract: it does not compile otherwise |
| A capability claim is true | The interface: it cannot be claimed without being implemented |
| An adapter cannot skip a layer rule | The layer owns the operation |
| An adapter cannot invent a name or a literal | A type only the framework constructs |
| A contributor cannot read an unkeyed input | It receives only its declared inputs |
| An active module contributes everywhere it must | Composition fails on an unanswered contribution point |
| Nothing resolves before its dependencies are ready | The dependency graph; resolution waits or fails, never skips |
| Every adapter behaves the same | One conformance class per layer, inherited down the chain; every spec runs on every adapter |

Governance (review, convention, a flag someone must remember to read) holds none of them.

## Failure boundary

The model fails in exactly these places, and nowhere else because a store lacks something:

1. **At composition**, for the framework's own integrity: a mandate not implemented (compile error), an
   unanswered contribution point, a dependency cycle, a compose-tier check.
2. **An entity is unavailable** on a source because a declared guarantee the user marked required cannot be
   provided.
3. **A call fails** because a per-call guarantee the user marked required cannot be provided.

Everything else proceeds, with a warning where a guarantee was not given.

## Consequences

**Replaced when implemented**

- `IRelationalStoreFeatures.Supports*`, `Describe(ICapabilities)` lists and capability `[Flags]` enums, by
  implemented interfaces.
- DATA-0107's stream rejection on InMemory, JSON and Redis, by the framework paging or materializing
  internally and recording the strategy.
- The `CLAUDE.md` law "Required guarantees negotiate or reject correctively", by "a guarantee the store lacks
  is supplied by a contributor or honoured with a warning; only a guarantee marked required fails".
- Lazy-only readiness, `AdapterReadinessState`, the fixed stages of `DataSourceReadinessCoordinator` and the
  per-adapter health contributors, by the dependency graph and the initialization pipeline.
- Adapter-built index, sequence and constraint names, by framework-issued names. Index names in existing
  databases may change; there are no external consumers to protect.
- Per-adapter repository classes in families that gain a layer-owned operation.
- The per-adapter entity plans and the separate per-type caches in the core and data layers, by slots on the
  entity catalog.

**Costs**

- Each layer becomes more complex so that its adapters become simple. The project accepts that trade:
  complexity centralized at one owner is acceptable; the same complexity distributed across consumers is not.
- Warn-and-proceed means an application can run with weaker guarantees than its code reads. The answer is
  that the degradation is in the call result and in startup facts, and that `Required` exists.
- Initializing every known entity at startup costs boot time on a large application.
- Stored spellings change on stores where today's name or projection is wrong or adapter-specific.

**What does not change**

- Application grammar. `Entity`, `AddKoan()`, the capability accessors and the pipeline contributor pattern
  stay as they are. This record is about what sits beneath them.
- DATA-0119. This record extends it.

## Assumptions to confirm

Not settled in the conversation; recorded as the working default.

1. **Startup width.** Every known entity initializes at startup, so readiness means every entity has been
   checked. The alternative is startup only for entities that declare something required, with the rest lazy.
2. **Spelling.** `Required` remains a property of the capability attribute; the recheck verb is
   `Schema.Recheck()`.
3. **Readiness.** An unavailable required entity makes `/health/ready` unhealthy for the whole host.

## Implementation order

Each step is a layer, not a finding. The audit rows are closed by the layer that owns them and are not fixed
in isolation.

1. **Core:** the entity catalog, the dependency graph and node states, the initialization pipeline and its verdict type, the
   memo primitive, contributor input declaration and sealed chains, framework-issued name and literal types.
2. **Spec harness:** one conformance class per layer, capability specs that assert by the binding, the
   fallback-equivalence check.
   Running it before migrating anything shows the true conformance matrix.
3. **Relational:** finish the existing layer on the new core; it is the nearest to the target.
4. **Vector:** a new layer; the largest duplication and the most wrong-result findings.
5. **AI:** the HTTP and CLI layers; the failure and secret-handling findings.
6. **Document and key-value**, then storage, messaging and auth.

[Adapter standards](../engineering/adapter-standards.md) lists what each family must meet and is updated as
each layer lands.

## Alternatives considered

- **Fix the audit rows one by one.** Rejected. It was the starting plan. It removes symptoms and leaves tools
  optional and specs opt-in, which is what produced them.
- **Capability flags with a validation mechanism.** Rejected. A flag can disagree with the implementation,
  and the tree already contains a case where it does. An interface cannot.
- **Refuse by default when the framework's own path gives a weaker guarantee.** Rejected. It prevents the
  user's intent. Bulk is not atomic by definition, upserts avoid the conditional-write race, and pipeline
  contributors supply what a store lacks. Failure is reserved for what the user marked required.
- **Callable tools with guards.** Rejected. A guard finds a bypass after it is written, and its list of
  exceptions is one more thing to keep true. A layer-owned operation makes the bypass impossible to write;
  where the adapter must own the flow, a tool that already holds what the flow needs makes the bypass
  pointless.
- **A separate startup check for required guarantees.** Rejected. Partitions and tenants appear after boot,
  so the same checks must be runnable later. One pipeline with several triggers covers both.
- **Ordering alone instead of a state machine.** Kept for activation, which is static. Rejected for readiness,
  which changes over time, can fail, and needs cycle detection and an explanation of what is waiting on what.

## Evidence

- [Adapter convergence findings](../initiatives/adapter-convergence/FINDINGS.md): the audit of
  2026-12-02, by family.
- Commits `8b3c19724` (one owner for JSON-path and literal escaping; `DictionaryKeyConvergence` on five
  stores), `2c3054421` (the `Async` rename and the reflection lookup it exposed) and `90c4a39c5` (nullability
  moved to the schema orchestrator).

## Amendment (2026-12-09): implemented

Adapter convergence phases 0 to 5 built this record: the core tools (`BoundedMemo`, the failure vocabulary, `Secret`,
`CredentialResolver`, `AdapterHttp`, the probe and `auto`, the node graph and initialization pipeline, the capability
binding), the data root, and the families in the order of the implementation list (relational, key-value, document,
vector, AI, storage, cache, messaging, auth). Every bridge in the ledger's table is deleted. The status moves from
Accepted to Implemented. Where the build differs from the text:

- Phase 5 added three things the record did not name. The read window became one contract axis, one read plan and one
  read executor (`docs/initiatives/data-spine/READ-WINDOW.md`, DATA-0170 amendment), replacing the per-axis receipt and
  the two stream algorithms. One HTTP source tool (`HttpSource`) holds the route, credential and probe of six
  HTTP-routed factories. An explicit `zen-garden://` intent is resolved by the node graph at reach (`ServiceIntent`).
- A store that lacks a mechanism is served by the framework or warned about once; a read refuses only when the caller
  marks it `Required`. The refusals audit of `RW6` found no remaining read refusal for a missing mechanism in
  `Koan.Data.Core` except lexical search with a caller scope (register `R95`).
- The adapter sizes landed above the estimates for 33 of 51 adapters. The owner accepted the gap with revised
  estimates (decision `O5`, ledger entry `Z2`).
- The proof of the rebuilt read path and of the cards from `RW2` on runs once, in the `C2` pass; the ledger lists what
  that pass must prove. Open follow-ups are register rows, not parts of this record.
