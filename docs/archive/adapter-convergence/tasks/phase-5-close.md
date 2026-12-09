---
type: GUIDE
domain: architecture
title: "Adapter convergence: phase 5 cards (close)"
audience: [ai-agents, maintainers]
status: archived
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-08
  status: draft
  scope: task cards that close ARCH-0151 and ARCH-0152; paths, line numbers and counts were read from the tree at b176c1350 and must be verified before use. No build or test was run while writing them.
---

# Phase 5: close

Read [BOOTSTRAP.md](../BOOTSTRAP.md) and §0 of [HANDOFF.md](../HANDOFF.md) first. Every rule there applies.
This page closes three things in one queue: the adapter convergence
([ARCH-0151](../../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md)), the data spine
([ARCH-0152](../../../decisions/ARCH-0152-data-kernel-one-binding-and-pillar-facets.md), plan in
[data-spine/PLAN.md](../../../initiatives/data-spine/PLAN.md)), and the first item of
[ARCH-0153](../../../decisions/ARCH-0153-data-plane-decisions-expressed-once.md). It replaces the "Z1 to Z3" row
of the [README](../README.md) with the cards below. The `RW` cards, added on 2026-12-08 when the owner accepted
[the read-window sketch](../../../initiatives/data-spine/READ-WINDOW.md), rebuild every Entity read after `C1`.

## What the review of 2026-12-08 found

These facts set the order of the cards. Each was read from the code, not from a ledger.

1. **Streaming has two algorithms and production uses the unguarded one.** `QueryStreamCoordinator.Execute`
   (`src/Koan.Data.Core/Querying/QueryStreamCoordinator.cs`) has a primitive branch (`:41-105`) and a legacy
   branch (`:107-263`). All 14 record stores are primitive now, so only test fakes reach the legacy branch. The
   guards live in the legacy branch: a store that ignores the seek (`:204`), a page that does not advance
   (`:249`), a page larger than asked (`:179`). The primitive seek loop (`:53-84`) has none. A store that
   ignores the seek filter streams forever. This is what the wrapped fake did in `EntityStreamingSpec`: the
   orphaned test process of 2026-12-08 reached 20 GB before it was stopped.
2. **`EntityStreamingSpec` tests the legacy branch.** Its 56 cases pass only because the fake is a legacy
   repository. Wrapping that fake in an `IDataStore` moves it to the primitive branch, where the refusals it
   expects do not exist. That is the 17 of 56 failures, not a capability-binding defect.
3. **The legacy contract has four test users left, not three.** `EntityStreamingSpec.cs:37,820`,
   `EntityTransferDsl.Spec.cs:1236,1353`, `RedisCacheAdapterSpec.cs:32`, and a message-text match in
   `DataVectorSeparation.Spec.cs:65`. No packaging probe references it any more. The `LegacyPath` hits in
   `Koan.Samples.ParadigmShift.Tests` are a property of that name and are unrelated.
4. **`IDescribesCapabilities` has no implementer.** Only `Koan.Core` names it (`CapabilityResolver.cs`,
   `CapabilitySet.cs`, the interface, two comments in `KoanModule.cs`).
5. **ARCH-0152 M3 is mostly delivered.** `PrimitivePath` passes the operation to every store call and a store
   receives its container as an argument. What remains is a handful of ambient reads below the entry;
   `MongoStore.cs:724` and `:782` read `EntityContext.Current` inside a store.
6. **Adapters are the right shape and not yet lean.** Tracked C# under `src/Connectors` went from 62.3k to
   51.9k lines; data connectors only from 42.5k to 38.4k. Thirteen non-relational factories hold 200 to 500
   lines each (about 4.3k in all). `QdrantVectorAdapterFactory` and `WeaviateVectorAdapterFactory` differ in
   48 of about 630 lines once the names are normalised. The Elasticsearch and OpenSearch factories, which sit
   on a sub-layer, are 32 lines each.
7. **Nothing has proved the whole since 2026-12-02.** No whole-solution run, no `green-ratchet`, no
   NativeAOT publish-and-run and no sample suite appears in the ledger for the roughly 290 commits since.

## Order

All cards are done (2026-12-09). The record of each is its ledger entry; the close is the last entry of the [ledger](../LEDGER.md).

One card at a time, in this order, on local `dev`. A card marked ⚑ carries a design ruling or a review: run it
on Opus, or stop after the card and wait for a review before the next one builds on it. The rest are Sonnet
work; `C1` and `Z2` are proof and counting and may run on Haiku.

| Card | Title | Model | Depends on | State |
|---|---|---|---|---|
| Z0 | Clean start | any | | Done |
| S1 ⚑ | One stream algorithm; the streaming fake becomes a store | Opus | Z0 | Done |
| S2 | The last legacy fakes | Sonnet | S1 | Done |
| Z1 | Delete the bridges | Sonnet | S2 | Done |
| M3 | No ambient read below the entry | Sonnet | Z1 | Done |
| T1 | Test hosts: measure one boot | Sonnet | M3 | Done |
| T2 ⚑ | Test hosts: the test host shape, tables at boot per host | Opus, owner `O7`, `O8` | T1 | Done |
| T3 | Test hosts: discovery once per process | Sonnet | T2 | Done |
| T4 ⚑ | Test hosts: the host owns its scope | Opus, owner `O9` | T3 | Done |
| T5 | Test hosts: the remaining process state moves into the host | Sonnet | T4 | Done |
| T6 | Test hosts: one host per shape, parallel runs on | Sonnet | T5 | Done |
| C1 ⚑ | Certification of the converged tree | Haiku to run, Opus to triage | T6 | Done |
| RW1 | Read window: acceptance specs, red | Sonnet | C1 | Done |
| RW2 ⚑ | Read window: the window as a contract axis | Opus | RW1 | Done |
| RW3 ⚑ | Read window: the plan | Opus | RW2 | Done |
| RW4 ⚑ | Read window: one executor, the continuation machine | Opus | RW3 | Done |
| RW5 | Read window: consumers off their own planners | Sonnet | RW4 | Done |
| RW6 | Read window: deletions | Sonnet | RW5 | Done |
| RW7 ⚑ | Read window: sorted streams seek (`R79`) | Opus, owner decision `O4` | RW6 | Done |
| F1 ⚑ | The HTTP source tool, proved on Qdrant and Weaviate | Opus | C1 | Done |
| F2 | Port the other HTTP-routed factories | Sonnet | F1 reviewed | Done |
| F3 ⚑ | Non-HTTP factories: measure and propose, no code | Opus | F2 | Done |
| E8 | Failure by code in the two vector adapters | Sonnet | C1 | Done |
| Z2 | Measure against the baseline | Haiku | F2, E8, RW6 | Done |
| Z3 | Documents, skills and records | Sonnet | Z2 | Done |
| C2 ⚑ | Final certification and close | Opus | Z3 | Done |

Proof per card is light (HANDOFF §0.6): `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`, then the
suites the card names. The wide runs belong to `C1` and `C2` only. One build or test run at a time in this
checkout: every project builds into one shared output path.

## Z0 · Clean start

1. No test process may be left running: `Get-Process Koan.Tests.* -ErrorAction SilentlyContinue`. Stop any
   you find and note it in the ledger entry.
2. `git status --short`. Two kinds of uncommitted change may be there on the first run:
   - the planning documents of 2026-12-08 (this file, `continuation.md`, `LEDGER.md`, `README.md`,
     `data-spine/PLAN.md`): commit them alone as `docs(convergence): add the phase 5 close cards`;
   - `tests/Suites/Data/Core/Koan.Tests.Data.Core/Specs/Streaming/EntityStreamingSpec.cs`, if it shows as
     modified: that is the wrapper attempt `S1` replaces (it was already restored once on 2026-12-08). Keep a
     copy and restore the file: `git diff -- <that file> > local/streaming-wrapper-attempt.patch`, then
     `git checkout -- <that file>`.
   Anything else uncommitted: stop and report.
3. `dotnet build Koan.sln --no-restore -p:NuGetAudit=false` must end with 0 errors.

**Exit.** Clean tree, green build. No ledger entry beyond one line.

## S1 ⚑ · One stream algorithm; the streaming fake becomes a store

**Ruling (consultant, 2026-12-08).**

1. `QueryStreamCoordinator.Execute` keeps one algorithm: today's primitive branch. The legacy branch is deleted
   in `Z1`, together with `LegacyPath`. Do not port its refusals for a *missing mechanism*: a store without
   bounded paging, without filter pushdown or without store-side comparison is served by the framework
   (ARCH-0151 §5). The rejection DATA-0107 introduced ends here.
2. The guards against a *faulty store* move into the surviving loop, because they protect every converged
   store:
   - after a seek, a batch that contains the row the stream continued from is refused with
     `InvalidStreamReceipt` (the text at `:207` stays);
   - when the page was pushed to the store (`remaining is null`), a batch larger than the batch size is
     refused with `StreamPageLimitExceeded`.
   Write the first as a spec that fails before the change: a store whose `IStoreQuery.Query` ignores its
   filter. Without the guard that spec does not end, so give it a timeout first (point 4).
3. Do not change what a stream with a non-identity sort does (it materialises the eligible set once and
   records the fact). Whether it should page by number on a store that has bounded paging is an owner
   decision, register row `R79`.
4. Every `[Fact]` and `[Theory]` in `EntityStreamingSpec` gets `Timeout = 30_000`. A stream that does not end
   then fails in thirty seconds.
5. The fake becomes a store. Replace `FakeStreamingRepository` and the wrapper attempt with one
   `FakeStreamingStore` that implements `IDataStore<TEntity,TKey>` and `IStoreQuery<TEntity,TKey>` directly
   over a list. Its `Reset` keeps the knobs that describe a store: `filterSupport`, `advertiseBoundedPaging`,
   `ignoreFilter`, `sortHandled`, `paginationHandled`, `returnOneExtraCandidate`. The factory implements
   `IDataStoreFactory`. No legacy repository remains inside the fake.
6. The fixture keeps rebooting the host after `Reset`: capabilities compile once per host shape, and that is
   the law, not a workaround.

**Reclassify the 35 test methods.** For each one write a row in the ledger entry: kept, changed (old
expectation, new expectation) or deleted, with the reason. The rule:

| The case asserts | Becomes |
|---|---|
| a refusal because the store lacks a mechanism (`Missing_capability_rejects_before_query`, the `..._is_refused_before_it_reads` keyset cases, `Custom_entity_key_rejects_before_provider_io` if it is one) | the stream or page returns the right rows, and the materialised-read fact is recorded |
| a refusal because the store lied (ignored the seek, returned too many, receipt invalid) | kept, against the surviving loop |
| a refusal for invalid input (batch size, cancelled token, offset beyond the contract) | kept |
| a behaviour of numbered pages that the surviving algorithm no longer performs (`Provider_that_does_not_handle_pagination_...`, `Provider_that_does_not_handle_sort_...`) | read the code path first; keep only if the primitive loop can meet that case, otherwise delete and say why |
| ordering, tie-breaking, facts, cancellation, routing across pages | kept |

If a case does not fit a row, write the question under "Open design questions" in the ledger entry and stop.

**Start here.** `QueryStreamCoordinator.cs:41-105` and `:107-263`; `PrimitivePath.cs:62-63,89-108,221-237`;
`Data.cs:1281,1309,1322` (the stream gate `UsesPrimitiveStore || BoundedPaging`);
`EntityInterceptorPipeline.Reads.cs:224-232,351`; `EntityStreamingSpec.cs` (961 lines; fake from `:820`).

**Proof.** Build; `Koan.Tests.Data.Core` in full, started with an outer timeout of fifteen minutes;
`pwsh scripts/forge-verify.ps1 -DockerFree -Plane record -NoBuild`.

**Exit.** `EntityStreamingSpec` uses no legacy type; the ignored-seek spec fails without the guard and passes
with it; the reclassification table is in the ledger. Stop for review before `S2`.

## S2 · The last legacy fakes

1. `EntityTransferDsl.Spec.cs:1236,1353`: `TransferAdapterFactory` becomes an `IDataStoreFactory` over a
   primitive store, the way `NonIsolatingFakeAdapterFactory` was migrated in ARCH-0152 M4.
2. `RedisCacheAdapterSpec.cs:32` resolves `IDataAdapterFactory` services: resolve `IDataStoreFactory`.
3. `DataVectorSeparation.Spec.cs:20,65`: the comment and the message match name the new contract.
4. `git grep -n -E 'IDataAdapterFactory|IRecordStoreFactory' -- tests samples tools templates` must then be
   empty.

**Proof.** Build; `Koan.Tests.Data.Core`; `Koan.Cache.Adapter.Redis.Tests` (Docker).

## Z1 · Delete the bridges

Two commits: the `Koan.Core` part alone (HANDOFF §0.5), then data.

- **Core commit.** Delete `IDescribesCapabilities` and the branch of `CapabilityResolver` that reads it; fix
  the comments in `CapabilitySet.cs:62` and `KoanModule.cs:18,64`. Proof: `Koan.Core.Tests`.
- **Data commit.**
  - Delete `LegacyPath.cs`, `IDataAdapterFactory.cs` and `IRecordStoreFactory.cs`. Members of
    `IRecordStoreFactory` that a store factory still needs move to `IDataStoreFactory`; provider identity is
    already on `IAdapterFactory` (ARCH-0153 A1).
  - Remove their users: `SourceBinding.cs:237` (the `IDataAdapterFactory legacy` arm),
    `EntityInterceptorPipeline.cs:149` (the `inner` fallback) and `:449`, `ServiceCollectionExtensions.cs:119`,
    `UsesLegacyProvisioningReadiness`, the comments in `IAdapterFactory.cs:9`, `IStorePath.cs:13` and
    `DataSourceRegistry.cs:254,529`.
  - Delete the legacy branch of `QueryStreamCoordinator.Execute` and `DataCapabilities.FromRepository` with
    its reflective `ReadProperty` (`DataCapabilities.cs:201`), if nothing else calls them.
  - Fix the three comments that still name the deleted `ManagedFieldWriteScope`
    (`OperationOverrideDescriptor.cs:9`, `ManagedFieldJsonInjector.cs:17,26`).
  - `IDataRepository<,>` and `IQueryRepository<,>` stay: they are the pipeline's own face towards `Data<,>`.
    If you find that no type outside the pipeline implements them, add a register row; do not remove them.

**Exit.** `git grep -n -E 'IDataAdapterFactory|IRecordStoreFactory|LegacyPath<|IDescribesCapabilities|ManagedFieldWriteScope' -- src tests`
is empty. The "Bridges" table in the ledger reads "Deleted" on every row.

**Proof.** Build; `aot-lint.ps1`; `Koan.Core.Tests`; `Koan.Tests.Data.Core`;
`forge-verify.ps1 -DockerFree -NoBuild` for both planes.

## M3 · No ambient read below the entry

ARCH-0152 §3: the facade captures `EntityContext` once; nothing below it reads a static.

1. `git grep -n -F 'EntityContext.Current' -- 'src/*.cs'`. On 2026-12-08: 31 files (Data.Core 18, Identity 3,
   Jobs 3, Web 2, Cache 1, Data.AI 1, Data.Abstractions 1, Data.Vector 1, Mongo 1).
2. Classify each read in the ledger entry. **Entry** (allowed): the `Data<,>` facade and Entity statics, Web,
   Jobs, Identity, and the place where an operation context is first built. **Below** (not allowed): a store,
   a store path, a pipeline's store call, a contributor, an adapter.
3. Fix the reads that are below. `MongoStore.cs:724,782` is certain: the store already receives its
   `ContainerName`, so it must not resolve storage from the ambient partition. For the others the value is
   already on `DataOperationContext` or `IDataOperationContext`; pass it.
4. A read that cannot be removed by passing an existing value gets a register row. Do not design a new type.

**Exit.** No read classified "below" remains. PLAN.md records M3 closed in this reduced form.

**Proof.** Build; `Koan.Tests.Data.Core`; the suites of each project you changed; `forge-verify -Adapter Mongo`.

## T · Test hosts: boot cost and parallel runs (queued 2026-12-08, before C1)

Why: a Data.Core test that boots a host costs 2 to 6 s, and 94 test projects run serially. `Koan.Tests.Data.Core` no
longer finishes inside its 15-minute bound, and `C1` would spend hours measuring that cost. The cause and the plan are in
[TEST-HOSTS.md](../TEST-HOSTS.md): a read-only research pass, 22 findings verified, none measured yet.

Two separate causes:
- **Boot cost.** `TablesAtBoot` readies a table for every Entity in the process, about 279, against one persistent
  SQLite file. Discovery repeats per boot. Workers start in every host. Data.Core has no shared fixtures.
- **Serial runs.** `AppHost._global` is last-writer-wins. `KoanIntegrationHost.Start` enters its scope only while it
  starts. There are 322 direct test writes to `AppHost.Current`, plus static fallback catalogs and `Reset` hooks.

The owner accepts break and rebuild here. A rule is held by an API's shape, never by a guard. Owner decisions `O7` to
`O9` block the cards named beside them.

## T1 · Measure one boot

1. Record `KoanStartupTimeline` stage durations for one host-booting Data.Core spec, three ways:
   - SQLite elected, as today;
   - `Koan:Data:Sources:Default:Adapter=inmemory`;
   - SQLite with a fresh, empty file.
2. Record, from a TRX of each run (`--logger trx`), the per-class host count and duration of `Koan.Tests.Data.Core`
   for both halves.

   Split the suite into two bounded halves:
   - half A: `FullyQualifiedName~.Specs.Streaming.|FullyQualifiedName~.Specs.Transfers.|FullyQualifiedName~.Specs.Entities.`
   - half B: the rest.

3. Write the numbers into `TEST-HOSTS.md` §1, and rank the causes by measured time. A cause the measurement does not
   confirm is struck, not kept.

No code change. **Exit.** §1 holds measured stage times. **Proof.** The numbers and the TRX files, kept under
`artifacts/test-hosts/`.

## T2 ⚑ · The test host shape, and tables at boot per host

Owner decisions `O7` (test default store) and `O8` (which Entities boot readies) apply.

1. **`Koan.Testing.Hosting`.** `KoanIntegrationHost.Builder.Build` gives each host a fresh temporary content root,
   deleted on dispose, so a file route belongs to one host by construction. The default store is the `O7` answer,
   unless the spec names a store. The background workers (jobs, embeddings, TTL purge, outbox sweeper, health probe)
   are off unless the spec asks for one, through one builder verb. `SpecStores.Host` and `DataCoreRuntimeFixture` use
   that builder.
2. **`Koan.Data.Core`.** `TablesAtBoot` takes its Entities from the host's composition (the `O8` answer), not from the
   process-wide discovery registry, and compiles the set once per host shape. A relational provider readies the set
   in one connection.
3. Every suite whose spec relied on the shared `.koan/data/Koan.sqlite`, or on a worker running by default, names
   what it needs. The suites that fail are fixed one by one.

**Exit.** Measured boot time per host, against T1. **Proof.**
- build;
- `Koan.Testing` tests;
- `Koan.Tests.Data.Core`, both halves;
- `Koan.Data.Connector.Sqlite.Tests`;
- the suites that changed;
- `forge-verify -DockerFree -NoBuild`, both planes.

## T3 · Discovery once per process

The assembly closure, the `Koan.*.dll` scan and the reflection manifest (`AppBootstrapper.cs:149-199`,
`RegistryManifestLoader.cs:49,148,163`) are facts about loaded types. They are computed once per process, in one lazy
owner keyed by the set of loaded assemblies. An `Assembly.Load` that failed is not retried on the next boot. Per-host
filtering stays per host.

This is the one process-level owner the T track keeps: it holds facts about types, not a host's values.

**Proof.** The second boot's discovery time, against T1. Then build, `Koan.Core.Tests`, `Koan.Tests.Integration.Bootstrap`.

## T4 ⚑ · The host owns its scope

Owner decision `O9` (a hostless Entity call) applies. This card makes parallel runs safe.

1. **Core commit (HANDOFF §0.5).** Delete `AppHost._global`, the `Current` setter and `Attach`:
   - `AppHost.Current` is the flow scope or nothing;
   - the host binder starts hosted services inside the host's scope;
   - the application entry point (`RunAsync`, `StartKoan`) enters the scope for the root flow.

   A read with no scope follows `O9`.
2. **Testing.** `Builder.Start`, `KoanDataSpec.Boot`, `DataCoreRuntimeFixture`, `SpecStores.Host` and
   `AdapterConformance.Boot` enter the host's scope in the caller's flow before they await start, and leave it on
   dispose. That is the `KoanTestHost` shape. Deleting the setter turns the 322 test writes into compile errors, and
   each becomes that shape.
3. **A concurrency spec, red then green**, as R06-01 did: two hosts start at once and write the same Entity type.
   Each reads only its own rows, and one stops while the other keeps working.
4. A dated note in `R06-foundation-capability-ring.md` lifts its stop condition (`:91`), citing this card.

**Proof.**
- build;
- `aot-lint`;
- `Koan.Core.Tests`;
- `Koan.Testing` tests;
- `Koan.Tests.Data.Core`, both halves;
- the concurrency spec;
- the suites the compile errors touched.

## T5 · The remaining process state moves into the host

Each item has one owner, and each ends without a `Reset`:
- **The eight fallback catalogs and their `CreateSeededFrom`:** `EventGateway`, `RoleLifecycle`, `AnalyticsCatalog`,
  `CanonEntityGateway`, `JobEvent`, `JobScheduleRegistry`, `EntitySchedulePlan` and `ManagedFieldRegistry`.
  Registration requires a composition scope, as `EntityLifecycleBuilder.cs:212-227` does.
- **`KoanEnv`'s process snapshot.** A hostless read computes from the process environment.
- **`KoanStartupTimeline`, `ProvenanceRegistry.Instance`, `AppBootstrapper._registrySummary` and its static test
  seam** live on the composition session.
- **`EntityMetadataProvider`'s access evaluators** become per-host services.
- **`EmbeddingRegistry` and `MediaAnalysisRegistry`** become per-host plans. Their `ResetForTesting` is deleted.
- **`AggregateConfigs.Reset` and `TestHooks`** are deleted with their call sites.
- **Background workers** (moved from `T2`, 2026-12-08): one Core-owned switch every hosted worker honours, off in test
  hosts unless a spec asks. Today `Koan:BackgroundServices:Enabled` stops only Jobs and the outbox sweeper; TTL purge,
  the embedding worker and the health probes each read their own option.
- **Environment variables that tests set** reach Koan only through host configuration (`Configuration.cs:96-110`).
  The specs pass in-memory configuration instead.

**Proof.** Build; the overlap spec for each registry that moved (a registration in host A does not run in host B); the
suites touched.

## T6 · One host per shape, and parallel runs on

1. Data.Core heavy classes boot one host per host shape, in a class or collection fixture, and keep tests apart by
   partition:
   - `EntityStreamingSpec`: one fixture per capability profile; a reset that changes only rows does not reboot;
   - `EntityTransferDsl.Spec`: four shapes;
   - the three Z1 migrations (`SpecStores`).
2. Remove `DisableTestParallelization` from every project whose shared state is gone. The order is in TEST-HOSTS.md §3:
   - Data.Core and the suites whose only reason was `AppHost`, after T4;
   - the rest, after T5.

   A project with a fixed port or container contention stays serial and is listed, with its reason.
3. Remove the "disable parallelization" step from `tests/README.md` "Adding a suite" and from
   `docs/engineering/test-authoring.md:56`.

**Exit.** `Koan.Tests.Data.Core` runs whole, inside its bound, ten times in a row, green. Record the time against T1.

**Proof.** Those ten runs; every project whose attribute was removed, run twice.

## C1 ⚑ · Certification of the converged tree

The first whole proof since 2026-12-02. Run each step alone, in the background, with full output kept. Read
nothing through a filter that drops the exception text.

1. `pwsh scripts/green-ratchet.ps1 -FullDocs -VerifyAot` (build, every deterministic suite with a TRX each,
   documents, skills, AOT lint, the SQLite AOT cell, lockfiles). The evidence is
   `artifacts/ratchet/test-manifest.json`.
2. `pwsh scripts/forge-verify.ps1 -All -Tier verify -Output json -DeadlineSeconds 3600`.
3. `pwsh scripts/aot-verify.ps1 -Connectors <every cell the script defines>` (read its header for the names).
4. A project that fails restore in seconds with an `NU19xx` advisory is not a result: rerun that project with
   `-p:NuGetAudit=false` and record it.

**Triage (Opus).** One table in the ledger entry: every failing spec, with one of *convergence regression*
(name the commit range or card), *known before 2026-12-02* (cite `BASELINE.md`), or *environment*. Each
regression gets a register row. A regression with a mechanical fix is fixed here, one commit each. A
regression that needs a design answer stops the queue with the question written down.

**Exit.** The table is complete, and every regression is fixed or has an owner question. Record the totals:
projects, specs passed, failed, skipped.

## RW · The read window (accepted 2026-12-08)

The owner accepted [the read-window sketch](../../../initiatives/data-spine/READ-WINDOW.md) on 2026-12-08, and with it the
standing direction that realignment is preferred regardless of splash damage. These cards rebuild every Entity read
onto one window and one continuation. Read the sketch's §3 before any of them: its three rules, the continuation
machine, the filter classes and the fixed Koan stage order are the specification. The cards do not restate them.

Two rules for every RW card:

- **No patch in the old structure.** A defect in a decision point the rebuild removes stays red until the card
  that removes that point. If a card seems to need a fix in a structure a later RW card deletes, write the question
  and stop.
- **Red specs are explicit, not skipped.** Acceptance specs carry `[Fact(Explicit = true)]` (xUnit v3; precedent:
  `CachePillarBootstrapSpec.cs:41`) until the card that turns them green removes the flag. A card's exit names the
  specs it un-flagged. Nothing else marks a spec as expected to fail.

## RW1 · Acceptance specs, red

Write the acceptance of the rebuild against public verbs only (`AllStream`, `QueryStream`, `Page` keyset and
numbered, `Query`, `Count`, `Search`, cascade delete), so the specs survive every internal change. Owner:
`Koan.Tests.Data.Core`, new folder `Specs/ReadWindow/`, one class per rule, store fakes built like S1's
`FakeStreamingStore` (an `IDataStore` with or without `IStoreQuery`, knobs that describe a store).

| Spec | Row | Proves |
|---|---|---|
| A stream across an expired row in a full batch returns every live row | `R83` | rule 2, batch take before a Koan filter; store declares no comparison on the TTL member |
| A keyset page across an expired row fills to its size and returns a `Next` | `R83` | rule 2 |
| A counterpart read does not return an expired row | `R84` | filter classes (TTL is movable, counterpart pinned) |
| A cascade whose first page holds no admitted row deletes every admitted row | `R85` | seek continuation for mutation feeds |
| Stream and keyset page over a store whose string comparison is case-insensitive while Koan's is ordinal, with and without a residual: no row skipped or repeated | S1-Q1 | rule 1 |
| A keyset page on a store that cannot compare, cannot page, or cannot apply the whole filter returns the right rows and records where the comparison was judged | S1-Q1 | §5, served not refused |
| A full-text search and a hybrid search whose residual empties the first take still return `limit` hits when they exist | §4 f | widen |
| A keyset page's load lifecycle runs only on the rows the caller receives | §4 g | stage order |
| A filter on a transformed field is evaluated after reverse, on stream, query and count | §4 h | stage order |

Run each with explicit tests included and record its failure message in the ledger entry: a spec that passes on
today's code is wrong or proves nothing; rewrite it until it fails for the stated reason.

**Exit.** Every spec exists, fails for its reason, and is `Explicit`. `Koan.Tests.Data.Core` is otherwise green.
**Proof.** Build; `Koan.Tests.Data.Core` (15-minute bound); the explicit run with its failure list.

## RW2 ⚑ · The window as a contract axis

Today the seek is ANDed into `QueryDefinition.Filter`, which is how a store can push the comparison while Koan
orders; and a store reports each axis handled on its own, which is how the relational store can push a non-prefix
of a sort (`RelationalStore.Queries.cs:208-246`).

1. `QueryDefinition` gains the window: order, seek (a `Keyset` continuation key, or none) and take, with the take's
   kind (result or batch). The seek leaves `Filter`.
2. `IStoreQuery` declares, per host shape, whether it judges the comparison for a given order and accepts the take
   with it. A store accepts the whole window or declines it whole; there is no partial sort.
3. The receipt shrinks to what verifies a lie: rows returned, whether the window was applied as accepted, count work.
   `SortHandled`, `PaginationHandled` and `MaterializedAllCandidates` go.
4. Rebuild the four implementers in the same card: `RelationalStore` (seven stores), `MongoStore`, `CouchbaseStore`,
   `CouchDbStore`; and `PrimitivePath`'s store-less shaping becomes "the store declines the window". Each spells the
   seek natively or declines it.

The old executors still run in this card; adapt them mechanically to the new contract (read the window from the
definition instead of the filter) and change no decision they make. That is the one exception to "no patch":
compiling against the new contract is not a fix.

**Ruling needed before work (Opus).** Whether the declaration is per order (some members comparable, others not)
or per store; how a provider-defined null placement is declared. Write the answer into the ledger entry first.
**Proof.** Build; `aot-lint.ps1`; `Koan.Tests.Data.Core`; `Koan.Data.Relational.Tests`; `forge-verify -Plane record`
for every adapter (Docker, one at a time); the four connector test projects. **Exit.** No store reports a sort or a
page per axis. Stop for review.

## RW3 ⚑ · The plan

One immutable read plan, compiled per host shape and read shape, owned by `Koan.Data.Core` beside the pipeline:

- filter classes from `ReadScopeFold.Compose` provenance: pinned (refuse when the store declines it), movable,
  Koan-only; `ReadScopeFilter`'s single merged filter goes;
- the comparison judge (store or Koan) from the store's RW2 declaration;
- the take kind and the continuation rule (seek or widen; none for a one-shot read);
- the fixed Koan stage order of sketch §3; the examination cap as a property of the cut;
- one fact per read, naming where the comparison and the take were judged. It replaces `StreamExecution`,
  `query:{entity}` (`QueryFallbackFacts`) and the stream strategy fact. Its subject must not collide with another
  fact's (`R82`).

One total-order stage derives the tie-break (`R76`): `EnsureOrderForPage`, `EnsureTotalOrder` and `Keyset`'s own
tie-break become one. Decide the tie-break's direction here (`Keyset` follows the last member; streams append
ascending `Id`) and write the ruling down.

**Proof.** Build; the plan's own specs (every store posture of RW1's fakes compiles to the expected plan, no I/O).
**Exit.** The plan exists and is specified; no executor uses it yet. Stop for review.

## RW4 ⚑ · One executor: the continuation machine

Replace, in one card and one design, every executor of an Entity read with the continuation machine running the
RW3 plan: `QueryStreamCoordinator` (the whole file), the keyset and numbered paths of `Data.Page`, `PageCore`, `Top`,
`QueryMaterialized`, `FilterPushdownCoordinator.Finalize`'s per-axis fallback, the count and aggregate fallbacks in
`Data.cs` and `EntityInterceptorPipeline.Reads.cs`, and `QueryCandidates`' post-window scope filter. Every Koan stage
runs in the plan's order; load and evidence run only on rows the caller receives.

The executor also serves a variant read (`R86`): `Data<TVariant>` streams, pages and counts through the root's
pipeline with the variant filter, so `QueryStreamCoordinator`'s repository branch, kept by `Z1` for
`EntityVariantRepository`, goes with the file.

`Data.Page` keyset serves what it refused (S1-Q1 closes); it refuses only when the caller marks bounded paging
`Required`. Rewrite DATA-0170's refusal as a dated amendment to that ADR.

`EntityStreamingSpec`'s cases that assert a refusal for a missing mechanism, or the old fact vocabulary, change with
the reason written in the ledger, as in S1.

**Proof.** Build; `aot-lint.ps1`; `Koan.Tests.Data.Core` with RW1's specs for rules 1 and 2, `R83`, `R84`, S1-Q1, §4 g
and §4 h un-flagged and green; `Koan.Data.Relational.Tests`; `forge-verify -DockerFree` both planes; Web and MCP test
projects (they read through these verbs). **Exit.** One executor; the un-flagged list in the ledger. Stop for review.

## RW5 · Consumers off their own planners

One commit each. Each removes a second decision about the read and calls the verbs RW4 rebuilt:

1. Web: the second in-memory window (`EntityEndpointService.cs:517-521, 2139-2149`), the consumer's counterpart
   branching (`:330-346, 811-847`), `RepositoryHandledPagination`.
2. MCP: the copy of that branching in `EndpointToolExecutor.cs:688-716`.
3. Relationships: `RelationshipQueryExecutor`'s own split and execution-kind taxonomy;
   `GovernedRelationshipExpander`'s key-type fork (`:223-255`).
4. Mutation feeds onto the seek continuation: cascade and set-null (`EntityOperations.KeyErased.cs:108-157`, `R85`
   un-flagged here), purge and mass delete (`EntityInterceptorPipeline.Mutations.cs:896-969, 1466-1488`),
   `DeleteWhere` and `Delete(predicate)`.
5. Jobs: the claim loop and lane-head walk (`DataJobLedger.cs:303-316, 625-638`) onto a stream with the claim
   predicate as a Koan residual; the counts onto the count verb.
6. Scheduler: `EntityScheduleAccessor.cs:37-61` drops its fallback to an unbounded read.
7. Search onto widen: full-text tier 2 (`Data.Search.cs:76-125`), the hybrid provider and embedding search
   (`EntityHybridSearchProvider.cs:115-140`, `EntityEmbeddingExtensions.cs:150-174`), and
   `VectorSearchOrchestrator` onto the same widen rule; RW1's widen specs un-flagged.

**Proof per commit.** Build; the touched project's suites; `Koan.Tests.Data.Core`'s RW specs.

## RW6 · Deletions

No shims. Delete what the rebuild left without a caller: `QueryFallbackFacts`, the `StreamExecution` and
`MaterializedBulkRead` reasons, `RepositoryQueryResult`'s per-axis members, `IBoundedQueryRepository` if no caller
remains, `VectorFilterUnsupportedException`'s stale "residual is an error" text, and every refusal for a missing
mechanism not marked `Required`. Close `R76`, `R80`, `R82`, `R83`, `R84`, `R85` in the register.

**Exit.** `git grep` for each deleted name over `src tests samples` is empty; no RW1 spec is still `Explicit`.
**Proof.** Build; `aot-lint.ps1`; `Koan.Tests.Data.Core`; `forge-verify -DockerFree` both planes.

## RW7 ⚑ · Sorted streams seek (`R79`)

A stream with a non-identity sort seeks through `Keyset` instead of materialising. Three blockers from the sketch's
§5 are this card's design: a null segment for nullable members (with provider-defined placement), collection and
aggregate terms (seek, or a numbered continuation, or refusal), and the tie-break direction RW3 settled.

**Ruling needed before work (Opus).** Owner decision `O4` now reads "how are null sort values segmented". Present
the options with their cost in the ledger and stop for the owner.
**Proof.** Build; `Koan.Tests.Data.Core`; `forge-verify -Plane record` for every adapter.

## F1 ⚑ · The HTTP source tool, proved on Qdrant and Weaviate

**Ruling (consultant, 2026-12-08).** The duplicated part of an HTTP-routed data factory becomes one tool that
the factory calls. It is a tool, not a base class (ARCH-0151 §4): it arrives holding the route, the
credential, the clock and the probe, so writing your own gains nothing.

- **Owner.** `Koan.Data.Core`, next to `AdapterConnectionResolver` and `DataSourceNodeDescriptor`. It serves
  record and vector stores alike.
- **Shape** (names are illustrative; fit them to the code):

  ```csharp
  public sealed record HttpSourceSpec(
      string DisplayName,          // "Qdrant", used in messages
      string? DefaultEndpoint,
      string? DefaultApiKey,
      string ApiKeySetting,
      HttpProfile Http,
      string ReadyPath,
      NameGrammar Names,
      TimeSpan ProbeTimeout);

  public sealed class HttpSource
  {
      public HttpSource(IAdapterFactory owner, IConfiguration configuration, DataSourceRegistry sources, HttpSourceSpec spec);
      public DataSourceNodeDescriptor Declare(IServiceProvider services, DataSourcePlan plan);
      public AdapterHttp Http(IDataStoreBinding? binding, string source, TimeProvider time);
  }
  ```

- **What moves into it, once:** `IsAuto`, `NormalizeEndpoint`, `ResolveRoute`, `ResolveHttp`, `ParseConsent`,
  the misconfigured-descriptor branch of `DeclareSource`, and the source probe class.
- **What a factory keeps:** its `[KoanService]` attribute, `Provider`, `Aliases`, `Names`, the naming
  capability, its `StoreProfile` and `VectorProfile`, the checks of its own numeric limits, and `CreateStore`.
- **Target.** A ported factory is about 120 lines or fewer. `QdrantVectorAdapterFactory.cs` is 304 today.

**Work.** Build the tool with its own specs in `Koan.Tests.Data.Core` (auto route, invalid endpoint, a bound
node's client reused, credential from the node before the option, probe outcomes by failure kind). Port
Qdrant and Weaviate. Their conformance classes are the acceptance: do not edit a conformance spec.

**Proof.** Build; `aot-lint.ps1`; the new specs; `forge-verify -Adapter Qdrant -Plane vector` and
`-Adapter Weaviate -Plane vector` (45 of 45 each); their connector test projects.

**Exit.** Line counts before and after in the ledger. Stop for review before `F2`.

## F2 · Port the other HTTP-routed factories

One commit each, in this order: Chroma, Milvus, `SearchEngineVectorAdapterFactoryBase` (which serves
Elasticsearch and OpenSearch), CouchDB. Milvus differs most (124 of about 650 lines against Qdrant); if a
part of it does not fit the tool, keep that part in the factory and say which. Do not widen the tool to fit
one adapter: write the question and stop.

**Proof per port.** Build; that adapter's `forge-verify` and connector test project.

## F3 ⚑ · Non-HTTP factories: measure and propose, no code

`PgVectorVectorAdapterFactory` 504, `MongoAdapterFactory` 354, `CouchbaseAdapterFactory` 350,
`RedisVectorVectorAdapterFactory` 323, `DynamoDbAdapterFactory` 285, `JsonAdapterFactory` 285,
`RedisAdapterFactory` 283, `MongoAtlasVectorAdapterFactory` 234, `SqliteVecAdapterFactory` 201.

Read them side by side. Write into the ledger: which members repeat across at least three of them, which
existing owner already holds the same logic (`NpgsqlConnector`, `Koan.Mongo`, the shared Redis connection),
and a proposal of at most one page. No code. The owner or consultant rules before any card is written.

## E8 · Failure by code in the two vector adapters

ARCH-0153 §8. Five sites match message text: `MongoAtlasVectorStore.cs:148`,
`RedisVectorVectorAdapterFactory.cs:275,276,280`, `RedisVectorStore.cs:91`.

- Mongo: use the driver's error code or code name for "already exists" through the adapter's `FailureMap`.
- Redis: the server gives no code for an unknown or existing index. Ask before acting instead of catching:
  check whether the index exists (`FT._LIST` or `FT.INFO` as a read), then create. If a race still needs the
  catch, write the question and stop; do not keep a message match.

**Exit.** `git grep -n -F 'Message.Contains' -- 'src/Connectors/*.cs'` is empty.
**Proof.** Build; `forge-verify -Adapter RedisVector -Plane vector`, `-Adapter MongoAtlasVector -Plane vector`.

## Z2 · Measure against the baseline

Run the two commands of [BASELINE.md](../BASELINE.md) §2 and §3 for every row and write the result as a table
in the ledger entry: baseline, estimate, now. For every adapter above twice its estimate add one line that
says what the remaining lines are (store spelling, the store class, the factory, options). Do not edit
`BASELINE.md`; it is a dated record.

**Exit.** The table. The owner then rules on the gap: accept the size with a revised estimate, or ask for
cards. That ruling is not part of this card.

## Z3 · Documents, skills and records

1. [FINDINGS.md](../FINDINGS.md): every row gets `Done (commit)` or stays `Open` with the register row that
   carries it. Check each against the code; do not copy a status from memory.
2. `docs/engineering/adapter-standards.md` and `docs/engineering/adding-a-connector.md`: rewritten onto the
   converged contracts, for all nine adapter kinds.
3. `.agents/skills/koan-create-adapter/SKILL.md` and `references/{data,document,vector,ai}.md` rewritten; add
   `key-value.md`, `storage.md`, `cache.md`, `messaging.md`, `auth.md`.
4. Regenerate `docs/reference/package-quality.json`, the connector matrix and the product surface (commands in
   `docs/MEMORY.md`, "Regenerate generated truth at the boundary").
5. `docs/MEMORY.md`, "Durable learnings": add what this phase learned. At least: two branches of one algorithm
   let the guards stay on the branch nobody uses; "every card done" is not the outcome until it is measured; a
   test that can fail to end needs a timeout in the test, not in the person running it.
6. ARCH-0151 and ARCH-0152: set the status to implemented and add a dated amendment note where the build
   differed from the text (ARCH-0152 §2: facets by concern, see PLAN.md M2c). Do this only after the owner
   has answered decision `O2` in the ledger. ARCH-0153 stays Accepted: only its items 1 and 8 are delivered.

**Proof.** `docs-lint.ps1` 0 errors; `skills-verify.ps1 -Structure`.

## C2 ⚑ · Final certification and close

1. Repeat `C1` steps 1 to 3 on the final tree. Triage the same way; only failures that `C1` did not have are
   new.
2. The consolidation register: every row is Done, or carries an owner decision, or is moved to
   `docs/engineering/deferred-capabilities.md` with its reason.
3. Only `main` and `dev` remain as branches; no worktree but the pinned `tangent-space` one. Do not push.
4. Update the product surface and archive the initiative as the README's "Completion" section says.
5. Report: branch tip, the three certification totals, the `Z2` table, the open owner decisions.

**The epic is achieved when** no bridge remains, every adapter derives its chain's one conformance class,
the HTTP-routed factories sit on the source tool, the whole run is green or every red is explained, and the
measure is recorded.
