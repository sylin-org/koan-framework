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
- **Git branch:** `dev` at `V16a` (`V16` in progress; `V15` `3b2964073`, `V14` `19cce0358`, `V13` `26d2b3af4`, `V12` `55e2239fc`, `V11` `6b190a7dd`, `V10` `7b11d1e72`, `V9` `374af0272`, `V8` `03fee0f4a`, `V7` `567177152`, `V6` `e3d062c3d`, `V5` `9deb6d927`, `V4` `f4957d2db`, `V3` `0794e1965`, `V2` `066995315`, `V1b` `3a24b68c0`, `V1a` `393cd9101`).
  - Pre-existing untracked script at repo root: `AGY-Q01-Trial2.ps1` (keep untouched and untracked).
- **Verified committed progress:** **`102 / 106` cards (`96.2%`)** — **100% of the Record plane (`14 / 14` stores) converged**, `0` Record-plane `LegacyPath` users remaining; **100% of shared Vector layer (`V1`–`V6`) complete** and **all `11/11` vector stores converged** (`InMemory`, `Qdrant`, `PgVector`, `ElasticSearch`, `OpenSearch`, `Chroma`, `Milvus`, `Weaviate`, `SqliteVec`, `RedisVector`, `MongoAtlasVector`), each green on `VectorConformance` (`SqliteVec` whole project **53/53**; `MongoAtlasVector` **46/46** on Atlas Local; `RedisVector` **46/46** on Redis Stack).

| Phase | Cards | State | Progress |
|---|---|---|---|
| **0 · Baseline** | `B1` | Done | `1 / 1` (100%) |
| **1 · Core** | `C1`–`C8` | Done | `8 / 8` (100%) |
| **2 · Data Root** | `D1`–`D9` (`R46`, `R75`) | Done | `9 / 9` (100%) |
| **4 · Other Families** | `AI*` (13), `A*` (9), `K*` (6), `M*` (7), `ST*` (10) incl. `AI14`, `A9` | Done | `45 / 45` (100%) |
| **3 · Key-Value** | `KV1`–`KV3b` (InMemory, Json, Redis, DynamoDB) | Done | `4 / 4` (100%) |
| **3 · Relational** | `RL0`–`RL15` (layer + all 7 SQL stores + cleanup) | Done | `16 / 16` (100%) |
| **3 · Document** | `X1` CouchDB (`7eaa5e995`), `X2` Couchbase (`0a57562b1`), `X3` `Koan.Mongo` (`284294728`), `X4` Mongo store (`9ea1b56eb`) | Done | `4 / 4` (100%) |
| **3 · Vector** | `V1` (`393cd9101` / `3a24b68c0`), `V2` (`066995315`), `V3` (`0794e1965`), `V4` (`f4957d2db`), `V5` (`9deb6d927`), `V6` (`e3d062c3d`), `V7` Qdrant (`567177152`), `V8` PgVector (`03fee0f4a`), `V9` SearchEngine (`374af0272`), `V10` Chroma (`7b11d1e72`), `V11` Milvus (`6b190a7dd`), `V12` Weaviate (`55e2239fc`), `V13` SqliteVec (`26d2b3af4`), `V14` RedisVector (`19cce0358`), `V15` MongoAtlasVector (`3b2964073`), `V16` in progress (`V16a` committed) | **In progress (`V1`–`V15` done; `11/11` stores)** | `15 / 16` (93.8%) |
| **5 · Close** | `Z1`–`Z3` (delete bridges, re-measure, full run, close ARCH-0151) | Not started | `0 / 3` (0%) |

---

## 3. Work Queue (execute one bounded closed unit at a time)

### Unit 1 (Immediate): Phase 3 Vector `V16b` (close)
- Read `docs/initiatives/adapter-convergence/tasks/phase-3-vector.md` (`V16`) and `specs/vector.md` (`§10`, `§11` step 7). `V16a` already deleted the adapter bridge; `V16b` deletes the capability vocabulary and the naming bridge.
- **`V16b`** deletes `VectorCaps` and every vector `Describe`, `VectorAdapterNaming`, `VectorConfigs`/`VectorConfig`, the kit's leftovers, and rewrites the suite README. Convert the kit's capability branches to behavioral assertions (isolation cells run their `realize` bodies), expose `FilterSupport` from the pipeline for `Koan.Data.AI`, then prove the full vector matrix, `Data.Core`, `Tenancy`, `Axes`, both samples' golden paths (GardenCoop C02, SnapVault), and the docker-free set.
- Check `§0.5` Core commit isolation before editing any `src/Koan.Core*` or `src/Koan.Testing` file.
- Note: if `Koan.Tests.Data.Core` ever stalls on host startup, check for a stale multi-MB `.koan\data\Koan.sqlite` in its `Temp` bin folder, and check for a lingering `Koan.Tests.Data.Core.exe` holding the test binary. A legacy fake adapter in a spec is also a hang source: after V16a, a factory that is not `IVectorStoreFactory` throws before a test gate is released.
- History: `V1` closed **`R3`**, **`R4`**, and Vector's **`R30`**; `V2` closed **`R63`** and Vector's **`R33`** election site; `V3` closed **`R64`**; `V4` converged `InMemory` (`1/11`); `V5` added variant provisioning/visibility lifecycle; `V6` delivered `IFilteredNearest<TNode>`, residual widening, and receipt accuracy; `V7`–`V15` converged the remaining ten stores (`9/11` more), with `V13` closing **`R18`**'s SqliteVec row. Remaining Vector consolidation items: **`R69`** (`InternalsVisibleTo` for `Koan.Data.Vector` -> `V16`).
- Remove vector bridge users (`ScopedVectorRepository`, `VectorAdapterNaming`) per `V9`–`V16` cards.
- Update `LEDGER.md` + `docs-lint.ps1` + `skills-verify.ps1 -Structure` on every card commit.

---

### Final Unit: Phase 5 Close (`Z1`–`Z3`)
- Per `docs/initiatives/adapter-convergence/README.md`:
  - **`Z1`**: delete remaining bridges (`LegacyPath`, `LegacyStoreAmbient`, `CurrentDataOperation`, `IDescribesCapabilities` for non-data families — confirm `0` callers left).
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
