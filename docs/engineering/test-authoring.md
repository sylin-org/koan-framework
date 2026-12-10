---
type: ENGINEERING
domain: engineering
title: "Test authoring guidance"
audience: [developers, maintainers]
status: current
last_updated: 2026-07-15
framework_version: v1.0.0
validation:
  status: verified
  scope: tests/README.md and the TEST-0004 test tiers
---

# Test authoring guidance

Koan tests use xUnit v3 directly. The former `TestPipeline`/`TestContext` DSL was removed by
ARCH-0091; do not copy it from history or add general test-harness primitives to `Koan.Testing`.
[`tests/README.md`](../../tests/README.md) is the detailed platform contract.

## Choose the smallest truthful proof

- Use a unit test for a pure policy, parser, serializer, or deterministic algorithm.
- Use `KoanIntegrationHost` when behavior depends on `AddKoan()`, discovery, DI, hosted services,
  configuration, startup ordering, or an ambient `AppHost`.
- Use `Koan.Testing.Containers` and the real provider fixture when claiming connector behavior.
- Use `EntityConformanceSpecs<TEntity>` when an application or adapter should inherit Koan's common
  entity behavior contract.

Reference = Intent is a runtime property. A hand-built service provider cannot prove that a referenced
module is discovered, ordered, started, and composed correctly.

## Choose a tier by what the test proves

A tier names what a test proves; its cost follows from that
([TEST-0004](../decisions/TEST-0004-test-tiers.md)). A test project declares one tier in its csproj, and every test in
the assembly inherits it as the `KoanTier` trait:

```xml
<PropertyGroup><KoanTestTier>Composition</KoanTestTier></PropertyGroup>
```

| Tier | Proves | Reaches | Budget per test | Runs |
|---|---|---|---|---|
| `Unit` | a pure policy, parser, codec, plan or algorithm | nothing outside the process | under 100 ms | every change |
| `Composition` | `AddKoan()` composition, discovery, ordering, facts, pipelines, Entity verbs | a real host, in-process stores only | under 1 s | every change, PR gate |
| `Contract` | one backend honours a Koan contract (the shared kits, connector mechanics) | one real backend in a container, minimal cardinality | under 5 s after fixture boot | certification, adapter change, forge `verify` |
| `Delivery` | the package, the publish and the NativeAOT output work | nested `dotnet pack` / `publish` | minutes | certification, release |
| `Saturation` | behavior under volume, throughput, measured latency, real limits at real size | real backends at real size | unbounded | on demand only (forge `scale`) |
| `Live` | a real external service or key | the network | unbounded | on demand only |

To pick the tier, ask what would be wrong if the test failed. A wrong plan or parse is `Unit`; a wrong composition,
ordering or Entity verb on an in-process store is `Composition`; a backend that does not honour a contract is `Contract`;
a package or AOT output that does not work is `Delivery`; a number that only appears at size is `Saturation`.

- **Where a tier lives.** A project that references `Koan.Testing.Containers` is `Contract` unless it says otherwise; any
  other test project is `Composition`. A spec whose tier differs from its project's moves to a project of its own tier;
  do not tag individual tests.
- **The *.Unit sibling.** When a Composition project holds pure specs, they move to a sibling project named
  `<Name>.Unit` (`<KoanTestTier>Unit</KoanTestTier>`, minimal references, no host or fixture). Pure model types that both
  projects need are linked, not copied, and an internal seam the specs read grants `InternalsVisibleTo` to the sibling.
- **Where saturation goes.** Volume specs sit in the shared kit's saturation class (`DataAdapterSaturation<TFixture>`) and
  in the adapter's `Koan.<Area>.<Adapter>.Saturation` project, or in a `Saturation` project for jobs, identity and
  communication. Default suites never contain them, and forge `scale` runs them on demand.
- **Prove a boundary at the boundary.** When a spec needs volume only to cross a limit, declare the limit small and put a
  few rows past it. A relational adapter lowers `Koan:Data:Relational:MaxParameters` to 10 and uses 35 rows
  (`DeclaredBounds`); a cache, page or window is declared the same way. Real size is a Saturation claim.
- **Prove a contract once.** The shared conformance kit proves it per backend; an adapter's own suite holds only the
  mechanics the kit cannot reach. A second variant of a spec exists only when it takes a different code path, and says which.
- **Budgets are a report, not a guard.** The run manifest lists each tier's total and slowest tests; nothing fails on a
  duration. An over-budget test is a review finding with its number.

Select by tier and nothing else. The filter vocabulary is `KoanTier=Unit|Composition|Contract|Delivery|Saturation|Live`;
`Category`, `Tier`, `KoanLane` and `PackagingBuild` traits no longer exist.

| Run | Tiers | How |
|---|---|---|
| Change (inner loop) | Unit and Composition of the owning project | `dotnet test <project>` |
| PR gate | all Unit and Composition | `scripts/green-ratchet.ps1 -CoreOnly` |
| Adapter change | the adapter's Contract project | `scripts/forge-verify.ps1 -Adapter <name>` |
| Certification | Unit, Composition, Contract, Delivery | `scripts/green-ratchet.ps1`, only when the maintainer asks for portfolio evidence |
| On demand | Saturation, Live | `scripts/forge-verify.ps1 -Tier scale`; `scripts/verify-ai-live.ps1` |

A larger run complements the smaller evidence; it does not replace judgment about the current change. Ordinary PRs,
package promotions, version calculation, and publication are not certification boundaries. Record one red certification
result and return to focused diagnosis: isolate each reported owner first, and rerun the complete certification only after
those owners have changed or the certification topology itself has been repaired. Name a cross-package matrix before
running it; unrelated providers do not join merely because they exist in the solution.
## Place and shape the suite

1. Put it under `tests/Suites/<Domain>/<Scope>/<ProjectName>/`, mirroring the source module, in a project whose `KoanTestTier` is the tier it proves.
2. Use the repository's xUnit v3 package versions and `<OutputType>Exe</OutputType>`.
3. Suites run their classes in parallel. Share one host per shape through a class or collection
   fixture (`IKoanHostFixture`), isolate tests by data (unique ids, `EntityContext.Partition`), and
   reset rows rather than hosts. Keep a suite serial only for an external singular resource, and state
   that reason beside its `DisableTestParallelization` attribute. When facts nest or overlap hosts,
   select the owned provider with `AppHost.PushScope` for each complete operation.
4. Keep behavior-focused specs under `Specs/<Feature>/`.
5. Reuse seed packs from `tests/SeedPacks` and fixtures from `Koan.Testing.Containers`.
6. Add the project to `Koan.sln` unless it is an explicitly documented bounded infrastructure lane.

## Canonical integration shape

```csharp
public class RuntimeFactsSpec
{
    [Fact]
    public async Task Referenced_modules_compose_through_the_real_host()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var host = await KoanIntegrationHost.Configure()
            .WithEnvironment("Test")
            .ConfigureServices(services => services.AddKoan())
            .Start(ct);

        var runtime = host.Services.GetRequiredService<IKoanRuntimeFacts>();
        Assert.True(runtime.Current.Complete);
    }
}
```

For a provider suite, derive from `KoanDataSpec<TFixture>` or use the documented class fixture. Required
provider infrastructure fails setup with its concrete reason; select a Docker-free fixture for a
deliberately infrastructure-free local run. A missing native prerequisite is never support evidence.

## Reliability rules

- Use `TestContext.Current.CancellationToken` and bounded polling; avoid unbounded waits and hard sleeps.
- Treat fixture lifetime and ambient host selection as separate concerns. A stopped or failed newer
  host correctly does not resurrect an earlier process default; scope fixture-owned Entity work to
  `fixture.Services` instead of assigning `AppHost.Current`.
- Give every execution an isolated partition, database, port, or temporary root as appropriate.
- A test never writes to the machine's temp directory. Every test process gets
  `<repo>/.ignored/test-temp/<assembly>-<pid>/` as its temp directory before any test runs, so
  `Path.GetTempPath()` lands there (`tests/Shared/KoanTestScratch.cs`; a self-executing lane opts in
  with `<KoanSelfHostedTests>true</KoanSelfHostedTests>`). A test cleans up what it makes: take a
  folder from `KoanTestFolder`, which is removed on dispose, and remove a SQLite or DuckDB database
  with `KoanTestFolder.DeleteDatabase`, which takes its sidecar files too. Removing the process folder
  on exit, and sweeping folders of dead processes, is the safety net, not the cleanup.
- Assert the user-visible contract and the failure message, not private implementation structure.
- Keep environment-dependent facts explicit. Unknown or unavailable is not success.
- When a test guards composition or startup behavior, say so in its name and failure message, so the guard is legible from a red run rather than only from the source.
- Do not weaken a suite to accommodate a connector. State and test the connector's capability boundary.

## Run it

```powershell
dotnet test tests/Suites/<Domain>/<Scope>/<ProjectName>/<ProjectName>.csproj -c Release
# One tier of a project:
dotnet test <project>.csproj -c Release --filter "KoanTier=Contract"
# Certification boundary only:
dotnet test Koan.sln -c Release
```

Bootstrap infrastructure has a separate bounded runner because loading its test assembly can start
expensive fixtures even when facts are filtered:

```powershell
./scripts/test-bootstrap.ps1 -Lane All
```

## Review checklist

- Does the proof exercise the layer named by the claim, and does the project's tier say what it proves?
- Does it reach a limit by volume when a declared small limit would do? Is the spec already proven by the shared kit?
- Is a Saturation or Live claim kept out of the default suites?
- Does it boot real Koan when composition matters?
- Does it isolate shared state and fail with useful diagnostics?
- Is external infrastructure either real or explicitly skipped?
- Is the project discoverable from the solution or its documented bounded runner?
- Did the public capability or surface ledger change with the behavior?

Related: [ARCH-0079](../decisions/ARCH-0079-integration-tests-as-canon.md),
[ARCH-0091](../decisions/ARCH-0091-integration-test-harness-redesign.md),
[ARCH-0121](../decisions/ARCH-0121-claim-scoped-validation.md), and
[`tests/README.md`](../../tests/README.md).
