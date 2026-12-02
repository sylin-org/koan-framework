---
type: GUIDE
domain: framework
title: "Koan v2.1 Principal Release Review Handoff (Batch 2 + Batch 3 Results and Open Architecture Decisions)"
audience: [maintainers, ai-agents]
status: current
last_updated: 2026-12-01
framework_version: v2.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: handoff prompt from the Batch 1-3 execution session to the Principal orchestrator; decisions are requested, not made
---

# Principal Release Review Handoff

Paste the block below into the orchestrator. It reports what the execution session shipped and found, and asks the
orchestrator to decide the architecture for every open item. The execution session deliberately made no
architectural decision beyond the minimal fixes needed to keep each track's gate honest. Those are listed so they
can be ratified or reversed.

```text
You are the Principal orchestrator for the Koan v2.1 Epic in e:\repo\github\sylin-org\koan-framework
(branch arch/greenfield-v2). The execution session has finished every track. Your job is NOT to write code yet:
review what shipped, ratify or reverse the session's local decisions, and decide the correct architecture for the
open items below. Then emit work packages (owners, file sets, proofs) for whatever you decide to fix.

Read first: CLAUDE.md, docs/MEMORY.md, docs/initiatives/koan-v2-1/README.md (Section 0),
docs/initiatives/koan-v2-1/PROGRESS.md (the "Epic Certification" block and every 2026-12-01 audit entry),
docs/reference/operations/performance-and-scale.md (Known limits), and E:\repo\github\sylin-org\frontier-koan\DOGFOOD-LOG.md.

## 1. State (all committed, nothing pushed; working tree clean)

| Commit    | Track | Content |
|-----------|-------|---------|
| 2745b9216 | T3b   | [Stored] encodings, custom codecs, redacted StoredValueException, EntityRowConverter |
| 2629a7669 | T6    | watch() store in /_koan/client.mjs + .d.ts, WEB-0095, connect-spa-frontends recipe |
| 2a04bfb08 | T4    | `outcomes` manifest command, Studio "Capabilities & Needs", Outcome Quick-Router |
| 7c3ac126a | T1 f/u| S3 emulator discovery logs through KoanLog (policy test had failed since T1) |
| 9eb3a0476 | T6.5  | watch() refresh/reconnect/rollback coherence; ReleasePlanner path normalization |
| 850ebb016 | T5    | benchmark harness + run-benchmarks.ps1, 4-replica contention suite, SQLite DDL race fix, scale reference |
| cf1bf7467 | T7    | samples/journeys/ParadigmShift showcase + golden path; NativeAOT boot fix; Epic marked done |

Final gate: build 0 warnings / 0 errors; green-ratchet -CoreOnly -FullDocs 9/9 (85 suites, 7,289 passed,
37 skipped, 0 failed); quality 100 packages 0 repair / 0 review; product-surface and outcomes --check current;
skills-verify PASS; aot-verify.ps1 (Sqlite, win-x64) GREEN. Not certified: Docker container lanes, non-Sqlite AOT
cells, live AI beyond the dated T2/T2.5 receipts.

## 2. Local decisions the session made: ratify or reverse

1. T4 has 9 outcome intents, not 8: "Operate, Observe & Ship" holds know-it-works, harden-for-production and
   ship-a-single-binary.
2. Recipe ingredient grammar: "A, B" means any one (the "user's choice" rows), and "A+B" means together. Thirteen
   ingredient lines were rewritten from comma to "+". The outcomes manifest has no config-key or
   verification-command fields, because recipe frontmatter does not declare them.
3. The Studio catalog reads composed modules from IProvenanceRegistry + KoanApplicationReferenceManifest. It cannot
   read the internal KoanCompositionSnapshot that writes koan.lock.json; a public read-only accessor in Koan.Core
   would make the two match exactly.
4. WEB-0095 React binding: no close() in an effect cleanup, because Strict Mode remounts would kill the store.
   Unsubscribe is the cleanup everywhere; close() discards a store for good.
5. WEB-0095 amendment: a superseded refresh() resolves instead of rejecting. Rollback replays stream deltas that
   arrived during the action. A refresh that publishes during the action wins. Overlapping mutations refetch on
   failure.
6. T5 scope narrowing:
   - The outbox spec proves the lease-CAS dispatch mechanism, not end-to-end .Emits/.Enqueue<TJob> exactly-once.
   - The transition race is single-host on SQLite.
   - The benchmark harness is a stopwatch harness, not BenchmarkDotNet (not centrally managed, no offline cache).
7. T7 deviations:
   - No [Searchable] act: it is refused on the Columns layout.
   - [Pii] needs Wire = Redact, because the default is Authorized.
   - The Studio requires a signed-in user, so the sample references the Test auth connector.
   - Cutover is exposed through a Development-gated sample controller over the package's own Plan/Run, because
     Koan.Data.Cutover has no HTTP surface.
   - The sample seeds its "legacy" table from a KoanModule ordered [Before(KoanDataCoreModule)].
8. The Frontier session's guard-refusal fix (EntityStateTransitionExecutor restores the instance state when a guard
   refuses) shipped inside T5, with credit in the ledger.

## 3. Open architecture decisions (found, deliberately not fixed)

A. NativeAOT: closed generics over value-type keys (systemic).
   - **Finding:** MakeGenericMethod/MakeGenericType over (TEntity, TKey) or (TChild, TChildKey) has no native code
     when the key is a value type (Entity<long|int|Guid>). Reference-type keys share canonical code, so string-keyed
     apps never see it.
   - **T7 fix:** only the boot path (TablesAtBoot). EntityOperations<TEntity,TKey> now implements an internal
     IEntityRepositoryReadiness, with an untyped EntityShape forwarder.
   - **Remaining latent sites:**
     - DataAxisPreflight (the Production read-scope leak check swallows the failure and passes silently);
     - DataAxis.Explain;
     - DataService variant repositories and root scope diagnostics;
     - TtlPurgeService (logged at Debug);
     - Restrict/Cascade/SetNull child operations in EntityInterceptorPipeline.Mutations;
     - relationship child loading (EntityShape, RelationshipGraphLoader);
     - LexicalRoutes health probe;
     - EntityShape<TEntity>'s reflective fallback constructor.
     Other packages (Koan.AI, Koan.Cache, Koan.Canon, Koan.Data.AI, Koan.Data.Analytics) also call
     MakeGenericMethod and were not audited for key types.
   - **Decide:**
     - the owner and the mechanism: per-operation internal interfaces on EntityOperations, as T7 did, versus the
       RegistrySourceGenerator emitting typed delegates per entity, versus forbidding value-type keys outside an
       allowlist;
     - whether a KOAN analyzer should reject MakeGenericMethod over key types in src;
     - whether the AotRelational fixture must cover a value-key variant, TTL, child edge and read scope;
     - whether aot-verify's Sqlite cell joins the ratchet or a required schedule. MEMORY already records that an AOT
       claim with no scheduled proof expires; T3a certified AOT by a JIT smoke, and the claim was false for one
       track.

B. Transition atomicity across adapters.
   - **Finding:** EntityEndpointService.Transition (HTTP) does Get, a state check, then an unconditional Upsert. It is
     serialized only where Data.Hold exists, so on InMemory, Json and other adapters concurrent POST /{id}/{verb}
     can return several 200s. The Entity-side TransitionById already uses a ReplaceIf compare-and-set.
   - **Related:** a refused or CAS-losing transition can leave mutate/stamp effects on the caller's in-memory
     instance (dogfood #5).
   - **Decide:** one transition executor for HTTP, MCP and Entity verbs, with a CAS on the from-state (or version)
     where holds are absent; and whether transitions should run on a snapshot/clone.

C. Outbox delivery semantics.
   - **Finding:** KoanOutboxProcessor deletes a dispatched entry with the sweeper's stopping token, treats a failed
     Delete as a dispatch failure, and upserts unconditionally on failure. That makes delivery at-least-once across
     a shutdown, and lets a late failure resurrect an entry another replica already settled.
   - **Decide:** whether the guarantee is at-least-once with idempotent handlers (document it and add dedupe
     guidance) or effectively-once (settle through a conditional delete/replace on Owner/Revision, with
     CancellationToken.None). Then add the end-to-end .Emits/.Enqueue<TJob> exactly-once proof T5 could not give.

D. Multi-host testability.
   - **Finding:** AppHost has one process-wide root on the TestServer path, and Koan.Web pushes no per-request
     AppHost scope there. Several KoanWebTestHost replicas in one process therefore share one provider for Entity
     statics.
   - **Decide:** a per-request AppHost.PushScope middleware or a per-host scope in KoanWebTestHost, so cross-replica
     HTTP races become testable.

E. Schema evolution across replicas.
   - **Finding:** SqliteDdlExecutor index and lexical provisioning is now atomic (BEGIN IMMEDIATE, proven by
     SqliteConcurrentIndexProvisioningSpec). AddColumn keeps a check-then-act shape across replicas, and the other
     relational executors were not audited for the same race.
   - **Decide:** a spine-level rule in Koan.Data.Relational (an executor contract: inspect-and-change under the
     store's write lock, or idempotent DDL) versus per-adapter fixes.

F. Projection pushdown on the Document layout.
   - **Measured:** on SQLite with 5,000 rows and 125 per query, Document Select (8.2 ms) is slower than full
     hydration (7.2 ms), while Columns is even (2.9 ms). An EntityController GET by id costs about 1.1 ms against
     0.16 ms raw.
   - **Decide:** whether projection on the Document layout should push down, be dropped, or be documented, and
     whether pipeline overhead has a budget and an owner.

G. Gate coverage gaps.
   - Koan.Packaging.Tests is excluded from -CoreOnly. A T1 policy failure therefore survived three tracks unseen.
   - JsonPersistenceSafetySpec.Pure_scope_diagnostics_do_not_create_the_store_directory races a background health
     probe under parallel load: one red run, then 3/3 green alone.
   - Decide how both enter a gate deterministically.

H. Concurrent writers in one checkout.
   - **Finding:** another agent session edited koan-framework while this session ran a gate, and its edits slipped
     into a commit. They were caught and backed out.
   - **Decide:** a guardrail, for example a lock file or a pre-commit check of the expected file set, versus
     separate worktrees per agent.

## 4. Dogfood intake (Frontier Chapters 1-2, items #1-#33; not actioned; repros in frontier-koan/DOGFOOD-LOG.md)

Bugs:
- #23: Data.Move never deletes a CanonEntity's source row. CanonMetadata.CanonizedAt is re-stamped on every read,
  which defeats DeleteUnchanged.
- #3: generator vs manifest module identity mismatch for source consumers.
- #6: [Embed(Async=true)] on a named non-default source expands an active mutation horizon.
- #12: Mongo ignores a type-level [JsonConverter] on collection types.
- #19: SQLite StartsWith is not an indexable range.
- #20: CompareOrdinal/CompareTo are not lowered to range filters.
- #13: FieldPath cannot address metabag/dictionary keys, and Filter.On has no string overload.
- #32: there is no atomic compare-and-move between partitions. An exact Move upserts over a newer destination row
  without checking [Version], and a Mutate racing the copy-then-delete can be lost. Frontier works around it with a
  per-subject process-local lock; it asks for a version-guarded Move or a partition-aware Mutate. Weigh it with
  decision B.

Ergonomics:
- #4/#21: an external source-consumer recipe (activation targets; dotnet sln add pulls references).
- #2: the SSH.NET advisory reaches consumers of Koan.Testing.Containers.
- #7: docs promise Version="2.*" before 2.x is on nuget.org.
- #8: no IAiPipeline decorator seam.
- #9/#18: effort, think and sampling rules belong to the connectors.
- #17: a [Version] blind upsert from a fresh instance.
- #24: nested partitions.
- #26: one rule for "" partitions.
- #27: bind Koan:Jobs.
- #29: report the elected AI provider per capability.
- #30: the embedding-worker flag bypasses the job coordinator.
- #33: assets/models ships only the bi-encoder all-MiniLM-L6-v2. Frontier asks for a small MNLI cross-encoder
  behind Ai.Judge for entailment.
  (2026-12-02: v2.3 / AI-0049 added a dedicated `Rerank` cross-encoder slot. `#33` stays open: `Ai.Judge`
  reads `EvaluatorModelPath`, never `RerankModelPath`, and no MNLI WordPiece asset ships.)

Doc drift:
- #1/#10: Canon OnIntake, AI-0046 RunDurable, a missing using in let-an-agent-use-my-app, WEB-0094 import names.
- #16: the AGENTS.md facts endpoint in Production.

## 5. What to produce

1. For each item in section 2: ratify, or reverse with the reason.
2. For each of A-H: the decision, the owner (package/pillar), the mechanism, the failure boundary, and the proof
   that would turn red without the fix (MEMORY: a guard is trusted only after it has failed against the thing it
   exists to catch). Say whether it needs an ADR (ARCH/DATA/WEB numbering), and whether it is v2.1 release-blocking
   or post-release.
3. Triage of the dogfood intake: fix now, schedule, or decline, with the reason.
4. Work packages for the release-blocking items in the house format (Owns / Delivers / Checklist / Proof), with
   strictly disjoint file sets and the serialized gatekeeper rules of README Section 0.
Do not run builds or edit code in this review step.
```
