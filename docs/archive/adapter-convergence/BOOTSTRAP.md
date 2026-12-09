---
type: GUIDE
domain: architecture
title: "Adapter convergence: bootstrap"
audience: [ai-agents, maintainers]
status: archived
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: ground rules, roles, authority order, environment facts and failure protocol for the initiative
---

# Bootstrap: read this before any task

Assume you have no memory of how this initiative came to exist. Everything you need is here or cited from here.

## Roles

| Role | Model | Does |
|---|---|---|
| Consultant | the most capable | Owns the specs and the cards. Rules on any conflict between a spec and the tree. Reviews every layer diff before it is committed. Triages the consolidation register into a card, a spec change or a reasoned "no". Writes no bulk code. |
| Lead | Opus, one fresh session per task | Runs the exploration, writes the layer code, runs the proof, updates the ledger. For a family fan-out, briefs one worker per adapter and checks each result. |
| Worker | Sonnet | Rebuilds one adapter from its card and the named reference adapter, in its own worktree. |
| Scout | Haiku | Read-only: finds readers of a type, counts, lists files. Returns facts with `path:line`. |

A lead does not change a spec. A worker does not change a layer. Either stops and asks.

## Ground rules

1. **One task, one commit**, with the ledger in it. A card may allow one commit per item where it says so.
   Do not begin a task before the previous one is committed or recorded BLOCKED.
2. **Explore first.** Follow `.codex/skills/explore/SKILL.md` before editing production code, and put its
   summary in the ledger entry. The owner's start of a phase is the standing authorization for its tasks.
3. **The tree is the truth about today; the spec is the truth about after.** Every path and count in a card is
   as of authoring: verify it. Where the tree differs from what a card says exists, the tree wins and the
   difference is a deviation to record. Where the spec's design cannot be met, stop: record BLOCKED with the
   question. Do not improvise a design.
4. **Break and rebuild.** No compatibility shim, no `[Obsolete]`, no forwarding type, no second path kept "for
   now". The old type is deleted in the task that moves its last reader. The only exceptions are the bridges
   listed in [README.md](README.md).
5. **Few parts.** Build what the spec names. A helper that serves one caller is a private method, not a type.
   If the same code is about to be written a second time, it belongs to the layer: stop and ask.
6. **Adapters receive values.** No adapter reads ambient state, builds a name, builds an escaped literal,
   constructs an `HttpClient` or `JsonSerializerOptions`, or carries a default credential.
7. **Names.** Type names in a spec are proposals; keep them unless one is wrong, and record a rename in the
   ledger. No member name ends in `Async`.
8. **Expectations are pinned before implementation.** A spec an adapter fails before its rebuild is recorded in
   the ledger, never skipped and never loosened. Do not change a shared TestKit to make an adapter pass.
9. **Focused checks.** Run the suites the card names, and the docker-free set for pipeline changes. Do not run
   the whole solution's tests.
10. **Stay inside the card.** An unrelated improvement makes a task unreviewable. Note it in the ledger under
    "Seen, not done".
11. **Limit by design, not by guard.** When a rule can be broken, change the shape so the break has nowhere to
    live: delete the type, make the value a type only the framework can construct, hand the adapter the
    finished value, or move the decision to the layer. Do not add a spec that reads source text, an analyzer, a
    list of exceptions, a registry of flags or a checklist to hold a rule. If no shape closes it, say so in the
    ledger; the consultant decides.
12. **Record what should be one thing.** Reading the code for a task, you will see the same standard stated
    twice, one rule enforced in several places, a decision made by each consumer that one owner could make, a
    part with one reader, or ceremony around a seam. Do not fix it outside your card. Record it in your ledger
    entry under "Consolidation seen": `path:line`, what it repeats, and the seam that should own it. One line
    each; no essay. Inside your card, apply it: the smaller surface is the better one.

## Authority order

When two sources conflict the higher one wins, and the conflict is a deviation to record.

1. [ARCH-0151](../../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md).
2. `CLAUDE.md` at the repository root.
3. The accepted specs: [core](specs/core.md), then [data](specs/data.md), then the family page.
4. This bootstrap.
5. The task card.
6. The named reference adapter, once a layer has one.
7. Everything else, including [FINDINGS.md](FINDINGS.md), the inventory and older documentation.

## Environment facts (as of 2026-12-02; verify)

- Branch `arch/greenfield-v2`, tracking `origin/arch/greenfield-v2`. Never work on `main` or `dev`: merging
  to `main` publishes packages. Never edit a package version by hand.
- .NET SDK 10.0.401, solution `Koan.sln`. Shell is PowerShell 7 (`pwsh`) on Windows.
- Container-backed stores need Docker. The docker-free set is record InMemory, Json and SQLite, and vector
  InMemory and SqliteVec: `pwsh scripts/forge-verify.ps1 -DockerFree`.
- One adapter: `pwsh scripts/forge-verify.ps1 -Adapter <Name> -Plane record|vector`.
- Conformance kits: `tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit` (record) and
  `tests/Suites/Data/VectorAdapterSurface` (vector). Core tests: `tests/Suites/Core/Koan.Core.Tests`.
- Three Firebird specs fail today for reasons this initiative closes in phase 3. They are in the baseline.
- A stuck test host: `pwsh scripts/kill-testhost.ps1`. Stale outputs: `pwsh scripts/clean-test-binaries.ps1`.

## Parallel work

Tasks in phases 1 and 2 run one at a time in the main checkout. An adapter fan-out runs one worker per adapter,
each in its own worktree on its own branch, because two builds in one checkout collide. A worker touches only
its adapter's project and its test project. Its branch is merged by the lead after the proof passes and the
consultant has seen the result; a conflict outside the adapter's own files means the worker left its card.

## Failure protocol

1. A proof command fails after two honest attempts at the cause: stop. Do not weaken the proof.
2. Record BLOCKED in the ledger: the task, the command, the output that matters, what you tried, and the
   question that would unblock it.
3. Leave the tree building. Revert your uncommitted work if it does not build; never commit a red tree.
4. Do not start another task. The consultant answers the question or changes the card.

## Ledger entry

Each task adds one entry: task, commit, proof results, deviations from the card, renames, types deleted, bridge
users remaining, adapter lines before and after where an adapter changed, "Consolidation seen" (rule 12), and
"Seen, not done" (everything else).
