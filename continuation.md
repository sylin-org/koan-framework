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

## 2. Exact Repository & Epic State (2026-12-06)

- **Workspace:** `E:\repo\github\sylin-org\koan-framework` (.NET 10, Windows, pwsh).
- **Git branch:** `dev` clean at `V1a` commit (following `9ea1b56eb` `X4`).
  - Pre-existing untracked script at repo root: `AGY-Q01-Trial2.ps1` (keep untouched and untracked).
- **Verified committed progress:** **`87 / 106` cards (`82.1%`)** + **`V1a` (`VectorConformance<TFactory>` + Docker-free baseline)** — **100% of the Record plane (`14 / 14` stores) converged**, `0` Record-plane `LegacyPath` users remaining.

| Phase | Cards | State | Progress |
|---|---|---|---|
| **0 · Baseline** | `B1` | Done | `1 / 1` (100%) |
| **1 · Core** | `C1`–`C8` | Done | `8 / 8` (100%) |
| **2 · Data Root** | `D1`–`D9` (`R46`, `R75`) | Done | `9 / 9` (100%) |
| **4 · Other Families** | `AI*` (13), `A*` (9), `K*` (6), `M*` (7), `ST*` (10) incl. `AI14`, `A9` | Done | `45 / 45` (100%) |
| **3 · Key-Value** | `KV1`–`KV3b` (InMemory, Json, Redis, DynamoDB) | Done | `4 / 4` (100%) |
| **3 · Relational** | `RL0`–`RL15` (layer + all 7 SQL stores + cleanup) | Done | `16 / 16` (100%) |
| **3 · Document** | `X1` CouchDB (`7eaa5e995`), `X2` Couchbase (`0a57562b1`), `X3` `Koan.Mongo` (`284294728`), `X4` Mongo store (`9ea1b56eb`) | Done | `4 / 4` (100%) |
| **3 · Vector** | `V1a` Docker-free conformance done; **`V1b`–`V16`** remaining (9 Docker baselines + layer + 11 stores) | **In progress (`V1a` done)** | `0.5 / 16` |
| **5 · Close** | `Z1`–`Z3` (delete bridges, re-measure, full run, close ARCH-0151) | Not started | `0 / 3` (0%) |

---

## 3. Work Queue (execute one bounded closed unit at a time)

### Unit 1 (Immediate): Phase 3 Vector `V1b` (Migrate 9 Docker Vector Projects & Pin Container Baseline)
- Read `docs/initiatives/adapter-convergence/tasks/phase-3-vector.md` (`V1`), `specs/vector.md` (`§9`, `§11`), and `BASELINE.md §6` first.
- Migrate the remaining 9 Docker vector projects (`Chroma`, `ElasticSearch`, `Milvus`, `MongoAtlasVector`, `OpenSearch`, `PgVector`, `Qdrant`, `RedisVector`, `Weaviate`) from `VectorAodbConformanceSpecsBase` onto `VectorConformance<TFactory>` (adding `<ProjectReference Include="..\..\..\..\..\src\Koan.Testing\Koan.Testing.csproj" />` and running offline `dotnet restore --source "$env:USERPROFILE\.nuget\packages"` on any edited `.csproj` so `Microsoft.Extensions.AI.Abstractions.dll` is copied to test output!).
- Delete `VectorAodbConformanceSpecsBase.cs` and remove `VectorAodbConformanceSpecsBase` from `scripts/forge-verify.ps1`.
- Run `Koan.sln` build + `--list-tests` parity (`46` methods on all 11 stores) + `forge-verify -DockerFree -Plane vector` + run each of the 9 Docker vector suites sequentially (`forge-verify -Adapter <Name> -Plane vector -Tier verify -Output json -NoBuild`, including `Milvus` for the first time, keeping Docker clean between runs). Do NOT fix failing stores; record every failure and measured `SimilarityConvergence` / `ReadYourWrites` result (Open questions 1 & 2) in `BASELINE.md §6` and `LEDGER.md`.
- Note: if `Koan.Tests.Data.Core` ever stalls on host startup, check for a stale multi-MB `.koan\data\Koan.sqlite` in its `Temp` bin folder.

### Unit 2+: Phase 3 Vector (`V2`–`V16`)
- Read `docs/initiatives/adapter-convergence/tasks/phase-3-vector.md` and `specs/vector.md` first.
- Execute cards in dependency order (`V1` layer + proof adapters first, then remaining vector adapters one by one).
- Fold in Consolidation Register items explicitly assigned to Vector:
  - **`R3`**: unify the five separate vector test base classes into one conformance class (`forge-verify -Plane vector`).
  - **`R4`**: align vector `AdapterSurface.TestKit` harness onto Core's conformance pattern.
  - **`R13`**: move the five vector HTTP clients (`ChromaClient`, `MilvusClient`, `QdrantClient`, `WeaviateClient`, `SearchEngineClient`) onto `AdapterHttp`.
- Remove vector bridge users (`ScopedVectorRepository`, `VectorAdapterNaming`) per `V4`–`V16` cards.
- Update `LEDGER.md` + `docs-lint.ps1` + `skills-verify.ps1 -Structure` on every card commit.

---

### Final Unit: Phase 5 Close (`Z1`–`Z3`)
- Per `docs/initiatives/adapter-convergence/README.md`:
  - **`Z1`**: delete remaining bridges (`LegacyPath`, `LegacyStoreAmbient`, `CurrentDataOperation`, `IDescribesCapabilities` for non-data families — confirm `0` callers left).
  - **`Z2`**: re-measure adapter sizes & removal counts vs `BASELINE.md` and run the full solution verification suite.
  - **`Z3`**: ensure all Consolidation Register rows are closed, mark `ARCH-0151` and adapter standards `"implemented"`, archive the initiative.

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
