---
type: GUIDE
domain: framework
title: "Koan v2.1 Live Execution Ledger"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: live track-by-track state ledger and rollback checkpoints
---

# Koan v2.1 Live Execution Ledger

> **Authority:** Update this file at the end of every Track **before** creating that Track's atomic commit so `git log` and `PROGRESS.md` stay 1:1 aligned. Read [README.md](README.md) for full requirements and guardrails.

## Protected Baseline

- **Branch:** `arch/greenfield-v2` (or dedicated branch `feat/koan-v2-1` branched from baseline)
- **Pre-Epic Baseline Commit:** `b3454e3ec` (`feat(samples): convert all 12 samples & sample tests to Koan 2.0 Waves 1-19 standards (Wave 20)`)
- **Baseline Health:** `Koan.sln` `0` warnings / `0` errors; `99/99` packages structurally ready; `59` claims; `78` core/sample suites (`6,464` passed, `0` failed).

---

## Track Status Table

| Track | Title | Status | ADR(s) | Commit SHA | Suites / Tests | Notes / Blockers |
|---|---|---|---|---|---|---|
| **T1** | AWS Emulator Harness, `Storage.Connector.S3` Graduation & `DynamoDb` Seed | `done` | `STOR-0013` | `33196e590` | Ratchet `-CoreOnly -FullDocs` 9/9: `80` suites, `6,634` passed, `28` skipped, `0` failed. New: S3 hermetic `108`; DynamoDb hermetic `46`. Container lane (run separately): S3 on AWS Emulator `35`; DynamoDb on AWS Emulator `32` passed / `4` shared-kit skips; fixture `17` | `S3` is `supported-extension` (claim `s3-object-storage`); `DynamoDb` ships **not assessed**. `100` packages, `60` claims, `0` repair / `0` review |
| **T2** | Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` Conformance & Live Harness | `done` | `AI-0047` | `e00856c11` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `6,865` passed, `36` skipped, `0` failed. Hermetic: OpenAI+GLM `55`, Anthropic `40`, Gemini `47`, AI.Web `29`, AI unit `386`. Live 2026-11-28: Anthropic chat+stream pass, Gemini chat+embedding pass, GLM chat pass / embedding blocked, OpenAI blocked (no credit) | `hosted-and-generative-ai-providers` and `ai-prompt-and-http-projection` are `supported-extension`. `100` packages, `60` claims, `0` repair / `0` review |
| **T2.5** | Principal Review fixes for T1/T2 | `done` | — | `8befbef3a` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `6,917` passed, `37` skipped, `0` failed. Cache topology `147`, AI unit `411`, AI.Web `29`, OpenAI+GLM `58`, Anthropic `53`, S3 hermetic `117`. Live 2026-11-29: Anthropic chat, stream and native structured output pass on `claude-sonnet-4-6`. Container: S3 on AWS Emulator `35` | Six findings resolved; see audit log |
| **T3** | Storage Overlays: Columns Layout, Read-Only Storage, Schema Investigation & Columns-Source Cutover | `done` | `DATA-0183` | `f69bece5f` (`T3a`); `T3b`: `2745b9216` | `T3b` ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `7,272` passed, `37` skipped, `0` failed. `Data.Core` `957`, `Relational` `384`, `Sqlite` `316`, `DuckDb` `75`, `Web.AdapterSurface.Sqlite` `118`, `Mcp.Verbs` `196`. (`T3a`: `7,138` passed.) | `100` packages, `60` claims, `0` repair / `0` review. CoreOnly certified, including `T3b`'s declared encodings, decode errors and row converter on SQLite and DuckDb. Docker container lanes (`Postgres`, `Cockroach`, `MySql`, `SqlServer`, `Firebird`, `CrossProvider` cutover, plus `T3b`'s `PostgresStoredEncodingsSpec`/`SqlServerStoredEncodingsSpec`) and NativeAOT `aot-verify` not run here |
| **T4** | Outcome-First, Agent-Assisted Discovery ("Needs, Not Packages") | `done` | — | `2a04bfb08` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `7,282` passed, `37` skipped, `0` failed. `Web.Admin` `37`; `Koan.Packaging.Tests` `68`/`69` (the new outcome tests pass; one pre-existing T1 telemetry-policy failure, see audit log) | `outcomes --check` current (9 intents, 30 recipes, zero broken package links); Studio **Capabilities & Needs** tab; Outcome Quick-Router in `capability-map.md`; front door and `koan` skill aligned. `100` packages, `60` claims, `0` repair / `0` review |
| **T5** | Reproducible Performance Benchmarks & 4-Replica Contention/Soak Suite | `done` | — | `850ebb016` | Ratchet `-CoreOnly -FullDocs` 9/9: `84` suites, `7,288` passed, `37` skipped, `0` failed. `MultiNodeContention` `4`/`4` on 3 consecutive runs (12 s, 9 s, 9 s); `run-benchmarks.ps1 -Smoke` 12.4 s measured / 25.9 s wall | `docs/reference/operations/performance-and-scale.md` carries the measured numbers. SQLite index provisioning race fixed and proven deterministically. `100` packages, `0` repair / `0` review |
| **T6** | Thin SPA Frontend Ergonomics (`watch()` Universal Store for React/Svelte/Vue + Vite) | `done` | `WEB-0095` | `2629a7669` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `7,275` passed, `37` skipped, `0` failed. `Web.WellKnown` `360`/`1` skipped (the Node end-to-end `watch()` fact ran), `Web.Admin` `30`, `Web.OpenApi` `23`/`2` skipped | `watch()` store in `/_koan/client.mjs` + `.d.ts` types, read-only entities get no `mutateOptimistic`; recipe `connect-spa-frontends.md` (30 recipes); Studio Typed Client panel gains the `.d.ts` download, Vite proxy and `watch()` bindings. `100` packages, `60` claims, `0` repair / `0` review |
| **T6.5** | Principal Review fixes for T6/T4: `watch()` refresh/reconnect coherence, ReleasePlanner outcomes trigger | `done` | `WEB-0095` (amendment) | `9eb3a0476` | Ratchet `-CoreOnly -FullDocs` 9/9: `83` suites, `7,283` passed, `37` skipped, `0` failed. `Web.WellKnown` `361`/`1` skipped, `Koan.Packaging.Tests` `71`/`71`, `Web.Admin` `37` | Two Node reverts turned the new fact red (no delta replay; no reconnect refresh) |
| **T7** | "60-Second Showstopper" Paradigm-Agnostic & Agent-Native Showcase | `done` | `DATA-0183`, `WEB-0095` | this commit | Ratchet `-CoreOnly -FullDocs` 9/9: `85` suites, `7,289` passed, `37` skipped, `0` failed. `Koan.Samples.ParadigmShift.Tests` golden path `1`/`1` (2-3 s); `aot-verify.ps1` (Sqlite, win-x64) GREEN, 27 MB | `samples/journeys/ParadigmShift` graduated (14 sample roots). NativeAOT boot fix in `TablesAtBoot`. **Epic `koan-v2-1` done** |

---

## Per-Track Verification Checklist (Must Pass Before Committing Any Track)

Every Track commit MUST satisfy all 7 checks sequentially:

1. `dotnet build Koan.sln -p:NuGetAudit=false` → `0 Warning(s)`, `0 Error(s)`
2. Targeted new/modified test suites pass (`dotnet test <csproj> --no-build`)
3. `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md` → `0 repair, 0 review`
4. `dotnet run --project tools/Koan.Packaging -- product-surface --check` → exit `0`
5. `Get-ChildItem -Path samples -Recurse -Directory -Filter ".koan" -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force`
6. `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` → **9/9 legs PASS**
7. `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure` & `git diff --check` → exit `0`

---

## Epic Certification (2026-12-01)

The `koan-v2-1` Epic is **done**. Tracks `T1`, `T2`, `T2.5`, `T3` (`T3a` + `T3b`), `T4`, `T5`, `T6`, `T6.5` and `T7` are committed atomically on `arch/greenfield-v2`, plus the T1 follow-up `7c3ac126a`, and nothing has been pushed.
- **Final gate (T7):** build `0` warnings / `0` errors; `green-ratchet.ps1 -CoreOnly -FullDocs` `9/9` (`85` suites, `7,289` passed, `37` skipped, `0` failed); `quality` `100` packages, `0` repair / `0` review; `product-surface --check` and `outcomes --check` current; `skills-verify.ps1 -Structure` PASS.
- **NativeAOT:** `aot-verify.ps1` (Sqlite cell, win-x64) GREEN after the T7 boot fix. It had been RED since `T3a` added a value-type-key entity to the fixture.
- **Not certified here:** the Docker container lanes (Postgres, Cockroach, MySql, SqlServer, Firebird, Mongo, CrossProvider cutover, AWS Emulator), the non-Sqlite AOT cells, and live AI providers beyond the dated T2/T2.5 receipts.
- **Open items handed to Principal Release Review:** the T5 "Found, not fixed" list, the T7 latent NativeAOT list, and the Frontier dogfood intake recorded under T5 and T7.

## Audit Log (Appended by Track Coordinators)

- **2026-12-01 (Stabilization Wave S-B + Principal Polish S-C):** Completed the remaining `v2.1` stabilization packages (`WP-S3`, `WP-S4`, `WP-S5`, `WP-S6`) and Principal polish (`S-C`).
  - **`WP-S3` (Web, MCP, Cache, Analytics, AI + Transition CAS):**
    - Eliminated all 12 Web/MCP/Cache/Analytics/AI `TKey` runtime generic closes plus `SentEmptyCollectionBinderProvider`.
    - Implemented HTTP/MCP `Transition` CAS via `ReplaceIf` on `Id`, `State`, and `Version` (`409` `transition` without `If-Match`, `412` `concurrency` on stale `If-Match` including `BeforeUpsert` prior-read races, and `501` refusal when a scoped route offers neither CAS nor held transactions).
    - Added the outermost per-request `AppHost.PushScope` middleware (`WEB-0096`), `Ai.Chat` `VendorOptions` forwarding (`#9a`), and unconditional `watch()` `pendingDeltas` reset.
  - **`WP-S4` + `S-C` (Provider Safety, Contention, and NativeAOT Floor):**
    - `SqliteDdlExecutor.AddColumn` runs `Exclusively` (`SqliteConcurrentAddColumnSpec`); SQLite `StartsWith` lowers to a sargable range (`#19`, `SqlitePrefixRangeSpec`); SQLite read-only / `External` brownfield posture skips WAL header rewrites and sidecar creation (`#35`, `SqliteReadOnlyBrownfieldPostureSpec`).
    - `DuckDbDdlExecutor` uses `IF NOT EXISTS` and lexer-aware index SQL canonicalization (`WP-S6`, `DuckDbIndexIdempotencyOnRebootSpec` — zero index rebuilds on second boot across all 6 index shapes).
    - `MongoEntityPlan.ToBson` round-trips custom `JsonConverter` types (attribute and `Options.Converters`, `#12`); `SSH.NET` transitive pin (`#2`); named-source `[Embed(Async = true)]` (`#6`); `JsonPersistenceSafetySpec` race removal; 4-replica `KoanWebTestHost` HTTP transition and outbox job enqueue contention (`MultiNodeContention`).
    - Fixed `IConfiguredEntity` compile-time registration precedence in `RegistryManifestLoader` and expanded the `AotRelational` floor (`Entity<Guid>`, relationships, TTL, soft-delete, preflight, and HTTP CRUD + state transitions).
  - **`WP-S5` + `S-C` (Gates, Ratification, and Documentation Alignment):**
    - Updated `scripts/aot-lint.ps1` allowlist and ratified the 7 non-Entity open-generic `v2.2` hazards (`ARCH-0150`), enabled fast `Koan.Packaging.Tests` in `scripts/green-ratchet.ps1 -CoreOnly` (excluding `[Trait("Category", "PackagingBuild")]`), wired the `pr-gate.yml` `aot-floor` job, recorded the `git worktree` rule in `MEMORY.md`, and completed doc alignments (`#1`, `#10`, `#16`, `#34`, `performance-and-scale.md`).
- **2026-12-01 (Stabilization Wave S-A: `WP-S1` + `WP-S2`):** Executed the Principal rulings (`koan_v2_1_principal_release_rulings.md`, Decisions A–C and E, plus dogfood #3/#5/#6/#20/#23) in one commit. Rulings 1–8 on the session's local decisions were all ratified.
  - **ADRs (`status: current`):**
    - `ARCH-0150`: NativeAOT value-key dispatch and the scheduled AOT floor.
    - `DATA-0184`: atomic transitions with clone isolation, fenced outbox settle, effectively-once outbox jobs, the DDL concurrency rule and post-horizon hooks.
    - `WEB-0096`: per-request `AppHost` scope.
  - **WP-S1:**
    - `RegistrySourceGenerator` emits `AssemblyMetadata("KoanModuleIdentity", <resolved id>)` when the compilation does not already carry it; test projects are skipped (#3).
    - The enum JSON converter is non-generic, and additive collections no longer close generics over value types (Decision A).
    - `LinqFilterCompiler` lowers `string.CompareOrdinal`, ordinal `string.Compare` and `CompareTo` against `0`, in either operand order, to range filters (#20).
  - **WP-S2:**
    - **Decision A:** every Data.Core reflective generic over a key or value type now dispatches through the generated `EntityOperations<TEntity,TKey>`:
      - the internal `IEntityKeyErasedOperations` and `IEntityVariantRepositoryFactory<TKey>`;
      - public `[EditorBrowsable(Never)]` key-erased members on `EntityShape` for the S-B consumers: `ParseKeyBoxed`, `GetRepositoryUntyped`, `SupportsConditionalReplace`, `Hold`, and `Accept` with `IEntityKeyVisitor`.
      
      `EntityShape`'s reflective fallback constructor is refused with a corrective `NotSupportedException` when dynamic code is unavailable. `DataAxisPreflight` counts a missing-code failure as a leak, and `TtlPurgeService` stops a missing-code entity after one Error. `ReflectiveGenericGuardSpec` allowlists the remaining reference-type-only sites, and the no-op `TryDecorate(IDataRepository<,>)` registration was removed.
    - **Decision B / #5:** transitions prepare on a clone and copy back only after commit, so a refused or CAS-losing transition leaves the caller's instance untouched. In an uncommitted scope the caller's instance is recorded, so later edits commit. `JsonRepository` gains conditional replace.
    - **Decision C:** settlement sits outside the dispatch `try`, under `CancellationToken.None`, fenced on `(Id, Owner, Revision)`, and failure bookkeeping uses a fenced conditional replace, never an unconditional `Upsert`. Outbox-derived jobs append through the new `IJobLedger.AppendIfAbsent` (insert-if-absent on `DataJobLedger`, atomic in memory, forwarded by the routing ledger).
    - **#6:** the single-route horizon lease is released before post-commit hooks outside an uncommitted scope.
    - **#23:** `CanonMetadata` keeps its persisted members across a round trip, and `CanonEntity`'s private `State` setter no longer re-stamps `CanonizedAt` on load. That second root cause defeated `Move`'s `DeleteUnchanged`.
  - **[R] trials, each performed once and each RED:**
    1. Generator identity guard (`ModuleIdentityGeneratorSpec`, 3 failed).
    2. Ordinal lowering (`LinqFilterOrdinalCompareSpecs`, 6).
    3. Clone isolation (`TransitionCloneIsolationSpec`, 2).
    4. Unconditional outbox upsert (`FencedOutboxSettleSpec`, 1).
    5. Settle on the stopping token (1).
    6. Get-then-append jobs (`OutboxReplicaReplaySpec`, 1).
    7. `CanonEntity` `State` re-touch (`CanonEntityMoveSpec`, 1).
    8. Horizon lease held through hooks (`PostCommitLifecycleHorizonSpec`, 2).
    9. TTL missing-code catch (1).
    10. Preflight missing-code leak (1).
    11. Enum alias formatting (`KoanJsonValueTypeConverterSpec`, 1).
  - **Verification:**
    - Build `0` warnings / `0` errors. `Koan.Core.Tests` `372`, `Koan.Tests.Data.Core` `991`, `Koan.Jobs.Tests` `173` / `8` skipped, `Integration.Bootstrap.Pillars` `18`.
    - Recipe index and skill snapshots regenerated. `quality` `0` repair / `0` review; `product-surface --check` and `outcomes --check` current; snippets `8/8`.
    - `green-ratchet.ps1 -CoreOnly -FullDocs`: `9/9` (`85` suites, `7,341` passed, `37` skipped, `0` failed).
    - `aot-verify.ps1 -Connectors Sqlite` GREEN, 27.1 MB. `skills-verify.ps1 -Structure` PASS; `git diff --check` clean.
  - **Gatekeeper fixes:** missing `using Koan.Data.Core.Model;` in two new specs; a missing `[MatchKey]` on the Move spec's Canon entity, which broke Canon discovery for its whole test project.
  - **Recorded in `DATA-0184` as bounded, not closed:**
    - The Entity-verb transition's fallback on adapters with neither holds nor conditional writes is still unconditional (HTTP and MCP refuse, in S-B). Making it refuse is a v2.2 item.
    - A get-only mutable collection member is not isolated by the clone.
    - Two effectively-once holes for outbox jobs: a replay after retention purges the record, and a replay after the first dispatch coalesced onto a holder that has since left the queue.
    - Zero resurrection needs an outbox store with `IConditionalWriteRepository`.
  - **Intake noted:** Frontier dogfood #34 (Mongo drops the sub-millisecond ticks of a `DateTimeOffset`, SQLite keeps them) is scheduled with the Tier 2 items for v2.2.
- **2026-12-01 (T7):** Verified and closed Track `T7`, and with it the Epic.
  - **What shipped:** `samples/journeys/ParadigmShift` (graduated: linked from `samples/README.md`, standard `start.bat`, canonical `Program.cs` with bare `AddKoan()` and `await app.RunAsync()`, `koan.lock.json`, `README.md`, `SHOWSTOPPER.md`, `requests.http`). One unsealed `Order : Entity` and a one-line `OrdersController : EntityController<Order>` tell three acts:
    - **Act 1, adopt:** the Entity binds a legacy flat SQLite table. `legacy_orders` is seeded by a clearly labelled raw-SQL simulator of the old system. The binding uses `[Storage(Name, Layout = Columns)]`, `[Column]`, T3b `[Stored]` encodings (`Y`/`N`, `yyyyMMdd`, enum codes via `[StoredValue]`), `[Pii(Wire = Redact)]`, `Lifecycle.States` living in the legacy status column, and `[Mcp]`. `Order.Schema.Investigate()` reports native column bindings.
    - **Act 2, project:** REST, transitions (`200`, and `409` on an invalid one), wire redaction, OpenAPI 3.1, `/_koan/client.mjs` with `watch()`, the `/_koan` Studio, and MCP tools, all with no repository or DTO.
    - **Act 3, cut over:** `Koan.Data.Cutover` promotes the data to a `Next` source configured `Layout=Document`. The same REST, transitions and MCP tools keep working with zero domain or controller change, and the target file holds only `Id` and `Json`.
  - **Proof:** `Koan.Samples.ParadigmShift.Tests` runs all three acts from a cold start on empty temp files (the module seeds the legacy table before data core provisions), in 2-3 s of test time. Removing `[Pii(Wire = Redact)]` turned it red, with 4 emails leaked.
  - **Production fix (NativeAOT):** `TablesAtBoot.Make` called `MakeGenericMethod(root, key)` to reach `Ready<TEntity,TKey>`. Under NativeAOT a value-type key has no shared canonical code, so the published `AotRelational` binary exited 1 with "missing native code" on `LegacyItem : Entity<long>`, an entity `T3a` added, and `T3a` certified the fixture by a JIT smoke only.
    - Boot provisioning now goes through `EntityShape.For(root).EnsureRepositoryReadyUntyped(...)`. That reaches the internal `IEntityRepositoryReadiness`, implemented by the generated, statically instantiated `EntityOperations<TEntity,TKey>`.
    - `aot-verify.ps1` went from RED to GREEN; the binary is 27 MB.
  - **Deviations from the Epic text:**
    - No BM25/`[Searchable]` act: `[Searchable]` is refused on the Columns layout (`lexical-unsupported`), and adding it after cutover would be a code change.
    - `[Pii]`'s default wire policy is `Authorized`, so the sample declares `Wire = Redact`.
    - The Studio needs a signed-in user in Development. The sample references the Test auth connector, and the spec uses a test-only header scheme.
    - Cutover has no built-in HTTP surface, so the sample exposes the package's own `Plan`/`Run` through a small Development-gated controller.
    - The domain is about 50 lines, not 150.
  - **Latent NativeAOT defects found by review, not fixed (the same `MakeGenericMethod` over a value-type key, none exercised by the AOT fixture):**
    - `DataAxisPreflight` (the Production read-scope leak check; the failure is swallowed, so the check passes silently).
    - Variant repositories and root scope diagnostics in `DataService`.
    - `TtlPurgeService` (failure logged at Debug).
    - Restrict/Cascade/SetNull child operations in `EntityInterceptorPipeline.Mutations`.
    - Relationship child loading (`EntityShape`, `RelationshipGraphLoader`).
    - `LexicalRoutes` health probe; the `DataAxis.Explain` diagnostic.
    - `EntityShape<TEntity>`'s fallback constructor, for entities the generator did not process.
    - Each needs the same treatment: route through the generated `EntityOperations<TEntity,TKey>`. The AOT fixture should also gain a value-key variant, TTL, child edge and read scope so the floor cell can catch them.
  - **Dogfood intake from Frontier Chapter 2 (not actioned):**
    - #23 (bug): `Data.Move` never deletes the source row of a `CanonEntity`, because `CanonMetadata.CanonizedAt` has a private setter, is re-stamped on every read, and so defeats `DeleteUnchanged`'s fingerprint comparison.
    - #24 nested partitions.
    - #26 one rule for `""` partitions across verbs.
    - #27 bind `Koan:Jobs`, and honour `BackgroundServices:Enabled`.
    - #29 report the elected AI provider per capability (InMemoryAi outranks ONNX).
    - #30 the embedding worker flag bypasses the job coordinator.
  - **Verification:**
    - Build `0` warnings / `0` errors (twice: before and after the AOT fix).
    - Golden path `1`/`1`.
    - `aot-verify.ps1` GREEN.
    - `quality` `0` repair / `0` review; `product-surface --check` and `outcomes --check` current; `lint-capability-snippets.ps1 -Clean` `8/8`.
    - `green-ratchet.ps1 -CoreOnly -FullDocs` `9/9`: `85` suites, `7,289` passed, `37` skipped, `0` failed. The run after the AOT fix was identical.
    - `skills-verify.ps1 -Structure` PASS; `git diff --check` clean.
- **2026-12-01 (T5):** Verified and closed Track `T5`.
  - **Benchmarks:** `benchmarks/Koan.Benchmarks` (`IsPackable=false`, outside the package inventory) is a deterministic stopwatch harness. BenchmarkDotNet is not centrally managed and there is no offline package cache, so no package was added.
    - Four scenario groups: HTTP pipeline (raw minimal API + ADO.NET vs `EntityController<T>` with `[Pii]` and ETag), query projection (Document vs Columns, `Select` vs full hydration), search (FTS5 BM25 vs portable `Bm25Scorer`, InMemory vector k-NN at 1,536 dims vs a `TensorPrimitives` baseline), and startup (JIT cold start; NativeAOT in `-Full` only).
    - Every case is gated on a correctness check before timing: same ids, same page size, elected search tier from runtime facts, k-NN top-10 identical to the baseline, readiness marker before the clock stops.
    - `scripts/run-benchmarks.ps1 -Smoke`: 12.4 s of measurement, 25.9 s wall, all cases measured. The numbers are published as measured, including that Document-layout `Select` is not faster than full hydration on SQLite in this run.
  - **Contention suite:** `tests/Suites/Integration/Concurrency/Koan.Tests.MultiNodeContention` (in `Koan.sln` and the CoreOnly lane).
    - (a) 4 hosts cold-start together against one empty WAL file.
    - (b) Outbox lease-CAS: 200 committed plus 100 sweeper-only entries across 4 sweeping replicas are dispatched exactly once and drain to zero. A crashed replica's live lease is left alone (negative control) and recovered exactly once after expiry.
    - (c) 20 concurrent `POST /{id}/approve` give exactly one `200` and nineteen `409`.
  - **Production fix:** `SqliteDdlExecutor.CreateIndex`/`CreateLexicalIndex` inspected `sqlite_master` and then issued a bare `CREATE INDEX` outside any transaction, so two replicas sharing a file could both see the index absent and the second failed with "already exists". The inspect-and-create now runs inside `BEGIN IMMEDIATE` (`Exclusively`), or the ambient atomic unit's transaction.
    - The cold-start spec passed 5/5 with the fix bypassed, because timing rarely lands in the window. The deterministic proof is `SqliteConcurrentIndexProvisioningSpec`: a second connection holds the write lock and creates the index on a lazily provisioned partition table while Koan waits. It is green with the fix and red 2/2 without it, with SQLite's exact "already exists" error.
  - **Included from the Frontier Chapter 1 dogfood session** (finished and verified there, Lifecycle filter `44/44`; re-verified here by this ratchet): `EntityStateTransitionExecutor` restores the caller's instance state when a guard refuses a transition, plus one assertion in `EntityStateMachineSpec`.
  - **Verification:**
    - `dotnet build Koan.sln -p:NuGetAudit=false`: `0` warnings, `0` errors.
    - `MultiNodeContention` 3 consecutive runs `4`/`4`.
    - `quality`: `100` packages, `0` repair, `0` review. `product-surface --check` and `outcomes --check` current.
    - `green-ratchet.ps1 -CoreOnly -FullDocs`: `9/9` (`84` suites, `7,288` passed, `37` skipped, `0` failed).
    - `docs-lint -ValidateToc` `0` errors; public-docs gate PASS; `skills-verify.ps1 -Structure` PASS.
  - **Scope narrowed against the Epic text:**
    - Spec (b) proves the outbox dispatch mechanism, not end-to-end `.Emits(...)`/`.Enqueue<TJob>(...)` exactly-once job execution.
    - Spec (c) is a single-host race on SQLite. In-process multi-host HTTP races are not testable today, because `AppHost` has one process-wide root on the TestServer path.
    - AOT cold start and footprint are measured only by `-Full`.
  - **Found, not fixed (recorded in `performance-and-scale.md` Known limits):**
    - `EntityEndpointService.Transition` reads, checks and then upserts without a compare-and-set on adapters without held transactions (InMemory, Json and others), so concurrent HTTP transitions there can both succeed. Entity-side `TransitionById` uses `ReplaceIf`.
    - `KoanOutboxProcessor` deletes a dispatched entry with the sweeper's stopping token and upserts unconditionally on failure, so delivery is at-least-once across a shutdown that lands right after dispatch.
    - `SqliteDdlExecutor.AddColumn` keeps a check-then-act shape for warm schema evolution across replicas.
    - A refused or CAS-losing transition can leave mutate/stamp effects on the caller's in-memory instance (dogfood #5).
  - **Dogfood intake from Frontier Chapter 1 (not actioned in v2.1; full repros in that repository's `DOGFOOD-LOG.md`):**
    - #3 generator vs manifest module identity mismatch for source consumers.
    - #6 `[Embed(Async=true)]` on a named non-default source expands an active mutation horizon.
    - #12 `MongoEntityPlan.ToBson` ignores a type-level `[JsonConverter]` on collection types.
    - #13 `FieldPathResolver` cannot address metabag/dictionary keys, and `Filter.On` has no string overload.
    - #19 SQLite `StartsWith` compiles to `substr(...) = p` rather than an indexable range.
    - #20 `LinqFilterCompiler` does not lower `string.CompareOrdinal`/`CompareTo`.
    - #4 and #21 external source-consumer recipe (activation targets, `dotnet sln add` pulls references).
    - #2 SSH.NET advisory reaches ProjectReference consumers of `Koan.Testing.Containers`.
    - #7 docs promise `Version="2.*"` before 2.x is on nuget.org.
    - #8 no `IAiPipeline` decorator seam.
    - #9/#18 effort/think/sampling rules belong to the connectors.
    - #10 and #1 doc drift (Canon `OnIntake`, AI-0046 `RunDurable`, missing `using` in let-an-agent-use-my-app, WEB-0094 import names).
    - #16 `AGENTS.md` facts endpoint in Production.
    - #17 `[Version]` blind upsert from a fresh instance.
- **2026-12-01 (T6.5):** Resolved the Batch 2 Principal Review items. Recorded as a dated amendment in `WEB-0095`.
  - **`watch()` (generated `/_koan/client.mjs`):**
    - SSE `upserted`/`deleted` deltas that arrive during an in-flight `refresh()` are buffered and replayed in order onto its list result, so an overlapping `GET` never wipes a newer upsert or resurrects a delete.
    - An `open` that follows an `error` (the browser reconnected to `SseHub`, which keeps no replay buffer) triggers `refresh()`; the initial `open` does not.
    - A superseded or post-`close()` refresh failure resolves silently, without `error` and without `params.onError`.
    - `mutateOptimistic` rejects on a closed store without calling `apply`/`action` and publishes nothing after `close()`. On success while connected it clears a prior `error`. On rejection it restores the pre-mutation items with the deltas received meanwhile replayed (review finding: the T6 identity check dropped the rollback whenever any delta arrived). A refresh published during the action wins, and an overlapping mutation's failure refreshes instead.
    - `subscribe()` notifies before it activates, and a store closed by that first notification never activates.
  - **Docs:** the recipe and the Studio now agree on `close()`: unsubscribing is the cleanup in every binding, and `close()` discards a store for good. The Studio's Svelte `onDestroy`/Vue `onScopeDispose` `close()` lines were removed.
  - **ReleasePlanner:** `EvaluateDirectChange` normalizes `\` to `/`.
  - **Proof:**
    - `LiveTypedWebClientSpec.Generated_watch_store_survives_refresh_races_reconnects_and_strict_mode_when_executed_in_node` runs the real generated client in Node. It covers delta survival across `refresh()`, reconnect resync, `mutateOptimistic` error clearing and `close()`, the Strict Mode `subscribe -> unsubscribe -> subscribe` sequence during an in-flight fetch, rollback over a concurrent delta, and listener-before-activate.
    - Removing the delta replay, or the reconnect refresh, each turned it red under `dotnet test`.
    - `ReleasePlannerTests` proves a `docs/reference/outcomes.json`-only diff publishes `Sylin.Koan.Web.Admin` (`source-changed`) and nothing else, and that a `\`-separated path is normalized.
  - **Verification:** build `0` warnings / `0` errors; `Web.WellKnown` `361` / `1` skipped, `Koan.Packaging.Tests` `71`/`71`, `Web.Admin` `37`; regenerated recipe index, skill snapshots and outcomes; `quality` `0` repair / `0` review; `product-surface --check` and `outcomes --check` current; `green-ratchet.ps1 -CoreOnly -FullDocs` `9/9` (`83` suites, `7,283` passed, `37` skipped, `0` failed); `skills-verify.ps1 -Structure` PASS.
  - **Contract change:** an explicit `await store.refresh()` that is superseded by a newer refresh now resolves instead of rejecting.
- **2026-12-01 (T4):** Verified and closed Track `T4`.
  - **What shipped:**
    - `dotnet run --project tools/Koan.Packaging -- outcomes [--output docs/reference/outcomes.json] [--check]` (`OutcomeManifestCompiler`, `RecipeFrontmatterParser`) parses every recipe's frontmatter.
    - It checks every `Sylin.Koan.*` ingredient against the evaluated package inventory, projects the `product/claims.json` claims that cite each package, groups recipes through the new input `product/outcome-intents.json`, and requires the capability map's Outcome Quick-Router to link every recipe exactly once.
    - It emits a deterministic `docs/reference/outcomes.json`: intents with a Recommended Default Stack and Additional Supported Engines, and recipes with ingredients, combine rule, claims and install lines. `--check` compares ignoring line endings (the repo has `core.autocrlf=true` and no `.gitattributes`).
    - `Koan.Web.Admin` embeds that file (a pack-time error if it is missing) and serves `GET /_koan/studio/capabilities` behind the existing Studio gate. The response lists composed modules, each recipe as `active`/`partial`/`available`, the missing install lines and an agent prompt; it carries no configuration values.
    - The Studio gains an accessible **Capabilities & Needs** tab (`<search>` filter, copy buttons).
    - `capability-map.md` opens with the Outcome Quick-Router. `README.md`, `docs/index.md`, the new `docs/getting-started/overview.md` (added to `docs/toc.yml`) and `.agents/skills/koan/SKILL.md` route a stated need through recipes, the Quick-Router and `outcomes.json`.
    - The PR gate runs `outcomes --check`. `ReleasePlanner` releases `Sylin.Koan.Web.Admin` when `docs/reference/outcomes.json` changes, because the package embeds it.
  - **Verification:**
    - `dotnet build Koan.sln -p:NuGetAudit=false`: `0` warnings, `0` errors.
    - Suites: `Web.Admin` `37` passed; `Koan.Packaging.Tests` 16 new outcome tests pass.
    - `outcomes --check` current. A deliberately broken ingredient id was rejected with a named error.
    - `build-recipe-index.ps1` (30 recipes) and `update-agent-skills.ps1` regenerated.
    - `quality`: `0` repair, `0` review. `product-surface --check` current. `lint-capability-snippets.ps1 -Clean` `8/8`. `docs-lint.ps1 -ValidateToc`: `0` errors, and no warning on any T4 file.
    - `green-ratchet.ps1 -CoreOnly -FullDocs`: `9/9` PASS (`83` suites, `7,282` passed, `37` skipped, `0` failed). `skills-verify.ps1 -Structure` PASS. `git diff --check` clean.
  - **Recipe data correction:** a comma in an ingredient's packages field means "any one of", as the `user's choice` rows use it. Thirteen ingredient lines used commas for packages that are needed together, so they now use the existing `A+B` form:
    - `accept-and-serve-files`, `adopt-and-migrate-legacy-databases` (two lines), `isolate-tenants`, `know-it-works`, `let-people-sign-in`, `photo-pipeline` (four lines), `poc-an-idea` (two lines) and `serve-a-web-frontend`.
    - The Quick-Router stack columns were then regenerated from `outcomes.json`.
  - **Deviations for review:**
    - The Epic names 8 intents; there are 9. `Operate, Observe & Ship` holds `know-it-works`, `harden-for-production` and `ship-a-single-binary`, rather than forcing them into a wrong group.
    - The manifest maps need → recipe → packages → claims → install lines. It carries no "required config keys" or "verification command" fields, because recipe frontmatter does not declare them and scraping the prose would not be machine-verified.
    - The Studio's composed modules come from the public `IProvenanceRegistry` plus `KoanApplicationReferenceManifest`. The code that writes `koan.lock.json` (`KoanCompositionSnapshot`) is internal to Koan.Core. A public read-only list of composed module identities in Koan.Core would make the match exact.
    - A recipe's free-text "any Koan Data connector" ingredient counts as satisfied when any `Koan.Data.Connector.*` module is composed.
    - Install lines are omitted for an alternative ingredient already satisfied by another composed package.
    - The Quick-Router stack columns are generated content placed by hand: `outcomes --check` verifies the recipe links, not the stack cells.
  - **Found, not changed (outside T4):**
    - `Koan.Packaging.Tests` `ConnectorTelemetryPolicyTests.Connector_startup_configuration_discovery_and_health_sources_use_the_safe_Koan_log_boundary` fails on a direct `ILogger` call in `src/Connectors/Storage/S3/Discovery/S3EmulatorDiscoveryConfigurator.cs`. That file dates from T1 (`33196e590`). `-CoreOnly` excludes `Koan.Packaging.Tests`, so no ratchet since T1 has run it. **Resolved after T4** in a follow-up commit: the configurator now logs through `KoanLog.BootInfo` with `S3StorageConstants.Logging.Discovery`; `Koan.Packaging.Tests` `69`/`69` and the S3 hermetic suite `117`/`117` pass.
    - The first T4 ratchet run went red once on `JsonPersistenceSafetySpec.Pure_scope_diagnostics_do_not_create_the_store_directory`. That spec asserts a directory a background health probe creates, which races under parallel load. It passed 3/3 alone, and the rerun ratchet was 9/9.
- **2026-12-01 (T6):** Verified and closed Track `T6` (`WEB-0095`, `status: current`). Every listable entity client in the generated `/_koan/client.mjs` gains `watch(params?)`, a zero-dependency store `{ subscribe, getSnapshot, refresh, close }`, plus `mutateOptimistic` only when the entity is writable (T3a read-only gating decides). `subscribe` calls the listener synchronously and returns an unsubscribe (Svelte `$store` contract); `getSnapshot` returns one frozen `{ items, loading, error, connected }` reference until state changes (`useSyncExternalStore`). Activation is lazy: the first subscriber fetches and opens the `[StreamChanges]` SSE stream when one exists, the last unsubscribe closes it, and without SSE the store keeps the initial fetch plus `refresh()`. Only the latest `refresh()` publishes; an optimistic rollback restores the pre-mutation items only when nothing newer replaced them. `/_koan/client.d.ts` exports `KoanWatchSnapshot<T>`, `KoanWatchStore<T>` and `KoanWritableWatchStore<T>`. `live()` and every existing member are unchanged.
  - **Verification:** `dotnet build Koan.sln -p:NuGetAudit=false` (`0` warnings, `0` errors); `Web.WellKnown` `360` passed / `1` skipped (unrelated Unix-only key-ring fact), `Web.Admin` `30`, `Web.OpenApi` `23` / `2` skipped; `build-recipe-index.ps1` (30 recipes) and `update-agent-skills.ps1` regenerated; `Koan.Packaging quality` (`0` repair, `0` review); `product-surface --check` current; `lint-capability-snippets.ps1 -Clean` `8/8`; `green-ratchet.ps1 -CoreOnly -FullDocs` `9/9` PASS (`83` suites, `7,275` passed, `37` skipped, `0` failed); `skills-verify.ps1 -Structure` PASS; `git diff --check` clean.
  - **Proof:** `LiveTypedWebClientSpec` asserts the `.mjs`/`.d.ts` emission (writable entities get `KoanWritableWatchStore<`, a read-only entity gets `KoanWatchStore<`) and runs the real generated `client.mjs` in Node against a fake `fetch` and `EventSource`. That run checks laziness, the synchronous first notification, snapshot reference stability and freezing, SSE merge, detached methods, last-unsubscribe close and resubscribe, `close()`, and optimistic rollback. Two reverts turned it red: `getSnapshot` returning a fresh object, and attaching `mutateOptimistic` to read-only entities. The fact skips only when `node` is not on `PATH`. `StudioClientSdkSnippetSpec` proves the served Studio carries the `.d.ts` download and the Vite proxy.
  - **Deviations for review:** the Batch 2 prompt's React binding (`useEffect(() => () => store.close(), [store])`) was dropped from the recipe and the Studio, because React Strict Mode's development remount would close the store permanently; unsubscribing is the cleanup. (T6.5: the recipe and the Studio now agree on this for every binding: Svelte's `$store` auto-subscription and Vue's `onScopeDispose(store.subscribe(...))` unsubscribe on teardown, and `close()` is reserved for discarding a store for good. The Studio's earlier Svelte `onDestroy`/Vue `onScopeDispose` `close()` lines were removed.) After a successful `mutateOptimistic` without a live stream, a failed follow-up `refresh()` is published on `snapshot.error` instead of rejecting the already-successful mutation. The Track text names `Koan.Web.OpenApi.Tests` for `LiveTypedWebClientSpec`; the spec lives in `Koan.Web.WellKnown.Tests` and was extended there. A listed item carries no `$etag` (the client tags only the response root), so the recipe says concurrency comes from `get()`/`{ ifMatch }`, not from `watch()` items.
- **2026-12-01 (T3b):** Verified and closed Track `T3b` (`DATA-0183`), and with it `T3`. Shipped: `[Stored(...)]` declared encodings (bool token pairs, `Format`, `Epoch`, enum `Name`/`Number`/`Code` with `[StoredValue]`, `Null`, `Trim`, `Zone`, `Fallback`, custom `Codec` with `CodecPreservesOrder`) in `Mapping/RelationalStoredCodecs.cs`; the automatic `bool-integer`/`enum-integer` codecs raise the internal `StoredValueDecodeException` (constant message); the 03b N wrap turns decode failures into `StoredValueException`, whose message names row key and column and never the value (the value lives only in `StoredValue`, truncated to 64 characters with control characters escaped; inner is a fresh `MappingValueException` with no chain); `[RowConverter<T>]` / `EntityRowConverter<T>` / `IRowConverterColumns` bind through R18 and the row-transform seam (`RelationalRowTransform`, `IRelationalRowWriter`, the internal `RelationalPlanGuard` overload, `RefuseField` giving F6); the B22/B24 correction suffixes; report additions (`stored-not-applicable`, `converter-not-applicable`, `Converted`); the `koan.data.storage.converter` fact.
  - **Verification:** `dotnet build Koan.sln -p:NuGetAudit=false` (`0` warnings, `0` errors); owner/consumer suites `Data.Core` `957`, `Relational` `384`, `Sqlite` `316`, `DuckDb` `75`, `Web.AdapterSurface.Sqlite` `118`, `Mcp.Verbs` `196`, all passing; `build-recipe-index.ps1` and `update-agent-skills.ps1` regenerated; `Koan.Packaging quality` (`100` packages, `0` repair, `0` review); `product-surface --check` current (`60` claims); `lint-capability-snippets.ps1 -Clean` `8/8`; `green-ratchet.ps1 -CoreOnly -FullDocs` `9/9` PASS (`83` suites, `7,272` passed, `37` skipped, `0` failed); `skills-verify.ps1 -Structure` PASS; `git diff --check` clean.
  - **[R] reverts (07 law 3), each performed once and each turned its spec red:** treat every format as order-preserving (`RelationalStoredEncodingSpec`, 11 failed); let the guard overload skip every id (`RelationalRowConverterBindingSpec`, 1 failed); drop the 03b N wrap, ignore `Fallback`, keep the original inner chain (`SqliteStoredEncodingsSpec`, 1 failed each); interpolate the value into `StoredValueException.Message` (`SqliteStoredEncodingsSpec` 1, `StoredValueRedactionHttpSpec` 3, `StoredValueRedactionMcpSpec` 1, `DuckDbStoredEncodingsSpec` 1 failed); fall through `RefuseField` (`SqliteRowConverterSpec`, 1 failed).
  - **Review fixes before the gate (adversarial review of the T3b diff):** the epoch decode boxed a `DateTimeOffset` for a `DateTime` property; the custom codec is created through the annotated type's parameterless constructor instead of `Activator.CreateInstance(Type)`; the converter cast check runs at the generic owner (`RelationalColumnsRequest.AcceptsConverter = converter is EntityRowConverter<TEntity>`) rather than by reflection in the non-generic binder; the `Null` token is converted to the inner codec's physical type, and a `Null` wrapper is never aggregable; Columns Min/Max decode through the binding's codec, and a failure becomes a redacted `StoredValueException`; a converter `Read` failure and an undecodable identity are redacted the same way (the row key reads `(unreadable key)` when the key itself is the failing column).
  - **Deviation for review:** for `timespan-unit-ambiguous` the B22 suffix is "or declare [Stored(Codec = typeof(...))] on {P}." rather than the contract's `Epoch` suffix, because `Epoch` applies only to `DateTime`/`DateTimeOffset` (03a section 8) and suggesting it for a `TimeSpan` would point at a refusal. `temporal-integer-ambiguous` carries the `Epoch` suffix as written. The contract (04 section 5) was not edited.
  - **What CoreOnly does not certify:** Postgres and SqlServer stored encodings (`PostgresStoredEncodingsSpec`, `SqlServerStoredEncodingsSpec`, container lanes only), the T3a container lanes, cross-provider cutover, NativeAOT publish-and-run.
- **2026-12-01 (T3a):** Verified and closed Track `T3a` (`DATA-0183`: `[Storage(Layout, ReadOnly)]` overlays, `Columns` layout binding/execution, `[FrameworkEntity]` shielding, `TEntity.Schema.Investigate`, HTTP/OpenAPI/client/MCP read-only outward projections, Studio/MCP schema surfaces, and Columns-source cutover).
  - **Verification:** `dotnet build Koan.sln -p:NuGetAudit=false` (`0` warnings, `0` errors); `Koan.Packaging quality` (`100` packages, `0` repair, `0` review); `Koan.Packaging product-surface --check` (`60` claims, `100` packages, current); `lint-capability-snippets.ps1 -Clean` (`8/8` compilable capability blocks, including `data/brownfield-columns.md#0`); `green-ratchet.ps1 -CoreOnly -FullDocs` (`9/9` legs PASS, `83` projects, `7,138` passed, `37` skipped, `0` failed); `skills-verify.ps1 -Structure` PASS; `AotRelational` JIT smoke against SQLite `OK`.
  - **Gatekeeper fixes during verification:**
    - `DuckDbEntityPlan.Hydrate(DbDataReader)`: DuckDB.NET's `GetValue` returns a `DateTimeKind.Unspecified` `DateTime` for `TIMESTAMPTZ` (failing `MappingValueConversion.To`), while `DuckDBParameter` binds `DateTime` and `DateTimeOffset` natively; `DuckDbEntityPlan.Hydrate` now reads `TimestampTz` columns via `reader.GetFieldValue<DateTimeOffset>(i)` without guessing a zone on naive `TIMESTAMP` columns (`DuckDbDialect.ForeignValues` stays `Default`).
    - `ReadOnlyStorageFilter`: evaluates `EntityAuthorization.Decide` before returning `405` so entity-level `[Access(...)]` / `IAuthorize` `401`/`403` takes precedence over `405` before body binding.
    - `RelationalColumnsMapping.Probe`: fallback binds `Object:$` with `ProbeRootObjectCodec` so `[FrameworkEntity]` types holding dictionaries/collections (e.g. `KoanOutboxEntry`) compile cleanly during `Schema.Investigate` / cutover `Plan()`.
    - Test, manifest, and doc alignment: fixed missing `using`s (`Koan.Data.Core.Sorting`, `Koan.Core`, `Koan.Data.Core`), `DefaultDataRouteSnapshot.Source` check in `ColumnsToDocumentCrossProviderSpec`, SQLite `t_ambig` distinct folded column names, `ManagedFieldRegistry` registration inside `KoanCompositionScope`, `Managed` source pairing for `EnsureReady`/`RemoveAll(Fast)` in SQLite Columns specs, `McpHarnessFixtureBase.ConfigureAppConfiguration` for `Koan:Mcp:Operations:Schema`, `product/claims.json` DuckDB `Specs/Columns/` paths, and `using Koan.Data.Core;` in `brownfield-columns.md`.
  - **What CoreOnly certifies (`07-test-plan.md`):** the relational spine; SQLite and DuckDb Columns end to end; `F11` and the projection guard (orchestrator); the read-only policy at the pipeline and its HTTP, OpenAPI, `client.mjs`, `Koan-Access` and MCP projections; framework-entity shielding; investigation via SQLite (on a `Managed`+`ReadWrite` source, without readiness) and the Core fallback; the pure, variant-aware policy resolution; Studio and MCP gating; SQLite(`Columns`) to SQLite(`Document`) cutover.
  - **What CoreOnly does not certify (`07-test-plan.md`):** Postgres, Cockroach, MySql, SqlServer and Firebird Columns (including ruling Q1's projected column name, which only MySQL and SQL Server build); cross-provider cutover; NativeAOT publish-and-run (`aot-verify`).
- **2026-11-28 (Principal Setup):** Initialized `koan-v2-1` Epic (`T1`–`T7`), ledger, and orchestrator starter prompts on top of certified Wave 20 baseline `b3454e3ec`.
- **2026-11-29 (T3 rulings):** `DATA-0183` accepted. Rulings Q1-Q8 and nine implementation traps folded into the ADR and the contract; an audit against the source found ten problems, all resolved. Where a ruling did not match the tree the contract follows the tree and says so (for example: `CompileProjections` did not call `ColumnNameOf`; `UpdateInPlace` does not exist yet, so its guard lives in the new `ReplaceCore`; shielding framework entities needed a new `[FrameworkEntity]` mark). The Epic README's T3 text and its ApiCompat statement were corrected to match.
- **2026-11-29 (T2.5):** Resolved the six Principal Review findings on T1/T2.
  - `BinaryCacheSerializer` awaits the stream copy before the buffer is read or disposed.
  - `AiTransientRetryHandler` no longer retries a `429` whose body (at most 8 KiB, buffered and re-presented intact with its headers) classifies as `Forbidden`, `Unauthenticated` or `InvalidRequest`; `credit_balance_exhausted`, observed live from OpenAI, joined the `Forbidden` codes. Proven over the loopback wire server (one journaled request for `insufficient_quota` and GLM `1113`).
  - S3: bucket creation is shared work no single caller can cancel, and a failed attempt is evicted before its failure is rethrown; the provenance probe carries the configured keys and trust root so the facts cannot disagree with adoption; the Moss presign body is written with `Utf8JsonWriter`.
  - `HealthProbeIntervalSeconds <= 0` disables the health monitor, as its documentation says; members stay Unknown and routable.
  - Anthropic structured output uses native `output_config.format` (`json_schema`); the synthetic tool and forced `tool_choice` are deleted. Verified live.
  - `POST /ai/sources/select` answers `404` for an unregistered source and keeps `409` for a registered source that is not ready.
  - **Deviation for review:** the `404` Problem word is the repository's existing canonical `absent`, not the `not-found` the review named, to avoid a second spelling for one meaning.
  - **Seen in passing, not changed:** `S3DiagnosticHandler` logs the upstream error body at Warning on a failed S3 response; Anthropic's `anthropic-version` default is `2023-06-01` while current documentation shows a newer one that rejects `temperature`/`top_p`; an `AiShape<T>` with dictionary-typed members is now refused up front for Anthropic because the native format requires closed objects; there is no typed failure kind for a model refusal.
- **2026-11-29 (T3 design, no code):** Mapped the relational spine, produced three independent designs, two adversarial reviews and one synthesized contract ([t3-design/](t3-design/README.md)). Owner review then widened the track into storage overlays: `[Storage(Layout, ReadOnly)]` on any adapter, `[Column]` precedence in both layouts, declared value encodings, an entity row converter in the first commit, read-only projected to HTTP, OpenAPI and MCP, deletion of the unused `[ReadOnly]` attribute, and no automatic layout election. Recorded as `DATA-0183` with status `proposed`, including eight questions open for the evaluator. Nothing is implemented and the contract's work packages must be re-cut.
- **2026-11-28 (T2):** Hosted AI providers and the HTTP projection graduated on hermetic wire-protocol suites; GLM added; live harness run once. Decisions and deviations for Principal Review:
  - **T2 needed production code, not only tests.** No retry, `Retry-After` handling, or failure shape existed. `Koan.AI` now owns one transient retry handler (`429`, `503`, `529` only; `Koan:Ai:Retry`) and one typed failure (`AiProviderException : HttpRequestException`, so existing catches keep working). `Koan.AI.Web` maps it to a redacted Problem (`502` for an upstream credential failure, `429`/`503` with `Retry-After`, `400`).
  - **Epic wording corrected against the tree:** routes are `/ai/embeddings` and `/ai/chat/stream` (not `/ai/embed`); structured output is `Ai.Chat<T>` (no `Ai.Prompt<T>`); source targeting is `ChatOptions.Source` / `Ai.Scope` / `Koan:Providers:Ai`; Gemini uses `batchEmbedContents` and `responseJsonSchema`; Anthropic has no embeddings; `tests/Suites/AI/Connectors/` is new.
  - **GLM is provider id `glm` inside `Sylin.Koan.AI.Connector.OpenAI`** (no new package), through an internal wire dialect. It declares `json_object` only (the vendor documents no `json_schema`; a requested schema travels as a system instruction), and drops embeddings on `api.z.ai`.
  - **Live cells are opt-in twice** (`KOAN_AI_LIVE=1` and a key), so the ratchet never spends money on a machine that holds keys. `scripts/set-ai-live-keys.ps1` stores keys by masked prompt into the ignored `local/.env.ai`.
  - **Live findings (dated receipt, 2026-11-28):** Anthropic's default model `claude-sonnet-4-5` retires 2026-11-30, so the default moved to `claude-sonnet-4-6`; GLM embeddings have no live receipt (the account's catalog lists no embedding model, `1211`); OpenAI could not be verified live (account without credit). An account-side refusal is reported as `blocked`, neither pass nor failure. A recording run wrote 22 sanitized fixtures; a scan for the exact key values found none. Recorded fixtures are git-ignored pending review.
  - **Open for review:** streamed tool-call deltas are not surfaced by any hosted adapter (the tool loop is proven non-streaming); the SSE projection has no terminal or error frame, so a truncated stream is only visible as a broken transport; a `429` whose vendor code means exhausted balance is still retried up to `MaxAttempts` before failing; newer Anthropic models reject the forced `tool_choice` Koan's structured output uses; `POST /ai/sources/select` answers `409` for an unregistered source where `404` may be intended; `AiOptions.HealthProbeIntervalSeconds = 0` does not disable monitoring as its XML doc says; the GLM connector docs say the vendor documents no model-listing route, while `GET /models` answered `200` on both endpoints during key validation; GLM vendor codes (`1113`, `1302`, `1305`, `1316`, `1317`) were added to the shared classifier on the vendor's documentation, and only `1211` was observed live.
- **2026-11-28 (T1):** `Sylin.Koan.Storage.Connector.S3` graduated and `Sylin.Koan.Data.Connector.DynamoDb` seeded. Decisions and deviations for Principal Review:
  - **The Epic's "official AWS Emulator container image" does not exist.** AWS's user guide states no prebuilt image is published; `AwsEmulatorFixture` builds one from AWS's documented Dockerfile (first run downloads the AWS package). The emulator is HTTPS-only with a per-run certificate and per-run SigV4 keys, and S3 is path-style only.
  - **`docs/recipes/entity-files.md` does not exist.** The page is `docs/capabilities/state/entity-files.md`; that page, `docs/recipes/accept-and-serve-files.md`, `capability-map.md` and `docs/reference/storage/index.md` were corrected instead.
  - **Three pre-existing defects found and fixed by the new suites** (recorded in `STOR-0013`): the SDK's ranged read fails on AWS's `206` to a ranged `HEAD` (caught only by the emulator lane; the first hermetic oracle had been tuned to the client and passed); `BlobRef.Store(bytes)`, `MediaRef.Upload(bytes)` and `IStorageService.Create(key, bytes)` disposed their stream before a remote provider read it; directory-marker keys were listed as objects.
  - **Presign moved in-provider** (local SigV4; Moss stays as an optional branch). `AutoCreateBuckets` is off by default; `Delete` stats first so it can report absence.
  - **Shared AWS primitives are linked internal source** (`src/Connectors/Shared/Aws/`), not a new package.
  - **Two S3 test projects, not one with a trait:** the ratchet's Docker-free lane filters by project name, so `*.AwsEmulator.Tests` and `*DynamoDb*` joined the container pattern; DynamoDb's Docker-free specs live in `Koan.Data.Connector.Dynamo.Hermetic.Tests`.
  - **`public-docs-lint` rule narrowed:** the numbered-sample pattern false-matched the namespace segment in `Connector.S3.Tests`; a leading dot now excludes it.
  - **Open for review:** DynamoDb answers every query with a full `Scan` plus framework-side filtering (declared as such) and serializes its document with `System.Text.Json`, following the CouchDb exemplar's code rather than its `TECHNICAL.md`; `IConditionalDeleteRepository` is not implemented. `S3StorageProvider.PresignViaMoss` still uses `PostAsJsonAsync`. `Koan.Cache/Serialization/BinaryCacheSerializer.cs` calls `CopyToAsync` without awaiting it (seen in passing, not touched). The emulator proves AWS's API model, not Amazon S3's durability, consistency, throttling or IAM behavior.
