---
type: GUIDE
domain: framework
title: "Koan v2.2 Live Execution Ledger"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.1
validation:
  date_last_tested: 2026-12-01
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
| **V1** | Zero-Hazard NativeAOT Completion & Guard-Spec De-Bloat | `pending` | `ARCH-0150` (update) | — | — | Empty `$knownHazards` in `aot-lint.ps1` + delete 5 duplicate C# source scanners |
| **V2** | AI Pipeline Middleware, Reasoning Ergonomics & Election Diagnostics | `pending` | `AI-0048` | — | — | Dogfood `#8`, `#9b`, `#18`, `#29`, `#44` |
| **V3** | Versioned Write Safety, Partition Ergonomics & Bulk Bootstrap Import | `pending` | `DATA-0185` | — | — | Dogfood `#17`, `#24`, `#26`, `#32`, `#38`, `#43` |
| **V4** | Dynamic Metabag Filtering, Brownfield `Columns` & Jobs/Logging Polish | `done` | — | `wip/koan-v2-2-wt` | Sqlite (`336/336`), Jobs (`176/184`), AI (`117/117`), Relational (`386/386`), Core (`372/372`) | `WP-V4a` & `WP-V4b` certified; Dogfood `#13`, `#27`, `#30`, `#36`, `#37`, `#39`, `#40`, `#42`, `#45` |
| **V5** | External Source-Consumer Bundle & Unmanifested Module Diagnostics | `pending` | — | — | — | Dogfood `#4`, `#21` |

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
