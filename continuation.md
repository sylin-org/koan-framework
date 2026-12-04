# Continuation

You are continuing ARCH-0151 "adapter convergence" in Koan Framework (.NET 10): rebuilding every adapter family
(data, AI, auth, vector, relational, document, key-value) on shared layers. You act as the consultant: you rule on
design questions, review, merge, and run worker subagents (cheaper models) for the cards.

## Read, in this order

1. `CLAUDE.md` (project laws) and `docs/MEMORY.md`.
2. `docs/initiatives/adapter-convergence/HANDOFF.md`: §0 rules every worker inherits, §2 the numbered prompts in
   order, §3 the merge procedure. Its tables mark what is done.
3. The State section below; it is newer than HANDOFF.md.
4. For any card: `BOOTSTRAP.md`, the card in `tasks/`, the cited `specs/`, the `LEDGER*.md` rows.

## How to work

- Quality bar: lean, greenfield, break and rebuild, no shims, one home for state, limit by shape rather than by
  guards. No `Async` suffix on Koan surfaces. One commit per slice, no attribution lines, never push.
- Proof per slice is light: build plus the touched projects' fast suites. Docker matrix, forge and docs-lint only at
  merge points. After each merge: `dotnet build Koan.sln` in the clean worktree `E:/repo/github/sylin-org/koan-wt/consult`
  (detached; `git checkout -- .` first).
- Workers stop under §0.8 with design questions when a card is underspecified. Rule briefly (write rulings under the
  card), then resume the same worker with the rulings.
- Watch the weekly quota (usage tool). Fable usage also counts against the all-models limit. Parallelize under
  96%; serial above; at about 97% start nothing new, merge, bring `dev` up, build and test, update this file.

## Current checkpoint (2026-12-04)

Local `dev` and `arch/greenfield-v2` share this checkpoint. The active checkout is on `dev`.
Use low-effort workers for bounded implementation and keep architectural rulings and integration
with the coordinator.

- Data D1–D4, D5a (`cd1e4176f`), D5b (`edb224351`), D5c1 (`41ce9a160`), D5c2/InMemory
  (`a23118e17`) and D5e/JSON (`9ef327dfb`) have landed. The captured-context cache correction
  (`1a4e568ee`) passed 162 cache tests over the new primitive path. Twelve record connectors still
  use the legacy path.
- **P5/D5f is complete.** Core dependency rebinding is `6baf4da47` (580 Core tests).
  Stable `data:default` cutover is `bc69361b5` (1,023 Data Core, 18 Cutover and 56 Catalogue tests).
  Bounded catalogue rebuilds and row stamps are `3d03dff73` (1,581 tests across seven suites).
  The final solution build passed. The previous local drafts were not merged.
- **D5g completed in `244ccc34f`.** JSON stores and locator were consolidated, and the factories retain
  their contract members. Solution build passed. JSON 48, InMemory 62, and Cutover 18 passed.
  R78 remains open for D9's ownership move.
- **Resume at D9.** Its open provisioning question is at the end of `tasks/phase-2-data.md`.
  The existing step learns whether creation is necessary inside the step, but D9 requires the gate
  before it. Resolve the ruling before Core or Data changes. After D9, complete the architecture
  review before D6, then D7, D8 and the phase 2 close.
- **AI P24 is complete.** AI8b (`e0325a5b0`), AI10 (`7fba94307`), AI12 (`d6db73528`), AI13
  (`853e3512b`), RA16 (`dbf09a4b0`), RA19 (`e9bf46374`) and RA3 (`e893d1399`) are integrated.
  The detached checkout built the full solution at `8ea63bc4a` with zero errors and 13 warnings.
  Twelve AI and Data.AI suites passed 1,047 tests with nine opt-in skips. Docker-free Forge passed
  74/74 across five adapter/plane combinations. Docs lint reported zero errors and 2,402 warnings.
  The five completed AI worktrees have been retired. AI14 follows phase 2.
- Auth: A1–A8 merged; A9 waits on D8 (HANDOFF P30 creates a fresh worktree).
- Phase 3 (relational, document, key-value, vector): cards written, not started; start after phase 2 closes.
- Phase 5: remove bridges (`LegacyPath`, `LegacyStoreAmbient`, `CurrentDataOperation`), one full test run, squash
  `f16b0a731` and `a22e03763`, end state only `main` and `dev`.
- Known failures, not regressions: CouchDb 28/29, Firebird 23/27 (R57), Postgres 77/78 (R74); Milvus skipped.
- The main checkout keeps two modified `tests/Suites/Communication/*/koan.lock.json` files; never stage them.
- Use `git worktree list` for the active checkouts and `koan-wt/consult` for merge proofs.
  The `tangent-space/.local/upstream` worktree belongs to another project.
