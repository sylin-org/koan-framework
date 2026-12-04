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

## Wind-down checkpoint

Local `dev` and `arch/greenfield-v2` share this checkpoint. The last production merge is
`8ea63bc4a`. The active checkout is on `dev`. All worker assignments have stopped. On resumption, give bounded implementation work to the cheapest model
available (Haiku or Sonnet at low effort); keep architectural rulings, reviews and merges with the coordinator.

- Data D1–D4, D5a (`cd1e4176f`), D5b (`edb224351`), D5c1 (`41ce9a160`), D5c2/InMemory
  (`a23118e17`) and D5e/JSON (`9ef327dfb`) have landed. The captured-context cache correction
  (`1a4e568ee`) passed 162 cache tests over the new primitive path. Twelve record connectors still
  use the legacy path.
- **Resume with P5/D5f, following the review amendments at the end of the D5 card** (`tasks/phase-2-data.md`,
  2026-12-04). Two drafts exist and neither is to be merged as is:
  - R73: `codex/d5f-default-node` `8b3f55d7c` (unbuilt) uses a run-time `Func<string>` dependency, a bare `catch`
    and a silent cycle drop. Replace it with an explicit `AdapterGraph.Rebind` that refuses cycles by throwing.
  - RS8: `codex/catalogue-stream` `ed8925410` (in `koan-wt/cache-review`; catalogue suite 56/56) still keeps every
    identity seen in memory. Replace that with a mark-and-sweep stamp on catalogue rows, then add the early-yield,
    Json, InMemory and race proofs.
- After D5f: D5g (R78, the factories cut and stores renamed), then D9 and its architecture review, D6 (also closes
  R77, the second capability home), D7, D8 and the phase 2 close.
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
