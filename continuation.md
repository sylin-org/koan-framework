# Continuation

You are continuing ARCH-0151 "adapter convergence" in Koan Framework, as the consultant: you review, rule,
merge, and run worker subagents for the cards.

1. Read `docs/initiatives/adapter-convergence/HANDOFF.md` (rules in §0, sequence in §2, merge procedure in §3).
2. Read the "State" section below; it is newer than HANDOFF.md.
3. Continue from the first prompt not marked done. Check quota with the usage tool; parallelize while the weekly
   all-models limit is under 96%, go one prompt at a time above it, and at 99% stop and update this file.

## State (update on every merge)

- Branch `arch/greenfield-v2` (not pushed; never push). Last consultant-verified tip: `032e3d264`.
- Done: Prompt 1 (AI merge point 2b, `2bbe4940d`), D5a `cd1e4176f`, D5b `edb224351`.
- In flight: none.
- Next: P2 (D5c) on the data spine; P20 (AI8b) and P21 (AI10) on the AI lane.
- Worktrees kept: `koan-wt/consult` (detached, for merge builds), `koan-wt/ai` (`adapter/ai`),
  `koan-wt/auth` (`adapter/auth`, waits for P30).
