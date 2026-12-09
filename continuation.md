# Continuation: close ARCH-0151 and ARCH-0152

> **Cold start.** If you were told to "work in continuation.md", do exactly this: read §1, find the first card
> in §3 that is not Done, do that one card, record it, commit, update §2 and §3, then take the next card. Stop
> at a card boundary when a card says stop, when you are unsure, or when quota runs low.

## 1. Read first, in this order

1. `CLAUDE.md`: the law of this repository.
2. `docs/initiatives/adapter-convergence/HANDOFF.md` §0: the nine rules every card inherits.
3. `docs/initiatives/adapter-convergence/tasks/phase-5-close.md`: **the cards.** Its opening section says what
   was found on 2026-12-08 and why the order is what it is.
4. `docs/initiatives/adapter-convergence/LEDGER.md`: "RESUME HERE", the status table, the register, "Owner
   decisions". The ledger is right when it and anything else disagree.
5. `docs/MEMORY.md` when something behaves oddly: most oddities here have been met before.

Do not read the whole ledger or every spec. Read what the card cites.

## 2. State (2026-12-09)

- Workspace `E:\repo\github\sylin-org\koan-framework`, branch `dev`. .NET 10, Windows, PowerShell 7. The owner prefers
  realignment over patches.
- Local `dev` is far ahead of every remote. **Never push.** The owner decides when (ledger, decision `O1`).
- **Everything in the queue is implemented.** ARCH-0151 (nine adapter kinds, the bridges deleted, the HTTP source
  tool, the explicit-intent owner) and ARCH-0152 (`M1` to `M4` done, `M5` is `Z2`, `Z3` and `C2`; §2 amended to "facets by concern" and §3 reduced)
  are marked Implemented. ARCH-0153 items 1 and 8 are delivered; items 2 to 7 are a backlog (decision `O3`).
- **What was proved.** `C1` ran the whole tree on 2026-12-09: 10,689 specs, four convergence regressions found and
  fixed. Every card from `RW2` on (the read window, `F1`, `F2`, `ZG`, `E8`) was built and compiled in batch mode, with
  its proof deferred (owner instruction, 2026-12-09: implement, compile, cluster, then test once). Each ledger entry
  lists what the clustered pass must prove.
- **What remains is `C2`, and it is running now:** the clustered test pass over the final tree; triage of its failures
  (convergence regression, known before 2026-12-02, or environment); closing or deferring every register row; the
  product-surface and archive steps in the `C2` card. Card `F4` (the six commonalities of the non-HTTP factories, in
  the `F3` ledger entry) is proposed and waits for the owner.
- `Z2` found 33 of 51 adapters above twice their estimate. The owner accepted the gap with revised estimates (`O5`);
  eight adapters have a row in `docs/engineering/deferred-capabilities.md` section 9.
- `Z3` is done in part. Not done: `FINDINGS.md` statuses, a rewrite of `adapter-standards.md`, the adapter skill and
  its new references, `package-quality.json` and the connector matrix, the `VectorCaps` text in two vector docs, and
  the deletion of three dead public types (`R87` to `R89`). The ledger's `Z3` entry has the list.

## 3. Queue

Cards are in `docs/initiatives/adapter-convergence/tasks/phase-5-close.md`. One at a time, top to bottom.

| # | Card | What it does | Model | State |
|---|---|---|---|---|
| 1 | `Z0` | Clean tree, green build | any | Done (`d437cce49`: clean tree, build 0 errors) |
| 2 | `S1` ⚑ | One stream algorithm; the streaming fake becomes a store | Opus | Done; reviewed 2026-12-08, not clean: verified findings fixed in `S1R` (row 11a) |
| 3 | `S2` | The last legacy fakes | Sonnet | Done (build 0 errors; Data.Core 1066/1066; Redis cache 23 + 1 skipped) |
| 4 | `Z1` | Delete the bridges | Sonnet | Done (`7485ef750` core, `37c7db196`, data commit; exit grep empty; Data.Core 1069/1069 (four bounded runs)) |
| 5 | `M3` | No ambient read below the entry | Sonnet | Done 2026-12-08 (five below reads removed; register `R90`, `R91`) |
| 6 | `T1` | Test hosts: measure one boot | Sonnet | Done (TEST-HOSTS.md §1) |
| 7 | `T2` ⚑ | Test hosts: the test host shape, tables at boot per host | Opus, owner `O7`, `O8` | Done (reduced; `R92`, workers to `T5`) |
| 8 | `T3` | Test hosts: discovery once per process | Sonnet | Done (`bb90cc612`) |
| 9 | `T4` ⚑ | Test hosts: the host owns its scope (parallel runs safe) | Opus, owner `O9` | Done (`aa216f64e`, `54fa60404`, `1dc9aea4d`, `b42a61b8b`, `6b65dfa4b`; 95/96 Docker-free suites in 7 m 24 s) |
| 10 | `T5` | Test hosts: the remaining process state moves into the host | Sonnet | Done (core `9ad04aa70`, `8914b4b71`, `593e36eee`, `f61774a7a`, `aa9126613`; 95/96 Docker-free suites in 7 m 23 s) |
| 11 | `T6` | Test hosts: one host per shape, parallel runs on | Sonnet | Done 2026-12-08 (`59da00bde`); O17 delivered in it |
| 11a | `S1R` | The S1 review's verified findings (see the T5 ledger entry) | Opus | Done 2026-12-08 (`fb1cd48c2`) |
| 12 | `C1` ⚑ | Certification of the converged tree | Haiku runs, Opus triages | Done 2026-12-09 (10,689 specs; four regressions fixed, register `R102`, `R103`, `R104`) |
| 13 | `RW1` | Read window: acceptance specs, red | Sonnet | Done (`24f1c1fff`, `6f457e74f`) |
| 14 | `RW2` ⚑ | Read window: the window as a contract axis | Opus | Done (`f5df1957f` and review) |
| 15 | `RW3` ⚑ | Read window: the plan | Opus | Done (`bf36586e3` and review) |
| 16 | `RW4` ⚑ | Read window: one executor, the continuation machine | Opus | Done (`5ebe27c0f` and review) |
| 17 | `RW5` | Read window: consumers off their own planners | Sonnet | Done (`8de5fde52` to `e60a05f89` and review) |
| 18 | `RW6` | Read window: deletions | Sonnet | Done (`de7539aec` and review) |
| 19 | `RW7` ⚑ | Read window: sorted streams seek (`R79`) | Opus, owner `O4` | Done (`0af3ec27f` and review) |
| 20 | `F1` ⚑ | The HTTP source tool, on Qdrant and Weaviate | Opus | Done (`36887125a`, `bdb3ea1ae`, `cb27227aa`) |
| 21 | `F2` | Port Chroma, Milvus, the search-engine base, CouchDB | Sonnet | Done (`0a312e53f` to `a672aa0f6`) |
| 22 | `F3` ⚑ | Non-HTTP factories: measure and propose, no code | Opus | Done (proposal `F4` in the ledger; the owner decides whether it runs) |
| 23 | `E8` | Failure by code in RedisVector and MongoAtlasVector | Sonnet | Done (`86cee0437`, `051049cbc`) |
| 24 | `Z2` | Measure against the baseline | Haiku | Done 2026-12-09 (33 of 51 adapters above twice the estimate; `O5` applied; `deferred-capabilities.md` section 9) |
| 25 | `Z3` | Documents, skills, records | Sonnet | Done in part 2026-12-09 (ledger entry lists what is not done) |
| 26 | `C2` ⚑ | Final certification and close | Opus | **Running now: the clustered test pass.** Then triage, close or defer every register row, archive |

**A ⚑ card** holds a design ruling or a review. If you are not an Opus-class model, you may still do `Z0`,
`S2`, `Z1`, `M3`, `T1`, `T3`, `T5`, `T6`, `RW1`, `RW5`, `RW6`, `F2`, `E8`, `Z2`, `Z3` and the running part of `C1`. At a ⚑ card you cannot do, stop and
report that the queue waits for it.

**After each card:** set its row here and in the ledger's status table to Done with the commit hash and one
line of proof, update the ledger's three "RESUME HERE" lines, and commit the ledger in the same commit as the
work.

## 4. Rules that are easy to break

1. **One build or test run at a time.** Every project builds into one shared output path outside the tree.
   Check for a running `dotnet` build or a `Koan.Tests.*` process before you start one.
2. **Always** `dotnet build Koan.sln --no-restore -p:NuGetAudit=false`. Never `--no-incremental`.
3. **Bound every test run.** Start long runs in the background with a time limit and keep the full output.
   `Koan.Tests.Data.Core` reboots a host about thirty times in its streaming class: give it fifteen minutes at
   most. On 2026-12-08 an unbounded run of that class reached 20 GB of memory.
4. **Proof is light per card** (HANDOFF §0.6): build plus the suites the card names. The wide runs are `C1`
   and `C2` only. No reruns unless you are chasing a failure.
5. **Core commit isolation** (HANDOFF §0.5): a change under `src/Koan.Core*` or `src/Koan.Testing` is its own
   commit with only those paths. Check with `git show --stat HEAD`.
6. **Commits:** conventional style as in `git log`, the card in parentheses, for example
   `refactor(data): one stream algorithm (adapter convergence phase 5, S1)`. No attribution or co-author
   lines. Never hand-edit a package version.
7. **Stop on doubt** (HANDOFF §0.8): if a card conflicts with the code, write the question under "Open design
   questions" in that card's ledger entry and stop. Do not invent a design, and do not widen a card.
8. **A rule is held by a shape.** Do not add a spec that scans source text, an analyzer, or a list of allowed
   exceptions.
9. **No `Async` suffix** on a Koan member. **No `new JsonSerializerOptions`** in a connector.
10. **Docker is yours to manage** for connector proofs: one adapter at a time, remove stale containers.
11. **Before every ledger commit:** `pwsh scripts/docs-lint.ps1` with 0 errors and
    `pwsh scripts/skills-verify.ps1 -Structure`.

## 5. What the owner decides, not you

These are recorded in the ledger under "Owner decisions" as `O1` to `O9`. None blocks the queue before the
card named beside it.

| # | Question | Blocks |
|---|---|---|
| `O1` | Back up `dev`: push to a remote branch, or keep it local | nothing; a risk while open |
| `O2` | Amend ARCH-0152 §2 to "facets by concern" as PLAN.md M2c found | decided 2026-12-08 (amend); applied in `Z3` |
| `O3` | ARCH-0153 items 2 to 7: do now, or hold as a backlog pulled by need | decided 2026-12-08: hold as a backlog |
| `O4` | How null sort values are segmented when a sorted stream seeks (`R79`); reframed by the read window | decided 2026-12-08: declared placement; built in `RW7` |
| `O5` | The size gap after `Z2`: accept with revised estimates, or new cards | decided 2026-12-08: accept; applied in `Z2` |
| `O6` | What `dev` becomes on release (2.x or a new major), and the compatibility text in `CLAUDE.md` | release, after `C2` |
| `O7` | The test host's default store: InMemory, or SQLite in memory per host so SQL paths stay tested | decided 2026-12-08: the recommendation in the ledger |
| `O8` | Which Entities boot readies a table for: every Entity the host composed, or only those on its default route | decided 2026-12-08: the recommendation in the ledger |
| `O9` | A hostless Entity call (no host scope in the flow): throw `MissingHost`, or the entry point always enters the scope so it cannot happen | decided 2026-12-08: the recommendation in the ledger |
| `O18` | Card `F4` (the `F3` proposal in the ledger): run it, and when | nothing in this queue |
