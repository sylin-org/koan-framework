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

## State (2026-12-03, work in progress)

- The data spine is on `arch/greenfield-v2`. `dev` is at the prior integration point, `1c0321c51`.
- D1�D4, D5a (`cd1e4176f`), D5b (`edb224351`) and D5c1 (`41ce9a160`) landed. The D5b review
  (`69bff9e58`) and D5c1 captured-cache-context correction (`f04cc0cb3`) are on `codex/d5c1-cache-review`.
  Integrate both after the D5c2 proof and before D5e. See the rulings in `tasks/phase-2-data.md`.
- P3/D5c2 is in implementation and proof in the main checkout. Data then proceeds through D5e, D5f, D9,
  D6, D7, D8 and phase 2 close/review.
- AI8b (`e0325a5b0`) and AI10 (`7fba94307`) were proved together on `adapter/ai` at `b229ad9bd`:
  seven suites passed 952 tests with nine opt-in live skips. AI12 (`d6db73528`) joined the lane at
  `8f042cfa7`; AI13 is in proof. P24 includes shared failure and sampling convergence (RA3 and RA19)
  and the integration matrix. AI14 follows phase 2.
- Auth: A1–A8 merged; A9 waits on D8 (HANDOFF P30 creates a fresh worktree).
- Phase 3 (relational, document, key-value, vector): cards written, not started; start after phase 2 closes.
- Phase 5: remove bridges (`LegacyPath`, `LegacyStoreAmbient`, `CurrentDataOperation`), one full test run, squash
  `f16b0a731` and `a22e03763`, end state only `main` and `dev`.
- Known failures, not regressions: CouchDb 28/29, Firebird 23/27 (R57), Postgres 77/78 (R74); Milvus skipped.
- The main checkout keeps two modified `tests/Suites/Communication/*/koan.lock.json` files; never stage them.
- Use `git worktree list` for the active checkouts and `koan-wt/consult` for merge proofs.
  The `tangent-space/.local/upstream` worktree belongs to another project.
