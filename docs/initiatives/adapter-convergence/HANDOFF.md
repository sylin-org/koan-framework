# Adapter convergence: handoff plan

Written 2026-12-03 when the consultant session ran short of quota. It closes work in flight and hands the rest
of ARCH-0151 to cheaper models as numbered prompts, run in order. Each prompt below is self-contained: paste it into
a new session whose working directory is `E:\repo\github\sylin-org\koan-framework` unless the prompt says otherwise.

**Lesson from the last run:** workers on a card often stop under §0.8 with design questions (D5c raised eight,
D5c1 four). That is correct behaviour; budget an Opus or frontier ruling pass per card that is not mechanical, and
answer by resuming the same worker so it keeps its context.

Suggested models: **Sonnet** for every card prompt; **Opus** only for the gate prompts marked ⚑ (they review a
design-heavy slice before the next one builds on it). Haiku is fine for proof-only reruns.

## 0 · Rules every prompt inherits

Every prompt starts with "Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`". The rules:

1. **Read first:** `docs/initiatives/adapter-convergence/BOOTSTRAP.md`, the card in `tasks/`, the spec sections it
   cites in `specs/`, and the family's `LEDGER*.md` rows. The card is the scope; do not widen it.
2. **Lean:** greenfield, break and rebuild, no shims, no compatibility layers, one home for state (projections read
   at the boundary, never a copy). Limit by shape, never by scanning guards or exception lists. Adapters own
   mechanics; pillars own policy; core owns generic law.
3. **Naming:** no `Async` suffix on Koan surfaces (only external contracts listed in `AsyncSuffixConformanceSpec`).
4. **Commits:** one commit per slice, conventional style as in `git log` (`feat(data)!: … (adapter convergence D5c)`).
   No attribution or co-author lines. **Never push.** Never hand-edit a package version.
5. **Core changes:** a change under `src/Koan.Core*` or `src/Koan.Testing` is its own commit holding only those
   paths; check with `git show --stat HEAD` before reporting the hash.
6. **Proof, light:** per slice, `dotnet build Koan.sln` plus the fast test suites of the projects you touched (and
   any reached by reflection or string names). Docker suites, forge, docs-lint and the wide matrix only at merge
   points (§3). No reruns unless chasing a failure. Known failures, not yours: CouchDb 28/29, Firebird 23/27 (R57),
   Postgres 77/78 (R74); Milvus skipped.
7. **Ledger:** on finishing a card, set its LEDGER row to Done with the commit hash and the proof run (one line).
   New debt gets a new `R` row; do not fix out-of-scope findings.
8. **Stop on doubt:** if the card conflicts with the code or spec, write the question under the card's
   "Open design questions" and stop; do not invent a design.
9. **Report:** one short message at the end: commit hash(es), proof counts, anything left.

## 1 · Close what is in flight (consultant or any Opus session)

| Lane | State at handoff | Close action |
|---|---|---|
| Data (main checkout, `arch/greenfield-v2`) | D5a done; D5b in proof | told to commit D5b and stop |
| AI (`adapter/ai`, worktrees `koan-wt/ai-8a`, `ai-9`, `ai-11`) | AI8a, AI9, AI11 running; two discovery commits ruled | told to commit all and stop |
| Auth (`adapter/auth`, `koan-wt/auth`) | A1–A8 merged; ledger commit `f5f0f879b` waits for A9 | idle |
| Phase 3 inventory sessions | cards written and merged | idle; may be archived |

**Prompt 1 is done:** `adapter/ai` (AI8a, AI9, AI11, the two discovery core commits) merged as `2bbe4940d`.
The consultant restored the local integration branch `adapter/ai` at `1c0321c51`. P20 and P21 resume their existing worktrees; new AI worktrees branch from `adapter/ai`. This replaces the historical worktree setup for P20–P23. AI open questions (Ollama `MaxBatch`, the model-pull
bound, the triplicated probe client, GLM's catalog and the duplicate `OpenAiWireDialect`) are in `LEDGER-ai.md`;
P20 settles the last two.

**Prompt 1 · Merge the AI lane (kept as the template for later merges).**
> Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`. In the main checkout (confirm `git status` shows
> no unrelated work in progress; if it does, stop and report), merge `adapter/ai` into `arch/greenfield-v2` with
> `git merge --no-ff`. Then in the clean worktree `E:/repo/github/sylin-org/koan-wt/consult` run
> `git checkout --detach arch/greenfield-v2 && dotnet build Koan.sln`, then Core tests and `Koan.Tests.AI.Unit`.
> A break gets one commit "fix: … (merge fix for ai merge point 2b)". Update `LEDGER-ai.md` rows AI8a, AI9, AI11.
> Remove worktrees `koan-wt/ai-8a`, `ai-9`, `ai-11` and their branches once merged. Report the merge hash.

## 2 · Sequence

Serial spine (data, main checkout, one at a time): **P2 → P3 → P4 → P5 → P6 ⚑ → P7 → P8 → P9 → P10 → P11 ⚑**.
Parallel with the spine, in worktrees: **AI lane P20–P24** (any time). After P11: **auth P30**, then
**phase 3 lanes P40, P50, P60, P70** in parallel. Last: **P90 phase 5**.

### Data spine (main checkout, branch `arch/greenfield-v2`)

Template for P2–P10 (replace `<CARD>`):
> Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`. Implement `<CARD>` from
> `docs/initiatives/adapter-convergence/tasks/phase-2-data.md` (spec: `specs/data.md` and `specs/core.md` sections
> the card cites). Work in the main checkout on `arch/greenfield-v2`; commit directly there. Proof: build plus
> Data core, InMemory, Json, Sqlite, Relational and any suite of a project you touched. Mark the LEDGER row and
> report the hash.

| Prompt | `<CARD>` | Notes |
|---|---|---|
| ~~P2~~ | D5c1 · cache onto the path (R72) | **Done** `41ce9a160` |
| P3 | D5c2 · the primitive path, proven by InMemory | rulings 1–8 at the end of the D5 card (and its D5c1 rulings: delete `ApplyDecorators` and `IDataRepositoryDecorator` here, give the six test seams a path seam); closes R60, R71 for record stores. Large: Sonnet or Opus, not Haiku |
| P4 | D5e · Json on `IDataStore`; the D5 deletions | |
| P5 | D5f · R73 `data:default` stable node, RS8 catalogue bounded stream | two commits allowed |
| P6 ⚑ | D9 · the data source as a full node | see the appendix in `tasks/phase-3-key-value.md` for scope; the core part is its own commit (§0.5). **Opus gate:** before P7, an Opus session reviews D9's diff against `specs/data.md` §8 and `specs/core.md` and records Accepted or the fixes in `LEDGER.md` |
| P7 | D6 · capability binding; `DataCaps` deleted | |
| P8 | D7 · data tools | |
| P9 | D8 · mandate specs on every store | this proof runs the Docker data matrix once (merge point) |
| P10 | Phase 2 close | `KoanProviderPreferences` (R75) reads only `Koan:Providers:{P}` and `Koan:Providers:{P}.{s}`; drop the other aliases and their tests; add one README line on the legacy repository bridge (`LegacyPath`, removed in phase 5); LEDGER phase 2 Done |
| P11 ⚑ | Phase 2 review | Opus: read `git log` since `cd1e4176f`, check each D row against its card; open `R` rows for gaps; no code |

### AI lane (worktrees off `adapter/ai`, parallel with the spine)

Template (replace `<CARD>`, `<wt>`):
> Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`. Implement `<CARD>` from
> `docs/initiatives/adapter-convergence/tasks/phase-4-ai.md` (spec `specs/ai.md`). Create a worktree:
> `git worktree add E:/repo/github/sylin-org/koan-wt/<wt> -b ai/<wt> adapter/ai` and work only there. Delete the
> adapter's own classifier, reader, media, overlay and model resolution in favour of the layer; derive the
> conformance class. Proof: build plus `Koan.Tests.AI.Unit` and the adapter's own test project. Commit, then report
> the branch and hash. Do not merge.

| Prompt | `<CARD>` / `<wt>` | Notes |
|---|---|---|
| P20 | AI8b / `ai-8b` | **Started, unbuilt WIP** on `ai/ai-8b` `1eb930ac5` in `koan-wt/ai-8b`: skip the worktree setup, review `git diff 052e309c1` there, drop the build-touched `koan.lock.json` files, finish. OpenAI and GLM onto the wire; R7 one credential path; settle GLM's catalog authority and the duplicate `OpenAiWireDialect` |
| P21 | AI10 / `ai-10` | **Started, unbuilt WIP** on `ai/ai-10` `166b769ae` in `koan-wt/ai-10`: same resume steps. codex, gemini, agy CLIs; agy has no `IChatStream` |
| P22 | AI12 / `ai-12` | ComfyUI; poll on core `RetrySchedule`; new test project |
| P23 | AI13 / `ai-13` | ONNX; probe loads the session; unknown model refused |
| P24 | AI merge point | Merge `ai/ai-8b`, `ai-10`, `ai-12`, `ai-13` into `adapter/ai`, then `adapter/ai` into `arch/greenfield-v2` as Prompt 1 does; run the AI Docker suites once; remove the worktrees |
| P25 | AI14 (after P11) | embedding declarations fold into the descriptor (Q7: the AI prompt writes both halves, in the main checkout, one commit) |

### After phase 2

**P30 · Auth A9.**
> Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`. Create the worktree
> `git worktree add E:/repo/github/sylin-org/koan-wt/auth -b adapter/auth arch/greenfield-v2`, then implement A9 from `tasks/phase-4-auth.md`
> (Atproto's data dependency is a node dependency on the D9 data node). Proof: build, `Koan.Web.Auth.Tests`, the
> Atproto suite. Then merge `adapter/auth` into `arch/greenfield-v2` (`--no-ff`), build in `koan-wt/consult`,
> remove the auth worktree and branch. Report the merge hash.

**Phase 3 lanes, in parallel.** Template (replace `<FAMILY>`, `<FILE>`, `<CARDS>`):
> Follow §0 of `docs/initiatives/adapter-convergence/HANDOFF.md`. You run the `<FAMILY>` lane of phase 3. Create a
> worktree `git worktree add E:/repo/github/sylin-org/koan-wt/<FAMILY> -b adapter/<FAMILY> arch/greenfield-v2`.
> Read `tasks/<FILE>` and `specs/<FAMILY>.md`. Do the cards `<CARDS>` in order, one commit each, on
> `adapter/<FAMILY>`. Per card, proof is build plus the touched connector's suite (Docker allowed only for the
> connector the card rebuilds). After the last card, merge `arch/greenfield-v2` into your branch, run the family's
> full suite list once, and report the branch tip. Do not merge into `arch/greenfield-v2`; P80 does.

| Prompt | `<FAMILY>` | `<FILE>` | `<CARDS>` |
|---|---|---|---|
| P40 | relational | phase-3-relational.md | RL0 → RL15 (RL8 before RL9; RL14 and RL15 last) |
| P50 | document | phase-3-document.md | X1, X2, X3, X4 |
| P60 | key-value | phase-3-key-value.md | KV1, KV2, KV3a, KV3b |
| P70 | vector | phase-3-vector.md | V1 → V16 |

The relational and vector lanes are long; split a lane into several sessions at card boundaries by restating the
prompt with the remaining cards. Card-level workers may be Haiku when the card is a mechanical adapter port
(RL9–RL13, V7–V15) and Sonnet otherwise.

**P80 ⚑ · Phase 3 merge point (Opus).**
> Follow §0. Merge `adapter/relational`, `adapter/document`, `adapter/key-value`, `adapter/vector` into
> `arch/greenfield-v2` one at a time (`--no-ff`), building Koan.sln in `koan-wt/consult` after each; a break gets one
> merge-fix commit. Then run the full Docker data matrix once. Review each family's closing card (RL14, RL15, V16)
> against its spec. Remove the lanes' worktrees and branches. Update `LEDGER.md`.

### Phase 5

**P90 ⚑ · Certification and coalescing (Opus).**
> Follow §0. (1) Remove the bridges: `LegacyPath`, `IStorePath`'s legacy half, `LegacyStoreAmbient`,
> `CurrentDataOperation`; one commit. (2) Run the full test run once (`dotnet test Koan.sln`), triage only new
> failures. (3) Rewrite history only where named: squash the noise commits `f16b0a731` and `a22e03763` into their
> neighbours. (4) Bring `dev` and `main` to the end state per `docs/engineering/nuget-publishing.md`: only `main`
> and `dev` remain; delete every `adapter/*`, `ai/*` and `data/*` branch and worktree. (5) Close ARCH-0151 in
> `LEDGER.md`. **Do not push**: report the branch tips and ask the user to push.

## 3 · Merge-point procedure (reference)

1. Main checkout clean (`git status`); merge the lane branch with `git merge --no-ff`.
2. `cd E:/repo/github/sylin-org/koan-wt/consult && git checkout -- . && git checkout --detach arch/greenfield-v2 &&
   dotnet build Koan.sln` (it catches real breaks; the main checkout may hold work in progress).
3. A break gets one commit "fix: … (merge fix for <merge point>)".
4. The wide matrix (Docker suites, forge, docs-lint) runs here once, not per slice.
