---
type: GUIDE
domain: architecture
title: "Sketch: the read window and its continuation"
audience: [maintainers, architects, ai-agents]
status: draft
last_updated: 2026-12-08
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-08
  status: draft
  scope: design sketch, no code. Tested against the tree at 76cd3e5ed by a read-only sweep of five areas (165 decision sites) and a critic pass; line numbers were read from that tree. Accepted 2026-12-08 as the answer to S1-Q1.
---

# Sketch: the read window and its continuation

**Status.** Accepted by the owner on 2026-12-08; the work is cards `RW1` to `RW7` in
[phase 5](../../archive/adapter-convergence/tasks/phase-5-close.md). Originally a proposal. It answers open question S1-Q1 (keyset pages that refuse in `Data.Page`) and
names the owner that the register rows R76, R79, R80 and R82 are each missing. It belongs under
[ARCH-0153](../../decisions/ARCH-0153-data-plane-decisions-expressed-once.md) ("decisions expressed once"), so it
is partly owner decision `O3`.

## 1. The problem

Every Entity read splits work between the store and Koan: who filters, who seeks, who orders, who takes the page,
who counts. Today that split is decided **per axis, in many places, often after the store has answered**. A
read-only sweep at `76cd3e5ed` found 165 sites that decide or execute part of it, across five areas:

| Area | Sites | Fit the first idea | Partly | Do not |
|---|---|---|---|---|
| Querying (`FilterPushdownCoordinator`, `QueryStreamCoordinator`, `Keyset`) | 40 | 22 | 15 | 3 |
| Facade (`Data.cs`, `Data.Search.cs`, `EntityOperations*`) | 32 | 9 | 18 | 5 |
| Pipeline (`EntityInterceptorPipeline.*`) | 21 | 10 | 8 | 3 |
| Stores (`PrimitivePath`, relational, Mongo, InMemory) | 29 | 9 | 17 | 3 |
| Consumers (Web, Vector, Jobs, Cutover, relationships, MCP) | 43 | 17 | 18 | 8 |

Each defect found this phase is the same missing owner seen from a different place: guards on the branch nobody
used (R80), sorted streams that always materialise (R79), a fact nobody sees (R82), two derivations of the
identity tie-break (R76), and the keyset refusals of S1-Q1.

## 2. What the first idea got wrong

The first idea was "one cut, and the window (seek, order, take) is indivisible". The sweep's critic refuted half of
it, with cases from the code:

- **Order commutes with a filter; a take does not.** "Store orders, Koan filters, Koan takes" is correct, and the
  stream depends on it: the store seeks, orders and takes a batch, and Koan post-filters with memory bounded by the
  batch (`QueryStreamCoordinator.cs:184-201`). Forcing that window into Koan would materialise a 10-million-row
  Postgres table because of one CLR-only filter leaf.
- **A score order can never move to Koan.** Vector nearest and native full-text answer a residual by asking the
  store again with a wider take (`VectorSearchOrchestrator.cs:56-111`, `Data.Search.cs:92-94`). One cut cannot
  express that.
- **The Koan side is a sequence, not a block.** Field-transform reverse, managed-field filter, residual, take, load
  lifecycle and evidence each have a fixed place (§3).

What survived is the part that holds the bug class: **the seek and the order must be judged on one side.** The seek
compares in the store's collation (`Keyset.cs:20-22`); `InMemorySorter` orders ordinally with nulls first. A seek
compared by one judge over rows ordered by the other skips or repeats rows, and nothing notices.

## 3. The shape

A read is a short pipeline whose store side is one call, followed by an optional **continuation** that calls the
store again. The rules are held by the shape of the plan, not by checks after the fact.

```text
route ─► [ pinned filter ─► movable filter ─► comparison (seek + order) ─► take ]  store, or refuse / Koan
                          │ cut
                          ▼
          reverse ─► managed filter ─► residual ─► take ─► load ─► evidence ─► terminal     Koan, in this order
                          │
                          └─► continuation: advance from the last *candidate*, re-enter the store, or stop
```

**Three rules.**

1. **One judge for the comparison.** Seek and order are one stage. The store runs both or Koan runs both; the plan
   cannot hold "store seeks, Koan orders". Whoever judges the comparison also judges the order of the output, so no
   store needs to declare whether its collation agrees with Koan's.
2. **A result take follows every filter; a batch take need not.** A *result take* (numbered page, `Top`, keyset
   page of N+1) is the caller's window: when any filter runs in Koan, that take runs in Koan too. A *batch take*
   only sizes one store call inside a continuation: it may precede Koan's filter, provided the continuation
   advances from the last candidate the store returned and ends only when the **store** returns a short batch.
3. **Within one store call, work moves store to Koan, never back.** A continuation is a new store call; it is the
   only way back.

**The continuation is a small state machine.** `Ready → Read (store) → Finish (Koan stages) → Emit → Advance`, then
`Read` again or `Done`. It has two advance rules:

- **Seek**, for any order whose comparison the store judges: continue after the last candidate's key. Streams,
  keyset pages with a residual (fill until N+1), mutation feeds (cascade, purge, job claims) all use it.
- **Widen**, for score orders that cannot seek: repeat the store call with a larger take until the result fills or
  the store is exhausted. Vector and native full-text use it; the result is marked approximate, as today.

When the store cannot judge the comparison at all, Koan does: one store call reads the candidates of the filter the
store can apply, *without* the seek, and Koan seeks, orders and takes. That is correct, costs a whole read per call,
and is recorded once as a materialised read.

**Filters come in three classes.** One merged filter (`ReadScopeFilter`, `EntityInterceptorPipeline.cs:320-342`)
cannot tell them apart; `ReadScopeFold.Compose` already carries the provenance needed.

| Class | Examples | If the store cannot apply it |
|---|---|---|
| Pinned | isolation scope (tenancy, soft-delete), counterpart `SameIdIn`, lexical scope, conditional-write guards, vector scope | refuse (it is `Required` by nature) |
| Movable | caller's filter, TTL not-expired | Koan applies it after the cut |
| Koan-only | CLR-only leaves, unpersisted members, transformed fields | always after the cut, after reverse |

**Decided once, verified at the boundary.** The plan is compiled per host shape from what the store declares and
what the read asks (the ARCH-0152 law: election and contribution compile once, runtime consumes immutable plans).
Executors run the plan; none decides. The store's receipt is checked only for lies (ignored seek, oversized page,
misreported axes): that is input validation of an external party, not a second decision. One fact per read says
where the comparison and the take were judged, replacing today's two vocabularies (`StreamExecution` and
`query:{entity}`) and the compensating `MaterializedAllCandidates`.

**Two properties sit on the cut, not in the window.** The *examination cap* (bounded candidates, `maxCandidates+1`)
bounds rows crossing the cut before Koan's filter (`Data.cs:191-209`, `MongoBsonSpelling.cs:246`). The *count*
terminal has no receipt flags (`CountResult`), so where a count was judged is known from the plan, not observed.

## 4. Defects the sweep found in today's code

Recorded here as found; each becomes a register row, not part of this sketch's scope.

| # | Defect | Evidence | Rule |
|---|---|---|---|
| a | **A stream or page ends early when the TTL scope is a residual.** `QueryCandidates` filters the non-isolation scope in memory after the store took a full page; the stream sees a short batch and stops, dropping every later row; a keyset page returns `Next = null` early; the page's total is copied stale. Only on a store that cannot push the TTL predicate. Verified by reading. | `EntityInterceptorPipeline.Reads.cs:177-196`; `QueryStreamCoordinator.cs:115,273`; `Data.cs:1474` | 2 |
| b | Counterpart reads drop the non-isolation scope, so they can return expired rows. | `EntityInterceptorPipeline.Reads.cs:611-620` | filter classes |
| c | The stream's identity seek can be pushed while Koan orders (the S1 loop with a residual). | `QueryStreamCoordinator.cs:48-62,93-94` | 1 |
| d | The relational store can push a non-prefix of the sort (`[A unorderable, B]` becomes `ORDER BY B`) and report it handled. | `RelationalStore.Queries.cs:208-246` | 1 |
| e | `CascadeByParentIds` re-reads numbered page 1 while deleting and stops when page 1 holds no admitted row, leaving admitted rows behind. | `EntityOperations.KeyErased.cs:108-134` | continuation |
| f | Full-text tier 2 and the AI hybrid search take from the store before a Koan filter with no widening, so they can return fewer hits than exist. | `Data.Search.cs:76-125`; `EntityHybridSearchProvider.cs:115-140` | widen |
| g | Keyset page runs the load lifecycle on its look-ahead row, which the caller never receives. | `Data.cs:1472-1476` | stage order |
| h | `QueryCandidates` evaluates the TTL residual before field-transform reverse; `UnorderedStream` reverses first. | `EntityInterceptorPipeline.Reads.cs:177-197` vs `:241-257` | stage order |

Items a, b and e lose or leak rows silently. They are the strongest argument for the shape: each is a decision made
in the wrong place, and each would be unrepresentable in it.

## 5. What it answers

- **S1-Q1.** Keyset pages are served, not refused. A store that judges the comparison seeks and orders, Koan applies
  any residual and the continuation fills the page to N+1. A store that cannot compare gives Koan the candidates,
  and Koan judges the comparison. DATA-0170's reason (no mixed judges) becomes rule 1; its refusal goes. The
  refusal stays only where the caller marks bounded paging `Required`.
- **R76.** One stage derives the total order and its tie-break; today `EnsureOrderForPage`, `EnsureTotalOrder` and
  `Keyset` each do.
- **R79, partly.** `Keyset` already builds a total order from any scalar sort and emits filter, seek, order and take
  as one definition (`Keyset.cs:36-70,138-160`), so a stream with a non-identity sort can seek instead of
  materialising. Three blockers remain: `Keyset` narrows nullable members to "is set" (`:67-69`), so a stream would
  drop null rows unless a null segment is added (and null placement is itself provider-defined); it refuses
  collection and aggregate terms that streams accept today (`:53-56`); its tie-break follows the last member's
  direction (`:60-61`) where streams append ascending `Id`.
- **R80 and R82** dissolve: one executor, one fact.

## 6. What it does not cover

- **Change feeds** (`StreamChangesEndpointContributor.cs:296-302`) evaluate rows with no store side; they are not
  Entity reads.
- **Raw queries** (`QueryRaw`) and cutover copy (`DataApplicationManifest.cs:283`) sit outside the scope and load
  stages by design.
- **Application hooks after the window** (`AfterCollection`, `EntityEndpointService.cs:548,708`) can drop rows after
  the take. The shape needs them to be non-filtering, or to declare that they filter.
- **Cost.** When the store cannot judge the comparison, every call of a continuation reads the whole candidate set:
  correct, recorded, and quadratic for a long stream. The shape makes that visible; it does not make it cheap.

## 7. If accepted: break and rebuild

The owner's standing direction (2026-12-08): architecture realignment is preferred regardless of splash damage or
rebuild cost. So the defects in §4 are **not** patched in today's structure: each would be fixed inside one of the
decision points the shape removes. They become the acceptance of the rebuild. No card is written until the sketch is
ruled. In dependency order:

1. **Baseline first.** `C1` (certification of the converged tree) runs before the rebuild, so the rebuild has a
   whole-tree result to be measured against. `S2` and `Z1` land before it as queued: `Z1` deletes the legacy branch,
   one decision point fewer to move.
2. **Acceptance specs, red.** Written against the public verbs (`AllStream`, `QueryStream`, `Page`, `Query`,
   `Count`, `Search`, cascade delete), so they survive every internal change: a stream across an expired row in a
   full batch (`R83`); a counterpart read that must not see expired rows (`R84`); a cascade whose first page holds no
   admitted row (`R85`); a store fake whose string comparison is case-insensitive while Koan's is ordinal, read by
   stream and by keyset page with and without a residual (rule 1); a full-text and a hybrid search whose residual
   empties the first take (widen). They stay red until step 5; nothing in the old structure is changed to turn
   them green.
3. **The window becomes a contract axis.** `QueryDefinition` gains a seek (today it is ANDed into `Filter`, which is
   how a store can push the comparison while Koan orders). A store accepts the comparison (seek and order) and its
   take as one unit or declines it whole; per-axis `SortHandled`/`PaginationHandled` reporting goes, and with it the
   relational non-prefix sort (§4 d). Every `IStoreQuery` adapter is rebuilt onto it, record and vector alike.
4. **The plan.** Filter classes from `ReadScopeFold.Compose` provenance (pinned, movable, Koan-only), the comparison
   judge, the take kind (result or batch), the continuation rule (seek or widen), the fixed Koan stage order and one
   fact. Compiled per host shape from store declarations. Its own specs.
5. **One executor: the continuation machine.** It replaces `QueryStreamCoordinator`, the keyset and numbered paths
   of `Data.Page`, `FilterPushdownCoordinator.Finalize`'s per-axis fallback, the aggregate and count fallbacks and
   `QueryCandidates`' post-window scope filter. The step-2 specs turn green here, and S1-Q1 closes.
6. **Consumers off their own planners**: Web's second in-memory window and its counterpart branching, the MCP
   tool executor's copy of it, the relationship executor, the job ledger's claim loop, mutation feeds (cascade,
   set-null, purge, mass delete) onto the seek continuation, full-text and hybrid search onto widen.
7. **Deletions**, no shims: `QueryFallbackFacts` and the `StreamExecution` vocabulary (one fact replaces both),
   `MaterializedAllCandidates`, `RepositoryHandledPagination`, `EnsureOrderForPage` and `EnsureTotalOrder` (one
   total-order stage), DATA-0170's refusal (a dated amendment to that ADR), and every refusal for a missing
   mechanism that is not marked `Required`.
8. **R79** through `Keyset` once its three blockers (§5) are settled; owner decision `O4` becomes "how are null
   sort values segmented", not "page or materialise".

`M3` (ambient reads below the entry) is independent and can run beside steps 2 to 4. `C2` certifies the result
against step 1's baseline.
