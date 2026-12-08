# Continuation — ARCH-0151 Adapter Convergence

> **Cold-start instruction:** If the user starts you with `"Continue work from continuation.md"`, execute the queue below **one bounded, closed unit (card/adapter) at a time** directly on local `dev`, with full proof suites, `LEDGER.md` updates, and clean commits on `dev`.
> The local Docker engine is yours to manage (start/stop/remove stale containers, pull/reuse cached images, flush state) when running connector proofs.
> Never push to any remote. Leave `AGY-Q01-Trial2.ps1` untracked. Stop cleanly at a bounded commit boundary if quota runs low or the user asks, updating this file before stopping.

---

## 1. Read First (authoritative context order)

1. `CLAUDE.md` — contributor law, product objective, architectural laws, commit rules.
2. `docs/MEMORY.md` — repo working conventions and hard-won lessons.
3. `docs/initiatives/adapter-convergence/BOOTSTRAP.md` & `HANDOFF.md` — convergence posture, §0 rules, §0.5 Core-commit isolation.
4. `docs/initiatives/adapter-convergence/LEDGER.md` — single source of truth for progress (`RESUME HERE`, status table, bridges, consolidation register `R*`).
5. `docs/initiatives/adapter-convergence/BASELINE.md` — pre-epic baselines and adapter sizes.
6. Active card & spec:
   - Next **`V1`–`V16`**: [phase-3-vector.md](docs/initiatives/adapter-convergence/tasks/phase-3-vector.md) + [specs/vector.md](docs/initiatives/adapter-convergence/specs/vector.md)
   - Finally **`Z1`–`Z3`**: [README.md](docs/initiatives/adapter-convergence/README.md) (Phase 5 Close)

---

## 2. Exact Repository & Epic State (2026-12-07)

- **Workspace:** `E:\repo\github\sylin-org\koan-framework` (.NET 10, Windows, pwsh).
- **Git branch:** `dev`, no remote push. Latest work: the vector close (`V16`), the data-spine milestones, and ARCH-0153 `A1` + the streaming fixture shape. `AGY-Q01-Trial2.ps1` stays untracked.
- **Three initiatives are active, in this order:**
  - **ARCH-0151 adapter convergence:** record plane `14/14` and vector plane `11/11` stores converged; vector phase `V1`–`V16` complete (`forge-verify -All -Plane vector` GREEN at an equal 45 conformance methods each). `R69` was closed by ARCH-0152 M1c. Remaining: Phase 5 `Z1`–`Z3` (delete the record legacy bridges, re-measure, archive).
  - **ARCH-0152 data spine:** `M1` (contracts, binding inversion, R69) and `M2` (facet registry; Vector, Search, Policy and Storage facets; `M2c` recorded) are committed. Remaining: `M3` (one operation plan below the entry) and `M5`.
  - **ARCH-0153 data plane:** ADR `63be9523c`; `A1` `00cb3c0fe` (provider identity on `IAdapterFactory`). `EntityStreamingSpec` is **56/56** by rebooting the host per capability shape (`d76c45724`); its fake is still legacy. A stream guard now refuses a numbered-page provider that does not advance (`QueryStreamCoordinator`). Remaining: migrate the streaming and transfer fakes and the packaging probe, delete `IDataAdapterFactory` / `IRecordStoreFactory` / `LegacyPath`, then the other seven accepted decisions (`ScopeIdentity`, variant state machine, vector pipeline split, composed conformance, options schema, naming service, failure codes).

| Phase | Cards | State | Progress |
|---|---|---|---|
| **0 · Baseline** | `B1` | Done | `1 / 1` (100%) |
| **1 · Core** | `C1`–`C8` | Done | `8 / 8` (100%) |
| **2 · Data Root** | `D1`–`D9` (`R46`, `R75`) | Done | `9 / 9` (100%) |
| **4 · Other Families** | `AI*` (13), `A*` (9), `K*` (6), `M*` (7), `ST*` (10) incl. `AI14`, `A9` | Done | `45 / 45` (100%) |
| **3 · Key-Value** | `KV1`–`KV3b` (InMemory, Json, Redis, DynamoDB) | Done | `4 / 4` (100%) |
| **3 · Relational** | `RL0`–`RL15` (layer + all 7 SQL stores + cleanup) | Done | `16 / 16` (100%) |
| **3 · Document** | `X1` CouchDB (`7eaa5e995`), `X2` Couchbase (`0a57562b1`), `X3` `Koan.Mongo` (`284294728`), `X4` Mongo store (`9ea1b56eb`) | Done | `4 / 4` (100%) |
| **3 · Vector** | `V1` (`393cd9101` / `3a24b68c0`), `V2` (`066995315`), `V3` (`0794e1965`), `V4` (`f4957d2db`), `V5` (`9deb6d927`), `V6` (`e3d062c3d`), `V7` Qdrant (`567177152`), `V8` PgVector (`03fee0f4a`), `V9` SearchEngine (`374af0272`), `V10` Chroma (`7b11d1e72`), `V11` Milvus (`6b190a7dd`), `V12` Weaviate (`55e2239fc`), `V13` SqliteVec (`26d2b3af4`), `V14` RedisVector (`19cce0358`), `V15` MongoAtlasVector (`3b2964073`), `V16` close (`V16a` `9b60fe5c7` + `V16b`) | Done | `16 / 16` (100%) |
| **5 · Close** | `Z1`–`Z3` (delete bridges, re-measure, full run, close ARCH-0151) | Not started; next is `Z1` | `0 / 3` (0%) |

---

## 3. Work Queue (execute one bounded closed unit at a time)

### Unit 1 (Immediate): finish the streaming/transfer store migration, then delete the legacy adapter contract
- **Where it is:** `EntityStreamingSpec` is green (56/56) on its legacy fake because the fixture reboots the host after each `_repository.Reset(...)`, so compiled capabilities match the declared posture. Wrapping the fake in a primitive `IDataStore` + `IStoreQuery<TEntity,TKey>` (the interface `PrimitivePath` actually reads) is the next attempt; it must reproduce the fake's `SupportsBoundedPaging`, `SupportsOptimizedCount`, `SupportsProjection`, `FilterSupport` and `FilterExecution` exactly.
- **A guard now exists:** `QueryStreamCoordinator` refuses a numbered-page provider whose page does not advance instead of trusting the receipt to `int.MaxValue`. A wrapper that claims `PaginationHandled` but ignores the page now rejects; it does not spin.
- **Then:** migrate `EntityTransferDsl.Spec` and the packaging probe, delete `IDataAdapterFactory`, `IRecordStoreFactory` and `LegacyPath`, and rerun Data core plus the affected connector suites.
- **Then:** ARCH-0152 `M3`/`M5`, then ARCH-0151 `Z1`–`Z3`.
- Check `§0.5` Core commit isolation before editing any `src/Koan.Core*` or `src/Koan.Testing` file.
- Note: if `Koan.Tests.Data.Core` ever stalls on host startup, check for a stale multi-MB `.koan\data\Koan.sqlite` in its `Temp` bin folder, and check for a lingering `Koan.Tests.Data.Core.exe` holding the test binary. Never launch the 29-reboot streaming suite without a bounded timeout.

---

### Final Unit: Phase 5 Close (`Z1`–`Z3`)
- Per `docs/initiatives/adapter-convergence/README.md`:
  - **`Z1`**: delete remaining bridges (`LegacyPath` and the legacy adapter contract after the fake migration, `IDescribesCapabilities` for non-data families — confirm `0` callers left). `LegacyStoreAmbient` and `CurrentDataOperation` are already deleted (ARCH-0152 M4).
  - **`Z2`**: re-measure adapter sizes & removal counts vs `BASELINE.md` and run the full solution verification suite.
  - **`Z3`**: ensure all Consolidation Register rows are closed, mark `ARCH-0151` and adapter standards `"implemented"`, archive the initiative, AND refresh adapter-authoring documentation for both humans and agents onto the converged contracts: update `docs/engineering/adding-a-connector.md` and `docs/engineering/adapter-standards.md` (covering all 9 adapter kinds), update `.agents/skills/koan-create-adapter/SKILL.md`, rewrite `references/{data,document,vector,ai}.md`, and author the 5 missing agent playbooks (`key-value.md`, `storage.md`, `cache.md`, `messaging.md`, `auth.md`).

---

## 4. What to Watch For (Hard-Won Operational & Architectural Rules)

1. **Windows Sandbox & Commands:**
   - Pass `BypassSandbox: true` for all `dotnet`, `docker`, mutating/diff `git`, and `forge-verify.ps1` commands.
   - Always pass `--no-restore -p:NuGetAudit=false` to `dotnet build` (no NuGet network/audit calls).
   - **Never run concurrent `dotnet build` or `dotnet test` processes** in the same checkout (shared build outputs cause MSBuild/file locks).
   - Run Docker-backed `forge-verify.ps1 -NoBuild` **one adapter at a time** sequentially. Keep Docker clean (`docker ps -a`, prune stale test containers if needed).
2. **Untracked Scratch Script & Git Hygiene:**
   - `AGY-Q01-Trial2.ps1` at repo root is pre-existing untracked work; **keep it untouched and untracked** (`git add -A -- ':!AGY-Q01-Trial2.ps1'`).
   - Work directly on local `dev`. **Never push** to any remote.
   - Zero co-author / AI attribution trailers in commit messages.
3. **Strict Contributor Rules (`HANDOFF.md §0` & `CLAUDE.md`):**
   - **`§0.5` Core commit isolation:** any change under `src/Koan.Core*` or `src/Koan.Testing` MUST be in its own commit containing ONLY those paths (`git show --stat HEAD`).
   - **No `new JsonSerializerOptions` in connectors:** always reuse `EntityJsonSerialization.CreateOptions(...)`.
   - **No `Async` suffix** on Koan public APIs (`AsyncSuffixConformanceSpec`).
   - **Conditional store capabilities:** use `ICapabilitySource` + `CapabilityBinding.Build` with private nested facet classes (like `RelationalStore` and `MongoStore`) so capability flags (`IInsertOnly`, `IConditionalReplace`, `IFastCount`, etc.) accurately reflect entity/mapping/provider state at runtime instead of leaking false interface claims.
   - **`FailureMap` placement:** keep `DataFailureKind.*` classifications on the Data connector factory's `StoreProfile.Failures` (`DataFailures`), so lower-level driver packages (`Koan.Mongo`, etc.) stay free of `Koan.Data.Abstractions` dependencies while duplicate-key/conflict errors still surface as `UniqueValueConflictException`.
   - **Docs & skills gate:** always run `docs-lint.ps1` (`0` errors) and `skills-verify.ps1 -Structure` (`0`) alongside every card's `LEDGER.md` update before committing.
   - **Test baselines already known (check `BASELINE.md` before chasing ghosts):** e.g., Milvus notes in `BASELINE.md` until addressed in Vector `V*`.
