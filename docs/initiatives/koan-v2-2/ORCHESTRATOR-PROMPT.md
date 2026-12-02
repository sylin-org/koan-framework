---
type: GUIDE
domain: framework
title: "Koan v2.2 Multi-Agent Orchestrator Prompts (Anti-Bureaucracy Edition)"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.1
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: turnkey multi-agent orchestration prompts for Opus, Sonnet, Codex, or Swarm coordinators
---

# Koan v2.2 Multi-Agent Orchestrator Prompts (`V1` → `V5`)

## Why This Prompt Enforces Subagent Orchestration

Single-agent execution on large reasoning models wastes tokens debating hypotheticals, runs redundant mid-flight builds, and invents bureaucratic meta-tests (such as 70-line source-text scanner specs that duplicate `scripts/aot-lint.ps1`).

Run `Koan v2.2` in **two clean Batches** (`Batch A: Tracks V1 + V2 + V3`, `Batch B: Tracks V4 + V5`) — or paste the **Master All-Tracks Orchestrator Prompt** below if your harness manages context cleanly across subagents.

---

## Master Multi-Agent Orchestrator Prompt (Paste into Opus / Coordinator)

```text
You are the **Lead Orchestrator** executing the **Koan v2.2 Epic** (`Tracks V1 -> V5`) in `e:\repo\github\sylin-org\koan-framework` on branch `arch/greenfield-v2`.

### HARD ORCHESTRATION & ANTI-BUREAUCRACY RULES (READ FIRST — NON-NEGOTIABLE)

1. **YOU ARE AN ORCHESTRATOR, NEVER A SOLO CODER:**
   - Do NOT implement tracks yourself in one monolithic context!
   - Every Track (`V1` through `V5`) in `docs/initiatives/koan-v2-2/README.md` is ALREADY partitioned into **2 strictly file-disjoint Work Packages (`WP-V*a` and `WP-V*b`)**.
   - For each Track: spawn `WP-V*a` and `WP-V*b` **in parallel in a single turn** as focused worker subagents (use a fast coding model tier such as `sonnet` / `flash` where selectable instead of max-effort reasoning).
   - Give each worker ONLY: (a) its exact owned file paths, (b) the exact spec for its work package from `docs/initiatives/koan-v2-2/README.md`, and (c) the rule: **"Edit only owned files. Run ZERO dotnet build, dotnet test, git, or pwsh commands."**

2. **KILL BUREAUCRACY & LOW-VALUE CEREMONY:**
   - **FORBIDDEN:** Never write C# tests that scan `.cs` files on disk (`*GuardSpec.cs`), inspect reflection metadata/visibility, or re-test what `scripts/aot-lint.ps1` and `Koan.Packaging` already enforce!
   - **STRICT TEST BUDGET:** At most **1 concise behavioral spec file (`<= 140` lines, `2-4` `[Fact]`s)** per work package exercising the real runtime behavior end-to-end. No sprawling 400-line fixtures, no essay-length XML comments on test helpers.
   - **NO PUNTED `Skip` TESTS:** Never add `[Fact(Skip = "Escalated...")]`. If a test fails, read the 30 relevant lines of production code, fix the root cause directly, and re-run that single filtered test.
   - **NO REDUNDANT GATES:** Never run `dotnet build` or `green-ratchet.ps1` inside workers or multiple times per Track. Run **one** `dotnet build Koan.sln -p:NuGetAudit=false` after both parallel workers finish, **one** targeted `dotnet test <affected.csproj> --no-build --filter ...` pass, and **one** `green-ratchet.ps1 -CoreOnly -FullDocs` right before committing the Track.

3. **CHECKOUT & FRAMEWORK LAWS:**
   - Before starting any Track, verify `git status --porcelain` is empty. If another session works concurrently, use `git worktree add`.
   - Before each `git commit`, inspect `git diff --cached --name-only` to confirm only Track-owned + regenerated files are staged. Never `git push`.
   - Obey `CLAUDE.md`: zero `Async` suffixes on new public members; zero `dynamic`, `MetadataToken`, or unguarded value-type `MakeGenericMethod`/`MakeGenericType`; additive public APIs only (new overloads or `init` properties — never add optional parameters to existing public methods); connectors log only via `KoanLog`; escape literal `$` as `\$` in Markdown prose outside backticks.

---

### Mandatory Startup Read (Keep Minimal — Do NOT Read the Whole Repo!)
Read ONLY these 3 files in your coordinator context before launching Track `V1` workers:
1. `CLAUDE.md`
2. `docs/initiatives/koan-v2-2/README.md`
3. `docs/initiatives/koan-v2-2/PROGRESS.md`
(Let each leaf worker read the specific `src/` and `tests/` files inside its own work package so your coordinator context stays lean!)

---

### Execution Loop (Repeat Cleanly for `V1`, `V2`, `V3`, `V4`, `V5` — One Atomic Commit Per Track)

For each Track `Vx` in order (`V1` -> `V2` -> `V3` -> `V4` -> `V5`):

1. **Preflight:** Confirm `git status --porcelain` is empty.
2. **Parallel Worker Fan-Out:** Spawn `WP-Vxa` and `WP-Vxb` in parallel in one turn with strictly disjoint file ownership as defined in `docs/initiatives/koan-v2-2/README.md` (zero builds/tests in workers).
3. **Fast Diff Review:** Inspect `git status --short` when both workers return to confirm disjointness and zero forbidden `*GuardSpec.cs` / `[Fact(Skip=...)]` bloat.
4. **Serialized Gatekeeper Pass (One Command at a Time):**
   - `dotnet build Koan.sln -p:NuGetAudit=false` -> must be `0 Warning(s), 0 Error(s)`.
   - Run ONLY the 1-3 modified test suites with `--no-build` (and `--filter` for new specs first).
   - For `V1`: also run `pwsh -NoProfile -File scripts/aot-lint.ps1` (verify `0` hazards / `0` warnings!) and `pwsh -NoProfile -File scripts/aot-verify.ps1 -Connectors Sqlite` -> must be GREEN.
   - If ADRs/docs/recipes changed (`V1`, `V2`, `V3`, `V5`): run `scripts/build-recipe-index.ps1`, `scripts/update-agent-skills.ps1`, `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md`, `-- product-surface --check`, and `-- outcomes --check`.
   - Clean stray sample `.koan` dirs, then run `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` (9/9 PASS) and `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure`.
5. **Ledger & Atomic Commit:**
   - Update `docs/initiatives/koan-v2-2/PROGRESS.md` marking `Vx` `done` with test counts, run `git diff --check`, stage, verify `git diff --cached --name-only`, and commit atomically:
     - `V1`: `refactor(aot): close remaining 7 non-Entity value-type generic hazards & remove duplicate scanner specs (v2.2 V1)`
     - `V2`: `feat(ai): add IAiMiddleware seam, portable reasoning options & startup election facts (v2.2 V2)`
     - `V3`: `feat(data): add MutateOrInsert, Data.Import, SubPartition, base-partition parity & version-fenced Move (v2.2 V3)`
     - `V4`: `feat(data,jobs,ai): add dictionary metabag filters, Columns diagnostics & bulk/jobs/logging polish (v2.2 V4)`
     - `V5`: `feat(build,docs): ship Koan.SourceConsumer MSBuild bundle, unmanifested module warning & guide (v2.2 V5)`

If your context window exceeds ~65% after committing `V3`, stop cleanly after `V3`'s commit and report the commit SHAs so a fresh coordinator session can pick up `V4` and `V5` from `PROGRESS.md`. Never `git push`.
```
