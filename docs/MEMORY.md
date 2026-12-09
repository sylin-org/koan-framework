---
type: GUIDE
domain: framework
title: "Koan durable working memory"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-09
framework_version: v1.0.0
validation:
  date_last_tested: 2026-08-20
  status: reviewed
  scope: pointer index and durable learnings; owns no state of its own
---

# Durable working memory

Several people and several agents work this tree in parallel, so anything that must outlive one
session belongs here, in the repository, rather than in a single assistant's private store. An
assistant's own memory is a cache; this file is the source.

It **points**. State lives once and decisions live once, in the documents named below — restating
them here would create a second copy to drift. What this file adds is the part that is written
nowhere else: how to work in this tree, and what earlier sessions learned the hard way.

Sensitive or session-scoped notes stay out of git — see [local/README.md](../local/README.md).

## Where current state lives

| Question | Authority |
|---|---|
| What may I change, and by what law? | [CLAUDE.md](../CLAUDE.md) |
| Which agent surface am I in? | [AGENTS.md](../AGENTS.md) |
| What does the framework offer today, and how proven is it? | [docs/reference/product-surface.md](reference/product-surface.md) (generated) · verb-level inventory + shaping backlog: [capability directory](engineering/capability-directory.md) |
| Why is it this way? | [docs/decisions/](decisions/) — ADRs are dated records; a later one supersedes or amends, never edits |
| What is deliberately deferred? | [docs/initiatives/koan-v1/POST-CYCLE-TODO.md](initiatives/koan-v1/POST-CYCLE-TODO.md) |
| How are shared foundations and application evolution being evaluated? | [Application evolution charter](initiatives/application-evolution/README.md) · [live progress](initiatives/application-evolution/PROGRESS.md) · [restart instructions](initiatives/application-evolution/NOW.md) |
| What was delivered in the Koan v2.1 Epic (S3/AWS Emulator, Live Frontier AI + GLM, Brownfield Flat-Column SQL, Outcomes, Benchmarks, SPA `watch()` & NativeAOT stabilization)? | [v2.1 Epic specification](initiatives/koan-v2-1/README.md) · [live ledger](initiatives/koan-v2-1/PROGRESS.md) · [orchestrator prompts](initiatives/koan-v2-1/ORCHESTRATOR-PROMPT.md) |
| What was delivered in the Koan v2.2 Epic (Tracks V1–V5 + Frontier Chapter 4 dogfood `#47` & `#48`: zero-hazard NativeAOT closure, `IAiMiddleware` & reasoning options, `MutateOrInsert` / `Data.Import` / `SubPartition` / version-fenced `Move`, metabag filters & `Koan.SourceConsumer`)? | [v2.2 Epic specification](initiatives/koan-v2-2/README.md) · [live ledger](initiatives/koan-v2-2/PROGRESS.md) · [orchestrator prompts](initiatives/koan-v2-2/ORCHESTRATOR-PROMPT.md) |
| How does a release happen? | [docs/engineering/nuget-publishing.md](engineering/nuget-publishing.md) |
| What does an application look like? | [samples/README.md](../samples/README.md) |
| Before changing production code | [.codex/skills/explore/SKILL.md](../.codex/skills/explore/SKILL.md) |

## How to work in this tree

- **A red tree is not a blocker; having no plan to make it green is.** Break-and-rebuild is the
  posture, so an intermediate red state is expected work, not a reason to stop. Keep the plan that
  turns it green explicit (which slice, which proof, what remains), and never end a unit without
  either a green proof or that plan recorded.
- **Verify empirically; do not reason-and-assert.** Probe the real store, read the startup facts,
  run the thing. Several confident claims in this repo's history were wrong in a way one command
  would have caught.
- **`git ls-files` is the authority for what exists.** Ignored `bin`/`obj` left in `src/` make
  retired packages look live. `ls` has produced false conclusions here more than once.
- **Root fix, not spot fix.** Do not drop a capability to the in-memory floor to make a suite green;
  repair the owner. Where two implementations converge, collapse them rather than adding a third.
- **Reference = Intent.** The canonical bootstrap is a bare `AddKoan()`. A sample that needs an
  argument to compose is reporting a framework gap, not configuring itself.
- **Never hand-edit a package version.** Each package's version is derived statelessly
  from NuGet `.nuspec` commit provenance and the Git DAG by `ReleasePlanner`
  ([BUILD-0075](decisions/BUILD-0075-stateless-provenance-per-package-releases.md)); merging to `main`
  releases only the packages that changed.
- **Fix the seam.** When a feature cannot ride an existing contributor pipeline, the pipeline is what
  needs work — bespoke per-feature logic is how axes drift apart.
- **One writing session per checkout: concurrent agents use `git worktree add`.** When more than one
  agent session changes `koan-framework` at the same time, each works in its own worktree on its own
  branch; the shared index of one checkout cannot tell whose edit is whose. On 2026-12-01, during the
  v2.1 tracks, another agent session edited this checkout while a session ran its gate, and those edits
  slipped into that session's commit; they were caught and backed out (Decision H of the v2.1
  Principal review). Where a coordinated wave deliberately shares one checkout across disjoint work
  packages, the orchestrator preflight applies instead: `git status --porcelain` is empty before a
  track starts, and `git diff --cached --name-only` is checked against the work package's owned paths
  before every `git commit` — see [the orchestrator prompts](initiatives/koan-v2-1/ORCHESTRATOR-PROMPT.md).

## Durable learnings

- **Eliminating causes is progress; inventing a fix for an unobserved mechanism is not.** A recurring SQLite
  failure cluster resisted nine reproduction attempts. Rather than restructure the suite on a hunch, each
  structural theory was tested and killed: parallelism was already disabled, the fixture path is a per-run
  GUID, in-memory sources are per-instance with pooling off, and a deliberately failed spec holding a live host
  against the shared store left the other 48 passing — so the suite has fault containment and a cluster is N
  independent failures, not one cascading. What remains is a hypothesis about the machine. An architectural
  change justified by none of that would have been a blind patch wearing a costume, and it would have made the
  next investigation harder by moving the ground. Bounding a problem honestly is a deliverable. (2026-08-21)
- **An intermittent that destroys its own evidence is two problems, and the second one is yours.** The same
  cluster was seen three times through a summary filter that kept the assertion and discarded the exception, so
  five hypotheses had to be eliminated by reading code instead of read off a stack trace in ten minutes. When
  batching suites, preserve full output or the TRX — the run you throw away is always the one that mattered.
  (2026-08-21)

- **When a comparison is unreliable, stop comparing and start marking.** A stored generated column can go stale
  without its type changing, and the obvious check — read the expression back and compare it — does not work,
  because a store returns its own canonical rendering rather than the text it was given. That fragility is what
  kept definition validation out of three relational adapters. Writing a fingerprint Koan controls, into a
  column comment, and comparing it against one Koan computes turned an open-ended parsing problem into string
  equality — and gave the absence of a marker a precise meaning: written by a version that did not know to
  leave one, which is exactly the population that needs repair. (2026-08-21)
- **A fix that only helps new installations is half a fix.** Correcting how MySQL reads a JSON null repaired
  every table created afterwards and left every existing one broken — the defect surviving the upgrade, and the
  declared indexes silently retiring because the optimizer no longer recognised the column. Neither showed up
  in any suite, because suites build their tables fresh. When a change alters something a store persists, ask
  what happens to the databases that already exist; the answer is rarely "nothing" and is never tested by
  default. (2026-08-21)

- **A guard is not trusted until it has failed against the thing it exists to catch — and running that
  trial is how you find the cells you are missing.** Three defects, three trials. Two were caught by the
  obvious cell. The third — `Assembly.GetName()` on a satellite resource assembly in invariant mode — was
  caught by *nothing*: SQLite ships no satellites, and the SQL Server build carries culture data because
  SqlClient demands it, which makes its satellites nameable. Both cells went green with the bug present.
  Reasoning about coverage would have concluded the lane was complete; breaking it on purpose is what
  showed the hole, and a cell now exists that puts satellites and invariant mode in one process.
  (2026-08-21)
- **The cheap proxy for an expensive check is worth exactly what it catches, and that is measurable.**
  PMC-050 first proposed an ILC compile instead of a publish-and-run, on cost. Reintroducing the
  `MetadataToken` defect settled it: the publish **succeeded** and the binary exited 1 on the first entity
  it mapped. The proxy would have gone green on the exact regression that invalidated an accepted ADR for
  five weeks — worse than no check, because it would have reported a certified single binary that dies on
  startup. Before accepting a proxy, run the real failure through it. The resolution is layering, not
  choosing: the grep became ratchet leg F for the constructs already known to break a binary, and the
  publish-and-run stayed the authority. A cheap check earns its place as a complement to the real one and
  never as a replacement for it. (2026-08-21)
- **A defect that fires only on a first run needs the guard to manufacture a first run.** The
  reference-manifest bug appears only when the RID-specific intermediate directory does not yet exist, so
  it reproduces on a fresh CI checkout and hides on any developer machine that has published once. The
  same check would have been honest in CI and quietly meaningless locally. `aot-verify.ps1` deletes the
  sample's `obj` before publishing, so both mean the same thing. Ask what state a check silently depends
  on. (2026-08-21)
- **Put the expensive proof on a schedule, not on a milestone.** ARCH-0093's AOT proof was a manual
  certification activity, and that is precisely why five weeks passed with a false claim standing in an
  accepted ADR. `skills-verify.yml` had already established the pattern here — cheap structural check
  per-PR, the real thing on a cron — and the same shape fits any capability whose proof is slow: the
  guard must not require a human to decide to run it. (2026-08-21)

- **A proof nothing re-runs is a claim with a shelf life.** ARCH-0093 certified the NativeAOT single binary on
  2026-07-17. The mapping compiler began using `MemberInfo.MetadataToken` on 2026-08-06, which ILC does not
  keep, and from that day every AOT-published Koan application failed on the first entity it mapped. Five weeks
  passed with the claim standing in an accepted ADR, and it was found only because an unrelated question sent
  someone to re-measure. The defect was not subtle; nothing was watching. When a capability is proven by a
  manual procedure, the procedure is the capability — schedule it or expect it to expire. (2026-08-21)
- **Do not cite a precedent without `git ls-files`.** A handoff prompt named
  "samples/guides/g1c2.GardenCoopEmbedded" as the worked SQLite precedent, on the strength of a PROGRESS.md
  entry describing it in detail. It does not exist in the tree. The prompt's own constraints told the reader to
  treat `git ls-files` as the authority, which is the check its author had skipped. Secondary documents describe
  the tree on the day they were written. (2026-08-21)

- **A certified capability decays silently; re-measure it before building on it.** ARCH-0093 certified a
  SQLite NativeAOT binary on 2026-07-17. Three weeks later a mapping compiler landed that ordered properties by
  `MemberInfo.MetadataToken` — which does not exist under ILC — and every AOT publish died on the first entity
  mapped. Nobody re-published, so the ADR still read as proof and a guide still read as blocked, both wrong in
  opposite directions. The question asked (do the *servers* publish?) could not be answered without first
  discovering the *floor* had stopped publishing. Where a capability has no suite, its certification is a
  timestamp, not a fact. (2026-08-21)
- **"The provider doesn't support it" is a hypothesis about someone else's code; check your own first.** The
  SQL Server AOT binary failed with `CultureNotFoundException`, which reads as a `Microsoft.Data.SqlClient`
  limitation. It was Koan's: `AppBootstrapper` called `Assembly.GetName()` on every assembly, which materializes
  the culture, and SqlClient merely happens to ship eleven satellite resource assemblies that an invariant
  process cannot name. The genuine SqlClient constraint was a *different* error found after fixing ours — an
  explicit `NotSupportedException` refusing invariant mode, which is driver policy and not about AOT at all.
  Two failures wearing one provider's name, and only one belonged to it. (2026-08-21)
- **A defect that only fires on the first run hides in a tree where everything has been built once.** The
  reference-manifest writer never created its RID-specific intermediate directory, so the first `-r <rid>`
  publish of any Koan application failed — and the second succeeded, on the directory the failure had left
  behind. It survived because the samples had all been published before. A new project is the only thing that
  tests a first run; reach for one when a build step looks unconditionally correct. (2026-08-21)
- **Make the probe name who answered.** The AOT relational probe prints the elected adapter
  (`adapter=NpgsqlRepository`2`) before it writes, and the row is then confirmed in the container from outside
  the application. Without both, a connector that failed election and fell back to another store would produce a
  perfectly green write-then-read — the proof would be of the fallback, not of the thing under test. An
  end-to-end assertion that reads back what it just wrote is self-consistent by construction. (2026-08-21)

- **Do not write a capability claim into a durable document ahead of its evidence — including your own.**
  Removing Dapper removed the blocker ARCH-0093 named, and the consequence "NativeAOT stops being SQLite's
  private property" went straight into DATA-0120. It is not established: whether a server adapter publishes
  under NativeAOT depends on `Npgsql`, `Microsoft.Data.SqlClient` and `MySqlConnector`, none of which had been
  looked at. The claim was demoted to a hypothesis and carried as PMC-049 the same day it was written. Four
  register entries closed this session had been misfiled by earlier confident notes, two of them mine; an ADR
  is a worse place to leave one than a register. (2026-08-21)
- **A centralized seam pays for itself the first time a provider disagrees.** Moving three adapters onto one
  parameter binder surfaced that Npgsql refuses to bind a CLR enum without an explicit type while SqlClient and
  MySqlConnector convert silently. Before the collapse that would have been three separate discoveries, each
  found by whichever store's suite happened to exercise an enum filter. After it, one fix in one method served
  every adapter — which is the concrete form of "complexity centralized at one owner". (2026-08-21)

- **Ask what a dependency is actually being used for before designing around it.** Dapper was treated as a
  constraint that split the relational adapters in two — the AOT floor without it, the servers with it — and it
  shaped an ADR. Reading the call sites showed every one of them was untyped or scalar, each immediately casting
  the row to a dictionary: the compiled materializer that is Dapper's entire reason for existing, and the exact
  thing NativeAOT forbids, was never called. The dependency was costing an architectural split and providing
  nothing. The check took one grep of the call shapes. (2026-08-21)
- **When a shared surface has no consumers, suspect the seam's altitude, not the idea.** ARCH-0093 built an
  AOT-clean command surface and a Dapper twin of it; the twin was retired for having no consumer, and the
  original then sat unused too. The instinct was right and the level was wrong: helper wrappers around
  `connection.QueryAsync` own mechanism, and nothing reaches for a seam that owns no semantics. The surface
  found its consumers the moment something above it — the repository execution path — actually needed one.
  (2026-08-21)

- **Read for the constraint before designing the collapse.** DATA-0120 opened proposing one relational core over
  four adapters. Reading found that SQLite uses raw ADO and references Dapper nowhere, because Dapper emits IL
  at runtime and NativeAOT forbids it — ARCH-0093's shipped single-binary proof depends on that. A Dapper-based
  core would have excluded SQLite; a Dapper-free one would have re-litigated a decided question. The constraint
  was findable in ten minutes and would have invalidated weeks of work. (2026-08-21)
- **"Obviously a decision" is as unreliable as "obviously duplication".** Of the members an inherited measurement
  labelled genuine divergences, `Order` and `Query` both turned out to be grammar — `Query` differs only in
  `OFFSET…FETCH` against `LIMIT…OFFSET`. Meanwhile `Upsert`, which looks like boilerplate, is three idiomatic
  strategies with different transactional semantics, and `Count` hides an overflow bound in `COUNT_BIG`. The
  label has to come from reading the member, in both directions. (2026-08-21)

- **"Flaky" is a diagnosis, and it is usually the wrong one.** A Jobs spec failed in batch runs and passed
  alone, on one store and then another, and was filed as a test-isolation problem. It was a spec depending on an
  order nothing specified: two ledger rows seeded at the same instant, tied on the claim window's entire sort,
  and the conveyor's behaviour differs by which it reaches first. Load changed the arbitrary choice, which is
  what produced the intermittency. An unrelated change then made the order deterministic and the failure
  reproducible on three stores — which is how it finally became diagnosable. Before filing intermittency as
  isolation, look for a tie the test is silently resolving. (2026-08-21)
- **Making an order deterministic will break whatever was relying on it being arbitrary.** Appending an identity
  tiebreaker to paginated reads was correct and well covered by the data suites; the failure landed two layers
  away, in the jobs conveyor's claim window, where a spec's two rows were tied. Any change that turns an
  unspecified order into a specified one needs its blast radius measured where orders are *consumed*, not only
  where they are produced. (2026-08-21)

- **A spec can encode the defect as the expected behaviour, and then nothing will ever catch it.**
  `PageOrderOwnershipSpec` asserted that a paged query carrying a caller's sort reaches the adapter with
  *exactly one* sort spec. That is precisely the bug — no tiebreaker — written down as the contract and kept
  green. When a defect has survived a suite that looks like it covers the area, read what the spec asserts
  before concluding the area is covered. (2026-08-21)
- **Closing half a law leaves the other half looking closed.** DATA-0119 moved "the order a page is a window
  onto" to the framework and closed the case where the caller named no order. Naming a sort is not naming a
  total order, and the second case sat open for a cycle under a rule everyone believed was finished. When a
  guarantee is stated as "X must always hold", enumerate the ways X can fail to hold, not the one that
  prompted the work. (2026-08-21)

- **Similarity metrics cannot answer "is this duplication".** Two attempts at scoring the four relational
  repositories both misled: raw ratios put `GetMany` at 34% when the two bodies are the same code (the score
  was eaten by `plan.` versus `_plan.` and four connection type names), and folding those differences away made
  it worse, scoring `UpdateSet` at 3% through a distortion the normalizer introduced. A ratio understates
  duplication wherever a mechanical difference repeats and overstates it wherever two stores spell different
  logic alike. Where the question is whether two implementations are the same, read them. (2026-08-21)
- **The odd one out may be the only one that is right.** Reading `Order` across four adapters to plan a
  collapse: three were identical down to the comment, and MySQL differed. The tempting reading is that MySQL
  drifted. The truth is that MySQL appends the identity to every ORDER BY as a tiebreaker and is the only store
  whose paged reads are stable over a non-unique sort — a framework gap the other three inherit. A collapse
  driven by majority rule would have deleted the fix and kept the bug. Explain the outlier before flattening
  it. (2026-08-21)

- **Check the premise of a deferred entry before believing its subject.** A register entry recorded MySQL's
  filter corpus as unmeasurable because seeding threw. The corpus was not the subject: `JSON_UNQUOTE` renders a
  JSON null as the string `null`, which is what a stored generated column is built from and what every filter
  emits, so the adapter could not write an entity with a null nullable scalar at all. It had survived because
  MySQL's suite was the smallest of the relational set and nothing in it wrote a null. A test-plumbing entry
  was a data-loss-adjacent defect. (2026-08-21)
- **When two stores fail the same way, check whether they fail for the same reason.** SQL Server and MySQL both
  refused to index text, so I declined it on both for symmetry. MySQL has prefix indexes and a prefix key is
  exact there — the engine seeks the prefix and rechecks the full column — so the symmetry was mine, not the
  stores'. Symmetry across adapters is a hypothesis to test, not a design goal. (2026-08-21)
- **A spec that claims exactness has to be given values that could break it.** The first prefix-index test
  compared a 2000-character string against `"short"`; they differ at character zero, so it would have passed
  against a truncating index. Two values sharing 2000 characters and differing only past the key is the case
  the claim is about. Ask what input would make the assertion pass while the claim is false. (2026-08-21)
- **Reuse a refusal record only where its axes are real.** DATA-0119 says new refusals adopt `KoanMagic`, but
  that record carries a Risk, a Consent flag, and an environment boundary. A capability the store does not have
  is refused in Development too and no consent unlocks it, so adopting the shape would have meant filling two
  fields with fiction. What generalizes is the obligation — name the capability, the store, the remedy — not
  the type. (2026-08-21)

- **A guard that resolves nothing answers "absent" and runs every time.** SQL Server's new index guard asked
  `OBJECT_ID(N'dbo.Koan.Jobs.JobRecord')`, which it reads as a four-part identifier, resolves to nothing, and
  returns NULL — so `object_id = NULL` was never true, the guard never fired, and the second boot failed with
  "an index with that name already exists". Koan's default storage names are namespaced and therefore full of
  dots, so any identifier passed to a name-parsing function has to be bracketed first. A guard that fails open
  is invisible on the first run and only appears on the second — which is why it took a jobs suite, not a
  connector suite, to find it. (2026-08-21)
- **A wall-clock assertion measures the machine, not the code.** A jobs spec asserting a bulk save completes in
  under ten seconds failed cold at 14.6s and passed warm, at a commit with none of the work under test in it.
  It cost a full worktree bisect to clear. Where the claim is "one batched write", assert the count, not the
  clock. (2026-08-21)

- **Before adding a capability, ask what it does to the values it touches.** Building declared indexes was the
  obvious half of the work. The half that mattered was asking what an index does to a text property: SQL Server
  read a mapped string out of the document as `nvarchar(4000)`, indexed it happily, and then rejected the first
  insert whose key exceeded 1700 bytes. Shipping that would have traded "the index does nothing" for "the index
  breaks writes", which is strictly worse, and no existing spec covered it because every fixture writes short
  strings. A new capability's failure mode is rarely where the capability is; it is in what the capability now
  constrains. (2026-08-21)
- **Sharing a runtime is not evidence.** CockroachDB speaks the PostgreSQL wire and runs the same executor, and
  MongoDB and SQLite both build indexes from the same `[Index]` attribute — none of which says the planner on
  the other engine will choose what was built. Where a claim is about a store's behaviour, prove it against that
  store. The cheap form is one spec per engine asserting the index exists *and* appears in a plan. (2026-08-21)
- **An index whose expression differs by a character from the query's is dead weight.** Every store here only
  uses an expression or computed-column index when the read spells the value identically, so the index has to be
  built from the dialect's own `Read` rather than from a spelling invented at the index site. On Couchbase this
  forced the path grammar out of the generic document plan, because an index built for a container and a filter
  compiled for an entity have to agree and could not while the grammar lived behind a type parameter. (2026-08-21)
- **`dotnet build --no-incremental` is unsafe in this repo.** It rebuilds every project at once into the one
  shared output path, and the projects clobber each other: a run produced 91 errors that a normal build did not
  have, and another left the test assemblies in a state where `dotnet test --no-build` exited 0 having run
  nothing. Warnings still surface reliably — but only on the build that actually recompiles the changed
  project, so read them from the build immediately after an edit rather than from a repeat build, which
  recompiles nothing and honestly reports zero. (2026-08-21)
- **Process-global registries are safe when one derivation owns a key, and dangerous when two do.** A sweep of
  every static registry in the tree after the pillar-catalog defect found only one shape that can go wrong:
  the same key written from two *different* derivations, one authoritative and one invented. Everything else is
  safe by construction — `ProviderMetadata` and `EntityTypeCatalog` derive the value from the key itself,
  `ManagedFieldRegistry` and the naming/write contributor registries take a union of contributions, and the
  rest have one writer. When adding process-global state, ask which derivations can reach a key: one is fine,
  two needs a rule about which wins. (2026-08-21)
- **A defensive catch that is wider than its comment will eventually swallow a deliberate guard.**
  `RegistryManifestLoader` caught every exception per type, documented as protecting the scan from types with
  unloadable references. It also silently discarded `RegisterSemanticModule`'s contradiction — one `KoanModule`
  registered under two identities — whose whole purpose is to tell an author to keep one activation owner per
  assembly. Catch the exceptions the comment names, not everything, or the guard next to it stops existing.
  (2026-08-21)
- **The framework is not announced, so an external contract is not a real constraint yet.** Package validation
  against the published 1.0.0 baseline was reporting 101 breaks — the schema orchestrator becoming a single
  owner, the vector adapter surface settling — and every one was deliberate design nobody depends on. The
  correct move was to turn the gate off (`KoanHasPublishedBaseline`) and keep the code lean, not to write 101
  suppressions recording debt to an audience of zero. Weigh a compatibility promise by who actually holds it.
  Re-enable at announcement; the gate runs at Pack only and never at Build, so it needs CI to pack deliberately
  to be worth anything. (2026-08-22)
- **Choose the verification set from what the change touches, not from habit.** This repo has 102 test
  projects; a comfortable rotation of about twenty covers the adapters and misses their abstractions.
  Promoting `TimeSpan` in `TypeClassification` (`Koan.Data.Abstractions`) was verified against nine connector
  suites and left `Koan.Tests.Data.Core` — 487 tests, the closest consumer of the type that changed — red on
  `dev` for a day. The rule that would have caught it: run the suite that owns the project you edited, before
  the suites that merely use it. (2026-08-22)
- **Prove a correctness spec by removing the guarantee, not by watching it pass.** A one-off failure of the
  jobs double-claim spec was suspected to be a real double claim. Reading settled that it could not be — the
  claim is one `UPDATE ... WHERE identity AND guard` succeeding on `rowcount == 1`, which no isolation level
  lets two callers win — but a green suite proves nothing on its own about a race. Disabling the conditional
  write turned the spec red at 104 claims where 24 were seeded, which is what makes its passing evidence.
  Do this for any spec guarding a concurrency property: the interesting question is not whether it passes, it
  is whether it can fail. (2026-08-22)
- **Three "intermittent" failures this cycle were all deterministic defects, and every one had its evidence
  discarded by a summary filter.** PMC-042 was a tie-order bug, PMC-053 was boot-order poisoning of a global
  catalog, PMC-048 turned out to be a SQL Server deadlock. None reproduced in isolation; all three reproduced
  under the batch shape that first produced them, and named themselves in one line once the output was kept.
  Treat "did not reproduce" as "was not captured" until the run has been repeated with the full log or TRX
  preserved. (2026-08-22)
- **A summary filter over a test run turns a deterministic defect into a folklore flake.** The SQLite connector
  suite reported a failure cluster four times across two days and passed on immediate re-run every time. Three
  investigations concluded "environment", eliminating parallelism, fixture paths, connection pooling and fault
  containment — all sound, all beside the point, because the defect was in `Koan.Core` and nothing about the
  suite could have led there. Every one of those runs was read through a `grep` that kept the pass/fail tally
  and discarded the exception. The run that was captured to a file named the cause in one line, and the fix
  landed the same hour. A cluster of unrelated failures is a question about *what was thrown*, and no amount of
  reasoning about the suite substitutes for reading it. Capture full output or the TRX before forming a
  hypothesis. (2026-08-21)
- **Process-global state that accepts a guess as authoritative will eventually refuse the truth.**
  `KoanPillarCatalog` let `ProvenanceRegistry` register an invented placeholder for a pillar no manifest had
  declared. When the real manifest arrived its colour and icon differed, the merge refused it, the owning module
  threw during register, and every `AddKoan()` in that process failed afterwards — the whole cascade decided by
  which module happened to report provenance first. A registry that holds both inferred and declared facts has
  to know which is which; the fix was one flag and a merge rule, and the absence of it cost four red runs
  diagnosed as flakiness. (2026-08-21)
- **A capability one adapter refuses and three ignore is a defect in the three.** SQLite and Redis refused an
  explicit map under an ambient partition — a declared map pins one container and cannot honour a request for a
  different one. MySQL, SQL Server and PostgreSQL served the pinned container silently, so a caller who asked
  for isolation got none and no signal. When adapters disagree about whether something is supported, the loud
  one is usually right: answering an impossible request with silence is worse than a wrong answer, because the
  caller's next step is to trust it. (2026-08-21)
- **This repo builds every project into one shared path outside the working tree, so only one build may be in
  flight at a time — and a worktree build clobbers the main tree's binaries.** Two false regressions came from
  this in one session. First, load-bearing checks running in the foreground rebuilt the shared assemblies with a
  fix deliberately disabled while a background regression was testing them: nine SQLite failures that did not
  reproduce. Then a baseline worktree built at an older commit overwrote the same output, and the next
  `--no-build` run tested a mixture of two trees. Rules that follow: never run a build or test while another is
  in flight; after building any worktree, rebuild the main tree before trusting `--no-build`; and treat a
  cluster of unrelated failures in one suite as a build-provenance question before a code question. (2026-08-21)

- **A shared seam is only proven by adopting it, and adoption is where its lies surface.**
  `RelationalSchemaOrchestrator` was 746 lines, registered in DI, resolved by nobody, and looked complete.
  Moving four adapters onto it found: an entry point that compiled a *second* mapping by reflection, so any
  caller would have validated a table it neither reads nor writes; four of nine members that existed only as
  defaults feeding the others, one of which rendered a JSON path in a spelling no dialect uses; no way to
  express the persisted computed columns two adapters have always built; and a neutral nullability field no
  executor read, whose only effect was to invent drift on the one store that checks. None of that was visible
  from reading the seam. Write the first consumer before believing the abstraction. (2026-08-21)
- **When four implementations disagree, decide which kind of disagreement it is before unifying.** SQLite,
  PostgreSQL, SQL Server and MySQL spelled nullability three different ways, validated to four different
  depths, and built indexes on one store out of four. Only the second and third were *decisions* to move to
  one owner. Nullability is a store convention, and forcing one neutral answer would have been wrong for
  three of the four; column types cannot be compared by the framework at all, because a CLR type cannot see
  a character set and a store type cannot be mapped back. Move the decision; leave the vocabulary. (2026-08-21)
- **A validation that reports one severity for everything was written by someone who only had one case.**
  Whether a schema difference stops a boot is a per-column answer — identity and the structured document on
  any matching mode, a projected column never under Relaxed, everything under Strict — and four private
  validations had each answered it differently and partially. Findings that carry their own severity replaced
  four parallel string lists; the shape of the type is what made the rule statable at all. (2026-08-21)
- **A hardcoded health answer is not a health answer.** Three relational adapters returned
  `TableExists = true, State = "Healthy"` as literals after a readiness call, so the schema-validate
  instruction was structurally incapable of reporting ill health, and no test noticed because the value was
  never wrong in the cases anyone ran. (2026-08-21)
- **Before attributing a red test to your change, run it against an unmodified worktree.** A Jobs/PostgreSQL
  failure appeared in the middle of a large refactor and looked like fallout; it reproduced identically at
  `HEAD` with none of the changes present. `git worktree add --detach <short-path> HEAD` is the cheapest
  answer — keep the path short, because a scratchpad path can exceed Windows' filename limit mid-checkout
  and leave a half-written tree. (2026-08-21)
- **A test double that is more capable than production hides defects.** Canon's persistence double
  returned the object it was handed, so nothing could ever be lost in storage. Every Canon spec
  passed while the pillar's central promise — messy arrivals converge — was broken for every real
  adapter. A double must be honest about the property that makes storage storage: serialization.
  Making it so gave an existing spec teeth it had never had. (2026-08-20)
- **A seam that cannot represent the concept produces a lying implementation, however well built.** Sparse
  projection blanked fields because `TEntity` had no vocabulary for *absent*, so `default` had to mean it — and
  `0001-01-01` is not "absent", it is a date. Before asking who should own a decision, ask what the type can
  *say*: a seam missing a word will be filled with a plausible wrong one. The relational schema seam needed two
  additions for exactly this reason before any adapter could adopt it without losing validation. (2026-08-20)
- **Assert the decision, not a sample of its effects.** A spec that paged an unsorted corpus and checked the
  pages partitioned it passed with the guarantee removed — five rows come back from a small table in physical
  order regardless. Where the change is "this decision now has one owner", assert that the owner made it; an
  end-to-end sample can agree by luck and then be kept as false comfort. Check a new spec against a *disabled*
  fix before trusting it. (2026-08-20)
- **A capability question belongs to the provider, not to a static list.** Streaming refused an order key by
  its CLR type before any adapter was asked, which held every provider to what the weakest one manages — and
  the remedy it offered, "materialize the query", was the one thing streaming exists to avoid. The per-provider
  check already existed a few lines below. Prefer: attempt, let the provider decline, and name it in the
  refusal. Where behaviour merely *varies* by backend rather than being unavailable, explain it in the facts
  instead of forbidding it. (2026-08-20)
- **A spec that only compares answers cannot see whether the store did the work.** Every adapter ordered
  `-Sightings.LastChangedAt` correctly while none of them pushed it down: the framework's sorter finished
  the job over the whole materialized result. The surface suites were green throughout. Where pushdown
  matters, assert the store's window declaration (`DataCapabilities.Window.Judges(order)`) alongside the ordering — and
  read a receipt before believing a claim about which layer answered. (2026-08-20)
- **A cross-adapter ordering corpus must be a total order.** Ties pin LINQ's stable sort against databases
  that promise nothing among equals, and fail on whichever store breaks them differently — a failure that
  is not a defect. (2026-08-20)
- **A suite that shells out must inherit its own build configuration.** A sample spec pinned
  `-c Release --no-build` while its build produced Debug, so it passed only on a machine where
  someone had previously built that sample by hand. (2026-08-20)
- **Readiness that cannot become green is worse than red.** A probe that reports unhealthy until
  something provisions, in a system where nothing provisions until traffic arrives, deadlocks under
  any orchestrator. Distinguish *not yet written to* from *broken*. (2026-08-20, ARCH-0128 wave)
- **Certification is deliberately manual.** `pr-gate` builds and projects but runs no tests, so red
  suites accumulate unseen between explicit ratchet runs. Run `scripts/green-ratchet.ps1` at a real
  boundary and read `artifacts/ratchet/test-manifest.json`, rather than trusting a green PR.
- **Sample suites are the only proof of the real process.** In-process specs cannot see stdout
  ownership, shutdown, discovery health, or ambient flow across an async hop. Every framework-level
  defect found by running a sample end-to-end was invisible to the in-memory suites.
- **A deferred entry records the tree on the day it was written.** Verify the premise before working
  one; the register's own contract says why.

- **Fail-fast beats heroic: forbid the workaround before praising the workaround.** The first cold run of the
  POC recipe spent fifty minutes inventing a seeder, vector wiring, and namespaces, and returned a 9/9 "pass"
  with a minefield under it. The same journey under stop-at-first-blocker rules produced three sub-eight-minute
  iterations, each carrying exactly one defect and one fix, and ended in a clean pass. An agent that pushes
  through ambiguity hides the defect behind a workaround; an agent that stops at it hands you the defect. Write
  the stop rules down - agents default to heroism because their training rewards task completion, and "the
  blocker report is the deliverable" changes behavior in one iteration. (2026-08-23)
- **Teach against the feed, not the source.** A recipe written against dev source failed on nuget.org's 1.0.2:
  `Dimensions` did not exist there, and the derived vector space did not either, so attribute-only saves threw
  "no declared space" while the docs promised they would just work. The code was right and the documentation was
  still wrong - repo-ahead-of-feed skew is a documentation defect even when the code is correct. State the
  package set a page was verified against, and when the feed lags the source, say which incantation works today.
  (2026-08-23)
- **What an agent builds while struggling is a diff of what the docs failed to say.** A cancelled evaluation left
  no report, but its final file states confessed everything: an invented HostedService seeder mapped to
  unspecified seeding, an explicit vector-space lambda mapped to unstated zero-wiring, three discovered usings
  mapped to a fragment instead of a whole file. Read the artifacts of a struggle as forensic evidence before
  asking for a summary. (2026-08-23)
- **Documentation that is not routed to at the moment of failure is indistinguishable from missing
  documentation.** The Onnx README always said "downloads nothing at runtime", and an agent still burned half an
  hour on a model acquisition that does not exist - because the error it saw ("No source found with capability
  Embedding") pointed nowhere. Fixing the content was not enough; the recipe now links the connector README, the
  README carries the acquisition block, and the deeper fix - the error message itself naming the correction - is
  queued. Route first, then write. (2026-08-23)
- **Verified exemplars beat instructions.** "Copy ProduceSearchController" resolved in seconds what paragraphs of
  explanation could not, and every ladder recipe now opens its moves with a copy-from-here table whose paths are
  lint-checked against the tree. Compiled samples cannot drift from the framework, which makes them the only
  instruction material that is simultaneously current and proven. (2026-08-23)
- **A property defined in Build.props is empty inside Packages.props.** The tmp/ scratch exemption referenced
  `$(_KoanScratchRoot)` from Directory.Packages.props; the property lives in Directory.Build.props, so it evaluated
  empty, `StartsWith('')` matched every project, and central package management switched off for the entire
  repository - surfacing as NU1015 storms in unrelated test projects. Define the root property in the file that
  consumes it, and treat "unrelated projects broke" as a props-scoping question first. (2026-08-23)
- **Blind cold-runs of the capabilities tree: four domains, zero routing failures - the leaves leaked, not the
  map.** Four parallel evaluators, each handed only a user sentence and `docs/capabilities/index.md`, routed to
  working code in every domain: ranked semantic search through a live Ollama, media derivatives with a
  recipe-hash fingerprint matching the served header, Acme/Globex isolation proven against IDOR and forged
  carriers, and background jobs surviving a mid-flight kill. Every failure was a leaf gap, and the class was
  always the same: symbol origins and environment facts (a missing using, an unstated namespace, a persona
  cookie, a template without a wwwroot). Routing, constraints, and honest absences all held. The corrective
  errors taught, too - the fail-closed tenancy message named its own fix. (2026-08-23)
- **MSBuild/NuGet/NativeAOT plumbing traps have their own page now.** Feature-switch folding at ILC time,
  SDK-seeded escape-hatch properties, NuGet's conventional-asset-name-only import rule, generated packaging
  output owning `<PackageId>.props`, and the diagnostic trio (`-preprocess`, `-getProperty`, `ilc.rsp`) are
  written once at [docs/engineering/msbuild-nuget-debugging-notes.md](engineering/msbuild-nuget-debugging-notes.md);
  consult it before debugging anything that lives between a package and the compiler.
- **Snippet usings are never optional — they are the #1 blind-run killer.** Across five cold-agent runs
  (2026-08-26), the dominant doc-defect class was missing `using` statements: `AddKoan()` (Koan.Core),
  `Save()` (Koan.Data.Core), `[Embedding]` (Koan.Data.AI.Attributes) — each caught by an agent that
  correctly refused to guess. Capability-leaf samples must state their complete using-block inline,
  labeled per symbol. A leaf that assumes "the app grammar" taught elsewhere is a leaf-island; cold
  readers island-hop.
- **Every capability needs the full scaffold named, layer by layer, with its corrective failure
  message.** The AI-gateway cold run composed four packages and still had zero embedding sources
  (first save threw "No source found with capability 'Embedding'"), then zero vector stores ("No
  vector adapter is available"). The "You need" table must name every layer and quote the exact
  error each missing layer produces — the error text is the doc that agents actually read at failure time.
- **KoanRegistry statics reset after module registration.** Anything needing discovered types at
  runtime (enqueue-time job binding, per-model closures) must build from composition-plan/DI state
  that survives, never from `KoanRegistry` snapshots taken at Register. Verified by the Canon
  stage-job seeding (canon-rides-jobs).
- **In-memory tier: Entity statics and the ledger's private store are two different worlds.**
  Ledger-owned data must be read through `IJobLedger` (e.g. `Running()`), never via `Entity.Query`
  on the in-memory tier — the Jobs death-sweep initially saw an empty world through the wrong pane.
- **bash-regex edits on C# files corrupt silently; revert-and-redo beats surgical debugging.**
  A PowerShell -replace overwrote a `SetStatus(Queued, deferred)` line with a Dead-branch line and
  duplicated notifies; the corruption surfaced two suites later. Fix: Edit tool only for code;
  when edits get weird, `git checkout` the file to last-green and re-apply carefully.
- **The external-agent blind run (prompt relayed by Leo to a different harness) works** and catches
  what context-poisoned agents cannot see. Two structural requirements for the prompt: docs fetched
  from the dev branch online (never local paths — no uncommitted state, no scaffolding leaks), and a
  restore-availability gate up front (nuget.org indexes list versions before blobs are restorable;
  new package IDs can queue ~35 minutes).
- **`Set-Content -NoNewline` on multi-line content flattens files to one line.** PowerShell string
  handling corrupted CONTINUATION.md during an edit; rebuild from known content rather than
  repairing character soup. (2026-08-24)

- **Newtonsoft hydration populates constructor-seeded collections — set `ObjectCreationHandling.Replace` at
  every framework deserialize site.** The default `Auto` handling ADDS stored list items onto whatever the
  entity's constructor built, so a ctor that seeds an audit collection (e.g. `CanonStage<T>`'s "Stage
  created" transition) duplicates that entry on EVERY save/reload cycle — 3–5 ghosts per receipt in the
  blind capability run (PMC-061, fixed 2026-08-27 in `RelationalManagedMapping` and
  `EntityJsonSerialization`). The law: hydration is store-authoritative; constructors own creation-time
  artifacts and hydration must discard them, never merge with them. When a ctor-seeded list grows across
  cycles, suspect the serializer before the state machine. (2026-08-27)

- **A plain-SDK package must never ship `<Content Include="wwwroot\**">`.** Static-web-assets from a
  plain `Microsoft.NET.Sdk` package re-root against the CONSUMING app's content root, so any referencing
  app without a `wwwroot` folder (`dotnet new web` creates none) crashes at startup with
  `DirectoryNotFoundException` in `StaticWebAssetsLoader` — before its own code runs. Ship the file as
  an `EmbeddedResource` and serve it from a mapped endpoint (the StaticController pattern). Found by the
  trust-leaf blind runs 2026-08-27 (`Sylin.Koan.Web.Auth.Connector.Test` 1.0.9 → fixed in 1.0.10).
  Related: nuget clients cache flatcontainer indexes ~30 min — a just-published fix resolves as the old
  version unless the consumer pins it. (2026-08-27)

- **A fix that compiles is not a fix that ships — reflection call sites bypass the compiler.** The
  `EntityUpsertRequest` arity change built with 0 errors while `Koan.Mcp`'s `RequestTranslator`
  constructed it via `typeof(EntityUpsertRequest<>).MakeGenericType(EntityType)` — one type
  argument, broken at runtime for every MCP upsert tool call. Found only when "do we have
  regressions?" forced a repo-wide sweep. The rule: on any changed contract, sweep repo-wide for
  reflection/`MakeGenericType`/string-based activation of it, and "verified" means full
  unfiltered suites plus a solution-wide build — filtered runs and single-project builds are
  assumptions, not verification. (2026-08-28)

- **Two agent sessions on one working tree will fuse each other's work.** The announcement and
  analytics sessions shared `dev`: staged files vanished between commands, an orphaned commit
  held the only copy of a fix, and the other session's cascade committed it under its own
  message — which is also why recovery was possible: that session narrated the race in its
  commit message. The rule: serialize sessions per working tree (lockfile or turn-taking),
  re-check `git log`/`status` immediately before staging, and never assume staged state survives
  a tool-call boundary. (2026-08-28)

- **Agents transcribe artifacts; they do not obey advice.** Adding a complete one-block skeleton
  to the skill cut a build's wall time 31% and input tokens 44% (404→279 s, 2.44 M→1.36 M); a
  sequencing *sentence* ("verify once, not twelve times") changed nothing — build/run cycles
  stayed 12/12 and wall rose. The durable rule: to change agent behavior, ship a mechanical
  artifact it can copy or execute; prose discipline is filtered out. (2026-08-28)

- **Unattended agent runs need the no-pause contract in the prompt, and globally installed skills
  are visible to every run in every directory.** The global `explore` skill's plan-approval gate
  stalled an unattended benchmark control arm at 33 seconds — zero code, waiting for a human who
  did not exist; one sentence in the prompt fixed it. Corollary: benchmark treatments must never
  ride on globally installed skills (they contaminate both arms) — deliver treatment through a
  pointer in the prompt. (2026-08-28)

- **Environment fixtures are traps for smaller models; sign every fixture.** A `local-feed/`
  folder of 0.8.x nupkgs (an offline-restore test fixture) redirected qwen38-27b's entire budget
  into hunting cache hits while frontier models ignored it; the stall vanished when the fixture
  was deleted. The rule: any directory that resembles a package source but is not one carries a
  README stating what it is and that public projects restore from nuget.org. (2026-08-28)

- **Grader bugs fabricate results in both directions — gate on the score line existing.** An
  empty grade file made a gate's score comparison vacuously true (a false ALL-STAGES-PASSED), and
  a `set -u` unbound-variable crash zeroed scores mid-run. The rule: a gate fails when the score
  line is absent, graders are smoke-tested against a known-good and a known-bad artifact before
  first use, and grader-defect classes found during a campaign are recorded beside the results
  they almost corrupted. (2026-08-28)

- **Local-tier agent failures must name their layer: transport, sustainment, or commitment.**
  The same "0/9, 0/1" outcome sat at three different layers: opencode↔Ollama dropped tool calls
  on real tasks (transport); qwen38 `daily` ended turns mid-research (sustainment); `max`
  researched for the full 45-minute cap and never wrote a file (commitment). The fix differs per
  layer — a "fails locally" datapoint without the layer named is uninterpretable, and the levers
  (different harness, auto-continue, task scaling) are operator decisions, never silent
  substitutions. (2026-08-28)
- **A discovered-descriptor Type needs its constructors rooted, and only the run finds the gap.**
  An adapter consumer published clean as a single NativeAOT binary and died at startup:
  `ValidateOnBuild` could not find "a suitable constructor" for `HealthProbeScheduler`, whose Type
  reaches DI through the generated `KoanRegistry` descriptors and is activated by
  `Describe(type, type, ...)` — nothing static, so ILC trimmed every ctor. The fix is
  `[param:|property: DynamicallyAccessedMembers(PublicConstructors)]` on the descriptor's Type
  (BOTH targets: a positional record's `[property:]` alone does not cover the ctor param the
  trimmer flows through). Publish-success would have hidden it forever; the binary's first run is
  the authority, and the same probe now serves 200. (2026-08-29)
- **A container fixture whose engine image ships no HEALTHCHECK hangs forever on the default wait.**
  `UntilContainerIsHealthy` waits for a status nothing will ever report — the Firebird suite sat
  27 minutes with zero output and an idle test process. Wait on the internal port instead
  (`UntilInternalTcpPortIsAvailable`) or a real endpoint, and when a run stalls with no output,
  stack the test process (`dotnet-stack report -p <pid>`): no test thread running means the fixture
  never finished, not that a spec is slow. Prefer running the xunit v3 exe directly for live output.
  (2026-08-29)
- **Regenerate generated truth at the boundary, and know which command owns the file.**
  `package-quality.json` (102) had drifted to 105 projects — `Hygiene` shipped but was absent, so
  the shelf check read a stale world; the connector matrix likewise. The writer is
  `dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json`
  (plain `inventory` prints a raw dump with trailing garbage, not the file), then
  `scripts/build-connector-matrix.ps1`. After regeneration the deeper latent defects surface (a
  shelf row missing its **not assessed** marker) — fix those, don't re-stale the file. (2026-08-29)
- **The package quality gate greps README shape, not intent**: the title line must be the exact
  `# <PackageId>`, install must be a real `dotnet add` expression, meaningful use and boundaries are
  recognized by heading keywords ("what it adds", "limits", "unsupported", "guarantees"...). Write
  the headings the gate can see; two new connectors went review-required → structurally-ready on
  nothing but title and heading spelling. (2026-08-29)
- **A scratch NativeAOT probe must import the Koan AOT substrate targets itself.**
  A `ProjectReference` consumer does not receive the package's buildTransitive targets, so a probe
  project in `%TEMP%` publishes with NO `koan.modules.manifest` and NO `koan.trimroots.xml` —
  Reference=Intent connectors are then invisible to boot discovery (ILC trims the whole assembly)
  and the app answers "No vector adapter is available" while everything looks installed. Import
  `src/Koan.Core/build/Sylin.Koan.Core.targets` explicitly in the probe csproj (samples get it
  centrally from Directory.Build.targets). Same family: anonymous-object metadata passed to
  `Vector<T>.Save` loses its properties under ILC — pass a dictionary. With both, the vector
  probe's full save/get/search/delete wire round-trip ran inside the single-file binary.
  (2026-08-29)
- **Options ctors need rooting at the registration chokepoint, not at the options type.**
  The AOT vector probe booted and died at `ValidateOnStart` with
  `MissingMethodException: Constructor on type 'Koan.Data.Core.Options.DirectOptions' not found` —
  ILC trimmed every `AddKoanOptions`-registered options ctor because nothing annotated the flow.
  The compile-time IL2091s were pointing at it the whole time. Fix at the flow source:
  `[DynamicallyAccessedMembers(PublicParameterlessConstructor | PublicProperties |
  NonPublicProperties)]` on `AddKoanOptions<TOptions>`'s generic parameter
  (`Koan.Core/Modules/OptionsExtensions.cs`), the options-twin of the KoanRegistry descriptor
  rooting. The publish log's trim warnings are the checklist; the run is the verdict. (2026-08-29)
- **A Kestrel wire-contract fixture must serialize with Newtonsoft, not `Results.Json`.**
  `Results.Json` runs System.Text.Json, which serializes `JObject`/`JArray` graphs as nested
  arrays of key/value pairs — the adapter then fails deserialization on responses that "look"
  right. Build the JObject and return `Results.Text(doc.ToString(Formatting.None),
  "application/json")`. And `deleted`-style counts from real stores can lie (Chroma counts
  requested ids, not removed rows): derive mutation outcomes from a pre-fetch, never from the
  wire receipt. (2026-08-29)
- **Chroma 1.5.9 quietly changed its wire**: REST v2 lives under
  `/api/v2/tenants/<t>/databases/<db>/`, item routes take the collection UUID only,
  `hnsw.dimensions` is not a create field (dimension pins from the first upsert), where-clauses are
  single-key dicts or explicit `$and`/`$or` (multi-key implicit AND is rejected), ranges are
  numeric-only, and a live-observed WAL bug corrupts null-metadata upserts around collection
  deletion — always write `{}` metadata entries. Probed facts live in the Chroma adapter's
  TECHNICAL.md; the reusable rules are in `references/vector.md` of the create-adapter skill.
  (2026-08-29)
- **Re-check the ledger before re-running a campaign: PMC-049 was already answered when re-asked.**
  The 2026-08-21 MEMORY note ("carried as PMC-049", server adapters unexamined) predates its own
  resolution — `aot-verify.ps1` measured all six cells (Sqlite, Postgres, Cockroach, MySql,
  SqlServer, SqlServerInvariant) and DATA-0120/ARCH-0093 record it. The genuine gaps after the
  create-adapter session were narrower: CouchDb had never been AOT-run at all, Firebird's proof
  lived only in a one-off scratch probe, and the vector claim had no durable artifact. All three
  closed 2026-08-29: aot-verify gained Firebird and CouchDb cells (green with receipts,
  win-x64), and `samples/fundamentals/AotVector` carries the vector/AI-composition proof as a
  runnable sample. The AotVector IL2091s were
  annotated away at their flow sources the next day (the other `AddKoanOptions` overloads,
  `FixedOptionsMonitor<T>`, and `BoundedSingleFlightCache` — whose `Lazy<TValue>` became a
  per-entry exactly-once holder because Lazy's trim metadata demands a public parameterless ctor
  its values never use); zero IL2091s on republish, Core 119/119, Data.Core 492/492. Remaining
  unmeasured: linux/arm64 (PMC-051). (2026-08-29/30)
- **Zero configuration is a claim to prove, not a phrase to write.** The connector-forge adoption
  audited each new adapter with a bare package reference + `AddKoan()` against a conventionally
  started container. Two failed: Firebird discovery health-checked by ATTACHING koan.fdb, so a
  fresh container (database not yet created by managed lifecycle) was "unhealthy" and auto refused
  to resolve — health now treats isc_io_error as reachable-and-authenticated. CouchDB 3.x refuses
  to start without an admin user, so a null credential default is a guaranteed 401 — credentials
  now layer config keys > the official image's COUCHDB_USER/COUCHDB_PASSWORD env > the
  Testcontainers/official-docs default admin/password (prior art: Testcontainers modules and the
  image docs both use admin/password; Aspire generates because it owns the container — Koan does
  not, so the stable convention is the honest default). Also: stale consumer builds will lie about
  a fix — ProjectReference consumers do not rebuild referenced projects under `--no-build`.
  (2026-08-30)
- **"The query is a SELECT" is not a read-only guarantee, and a security text rule should not need a lexer.**
  `?q=` reached `QueryRaw` as SQL, and measuring the drivers showed more than the audit had claimed: Npgsql
  executes every statement of a command, and `Microsoft.Data.Sqlite` runs the rest of a batch when the reader is
  *disposed* — even when the first statement returned rows — so a stacked `DROP TABLE` ran on both. The floor
  that holds is a text rule plus an engine-enforced mode: `RawSql` refuses `;` and NUL wherever they appear (a
  lexer that disagrees with the engine is how a second statement gets through; the cost is that a value
  containing `;` travels as a parameter), PostgreSQL runs the read in `SET TRANSACTION READ ONLY`, and SQLite on
  an *unpooled* connection with `PRAGMA query_only` — a pooled one goes back to its pool still holding the
  pragma, which was measured, not assumed. A mode that must not leak is set on a connection that cannot be
  reused. (WEB-0074, 2026-10-19)
- **A green NuGet audit says nothing about the media codecs.** SkiaSharp publishes no advisories for what it bundles
  (libwebp, libpng, libjpeg-turbo, zlib, expat, FreeType, Brotli, Wuffs), so a codec CVE has to be watched for and
  answered by a version bump. And when the same recipe steps start producing different bytes, bump
  `MediaRecipe.OutputGeneration`, or old renders keep being served. (MEDIA-0010, 2026-10-31)
- **Some test projects cannot restore today, and it is not your change.** `NuGetAudit` fetches advisories online
  and `tests/Directory.Build.props` turns warnings into errors, so a newly published advisory (MessagePack 3.1.8
  NU1902) makes the MCP, Tenancy, and Cache.Web suites fail restore in 3 seconds with no
  test output. Run them with `-p:NuGetAudit=false` before concluding anything about a change. Test outputs also
  live in `%TEMP%\Koan-framework\tests\<project>\` — shared by every worktree of this repository.
  (2026-10-19)
- **`--no-incremental` cannot build a test project here.** Rebuild's Clean deletes the restored assets in that shared
  `%TEMP%` output, so the build fails `NETSDK1004`; prove warnings with `--no-incremental` on the source project, and
  treat a `NETSDK1004` as a missing restore, not a defect. (2026-10-29)
- **"The facade is the gate" is a claim about every verb, so the proof needs a leg per verb.** ARCH-0103 dismissed the
  batch-delete IDOR on exactly that argument, and the batch was the one facade verb that forwarded caller ids to an
  identity-only native delete: `Batch().Delete(otherTenantsId)` deleted the row on SQLite, InMemory and Json. The
  isolation proofs (`DataAxis.AssertNoLeak`, `ManagedFieldNoLeak`) covered DeleteMany, DeleteAll and RemoveAll and
  had no batch leg, so a matrix read as complete while it skipped a verb. When a guarantee is "every path through the
  owner", list the owner's public verbs and check the proof names each one. (DATA-0124, 2026-10-21)
- **A guard that compares what the caller wrote guards spelling, not safety.** `Move` refused a transfer onto itself
  by comparing the declared `(source, adapter, partition)` triples, after resolving both routes and discarding the
  result. `From(source: "Default").To()`, a source in another case, a source with no connection of its own, an
  inherited ambient partition and a partition in another case all passed it, and each Move deleted every row it had
  just written onto itself. The routes the operation will use are the only honest input to a same-place check; ask
  the owner that opens the connection (the adapter) where it lands. (DATA-0125, 2026-10-21)
- **A label the caller writes is a claim, so the owner that can check it must.** Source policy admitted
  `Execute("DELETE ...", Read)` on a ReadOnly source because the effect is whatever the caller declares, and the
  raw-read lane that would have refused the write already existed one method away. The same shape hid in analytics:
  its SQL ran through the instruction gate labelled Read, so the gate's scope rule never asked what the SQL read.
  Where a guarantee rests on a declared effect, put the enforcement where the effect actually happens (the
  connection), and give framework-composed SQL its own door bound to the scope it was composed under.
  (DATA-0128, DATA-0129, 2026-10-21)
- **Lowering one verb onto another inherits the other's defects.** Routing `Clear` to the facade's `DeleteAll` gave it
  scope, Lifecycle and soft-delete semantics, and also NK-100: inside `WithDeleted()` the bounded-page soft delete
  never terminates, so a spec that used to finish hung the suite. When a fix re-expresses a path through an existing
  owner, run the new path under every ambient that owner is already known to mishandle. (DATA-0129, 2026-10-21)
- **"Inside the transaction" is a property of every write, so the refusal belongs at the one chokepoint writes
  cross.** Deferral lived per verb in `Data<T,K>`, and every verb that did not opt in quietly ran at once. Data now
  defers what it can, and any write that still reaches the facade guard under an ambient coordinator is by
  construction one that could not be deferred, so the guard refuses it. (DATA-0131, 2026-10-21)
- **A native transaction is an ambient the adapter owns, and two things leak out of it: the schema and the
  ambient itself.** Dispatching a scope's writes inside one SQLite `BEGIN IMMEDIATE` is only the start. Readiness
  provisions tables on its own connection, which then waits on the write lock the scope holds, so provisioning runs
  before the transaction opens; a table a lifecycle write still creates inside it rolls back with it while readiness
  remembers it as provisioned, so the unit invalidates what it provisioned on rollback. And an `AsyncLocal` assigned
  inside an `async` method never reaches the caller: the ambient is set synchronously, in the caller's flow, before
  the first await, through a box the asynchronous open fills in later. (DATA-0158, 2026-10-29)
- **A store-kept index rides the row's own statement, so no write path has to know it exists.** Maintaining SQLite's
  FTS5 table from the repository would have touched every write path (single, bulk, batch, conditional, transfers) and
  still missed the next one; triggers on the table, and a generated column on PostgreSQL, put the entry in whatever
  write unit the row is in, the ambient atomic commit included. FTS5's auxiliary functions and `MATCH` name the
  virtual table itself, never an alias of it. (DATA-0159, 2026-10-29)
- **Koan v2.3 delivered disjunctive bitset facets, HTTP/syndication/OpenGraph helpers, ONNX CPU `Ai.Rerank`, and ordinal string range pushdown.**
  `BitsetFacetIndex` and `Data.FacetCounts` provide leave-one-out disjunctive counts (`Koan.Data.Core`);
  `KoanConditionalGet` (weak-ETag `304`), `KoanContentNegotiation` (`.md` / `text/markdown`), `KoanSyndication` (Atom 1.0 /
  JSONFeed 1.1), and `SocialCardSvg` (`Koan.Web.OpenGraph`) cover web/feed/card primitives; `OnnxEmbeddingAdapter` implements
  in-process CPU `IRerank` / `Ai.Rerank`; and `InMemoryFilterEvaluator` now compares strings ordinally,
  matching the v2.1 `LinqFilterCompiler` ordinal lowering and SQLite's prefix range (`#19`/`#20`). (2026-12-02)
- **The v2.3 and v2.2 V4/V5 surface was recorded after the fact, and reading the code changed the claims.**
  DATA-0186, DATA-0187, JOBS-0012, BUILD-0076, WEB-0097 and AI-0049 were written on 2026-12-02 from the shipped
  code rather than from the commit messages, and each carries a "Known limits" section. What that reading found:
  dogfood `#33` is still open (`Ai.Judge` never reaches `RerankModelPath`, and no cross-encoder asset ships);
  `FacetCounts` materializes every matching row with no bound; the four web helpers are static utilities that
  `AddKoan()` does not compose, and `KoanConditionalGet` defaulted to `Cache-Control: public` (now
  `private, no-cache`); DATA-0185 said `SubPartition` joins with `/` when the code joins with `.`; and V4 let a
  dictionary filter key reach a SQL literal unescaped. A feature that ships without its record ships without
  anyone having read it whole. (2026-12-02)
- **The same escaping written in four adapters was wrong in four adapters; written once, it was testable once.**
  The dictionary-key injection existed because SQLite, DuckDB, SQL Server and PostgreSQL each built a JSON path
  into a SQL literal themselves, and each forgot the same quote. Moving it to `RelationalJsonPath` left the
  dialects one call each, and running one shared oracle (`DictionaryKeyConvergence`) on real stores then found
  what reading could not: SQL Server matches a path label against the raw stored key text, so `'`, `"` and
  non-ASCII keys silently matched nothing even after the injection was closed. Before adding a helper to an
  adapter, look for the level (core, data, relational, document) where every adapter already needs it, and put
  the proof in the shared test kit so each store runs it. (2026-12-02)
- **Two branches of one algorithm let the guards stay on the branch nobody uses.** `QueryStreamCoordinator` held a
  primitive loop and a legacy loop; every store had moved to the first, and the refusals for a store that ignores the
  seek lived in the second. A fake that was only a legacy repository kept the suite green, and a store that ignored the
  seek would have streamed forever (a test process reached 20 GB). Keep one algorithm, put the guards on it, and give a
  test that can fail to end its own timeout in the test, not in the person running it. (adapter convergence `S1`,
  2026-12-08)
- **"Every card done" is not the outcome until the whole tree is measured.** About 290 commits went in with focused
  proofs and no whole-solution run; the first one (`C1`, 10,689 specs) found four convergence regressions (a probe
  template on the old factory contract, a required zen-garden intent with no owner after a rebuild, a partition hashed
  case-sensitively, a provisioning gate reading the process environment) and six fixtures that probe a container and
  then bind it. Each regression sat behind a green focused suite. The size measure (`Z2`) likewise found 33 of 51
  adapters above twice their estimate, which no card had been asked to watch. (2026-12-09)
- **A read has one judge for the window, declared per order and applied whole.** A store declares which orders it
  judges (`WindowSupport.Judges`) and where it puts nulls; it takes the order, the seek and the take together or none of
  them, and Koan applies the rest. A partial sort or a per-axis receipt allowed a store to seek while Koan ordered, so
  one page could skip or repeat rows. One compiled `ReadPlan` and one executor serve every verb; the parallel planner
  and its per-axis facts were deleted in `RW6` so a spec cannot pass on dead code. A read refuses only when the
  caller marks the capability `Required`. See the `docs/initiatives/adapter-convergence/LEDGER.md` entries `RW2` to
  `RW7`. (2026-12-09)
- **A required intent resolves in the graph at reach, never in options, and a failure that waiting can fix is retried.**
  `zen-garden://` and `auto` are routes; `AdapterGraph.Reach` resolves them once for every node, and an options type
  that discovers or throws on an intent has two owners. The discovery result says whether waiting can help
  (`UntilChanged`): a container still starting is retried, an invalid intent waits for a change. (`ZG`, 2026-12-09)
- **Ask the server before acting, and classify by code, never by message text.** A lost create race is recognized by a
  code in the store's one failure map (Mongo 48, 68, 85, 86 as `Conflict`). Redis gives no code, so RedisVector asks
  `FT._LIST` before creating or reading an index and asks `COMMAND INFO FT.CREATE` before probing Search. A copy of the
  same `NodeNotReadyException` entry in 20 failure maps had drifted (`MissingDependency` retried on some stores and
  failed on others); the owner is Core. (`E8`, `F3`, 2026-12-09)
- **Implement, compile, cluster, then test once.** From `RW2` on the cards were built and compiled in batch and proved
  together in the final pass (owner instruction, 2026-12-09), so each ledger entry lists what that pass must prove,
  including the specs that were edited blind. A review that reads the diff finds defects the focused runs do not (the
  `RW2` review withdrew the claim that no executor decision changed). (2026-12-09)
- **A test tier is what the test proves, held by the project that contains it.** Six tiers (`Unit`, `Composition`,
  `Contract`, `Delivery`, `Saturation`, `Live`) are declared once per test project (`<KoanTestTier>`) and stamped as the
  `KoanTier` trait; no spec carries its own tier. A boundary is proven at a declared small limit
  (`Koan:Data:Relational:MaxParameters` at 10 with 35 rows), a contract is proven once by the shared kit, and Saturation
  and Live run on demand only; a budget is a visible report, never a guard (TEST-0004, 2026-12-09).
