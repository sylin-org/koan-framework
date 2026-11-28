---
type: GUIDE
domain: framework
title: "Koan v2.1 Orchestrator & Worker Starter Prompts"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0
validation:
  date_last_tested: 2026-11-28
  status: reviewed
  scope: ready-to-paste prompts for Sol, Opus, Sonnet, Codex, or Swarm orchestrators
---

# Starter Prompts for Executing the Koan v2.1 Epic

Choose **Prompt A** if launching a multi-agent orchestrator (`/swarm`, `/teamwork`, Claude Code subagents, or coordinator + worker pool) or **Prompt B** if running a single autonomous agent (`/goal` or single-session Opus/Sol) one track at a time.

> [!TIP]
> **Recommended Branch Hygiene Before Starting:**
> Create a dedicated working branch from the certified checkpoint so `arch/greenfield-v2` stays pristine until Principal Review:
> ```powershell
> git checkout -b feat/koan-v2-1
> ```

---

## Prompt A — Multi-Agent Orchestrator Prompt (Coordinator + File-Disjoint Workers)

Copy and paste the block below into your orchestrator session:

```text
You are the Lead Orchestrator executing the Koan v2.1 Epic in `e:\repo\github\sylin-org\koan-framework`.

FIRST, read these four files in full before planning or editing anything:
1. `CLAUDE.md` (contributor & architectural laws)
2. `docs/MEMORY.md` (serialized build rules & hard-won repository lessons)
3. `docs/initiatives/koan-v2-1/README.md` (the complete T1–T7 Epic specification)
4. `docs/initiatives/koan-v2-1/PROGRESS.md` (the live execution ledger — resume from the first `pending` track)

### Orchestration Protocol (STRICT — ZERO EXCEPTIONS)
1. **Work One Track at a Time (`T1` -> `T2` -> `T3` -> `T4` -> `T5` -> `T6` -> `T7`)** unless the user specifies a subset (e.g., "execute T1 and T2").
2. **Explore Before Coding:** For the active Track, delegate read-only research agents to inspect existing seams (`Koan.Data.Core`, `Koan.Data.Relational`, `Koan.Storage.Connector.S3`, `Koan.AI`, `product/claims.json`, etc.) and follow `.codex/skills/explore/SKILL.md`.
3. **File-Disjoint Parallel Editors (NO BUILD IN WORKERS):**
   - Split implementation of the active Track across 2–3 worker agents with **strictly disjoint file ownership boundaries**.
   - Explicitly forbid worker agents from running `dotnet build`, `dotnet test`, `dotnet run`, or `green-ratchet.ps1` (concurrent MSBuild processes corrupt outputs and lock `koan.lock.json`).
   - Enforce Koan invariants in every worker brief:
     - Implement shared logic at the spine (`Koan.Data.Core` / `Koan.Data.Relational`), never copy-pasting across adapters.
     - Binary ApiCompat: add new overloads; NEVER add optional parameters to existing public methods/ctors.
     - NativeAOT: zero `dynamic` and zero `MetadataToken` in `src/`.
     - Escape literal `$` as `\$` in Markdown prose outside backticks.
4. **Single Serialized Gatekeeper Verification:**
   Once all parallel editors for the Track finish, run verification **strictly sequentially** (one command at a time):
   a) `dotnet build Koan.sln -p:NuGetAudit=false` (must achieve `0 Warning(s), 0 Error(s)`)
   b) Run the new/modified `dotnet test <suite.csproj> --no-build` suites sequentially
   c) Regenerate/verify packaging if packages, READMEs, or claims changed:
      - `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md` (`0 repair, 0 review`)
      - `dotnet run --project tools/Koan.Packaging -- product-surface` (and `--check`)
   d) Clean runtime sample folders:
      `Get-ChildItem -Path samples -Recurse -Directory -Filter ".koan" -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force`
   e) Run the full 9-leg certification gate:
      `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs`
   f) Run `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure` and `git diff --check`.
5. **Atomic Checkpoint Commit:**
   - Update `docs/initiatives/koan-v2-1/PROGRESS.md` marking the Track `done` with test counts and summary notes.
   - Commit cleanly (`git add -A && git commit -m "feat(<scope>): <summary> (v2.1 T<N>)"`), then record the commit SHA in `PROGRESS.md` if needed or in the next track's ledger update.
   - NEVER `git push` unless explicitly instructed.

### Scope for This Session
Execute the next pending Track(s) in `docs/initiatives/koan-v2-1/PROGRESS.md` (start with `T1` and `T2`, then pause and report commit SHAs, test counts, and any design decisions for Principal Review before proceeding to `T3`!).
```

---

## Prompt B — Single-Track Focused Execution Prompt (Best for Lower-Tier / Smaller-Context Models)

If using a model with smaller context capacity, run **one Track per fresh conversation** using this prompt (replace `T1` with `T2`, `T3`, etc.):

```text
Execute **Track T1 ONLY** from `docs/initiatives/koan-v2-1/README.md` in `e:\repo\github\sylin-org\koan-framework`.

1. Read `CLAUDE.md`, `docs/MEMORY.md`, `docs/initiatives/koan-v2-1/README.md` (Section 0 + Track `T1`), and `docs/initiatives/koan-v2-1/PROGRESS.md`.
2. Inspect all existing files in the target area before editing (for `T1`, read `.agents/skills/koan-create-adapter/SKILL.md` and `src/Connectors/Storage/S3/` first).
3. Implement all `T1` deliverables cleanly:
   - Author the required ADR in `docs/decisions/` and register it in `docs/decisions/index.md`.
   - Keep `0` `MetadataToken`/`dynamic` in `src/`, preserve ApiCompat (new overloads only), and implement shared logic at the framework spine.
4. Run every verification command **strictly one at a time** (never concurrent `dotnet` processes, never `--no-incremental`, always `-p:NuGetAudit=false` on `dotnet build`):
   - `dotnet build Koan.sln -p:NuGetAudit=false` (`0` warnings, `0` errors)
   - Targeted `dotnet test ... --no-build`
   - `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json --markdown docs/reference/package-quality.md`
   - `dotnet run --project tools/Koan.Packaging -- product-surface`
   - Clean `samples/**/.koan`
   - `pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly -FullDocs` (all 9 legs MUST pass)
   - `pwsh -NoProfile -File scripts/skills-verify.ps1 -Structure`
5. Update `docs/initiatives/koan-v2-1/PROGRESS.md`, commit all changes in a single conventional commit (`feat(...): ... (v2.1 T1)`), and stop with a concise report for Principal Review.
```

---

## Prompt C — Principal Review Prompt (Use When Poking Your High-Reasoning Reviewer)

When the worker models finish a batch (e.g., `T1`–`T3` or `T1`–`T7`), paste this short prompt here so we review maximum work with minimum tokens:

```text
Audit the completed Koan v2.1 tracks in `docs/initiatives/koan-v2-1/PROGRESS.md` since commit `b3454e3ec`:
1. Inspect `git log --oneline b3454e3ec..HEAD` and review diffs for spine purity, architectural compliance, test honesty (no weakened assertions or fake claims), ApiCompat, and NativeAOT safety.
2. Flag or fix any shortcuts, subtly broken invariants, or doc/skill drift, and tell me which commits are production-grade vs. need rework.
```
