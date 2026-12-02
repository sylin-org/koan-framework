---
type: GUIDE
domain: framework
title: "Koan v2.1 Continuation Prompts (Post-T3a Handoff for Opus / Fable)"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: turnkey post-T3a continuation prompts for Opus, Fable, Sonnet, Codex, or Swarm orchestrators
---

# Post-`T3a` Continuation Prompts for Opus / Fable (`T3b` → `T7`)

## Current Certified Baseline

- **Branch:** `arch/greenfield-v2`
- **Completed & Certified Commits:**
  - `33196e590` — **T1:** S3 Graduation (`supported-extension`), SigV4 wire oracle + AWS Emulator, `DynamoDb` seed (`unassessed`).
  - `e00856c11` — **T2:** Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` wire suites, shared `Koan.AI.Resilience` retry & `AiProviderException`, live harness.
  - `8befbef3a` — **T2.5:** Principal Review fixes across `Koan.Cache`, `Koan.AI`, `Anthropic` native `output_config`, and `S3`.
  - `b943050ba` — **T3 Rulings:** Accepted `DATA-0183` and amended `docs/initiatives/koan-v2-1/t3-design/` (`01`–`09`).
  - `f69bece5f` — **T3a:** `[Storage(Layout, ReadOnly)]` overlays, `Columns` layout binding/execution across all 6 relational implementations, `[FrameworkEntity]` shielding, `TEntity.Schema.Investigate`, HTTP `405` / OpenAPI / `client.mjs` / `Koan-Access` / MCP read-only outward projections, Studio/MCP schema surfaces, `Columns`-source `Cutover`, and `adopt-and-migrate-legacy-databases.md` (`9/9` green-ratchet PASS, `83` suites, `7,138` passed, `0` failed).

Run the remaining work in **three context-safe Batches** below (`Batch 1: T3b`, `Batch 2: T6 + T4`, `Batch 3: T5 + T7`), starting a fresh session per Batch if context grows past ~60%.

## Mandatory Writer Preflight (Decision H, every Batch, Wave and Track)

Another agent session once edited this checkout while a gate ran, and its edits slipped into a commit (caught and backed out, 2026-12-01; Decision H of the v2.1 Principal Release Review, recorded in [`docs/MEMORY.md`](../../MEMORY.md)). Every orchestrator and worker applies these checks; they override any step below that says otherwise.

1. **One writing session per checkout.** When more than one agent session works `koan-framework` at the same time outside one coordinated wave, each session uses its own `git worktree add <path> <branch>`; never share a working tree across uncoordinated sessions.
2. **Clean before a Track starts.** Run `git status --porcelain` before starting any Track (or Wave). It must print nothing. If it prints anything, stop and report it; do not stash, reset, or commit someone else's work.
3. **Owned paths before every commit.** Before each `git commit`, run `git diff --cached --name-only` and compare every staged path against the Track's (or work package's) owned paths. Unstage anything outside them (`git restore --staged <path>`) and report it; never commit a file the Track does not own.
4. **Clean after a commit.** After the commit, `git status --short` must be empty again, or every remaining entry must be named as another work package's in-flight file.

---

## Batch 1 Prompt — Track `T3b` (`[Stored]` Encodings, Custom Codecs, Redacted `StoredValueException` & `EntityRowConverter`)

Paste into Opus / Fable:

```text
You are executing **Track T3b** of the Koan v2.1 Epic in `e:\repo\github\sylin-org\koan-framework`, building directly on certified commit `f69bece5f` (`T3a`).

### Mandatory Pre-Read (Read in full before planning or editing)
1. `CLAUDE.md` and `docs/MEMORY.md`
2. `docs/decisions/DATA-0183-storage-overlays-columns-layout-read-only-and-schema-investigation.md`
3. `docs/initiatives/koan-v2-1/PROGRESS.md`
4. The authoritative `T3b` implementation contract in `docs/initiatives/koan-v2-1/t3-design/`:
   - `08-work-packages.md` (Section `# T3b`: `T3b-1`, `T3b-2`, `T3b-3` — obey exact file ownership and checklists!)
   - `02-public-surface.md` (Section 3)
   - `03a-internal-seam-binding.md` (Sections 8 and 9)
   - `03b-internal-seam-branch-points.md` (Sections M and N)
   - `04-failures-and-facts.md` (Sections 1, 2, and 8 — especially the `StoredValueException` message redaction rule!)
   - `05-investigation.md` (Section 3)
   - `07-test-plan.md` (Section `T3b`)

### Strict Execution & Orchestration Rules
- **Order (`08-work-packages.md` `# T3b`):**
  1. Complete `T3b-1` (`src/Koan.Data.Abstractions/**`) first.
  2. Complete `T3b-2` (`src/Koan.Data.Relational/**`, `tests/Suites/Data/Relational/**`, and the converter fact in `DataService.cs` / `StorageFacts.cs`) and `T3b-3` (`Connector.Sqlite`, `Connector.DuckDb`, `Connector.Postgres`, `Connector.SqlServer` specs, `StoredValueRedactionHttpSpec`, `StoredValueRedactionMcpSpec`, and docs/claims updates) on strictly disjoint file sets.
- **NO `dotnet build` or `dotnet test` inside parallel worker agents.** Only the single serialized Gatekeeper runs builds, tests, regeneration scripts, and `green-ratchet.ps1` one command at a time (`-p:NuGetAudit=false`, never `--no-incremental`).
- **Laws:**
  - No `Async` suffix on new members; no `dynamic`, `MetadataToken`, `Expression.Compile`, reflection emit, or `MakeGenericType`.
  - Never add optional parameters to existing public methods/constructors (new overloads or `init` properties only).
  - One public top-level type per production `.cs` file; preserve BOM and line endings; escape literal `$` as `\$` in Markdown prose outside backticks.
  - `StoredValueException` MUST truncate/escape in its constructor and MUST NEVER interpolate `storedValue` into `.Message` (message carries row key and column only; raw value stays on `StoredValue` property; do not override `ToString()`).

### Serialized Gatekeeper Verification (Run Strictly One Command at a Time)
1. `dotnet build Koan.sln -p:NuGetAudit=false` -> `0 Warning(s), 0 Error(s)`
2. Run affected test suites sequentially with `--no-build`:
   - `Koan.Tests.Data.Core`
   - `Koan.Data.Relational.Tests`
   - `Koan.Data.Connector.Sqlite.Tests`
   - `Koan.Data.Connector.DuckDb.Tests`
   - `Koan.Web.AdapterSurface.Sqlite.Tests`
   - `Koan.Mcp.Verbs.Tests`
3. Regenerate indexes and verify surface/snippets sequentially:
   - `pwsh -NoProfile -File scripts/build-recipe-index.ps1`
   - `pwsh -NoProfile -File scripts/update-agent-skills.ps1`
   - `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md` (`0 repair, 0 review`)
   - `dotnet run --project tools/Koan.Packaging -- product-surface` and `-- product-surface --check`
   - `pwsh -NoProfile -File scripts/lint-capability-snippets.ps1 -Clean`
4. Clean `samples/**/.koan` and run the full 9-leg certification gate:
   `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs`
5. Run `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure` and `git diff --check`.
6. Update `docs/initiatives/koan-v2-1/PROGRESS.md` marking `T3` (`T3a` + `T3b`) `done`, then create one atomic commit:
   `feat(data): ship [Stored] encodings, custom codecs, redacted decode failures & EntityRowConverter (v2.1 T3b)`
   Do NOT `git push`. Stop and report commit SHA and test counts.
```

---

## Batch 2 Prompt — Track `T6` (Universal `.watch()` SPA Store) + Track `T4` (Outcome-First Discovery & Studio Catalog)

*(Note: `T6` runs before `T4` so `T4`'s `outcomes.json`, Studio catalog, and skill snapshot regeneration index all 30 recipes including `connect-spa-frontends.md` in one pass!)*

Paste into Opus / Fable after `T3b` is committed:

```text
You are executing **Track T6** followed by **Track T4** of the Koan v2.1 Epic in `e:\repo\github\sylin-org\koan-framework` (two separate atomic commits: `T6` first, then `T4`).

### Mandatory Pre-Read
1. `CLAUDE.md`, `docs/MEMORY.md`, `docs/initiatives/koan-v2-1/README.md` (Section 0 + Tracks `T6` and `T4`), and `docs/initiatives/koan-v2-1/PROGRESS.md`.
2. Inspect the real files before designing:
   - For `T6`: `src/Koan.Web/Client/KoanClientSurfaceBuilder.cs`, `src/Koan.Web/Controllers/KoanClientController.cs`, `tests/Suites/Web/Koan.Web.WellKnown.Tests/LiveTypedWebClientSpec.cs`, `docs/decisions/WEB-0094-live-typed-web-client-and-unified-koan-dev-studio.md`, and `docs/recipes/publish-api-contracts-and-clients.md`.
   - For `T4`: `tools/Koan.Packaging/`, `tests/Koan.Packaging.Tests/`, `src/Koan.Web.Admin/`, `tests/Suites/Web/Koan.Web.Admin.Tests/`, `docs/reference/capability-map.md`, `docs/recipes/index.md`, `.agents/skills/koan/SKILL.md`, `README.md`, and `docs/index.md`.
   - For any Studio HTML/CSS/JS UI edits in `Koan.Web.Admin`: read `C:\Users\Leo\.gemini\config\plugins\modern-web-guidance-plugin\skills\modern-web-guidance\SKILL.md` first if available, or preserve semantic accessible HTML (`<search>`, `aria-selected`/`aria-pressed`, keyboard navigation).

### Step 1 — Track `T6` (`feat(web): add universal watch() reactive store to /_koan/client.mjs & SPA frontend recipe (v2.1 T6)`)
1. **ADR `WEB-0095`:** Author `docs/decisions/WEB-0095-universal-reactive-watch-store-and-spa-client-ergonomics.md` with frontmatter `type: ARCHITECTURE`, `domain: web`, `status: current` (matching `WEB-0094`/`DATA-0183` so `docs-lint` passes with 0 warnings!), and register it in `docs/decisions/index.md` and `docs/decisions/toc.yml`.
2. **Universal Zero-Dependency `.watch(params?)` Store in `KoanClientSurfaceBuilder.cs`:**
   - Preserve 100% backward compatibility with existing `createKoanClient` methods (`list`, `get`, `create`, `update`, `save`, `patch`, `remove`, `search`, `transition`, `live`, etc.) and `T3a`'s read-only gating!
   - On entities supporting collection reads (and live SSE where `[StreamChanges]` is active, degrading gracefully to initial fetch + manual `refresh()` when SSE is absent), emit `watch(params?)` returning an immutable-snapshot store `{ subscribe(listener), getSnapshot(), refresh(), close() }` (plus `mutateOptimistic` only on writable entities — omit mutation helpers when `readOnly` is true!):
     - `getSnapshot()` returns `{ items, loading, error, connected }` (referentially stable object until state changes, as required by React 18/19 `useSyncExternalStore(store.subscribe, store.getSnapshot)`!).
     - `subscribe(listener)` invokes `listener(snapshot)` synchronously on subscription (or provides Svelte `$store`-compatible notification while keeping React `useSyncExternalStore` tear-free — note: in Svelte's store contract `subscribe(run)` calls `run(currentValue)` immediately and returns `unsubscribe()`; in React's `useSyncExternalStore(subscribe, getSnapshot)`, `subscribe(onStoreChange)` ignores arguments passed to `onStoreChange` and re-reads `getSnapshot()`, though calling `onStoreChange` synchronously *inside* `subscribe` causes unnecessary re-check in React unless guarded or via `{ subscribe, getSnapshot, [Symbol.observable] }` / separate `.subscribeValue` or clean standard pattern! Verify carefully that calling `listener(state)` on future changes works identically for React `useSyncExternalStore`, and document/provide the exact 1-line Svelte `$` / `fromStore` + Vue `shallowRef` bindings truthfully!).
   - Emit full TypeScript definitions (`KoanWatchSnapshot<T>`, `KoanWatchStore<T>`) in `/_koan/client.d.ts`.
   - Update `GET /_koan` Studio's Client SDK snippet panel (if present in `Koan.Web.Admin`) with the 1-line `.d.ts` download + Vite `/api` & `/_koan` proxy config.
3. **Tests & Recipe:**
   - Extend `tests/Suites/Web/Koan.Web.WellKnown.Tests/LiveTypedWebClientSpec.cs` (and `ReadOnlyOpenApiSpec.cs` if needed) proving `.watch()` emission in `.mjs` and `.d.ts`, read-only mutation omission, and end-to-end JS/wire contract.
   - Author `docs/recipes/connect-spa-frontends.md` (copying exact frontmatter structure from `docs/recipes/publish-api-contracts-and-clients.md`; escape `$` as `\$` outside backticks!), update `docs/reference/capability-map.md`, and run `build-recipe-index.ps1`, `update-agent-skills.ps1`, `Koan.Packaging`, `green-ratchet.ps1 -CoreOnly -FullDocs`, and `skills-verify.ps1 -Structure`.
   - Update `PROGRESS.md` and commit `T6` atomically.

### Step 2 — Track `T4` (`feat(packaging,docs): add outcome-first discovery manifest, Studio capability catalog & front-door routing (v2.1 T4)`)
1. **Machine-Verified `docs/reference/outcomes.json` (`tools/Koan.Packaging`):**
   - Add an `outcomes` command to `tools/Koan.Packaging` (`outcomes --output docs/reference/outcomes.json` and `--check`) that parses all `docs/recipes/*.md` YAML frontmatter (`recipe`, `title`, `domain`, `gets_you`, `works_if`, `costs`, `ingredients`) and cross-checks every `Sylin.Koan.*` ingredient against evaluated packages & `product/claims.json`, emitting deterministic JSON with zero broken recipe/package links. Add tests in `tests/Koan.Packaging.Tests/`.
2. **Studio Capabilities & Needs Catalog (`src/Koan.Web.Admin/`):**
   - Expose active capabilities + available outcome recipes in `GET /_koan` Development Studio (`KoanStudioController` + Studio UI, Development-gated per `KoanEnv.Gate`, read-only, zero secrets) so developers and agents see both what is currently elected in `koan.lock.json` / `IKoanRuntimeFacts` and copyable outcome recipes (`dotnet add package ...` + recipe path). Add tests in `tests/Suites/Web/Koan.Web.Admin.Tests/`.
3. **Outcome-First Front Door & Skills (`README.md`, `docs/index.md`, `docs/getting-started/overview.md`, `docs/reference/capability-map.md`, `.agents/skills/koan/SKILL.md`):**
   - Add a concise **Outcome Quick-Router** at the top of `docs/reference/capability-map.md` grouping all 30 recipes into plain-English needs (distinguishing the Recommended Default Stack from Extended Supported Engines) while preserving all existing table rows/links checked by `public-docs-lint.ps1` and `skills-verify.ps1`!
   - Refresh `README.md`, `docs/index.md`, and `docs/getting-started/overview.md` to emphasize **"State Your Need, Not Package IDs"** and **Paradigm-Agnostic Portability** (EF-style flat SQL tables alongside Document, Vector, and Agentic capabilities under one `Entity` grammar).
   - Run `build-recipe-index.ps1`, `update-agent-skills.ps1`, `Koan.Packaging` (`quality`, `product-surface --check`, `outcomes --check`), `green-ratchet.ps1 -CoreOnly -FullDocs`, and `skills-verify.ps1 -Structure`.
   - Update `PROGRESS.md` and commit `T4` atomically. Do NOT `git push`.
```

---

## Batch 3 Prompt — Track `T5` (Benchmarks & 4-Replica Contention) + Track `T7` ("60-Second Showstopper" Showcase)

Paste into Opus / Fable after `T6` and `T4` are committed:

```text
You are executing **Track T5** followed by **Track T7** (the final two tracks of the Koan v2.1 Epic) in `e:\repo\github\sylin-org\koan-framework` (two separate atomic commits: `T5` first, then `T7`).

### Mandatory Pre-Read
1. `CLAUDE.md`, `docs/MEMORY.md`, `docs/initiatives/koan-v2-1/README.md` (Section 0 + Tracks `T5` and `T7`), and `docs/initiatives/koan-v2-1/PROGRESS.md`.
2. Inspect `Directory.Build.props`, `Directory.Packages.props`, `scripts/green-ratchet.ps1`, `scripts/public-docs-lint.ps1` (especially how `samples/` and `docs/toc.yml` are validated!), `src/Koan.Data.Core/Outbox/`, `src/Koan.Jobs/`, and `samples/README.md` before creating any new `.csproj` or sample directory.

### Step 1 — Track `T5` (`feat(perf,tests): add BenchmarkDotNet suite, 4-replica contention specs & scale reference (v2.1 T5)`)
1. **Reproducible Benchmark Harness (`benchmarks/Koan.Benchmarks/Koan.Benchmarks.csproj` + `scripts/run-benchmarks.ps1`):**
   - Set `<IsPackable>false</IsPackable>` (ensure `Koan.Packaging` ignores `benchmarks/` or treats it as non-packable tool/benchmark so `100` installable packages remain `0 repair, 0 review`!).
   - Implement clean, AOT-friendly benchmarks (supporting a fast `-Smoke` mode in `< 20s` via `ShortRun` / deterministic stopwatch iteration harness if `BenchmarkDotNet` is not in `Directory.Packages.props`, or `BenchmarkDotNet` if centrally managed — check `Directory.Packages.props` and offline NuGet cache first so restore never fails!):
     a) Raw ASP.NET Core Minimal API + SQLite ADO baseline vs. `EntityController<T>` + `WirePolicy` (`[Pii]` redaction + `ETag`).
     b) `Entity.Where(...).Select(...)` pushdown vs. full hydration on SQLite (`Document` layout vs. `Columns` layout).
     c) `[Searchable]` SQLite FTS5 BM25 vs. portable `Bm25Scorer` over 10,000 rows, plus SIMD `InMemory` vector k-NN.
     d) JIT cold start vs. NativeAOT (`templates/koan-web` or `AotRelational`) startup & binary footprint.
2. **4-Replica Multi-Node Contention Integration Suite (`tests/Suites/Integration/Concurrency/Koan.Tests.MultiNodeContention/Koan.Tests.MultiNodeContention.csproj`):**
   - Add to `Koan.sln` so `green-ratchet.ps1` runs it automatically (must finish deterministically in `< 15s` with `0` flakes across 3 consecutive runs!):
     a) **Concurrent Cold DDL Startup Barrier:** 4 independent `KoanIntegrationHost` instances released via `TaskCompletionSource` simultaneously against one empty SQLite WAL file — assert zero DDL race exceptions.
     b) **Transactional Outbox Lease-CAS Contention & Crash Recovery:** 200 `.Emits(...)` / `.Enqueue<TJob>(...)` writes across 4 hosts with `KoanOutboxSweeper` running on all 4, plus a simulated expired-lease recovery — assert exact-once delivery and zero lost/wedged `KoanOutboxEntry` rows.
     c) **Parallel State-Machine Race:** 20 concurrent callers invoking `POST /{id}/approve` (or `.Transition("approve")`) on one entity — assert **1** success and **19** `409 Conflict` / concurrency refusals.
3. **Published Operations Reference (`docs/reference/operations/performance-and-scale.md`):**
   - Run `pwsh -NoProfile -File scripts/run-benchmarks.ps1 -Smoke`, record real measured numbers and the 4-replica contention guarantees (no fabricated numbers!), register in `docs/toc.yml` and `llms.txt`, verify `green-ratchet.ps1 -CoreOnly -FullDocs` (9/9 PASS), update `PROGRESS.md`, and commit `T5` atomically.

### Step 2 — Track `T7` (`feat(samples): add ParadigmShift brownfield-to-document & agentic Showstopper showcase (v2.1 T7)`)
1. **Flagship Showcase (`samples/journeys/ParadigmShift/` + `tests/Suites/Samples/Koan.Samples.ParadigmShift.Tests/`):**
   - Check `scripts/public-docs-lint.ps1` and `samples/README.md` FIRST so the new sample satisfies every graduated-sample rule (`README.md`, `requests.http`, bare `builder.Services.AddKoan();`, `await app.RunAsync();`, unsealed `Entity` & `EntityController<T>`, `koan.lock.json` committed and matching build!).
   - Showcase the complete Koan 2.1 thesis in one compact, authentic application (~150 lines of domain C#):
     - **Act 1 (Legacy SQL Adoption):** Boots over a seeded brownfield flat-column SQLite table (`[Storage(Name = "legacy_orders", Layout = StorageLayout.Columns)]`, `[Column]`, `[Stored]` boolean/enum/date encoding from `T3b`, `[Pii]`, `Lifecycle.States`, `[Mcp]`). `Order.Schema.Investigate()` reports native column bindings.
     - **Act 2 (Full Multi-Surface Projection):** Without a single repository or DTO class, serves governed REST CRUD, `POST /{id}/{verb}` transitions, `[Pii]` wire redaction, OpenAPI 3.1 (`/openapi/v1.json`), live reactive client (`/_koan/client.mjs` with `.watch()`), `GET /_koan` Studio, and MCP tools (`/mcp`).
     - **Act 3 (Zero-Rewrite Paradigm Cutover):** Promotes/cuts over from the `Columns` source to a `Document` target source via `Koan.Data.Cutover` (`Data.Source("Next").PromoteToDefault().Run()`) and proves the **exact same** Entity queries, REST endpoints, transitions, and MCP tools continue working seamlessly on the new paradigm!
   - Add `Koan.Samples.ParadigmShift.Tests` to `Koan.sln` proving all 3 acts end-to-end in `< 3s`, plus a crisp `SHOWSTOPPER.md` 60-second walkthrough in `samples/journeys/ParadigmShift/`.
2. **Final Epic Certification:**
   - Build `Koan.sln -p:NuGetAudit=false` (refreshing `koan.lock.json`), run `Koan.Samples.ParadigmShift.Tests`, run `Koan.Packaging quality` (`0 repair, 0 review`) and `product-surface --check`, clean all `samples/**/.koan` directories, and pass all 9 legs of `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` + `skills-verify.ps1 -Structure`.
   - Mark `T7` (and the entire `koan-v2-1` Epic!) `done` in `docs/initiatives/koan-v2-1/PROGRESS.md`, commit `T7` atomically, verify `git status --short` is empty, and stop for final Principal Release Review. Do NOT `git push`.
```
