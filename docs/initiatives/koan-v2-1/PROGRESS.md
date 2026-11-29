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
| **T1** | AWS Emulator Harness, `Storage.Connector.S3` Graduation & `DynamoDb` Seed | `done` | `STOR-0013` | see `git log` (`v2.1 T1`) | Ratchet `-CoreOnly -FullDocs` 9/9: `80` suites, `6,634` passed, `28` skipped, `0` failed. New: S3 hermetic `108`; DynamoDb hermetic `46`. Container lane (run separately): S3 on AWS Emulator `35`; DynamoDb on AWS Emulator `32` passed / `4` shared-kit skips; fixture `17` | `S3` is `supported-extension` (claim `s3-object-storage`); `DynamoDb` ships **not assessed**. `100` packages, `60` claims, `0` repair / `0` review |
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
- **2026-11-28 (T1):** `Sylin.Koan.Storage.Connector.S3` graduated and `Sylin.Koan.Data.Connector.DynamoDb` seeded. Decisions and deviations for Principal Review:
  - **The Epic's "official AWS Emulator container image" does not exist.** AWS's user guide states no prebuilt image is published; `AwsEmulatorFixture` builds one from AWS's documented Dockerfile (first run downloads the AWS package). The emulator is HTTPS-only with a per-run certificate and per-run SigV4 keys, and S3 is path-style only.
  - **`docs/recipes/entity-files.md` does not exist.** The page is `docs/capabilities/state/entity-files.md`; that page, `docs/recipes/accept-and-serve-files.md`, `capability-map.md` and `docs/reference/storage/index.md` were corrected instead.
  - **Three pre-existing defects found and fixed by the new suites** (recorded in `STOR-0013`): the SDK's ranged read fails on AWS's `206` to a ranged `HEAD` (caught only by the emulator lane; the first hermetic oracle had been tuned to the client and passed); `BlobRef.Store(bytes)`, `MediaRef.Upload(bytes)` and `IStorageService.Create(key, bytes)` disposed their stream before a remote provider read it; directory-marker keys were listed as objects.
  - **Presign moved in-provider** (local SigV4; Moss stays as an optional branch). `AutoCreateBuckets` is off by default; `Delete` stats first so it can report absence.
  - **Shared AWS primitives are linked internal source** (`src/Connectors/Shared/Aws/`), not a new package.
  - **Two S3 test projects, not one with a trait:** the ratchet's Docker-free lane filters by project name, so `*.AwsEmulator.Tests` and `*DynamoDb*` joined the container pattern; DynamoDb's Docker-free specs live in `Koan.Data.Connector.Dynamo.Hermetic.Tests`.
  - **`public-docs-lint` rule narrowed:** the numbered-sample pattern false-matched the namespace segment in `Connector.S3.Tests`; a leading dot now excludes it.
  - **Open for review:** DynamoDb answers every query with a full `Scan` plus framework-side filtering (declared as such) and serializes its document with `System.Text.Json`, following the CouchDb exemplar's code rather than its `TECHNICAL.md`; `IConditionalDeleteRepository` is not implemented. `S3StorageProvider.PresignViaMoss` still uses `PostAsJsonAsync`. `Koan.Cache/Serialization/BinaryCacheSerializer.cs` calls `CopyToAsync` without awaiting it (seen in passing, not touched). The emulator proves AWS's API model, not Amazon S3's durability, consistency, throttling or IAM behavior.
