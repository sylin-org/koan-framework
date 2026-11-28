---
type: GUIDE
domain: framework
title: "Koan v2.1 Live Execution Ledger"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0
validation:
  date_last_tested: 2026-11-28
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
| **T1** | AWS Emulator Harness, `Storage.Connector.S3` Graduation & `DynamoDb` Seed | `pending` | `STOR-0013` | — | — | Graduate `S3` (`unassessed` → `supported-extension`); seed `DynamoDb` cleanly |
| **T2** | Frontier Cloud AI (`OpenAI`, `Anthropic`, `Gemini`) + `GLM` Conformance & Live Harness | `pending` | `AI-0047` | — | — | Hermetic wire suites + `scripts/verify-ai-live.ps1` (`local/.env.ai`) |
| **T3** | Paradigm-Agnostic Brownfield Flat-Column SQL (`RelationalLayout`) & Cross-Paradigm Cutover | `pending` | `DATA-0183` | — | — | Flat-column tables without `Json` column + `Schema.Investigate` + SQL↔Mongo Cutover |
| **T4** | Outcome-First, Agent-Assisted Discovery ("Needs, Not Packages") | `pending` | — | — | — | `outcomes.json` + `/_koan` Studio Capabilities Catalog + skills sync |
| **T5** | Reproducible Performance Benchmarks & 4-Replica Contention/Soak Suite | `pending` | — | — | — | `benchmarks/Koan.Benchmarks` + `Koan.Tests.MultiNodeContention` + published report |
| **T6** | Thin SPA Frontend Ergonomics (`watch()` Universal Store for React/Svelte/Vue + Vite) | `pending` | `WEB-0095` | — | — | `useSyncExternalStore` + Svelte `$store` compatible `watch()` in `/_koan/client.mjs` |
| **T7** | "60-Second Showstopper" Paradigm-Agnostic & Agent-Native Showcase | `pending` | — | — | — | Flat-SQL → Cutover → Document + Hybrid Search + MCP + Live Client golden spec |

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

## Audit Log (Appended by Track Coordinators)

- **2026-11-28 (Principal Setup):** Initialized `koan-v2-1` Epic (`T1`–`T7`), ledger, and orchestrator starter prompts on top of certified Wave 20 baseline `b3454e3ec`.
