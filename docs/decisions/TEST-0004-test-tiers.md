---
id: TEST-0004
slug: test-tiers
domain: Testing
status: Accepted (owner instruction to start, recommended defaults)
date: 2026-12-09
title: Test tiers - a test runs where the value of what it proves pays for its cost, and a tier is held by project shape
related:
  - TEST-0001
  - TEST-0003
  - ARCH-0121
---

# TEST-0004: Test tiers

## Context

The 2026-12-09 certification run (126 projects, 10,877 tests) showed that 84% of the tests cost 11% of the time and 1,690
tests (16%) cost 89%. One family dominated the tail: "large identity sets" specs copied into every data adapter that read
and removed 70,000 ids to prove the driver's parameter limit is crossed. The "rings" of `test-authoring.md` said how much
to run, not what a test is, so certification ran saturation, packaging and contract specs together. A scale marker existed
only as a per-test trait in two spellings (`Tier=Scale`, `category=scale`) that one runner honoured and the ratchet
ignored; tagging test by test did not hold.

**The business sentence:** a test proves one kind of thing, the project that holds it says which, and every run selects by
that one word.

## Decision

1. **Six tiers, named by what a test proves.**

   | Tier | Proves | Reaches | Budget per test |
   |---|---|---|---|
   | `Unit` | a pure policy, parser, codec, plan or algorithm | nothing outside the process; no host | under 100 ms |
   | `Composition` | `AddKoan()` composition, discovery, ordering, facts, pipelines, Entity verbs | a real host; in-process stores only (InMemory, Sqlite, Json) | under 1 s |
   | `Contract` | one backend honours a Koan contract (the shared conformance kits, connector mechanics) | one real backend in a container at minimal cardinality | under 5 s after fixture boot |
   | `Delivery` | the package, the publish and the NativeAOT output work | nested `dotnet pack` / `publish`, AOT cells | minutes |
   | `Saturation` | behavior under volume, throughput, measured latency, real limits at real size | real backends at real size | unbounded |
   | `Live` | a real external service or key (cloud AI, subscription CLIs) | the network | unbounded |

2. **A tier is held by project shape, not by tagging tests.** A test project declares `<KoanTestTier>`; when it does not,
   a project that references `Koan.Testing.Containers` is `Contract` and every other test project is `Composition`.
   `tests/Directory.Build.props` stamps the value as the assembly trait `KoanTier`, so every test in the assembly inherits it
   and an unknown value fails the build. No test carries a per-test tier trait.
3. **Saturation and Live live in their own projects or kit base classes.** The shared kits split the Contract class
   (`DataAdapterConformance<TFixture>`) from the Saturation class (`DataAdapterSaturation<TFixture>`); each adapter forge
   scales has a `Koan.Data.Connector.<X>.Saturation` project that derives the second. A default suite does not contain a
   saturation spec, so one cannot run by accident.
4. **One filter vocabulary.** `KoanTier=Unit|Composition|Contract|Delivery|Saturation|Live` replaces `Category`, `category`,
   `Tier`, `KoanLane` and `PackagingBuild`. The ratchet, forge `verify`, `koan-test` and the PR gate select by tier and by
   nothing else.
5. **Which run selects which tiers.**

   | Run | Tiers | Target |
   |---|---|---|
   | Change (inner loop) | Unit and Composition of the owning project | seconds |
   | PR gate (`green-ratchet -CoreOnly`) | all Unit and Composition | under 10 minutes |
   | Adapter change | the adapter's Contract project and forge `verify` | under 5 minutes per adapter |
   | Certification (`green-ratchet`) | Unit, Composition, Contract, Delivery | under 20 minutes |
   | On demand | Saturation (forge `scale`), Live (`verify-ai-live.ps1`) | as long as they need |

   No default run (change, PR gate, certification) executes Saturation or Live.
6. **Budgets are a visible report, not a guard.** The run manifest (`artifacts/ratchet/test-manifest.json`) reports each
   tier's total and slowest tests. No guard fails a build on a duration; an over-budget test is a review finding with the
   number attached.
7. **A boundary is proven at the boundary: the declared-small-limit rule.** A spec that needs volume to reach a limit
   declares the limit small instead and puts a few rows past it; real size moves to Saturation. A relational adapter
   proves that reads and deletes continue past the driver's parameter limit by setting
   `Koan:Data:Relational:MaxParameters` to 10 and using 35 rows (`DeclaredBounds` in the AdapterSurface kit), where the
   Saturation tier uses tens of thousands. The limit was already a declared value (`StoreProfile.MaxParameters`), so the
   code path crossed is the same. Stores with a different bound (identity, communication, jobs) declare a small cache or
   page the same way.
8. **A contract is proven once, by the shared kit, per backend.** An adapter's own suite covers only the mechanics the kit
   cannot reach. A second variant of a spec exists only when it takes a different code path, and says which.

## Consequences

- **Positive:** the slow tail leaves the default runs; a spec's tier follows from where it lives; one trait answers every
  "what do I run" question; saturation cannot run by accident.
- **Negative:** a spec whose tier differs from its project's moves into a project of its own tier; there is no escape
  hatch of a per-test trait.
- **Owed:** the tiered certification run itself (adapter-convergence `C2`) and the Docker proof of the moved specs.

## Coalescence

- **Owners:** `tests/Directory.Build.props` (`KoanTestTier`, the `KoanTier` trait), `scripts/green-ratchet.ps1`,
  `scripts/forge-verify.ps1`, `scripts/koan-test.ps1`, `scripts/aggregate-test-evidence.ps1`.
- **Guidance:** [test authoring](../engineering/test-authoring.md).
- **Evidence:** [the proposal](../initiatives/test-tiers/PROPOSAL.md) and [the surface audit](../initiatives/test-tiers/SURFACE.md).
