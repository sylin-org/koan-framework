---
type: GUIDE
domain: framework
title: "Koan v2.2 Live Execution Ledger"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.1
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: live track-by-track state ledger and rollback checkpoints for Koan v2.2
---

# Koan v2.2 Live Execution Ledger

> **Authority:** Update this file at the end of every Track **before** creating that Track's atomic commit so `git log` and `PROGRESS.md` stay 1:1 aligned. Read [README.md](README.md) for full requirements and anti-bureaucracy orchestration guardrails.

## Protected Baseline

- **Branch:** `arch/greenfield-v2`
- **Pre-Epic Baseline Commit:** `15abc1efc` (`fix(web,connectors,aot): complete AOT value-key consumers, HTTP/CAS races, DuckDB index equivalence & v2.1 stabilization (S-B/S-C)`)
- **Baseline Health:** `Koan.sln` `0` warnings / `0` errors; `100/100` packages structurally ready (`0` repair, `0` review); `60` claims; `86` CoreOnly suites (`7,451` passed, `37` skipped, `0` failed); `aot-verify.ps1 -Connectors Sqlite` GREEN.

---

## Track Status Table

| Track | Title | Status | ADR(s) | Commit SHA | Suites / Tests | Notes / Blockers |
|---|---|---|---|---|---|---|
| **V1** | Zero-Hazard NativeAOT Completion & Guard-Spec De-Bloat | `done` | `ARCH-0150` (updated) | `45299728b` | Jobs (`177/185`), WellKnown (`368/369`), Data.AI (`117/117`), Core (`372/372`), `aot-verify` Sqlite GREEN | `WP-V1a` & `WP-V1b` certified; `$knownHazards = @()` (`0` hazards), 5 duplicate C# guard specs deleted; Live Dogfood `#47` |
| **V2** | AI Pipeline Middleware, Reasoning Ergonomics & Election Diagnostics | `done` | `AI-0048` | `wip/koan-v2-2-wt` | AI.Unit (`419/419`), Anthropic (`58/61`, 3 live skipped), OpenAI (`68/72`, 4 live skipped), Gemini (`54/56`, 2 live skipped) | `WP-V2a` & `WP-V2b` certified; `IAiMiddleware`, `AiReasoningEffort`/`ThinkingBudgetTokens`, `ai.elected.*` facts & `BootInfo`, `StrictSchemaStubs`; Dogfood `#8`, `#9b`, `#18`, `#29`, `#44` |
| **V3** | Versioned Write Safety, Partition Ergonomics & Bulk Bootstrap Import | `done` | `DATA-0185` | `wip/koan-v2-2-wt` | Data.Core (`998/998`) | `WP-V3a` & `WP-V3b` certified; `MutateOrInsert`, conditional `Mutate`, `Data.Import`, batched `UpsertMany` priors, `""` base partition, `SubPartition`, `.GuardVersions()` / `.DeferOnTransactionCommit()` `Move`; Dogfood `#17`, `#24`, `#26`, `#32`, `#38`, `#43`, `#46`, `#48` |
| **V4** | Dynamic Metabag Filtering, Brownfield `Columns` & Jobs/Logging Polish | `done` | `DATA-0187`, `JOBS-0012` | `542343ec3` | Sqlite (`336/336`), Jobs (`176/184`), AI (`117/117`), Relational (`386/386`), Core (`372/372`) | `WP-V4a` & `WP-V4b` certified; Dogfood `#13`, `#27`, `#30`, `#36`, `#37`, `#39`, `#40`, `#42`, `#45` |
| **V5** | External Source-Consumer Bundle & Unmanifested Module Diagnostics | `done` | `BUILD-0076` | `wip/koan-v2-2-wt` | Core (`375/375`) | `WP-V5a` & `WP-V5b` certified; `build/Koan.SourceConsumer.*`, `RegistryManifestLoader` fallback warning, `docs/guides/source-consumption.md`; Dogfood `#4`, `#21` |

---

## End-of-Track Serialized Gatekeeper Checklist (Run Once Per Track, Never Inside Workers)

1. `dotnet build Koan.sln -p:NuGetAudit=false` -> `0 Warning(s)`, `0 Error(s)`
2. Run ONLY the 1–3 directly modified test suites (`dotnet test <csproj> --no-build`)
3. If recipes, skills, ADRs, or public docs changed:
   - `pwsh -NoProfile -File scripts/build-recipe-index.ps1`
   - `pwsh -NoProfile -File scripts/update-agent-skills.ps1`
   - `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md` (`0 repair, 0 review`)
   - `dotnet run --project tools/Koan.Packaging -- product-surface --check`
   - `dotnet run --project tools/Koan.Packaging -- outcomes --check`
4. If `V1` (or NativeAOT seams) changed: `pwsh -NoProfile -File scripts/aot-verify.ps1 -Connectors Sqlite` -> GREEN
5. `Get-ChildItem -Path samples -Recurse -Directory -Filter ".koan" -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force`
6. `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` -> **9/9 legs PASS**
7. `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure` & `git diff --check` -> exit `0`

---

## Audit Log (Appended by Track Coordinators)

- **2026-12-01 (Principal Setup):** Certified `Koan v2.1` (`15abc1efc`: `86` suites, `7,451` passed, `0` failed, `aot-verify.ps1 -Connectors Sqlite` GREEN) and initialized `koan-v2-2` Epic (`V1`–`V5`) with strict multi-agent orchestration and anti-bureaucracy guardrails.
- **2026-12-02 (Gatekeeper-V4):** Certified `V4` (`WP-V4a` & `WP-V4b`) on `wip/koan-v2-2-wt`: closed `#39` partial batch completion in `EntityInterceptorPipeline.Mutations.cs`, fixed `RelationalFilterSupport.Default.NestedPaths` (preserving `NestedPaths = false` on `StorageLayout.Columns`), and verified targeted suites + `green-ratchet.ps1 -CoreOnly -FullDocs`.
- **2026-12-02 (Gatekeeper-V1):** Certified `V1` (`WP-V1a` & `WP-V1b`) + Live Dogfood `#47` on `wip/koan-v2-2-wt`: emptied `$knownHazards` in `scripts/aot-lint.ps1` (`0` hazards, `-SelfTest` OK), guarded/eliminated all 7 non-Entity value-type generic sites, removed 5 duplicate C# source-scanner guard specs, supported read-only web Jobs/Outbox boot (`#47`), and verified `Koan.sln` (`0` warnings / `0` errors), targeted suites, `aot-verify.ps1 -Connectors Sqlite` (`50.7 MB`, GREEN), and `green-ratchet.ps1 -CoreOnly -FullDocs`.
- **2026-12-02 (Gatekeeper-V2-V3-V5):** Certified Tracks `V2` (`AI-0048`), `V3` (`DATA-0185` + Live Dogfood `#48`), and `V5` (`Koan.SourceConsumer` + unmanifested module warning + `source-consumption.md`) on `wip/koan-v2-2-wt`, completing all 5 Tracks (`V1`–`V5`) of `Koan v2.2`: fixed compile ambiguities/XML refs (`ChatOptionsMapper.cs`, `Data.cs`, `EntityModelExtensions.cs`, V3 specs), registered `AI-0048` / `DATA-0185` / `source-consumption.md`, verified `Koan.sln` (`0` warnings / `0` errors), targeted suites (`AI.Unit` `419/419`, `Anthropic` `58/61`, `OpenAI` `68/72`, `Gemini` `54/56`, `Data.Core` `998/998`, `Core` `375/375`), skill sync (`update-agent-skills.ps1`), `skills-verify.ps1 -Structure`, and `green-ratchet.ps1 -CoreOnly -FullDocs` (9/9 PASS: `86` projects, `7,498` passed, `37` skipped, `0` failed; `0` AOT hazards).
