---
type: PROPOSAL
domain: testing
title: "Test tiers: a test runs where the value of what it proves pays for its cost"
status: implemented (recommended defaults, 2026-12-09; recorded in TEST-0004)
created: 2026-12-09
---

# Test tiers

**Contents:** [Evidence](#evidence) · [Tiers](#tiers) · [How a tier is held](#how-a-tier-is-held) ·
[Runs](#runs) · [Surface](#surface) · [Cards](#cards) · [Decisions](#decisions-for-the-owner)

## Evidence

Measured from the 2026-12-09 certification run (126 projects, 10,877 tests, TRX durations):

| Per-test duration | Tests | Summed time |
|---|---:|---:|
| under 0.1 s | 6,790 | 113 s |
| 0.1–1 s | 2,397 | 885 s |
| 1–5 s | 1,291 | 3,160 s |
| 5–30 s | 386 | 3,347 s |
| 30 s and over | 13 | 1,431 s |

- 84% of tests cost 11% of the time. 1,690 tests (16%) cost 89%.
- One family dominates the tail: "large identity sets / 70,000 ids are read and removed", copied into every
  data adapter and run twice on some (SqlServer 282 s + 167 s, MySql 250 s, Redis 223 s, CouchDB 198 s,
  Mongo 103 s + 99 s). It proves that reads and deletes continue past the driver's parameter limit. The
  limit is already a declared value (`StoreProfile.MaxParameters`), so the same claim holds with a declared
  limit of 10 and 35 rows.
- A scale tier already exists, but only as a per-test trait in two spellings (`Tier=Scale` on 3 specs,
  `category=scale` on 3) that forge-verify honours and the ratchet ignores. The 70,000-id specs carry
  neither. Tagging test by test did not hold.
- Test code is 248,537 lines against 292,444 lines of `src`.
- Today's "rings" (test-authoring.md) say how much to run, not what a test is, so the certification ring
  runs saturation, packaging and contract specs together.

## Tiers

A tier names what a test proves. Its cost follows from that, not the other way round.

| Tier | Proves | Reaches | Budget per test | Runs |
|---|---|---|---|---|
| **Unit** | a pure policy, parser, codec, plan or algorithm | nothing outside the process; no host | < 100 ms | every change |
| **Composition** | `AddKoan()` composition, discovery, ordering, facts, pipelines, Entity verbs | a real host; in-process stores only (InMemory, Sqlite, Json) | < 1 s | every change, PR gate |
| **Contract** | one backend honours a Koan contract (the shared conformance kits, connector mechanics) | one real backend in a container, minimal cardinality; boundaries proven by declared small limits | < 5 s after fixture boot | certification, an adapter change, forge `verify` |
| **Delivery** | the package, the publish and NativeAOT output work | nested `dotnet pack`/`publish`, AOT cells | minutes | certification, release |
| **Saturation** | behaviour under volume, throughput, measured latency, real limits at real size | real backends at real size | unbounded | on demand only (forge `scale`) |
| **Live** | a real external service or key (cloud AI, subscription CLIs) | the network | unbounded | on demand only |

Rules that follow:

- A boundary is proven at the boundary. A spec that needs volume to reach a limit declares the limit small
  instead; real size moves to Saturation.
- A contract is proven once, by the shared kit, per backend. An adapter's own suite covers only the
  mechanics the kit cannot reach. A second variant of a spec exists only when it takes a different code
  path, and says which.
- No default run (change, PR gate, certification) ever executes Saturation or Live.

## How a tier is held

By shape, not by tagging each test:

- **The project declares its tier.** `<KoanTestTier>Composition</KoanTestTier>` in the test project (default
  from its location and references: a project that references `Koan.Testing.Containers` is Contract). The
  build stamps it as an assembly trait, so every test in it inherits it.
- **Saturation and Live live in their own projects or kit base classes.** The shared kits split
  `…ConformanceSpecs` (Contract) from `…SaturationSpecs` (Saturation). An adapter suite inherits the first;
  forge `scale` builds the second. A saturation spec cannot run by accident because the default suites do
  not contain it.
- **One filter vocabulary.** `KoanTier=Unit|Composition|Contract|Delivery|Saturation|Live` replaces
  `Category`, `category`, `Tier`, `KoanLane` and `PackagingBuild` traits. The ratchet, forge-verify, the PR
  gate and `koan-test` select by tier, and nothing else.
- **Budgets are visible, not policed.** The run manifest reports each tier's slowest tests and its total.
  No guard fails a build on a duration; an over-budget test is a review finding with a number attached.

## Runs

| Run | Tiers | Target |
|---|---|---|
| Change (inner loop) | Unit + Composition of the owning project | seconds |
| PR gate | all Unit + Composition | under 10 minutes |
| Adapter change | + that adapter's Contract project and forge `verify` | under 5 minutes per adapter |
| Certification | Unit + Composition + Contract + Delivery | under 20 minutes (today 54 minutes for tests alone) |
| On demand | Saturation, Live | as long as they need |

## Surface

"More tests than function" is checked as a measured surface, not by opinion:

- Per package: test lines against `src` lines, tests per public member, and specs whose assertion repeats
  another spec's on the same code path.
- Every spec family over 5 s gets a verdict: keep in Contract (state why it needs the backend), shrink to the
  boundary, or move to Saturation.
- Duplicated and vacuous specs (a guard that checks nothing, as `PushdownGuard` did after RW6) are deleted
  with the reason in the commit.

## Cards

1. **TT1 — tier primitive.** `KoanTestTier` MSBuild property and assembly trait in `Koan.Testing`; the
   `KoanTier` filter in green-ratchet, forge-verify, koan-test and the PR gate; the old trait spellings
   removed. Own commit for `src/Koan.Testing*`.
2. **TT2 — saturation out of the default suites.** Split the shared kits; move the 70,000-id, 4,100-op,
   5,000-member, twenty-thousand-burst, high-volume-scan and measured-latency specs to Saturation; rewrite
   each boundary claim against a small declared limit in Contract.
3. **TT3 — the slow Contract tail.** The remaining 5 s+ specs by family: schema/index DDL specs, transfer
   drains, fixture boot; parallel classes in Docker suites (R103) and port-0 binding (R102).
   *Landed (code and compile; Docker proof still owed).* In-process adapter suites declare Composition;
   `Koan.Packaging.Tests` splits into a Composition policy project and a Delivery nested-build project;
   volume claims moved to Saturation with small declared-limit boundary specs (`DeclaredBounds`);
   Saturation projects exist for Cockroach, Firebird, Couchbase, DynamoDb, InMemory and Json, and
   `forge-verify -Tier scale` also discovers the jobs, identity and communication ones. R103: the data,
   cache and Mongo-identity Docker suites run classes in parallel; Saturation, vector, jobs, web adapter,
   communication, cutover and bootstrap suites stay serial with the reason stated beside the attribute.
   R102: in-process Kestrel fixtures bind port 0 and read the port after start (or retry the start on a
   taken port when their own configuration names the address first); vector engine containers keep a
   pinned port so the restart specs hold, and `PinnedPort.Start` retries the start on a taken port.
4. **TT4 — surface audit.** The measured surface report; delete duplicates and vacuous specs; one verdict
   per spec family.
5. **TT5 — record.** TEST-0004 decision; test-authoring.md tiers replace "rings"; koan skills; the run
   manifest's per-tier report.

Then the adapter-convergence C2 certification resumes on the tiered run.

## Decisions for the owner

1. Accept the six tiers and their budgets as written?
2. Saturation held by separate kit classes/projects (recommended: cannot run by accident) rather than a
   per-test trait?
3. Certification target under 20 minutes, PR gate under 10 minutes?

## TT1 exceptions for TT2

TT1 holds the tier by project (`<KoanTestTier>`, stamped as the assembly trait `KoanTier`) and removes the old
trait spellings. A spec whose tier differs from its project's moves into a project of its own tier in TT2; none
carries a per-test tier trait meanwhile.

- **Saturation (was `Tier=Scale` / `category=scale`)**: resolved by TT2. The kit's three volume specs are
  `DataAdapterSaturation<TFixture>`, and each adapter forge scales has a `Koan.Data.Connector.<X>.Saturation` project
  (Sqlite, DuckDb, Postgres, SqlServer, MySql, Mongo, Redis, CouchDb) that derives it; forge `scale` selects those
  classes. `HighVolumeScanShapeSpec` moved to `Koan.Jobs.Adapter.Sqlite.Saturation`. The boundary a volume spec proved is
  proven at the boundary in Contract with `Koan:Data:Relational:MaxParameters` (relational adapters) or a small declared
  cache and page (identity, communication, jobs).
- **Live (still `Category=LiveAi`)**: `AnthropicLiveSpec`, `GeminiLiveSpec`, `LiveProviderSpec` sit in hermetic
  connector projects (Composition by default) and self-skip without `KOAN_AI_LIVE=1`. `scripts/verify-ai-live.ps1`
  still selects them by that trait; it moves to `KoanTier=Live` when they move to a Live project.
- **Unit (was `Category=Unit`)**: 39 pure specs in `Koan.Tests.AI.Unit` (a Composition project, since its other specs
  open hosts) and `TransactionStateValidation.Spec` in `Koan.Tests.Data.Core` belong in a Unit project.
- **Fast policy tests in `Koan.Packaging.Tests`** (Delivery): `ConnectorTelemetryPolicyTests`,
  `ProductSurfaceCompilerTests` and the rest that never launch a nested build ran in the PR gate; as a Delivery
  project it no longer does. They move to a Composition or Unit project.
- **Native lane (was `KoanLane=native`)**: two real-container specs in `Koan.Testing.Containers.Tests` (Contract);
  certification now runs them with the other Contract projects.
- **Integration (was `Category=Integration`)**: 3 Couchbase specs and 3 vector `AodbSpecs` carried a label with
  no filter behind it; they are plain specs of their project's tier.

## Closing note

Implemented by cards TT1 to TT5 and recorded as [TEST-0004](../../decisions/TEST-0004-test-tiers.md); the surface audit is
[SURFACE.md](SURFACE.md). The three decisions above were taken at the recommended defaults on the owner's instruction to start.

Remains for the owner:

- Prove the tiered work on Docker: the moved and shrunk Contract specs, the `Saturation` projects (one run each through
  forge `scale`), the parallel Docker suites (R103) and the port-0 fixtures (R102) were built, never run.
- Run the tiered certification (adapter-convergence `C2`) and read the per-tier report in
  `artifacts/ratchet/test-manifest.json` against the budgets and the 20-minute and 10-minute targets.
- Move the Live specs (`Category=LiveAi`, `scripts/verify-ai-live.ps1`) into a `Live` project, move the 39 pure specs of
  `Koan.Tests.AI.Unit` and `TransactionStateValidation.Spec` into a `Unit` project, and move the fast policy specs of
  `Koan.Packaging.Tests` into a Composition project.
- Decide the cross-adapter spec bodies SURFACE.md leaves for the owner.
