---
name: koan-create-adapter
description: Author a new Koan connector/adapter package for a provider Koan does not yet reach (relational, document or key-value store, vector index, AI runtime, storage backend, cache store, messaging transport, or auth provider), prove it against its family's one conformance class, and land it with truthful not-assessed maturity. Use when the target provider is absent from the connector matrix and an agent must research, implement, place, and prove a conformant adapter. For composing existing capabilities into an application use koan; for read-only explanation use koan-explain; for framework migration use koan-upgrade.
---

# Create a Koan adapter

Extend the framework through its own seams: research the target, author a thin adapter package, pass the family's conformance class against a real provider, and land it with honest claims. The adapter is proven by behavior, never by its author's say-so; merging grants no maturity (ARCH-0120): every adapter this skill produces ships **not assessed**.

An adapter is thin by design (ARCH-0151). The layer above it owns the algorithms (operations, paging, filtering walks, retries, key grammar, settlement, streams); the adapter says only what its store alone can say: how the store spells a thing, how it fails (by native code), and what it can do (an implemented interface with its own limits). If you are about to write an algorithm a sibling adapter also needs, stop: find the layer owner and call it.

## Scope

This skill owns *new connector construction* in this repository: package placement, adapter implementation, conformance proof, and the obligations that make a connector findable and truthful.

It does not own: framework changes outside an adapter (stop and report the gap), product-claim work (ARCH-0120 ledger, maintainer decisions), or hand edits of generated files (`docs/reference/connector-matrix.md` and `docs/reference/package-quality.json` are generated; run their scripts).

## Workflow

Run the steps in order. Every gate is hard: a skipped gate produces an adapter that is not proven, which is worse than no adapter.

1. **Prove necessity (reuse before build).** Read the [connector matrix](../../../docs/reference/connector-matrix.md) and the [capability map](../../../docs/reference/capability-map.md). If a shipped connector or an ordinary SDK integration in the application already satisfies the outcome, stop: reference it and say so. Record the family, the alternatives checked, and the concrete gap.
2. **Research and select the target.** For a provider Koan does not reach, apply all five criteria and record the selection rationale plus why each evaluated alternative lost:
   - free/open-source license;
   - absent from the connector matrix (genuinely new ground; near-names are not the same provider: Couchbase is not CouchDB);
   - drivable from .NET (official managed driver, ADO.NET provider, or a plain HTTP wire protocol);
   - runnable for tests (local process, embedded engine, or container; the repo has `Koan.Testing.Containers` fixtures);
   - preferably NativeAOT-viable (managed protocol or P/Invoke; no runtime IL emit, no `dynamic`).
3. **Pick the seam and load its playbook** from `references/`:

   | Adapter kind | Playbook | Contract an adapter implements | Conformance class |
   |---|---|---|---|
   | Relational store | [`data.md`](references/data.md) | `IDataStoreFactory` + `IRelationalDialect` + `IRelationalDdl` | `RelationalConformance<TFixture>` |
   | Document store | [`document.md`](references/document.md) (with `data.md`) | `IDataStoreFactory`, `IDataStore<TEntity, TKey>`, `IFilterSpelling<TNode>` | `DataAdapterConformance<TFixture>` |
   | Key-value store | [`key-value.md`](references/key-value.md) (with `data.md`) | `IDataStoreFactory`, `IDataStore<TEntity, TKey>` | `DataAdapterConformance<TFixture>` |
   | Vector store | [`vector.md`](references/vector.md) | `IVectorStoreFactory`, `IVectorStore<TKey>`, `IVectorSpaceShape` | `VectorConformance<TFactory>` |
   | AI runtime | [`ai.md`](references/ai.md) | `IAiProvider` + verb interfaces + `AiProfile` | `AiConformance` |
   | Storage backend | [`storage.md`](references/storage.md) | `IBlobStore` (+ `IRangedRead`, ...) | `StorageProviderConformance` |
   | Cache store | [`cache.md`](references/cache.md) | `ICacheStore` (+ `ITagIndex`, `IExpirySweep`) | `CacheAdapterConformanceSpecs` |
   | Messaging transport | [`messaging.md`](references/messaging.md) | `ICommunicationAdapter` + `CommunicationProfile` | `CommunicationAdapterConformance` |
   | Auth provider | [`auth.md`](references/auth.md) | `AuthProviderDefinition` | `ProviderConformance` |

   A new kind with no playbook: read one exemplar in the nearest family, `docs/engineering/adapter-standards.md`, and the family's conformance class, then write what you derived as `references/<seam>.md` so the next adapter does not re-derive it. A playbook you follow is also a playbook under test: every place it is ambiguous or wrong, fix it in the same change.
4. **Place the package per module-authoring law.** `src/Connectors/<Pillar>/<Name>/` (never `samples/` or `tests/`), package id `Sylin.Koan.<...>` inherited from the root props, exactly one concrete `KoanModule`, `[KoanService]` + `[ProviderPriority]` on the factory, `Provider` as the one canonical id plus declarative `Aliases`. Follow `docs/engineering/adding-a-connector.md` for package mechanics (csproj, `version.json`, test layout).
5. **Implement against the shared substrate, not around it.** The adapter owns provider translation and execution only. Route, credential, probe and source node for an HTTP-routed data store come from `HttpSource`; clients live in a `BoundedMemo`; failures are a `FailureMap` of native codes; filters are an `IFilterSpelling<TNode>` consumed by `FilterWalker`; a window is declared per order through `WindowSupport` with its null placement; `auto` and `zen-garden://` routes are resolved by `AdapterGraph.Reach`, never parsed in a factory. One activation route, one native execution route per declared operation.
6. **Pass the family's one conformance class** against a real provider instance (container or embedded engine; fakes prove framework orchestration only, never adapter claims). Derive it once in the adapter's test project; do not opt into individual specs. Full pass, or an explicit reasoned decline per cell: a provider that genuinely cannot honour a behavior rejects it correctively, and that rejection is the tested behavior. "Skip because hard" is not a reason. Record pass counts and the decline list with reasons. Declare a capability interface (`IHeldTransactionProvider`, `ILexicalStore`, `INativeExpiry`, `IAtomicBatch`, ...) only when backed by a passing real-store test. Run `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane record|vector` where the plane applies.
7. **Run the standing gates.** All are non-skippable:
   - **Truthful maturity:** the adapter ships **not assessed**. No product claim in README, `Description`, facts, recipes, or docs; the capability-map entry and connector obligations rows state not-assessed truthfully.
   - **NativeAOT-clean:** no `dynamic`, no runtime IL emit, no `Reflection.Emit`; Newtonsoft is the canonical serializer where the seam uses one; consult `docs/guides/nativeaot-howto.md` and run `pwsh scripts/aot-lint.ps1`. Attempt an AOT publish of a consumer (or the adapter's own probe) and report the result; native dependencies are per-RID claims, and an unverifiable RID is reported as blocked, with the blocker, not claimed.
   - **`MakeGenericType` sweep:** on every changed generic contract, sweep repo-wide for reflection construction (`MakeGenericType`, string-based activation) over the touched type names. The compiler cannot see these call sites; the sweep is the only proof they survived.
   - **Obligations sweep:** capability-map entry with truthful claims, recipe ingredients for every recipe whose ingredient list the adapter belongs to, package README + TECHNICAL, `version.json` (release-train membership), tests registered, and regeneration of the generated files (`dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json`, `pwsh scripts/build-connector-matrix.ps1`).
   - **Staging discipline:** stage exactly the files this task owns. Re-check `git status` immediately before staging; the tree routinely carries unrelated in-flight files that must not be committed.
8. **Report.** Lead with what shipped and its conformance result: pass counts, reasoned declines, playbook fixes discovered while following it, selection rationale, build state (0 errors, its own test project green), AOT outcome, and any deviation with its reason.

## Honest-boundary rules

- Same syntax does not imply backend parity. Declare only capabilities a real-store test proves; every unsupported path rejects correctively before provider I/O, or the framework supplies it or warns once.
- A provider that cannot honor a declared isolation, filter, window or paging behavior must say so; answering an impossible request with silence or a silent fallback is worse than a wrong answer.
- Readiness that cannot become green is worse than red; a business operation is never a missing-shape probe. A node reports an `AdapterReason` with a correction.
- Cancellation, timeout, and provider failure remain distinct; a failed mutation never becomes success and a failed existence probe never becomes not-found. A driver exception is never "the table is absent" unless it is the specific absent-store code.
- Classify failures by native code through a `FailureMap`; never read a message.
- Koan surfaces never take the `Async` suffix (`Save()`, `Query()`).

## Trust boundary

This skill does not publish packages, edit product claims, or alter existing connectors. Promotion of a not-assessed adapter into the supported fleet is a maintainer decision (ARCH-0120/ARCH-0127) and is out of scope by design.
