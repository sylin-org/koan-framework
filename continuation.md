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
- **Git branch:** `dev` at `V14` (`V13` `26d2b3af4`, `V12` `55e2239fc`, `V11` `6b190a7dd`, `V10` `7b11d1e72`, `V9` `374af0272`, `V8` `03fee0f4a`, `V7` `567177152`, `V6` `e3d062c3d`, `V5` `9deb6d927`, `V4` `f4957d2db`, `V3` `0794e1965`, `V2` `066995315`, `V1b` `3a24b68c0`, `V1a` `393cd9101`).
  - Pre-existing untracked script at repo root: `AGY-Q01-Trial2.ps1` (keep untouched and untracked).
- **Verified committed progress:** **`101 / 106` cards (`95.3%`)** — **100% of the Record plane (`14 / 14` stores) converged**, `0` Record-plane `LegacyPath` users remaining; **100% of shared Vector layer (`V1`–`V6`) complete** + **`Qdrant` (`V7`, `2/11`)** + **`PgVector` (`V8`, `3/11`)** + **`ElasticSearch` & `OpenSearch` (`V9`, `5/11`)** + **`Chroma` (`V10`, `6/11`)** + **`Milvus` (`V11`, `7/11`)** + **`Weaviate` (`V12`, `8/11`)** + **`SqliteVec` (`V13`, `9/11`)** + **`RedisVector` (`V14`, `10/11`)** vector stores converged (`InMemory` **46/46 GREEN**, `Qdrant` **46/46 GREEN**, `PgVector` **46/46 GREEN**, `ElasticSearch` **46/46 GREEN**, `OpenSearch` **46/46 GREEN**, `Chroma` **46/46 GREEN**, `Milvus` **46/46 GREEN**, `Weaviate` **46/46 GREEN**, `SqliteVec` **46/46 GREEN** + whole project **53/53**, `RedisVector` **46/46 GREEN**).

| Phase | Cards | State | Progress |
|---|---|---|---|
| **0 · Baseline** | `B1` | Done | `1 / 1` (100%) |
| **1 · Core** | `C1`–`C8` | Done | `8 / 8` (100%) |
| **2 · Data Root** | `D1`–`D9` (`R46`, `R75`) | Done | `9 / 9` (100%) |
| **4 · Other Families** | `AI*` (13), `A*` (9), `K*` (6), `M*` (7), `ST*` (10) incl. `AI14`, `A9` | Done | `45 / 45` (100%) |
| **3 · Key-Value** | `KV1`–`KV3b` (InMemory, Json, Redis, DynamoDB) | Done | `4 / 4` (100%) |
| **3 · Relational** | `RL0`–`RL15` (layer + all 7 SQL stores + cleanup) | Done | `16 / 16` (100%) |
| **3 · Document** | `X1` CouchDB (`7eaa5e995`), `X2` Couchbase (`0a57562b1`), `X3` `Koan.Mongo` (`284294728`), `X4` Mongo store (`9ea1b56eb`) | Done | `4 / 4` (100%) |
| **3 · Vector** | `V1` (`393cd9101` / `3a24b68c0`), `V2` (`066995315`), `V3` (`0794e1965`), `V4` (`f4957d2db`), `V5` (`9deb6d927`), `V6` (`e3d062c3d`), `V7` Qdrant (`567177152`), `V8` PgVector (`03fee0f4a`), `V9` SearchEngine (`374af0272`), `V10` Chroma (`7b11d1e72`), `V11` Milvus (`6b190a7dd`), `V12` Weaviate (`55e2239fc`), `V13` SqliteVec (`26d2b3af4`), `V14` RedisVector complete; **`V15`–`V16`** remaining (1 store + vector close) | **In progress (`V1`–`V14` done; `10/11` stores)** | `14 / 16` (87.5%) |
| **5 · Close** | `Z1`–`Z3` (delete bridges, re-measure, full run, close ARCH-0151) | Not started | `0 / 3` (0%) |

---

## 3. Work Queue (execute one bounded closed unit at a time)

### Unit 1 (Immediate): Phase 3 Vector `V15` (MongoAtlasVector)
- Read `docs/initiatives/adapter-convergence/tasks/phase-3-vector.md` (`V15`) and `specs/vector.md` (`§5.3` MongoAtlasVector row).
- **`V15`** rebuilds `MongoAtlasVector` onto `IVectorStore<TKey>` + `IVectorSpaceShape`, reading the Mongo adapter's client per route, mapping command codes through `FailureMap`, delegating its visibility barrier to the layer's `VectorVisibilityPoll`, and spelling compound and range filter leaves natively; verified on the MongoAtlasVector Docker suite (`46/46`) plus the Docker-free set.
- Check `§0.5` Core commit isolation before editing any `src/Koan.Core*` or `src/Koan.Testing` file.
- Note: if `Koan.Tests.Data.Core` ever stalls on host startup, check for a stale multi-MB `.koan\data\Koan.sqlite` in its `Temp` bin folder.

### Unit 2+: Phase 3 Vector (`V16`)
- Execute `V16` close (delete the vector bridge, `VectorCaps` and vector `Describe`, `VectorAdapterNaming`; full vector matrix; samples' golden paths).
- Note: `V1` closed **`R3`**, **`R4`**, and Vector's **`R30`**; `V2` closed **`R63`** and Vector's **`R33`** election site; `V3` closed **`R64`**; `V4` converged `InMemory` (`1/11`) with zero `CurrentDataOperation` reads/writes; `V5` added variant provisioning/visibility lifecycle (`IVisibilityBarrier`, `VectorVisibilityPoll`, compose checks); `V6` delivered `IFilteredNearest<TNode>` over `FilterWalker`, residual widening, receipt accuracy, scoped `Clear`, and removed `VectorCaps` filter reads from `VectorPipeline`; `V7` converged `Qdrant` (`2/11`, closing Qdrant's `R13`, `R21`, `R22`, `R26`, `R31`); `V8` converged `PgVector` (`3/11`, closing PgVector's `R17`, `R21`, `R22`, `R26`, `R31`); `V9` converged `SearchEngine`, `ElasticSearch`, and `OpenSearch` (`5/11`, closing `SearchEngineClient` `R13`, `R21`, `R22`, `R26`, `R31`, `R60`); `V10` converged `Chroma` (`6/11`, closing `ChromaClient` `R13`, `R21`, `R22`, `R26`, `R31`, `R60`); `V11` converged `Milvus` (`7/11`, closing `MilvusClient` `R13`, `R21`, `R22`, `R26`, `R31`, `R60`); `V12` converged `Weaviate` (`8/11`, closing **`R13`** and Weaviate's `R21`, `R22`, `R26`, `R31`, `R60`). `V13` converged `SqliteVec` (`9/11`, closing **`R18`**'s SqliteVec row); `V14` converged `RedisVector` (`10/11` over the shared `IRedisConnectionProvider` and `redis` node, fixed TAG projection schema). Remaining Vector consolidation items: **`R69`** (`InternalsVisibleTo` for `Koan.Data.Vector` -> `V16`).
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
