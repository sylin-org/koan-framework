# Test hosts: boot cost and parallel runs (proposal, 2026-12-08)

> Status: accepted (owner decisions O7 to O9, 2026-12-08); §1 measured in T1. Produced by a read-only research workflow (four angles, each claim refuted or kept by a second reader; 22 kept, 0 refuted).

## 1. Why one host boot costs seconds

### Measured (T1, 2026-12-08)

A throwaway probe spec in `Koan.Tests.Data.Core` booted a real `AddKoan()` host five times per store and timed
`Build`, `Start`, a second `TablesAtBoot.Make` on the started host, and dispose (Stopwatch, Debug build). The probe
is not committed; its output is under `artifacts/test-hosts/boot-probe.txt`. Boots 1 to 4 (boot 0 includes JIT):

| Default store | Build | Start | Second `TablesAtBoot` | Dispose |
|---|---|---|---|---|
| SQLite, the shared `.koan/data/Koan.sqlite` (today) | 80-125 ms | **9.1-11.4 s** | 1-3 ms | 110-150 ms |
| SQLite, a fresh empty file per host | 90-210 ms | **2.0-2.1 s** | 2 ms | 20-55 ms |
| InMemory (`Koan:Data:Sources:Default:Adapter=inmemory`) | 95-130 ms | **65-105 ms** | 0 ms | 1-13 ms |

The process discovers 154 `IEntity` types; a fresh file ends with 119 tables. The shared file in the test bin folder
is 25 MB and holds **2,858 tables and 2,754 indexes**, left by earlier runs (partition and variant tables are never
dropped). SQLite parses the whole schema on every connection it opens, and readiness opens one per Entity.

Ranked by measured time per boot:
1. **The shared, ever-growing SQLite file: about 7 to 9 s.** Not in the code-reading list below: the cost is the
   file's history, not the number of Entities. A fresh file per host removes it.
2. **`TablesAtBoot` on a fresh SQLite file: about 1.9 s** (creating about 119 tables and their indexes). InMemory
   holds no transactions, so `TablesAtBoot` does nothing and the whole start is under 0.1 s.
3. **Too many boots** (unchanged, item 4 below): every one of the costs above is paid per boot.
4. **Discovery: at most about 0.1 s.** `Build`, which runs `AddKoan()` and its discovery, costs 80 to 210 ms after
   the first boot. Item 2 below is confirmed as small; card `T3` is worth at most that.
5. **Background workers: struck as a boot cost.** An InMemory host starts every worker and still starts in under
   0.1 s. Workers may still interfere at run time; that is a shape question for `T2`, not a boot cost.

Not measured in T1: the per-class host count and duration from a TRX of both halves. The current suite needs about 35
minutes for that and its cost is already known (Z1: 825 tests in 13 m 36 s, streaming 7 m 52 s, transfers 4 m,
entities 8 m 9 s). The TRX is taken by `T2`'s proof run instead, on the new shape, where it decides `T6`'s fixtures.

### From reading the code (2026-12-08, before T1)

The list below is ranked from reading the code; the measured ranking above replaces it.

1. Boot readies a table for every Entity in the process. `TablesAtBoot.Roots()` reads the list of every Entity type found in the process (`src/Koan.Data.Core/Composition/TablesAtBoot.cs:74`), not the Entities this host composed. It then readies each one in turn (`:115`), and host start waits for it (`KoanDataCoreModule.cs:95-102`). This runs whenever the default store keeps transactions open, and SQLite does. SQLite wins the default because it has the highest priority (`SqliteProvider.cs:29`, priority 10, against InMemory at -100). In `Koan.Tests.Data.Core` that means about 279 Entities. Each one costs a connection with setup pragmas (`SqliteConnector.cs:402-420`) and a schema check. This is probably the largest single cost.
2. Each `AddKoan()` repeats the process-wide discovery. `AppBootstrapper.cs:149-199` rebuilds the assembly closure, retries `Assembly.Load` calls that already failed, and scans `Koan.*.dll`. `RegistryManifestLoader.cs:49,148,163` reflects every type again. The results are already stored and change nothing. Likely tens to low hundreds of ms per boot.
3. Background workers start in every host whether the spec uses them or not: Jobs, EmbeddingWorker, TtlPurge, health probe, outbox sweeper. A few specs turn them off by hand (`AggregateConfigHostOwnershipSpec:166-172`).
4. Too many boots. No class or shared fixtures exist in `Koan.Tests.Data.Core`. `EntityStreamingSpec` boots about 64 hosts for 33 cases (`:36-65`). `EntityTransferDslSpec` boots about 40 hosts but uses only 4 host shapes (`:1232-1242`).

For comparison, lean test lanes recorded about 0.3 s per boot (`ARCH-0109:64-66`). So 2 to 6 s is not the normal cost of `AddKoan()`.

## 2. What stops tests from running in parallel

- One process-wide provider. `AppHost.Current` returns the flow scope, else `_global` (`AppHost.cs:26,31`). Its public setter writes `_global` directly (`:32`). Every host start overwrites it: `AppHostBinderHostedService.cs:27`, and again in `ServiceCollectionExtensions.cs:213`. When a host stops, it clears the slot and does not restore the previous host (`AppHost.cs:131`).
- The scope set at start is lost. `IntegrationHost.Start` enters its host scope only while the host starts (`KoanIntegrationHost.cs:188-191`). That value never reaches the spec, so the spec falls back to `_global`. `KoanDataSpec.Boot` has the same flaw. `KoanTestHost` already does this correctly.
- Tests write the global directly: 322 sites in 116 files, including `DataCoreRuntimeFixture.cs:70,80`.
- One shared SQLite file. When no connection string is set, SQLite uses `.koan/data/Koan.sqlite` (`Sqlite/Infrastructure/Constants.cs:7`). The path is relative to the test bin folder because `KoanIntegrationHost.cs:120-131` sets no content root. Every host in the process shares the file, and it keeps rows and tables between runs (files of 18 to 105 MB found on disk).
- Fallback catalogs and static resets. Eight registries (`EventGateway.cs:107`, `RoleLifecycle.cs:138`, `AnalyticsCatalog.cs:80`, `CanonEntityGateway.cs:264`, `JobEvent.cs:108`, `JobScheduleRegistry.cs:65`, `EntitySchedulePlan.cs:78`, `ManagedFieldRegistry.cs:12`) keep a process-wide fallback catalog and seed every new host from it. `AggregateConfigs.Reset` (`AggregateConfigs.cs:63-69`, reached through `TestHooks.cs:5`) clears every host's cached configs.
- Other process-wide state:
  - `KoanEnv` keeps the first host's environment snapshot for the rest of the process (`KoanEnv.cs:59-71`).
  - `KoanStartupTimeline` (`:71-94`) and `ProvenanceRegistry` (`:10-15`) fall back to process-wide singletons.
  - `AppBootstrapper` keeps `_registrySummary` and a static test seam (`AppBootstrapper.cs:29,474`).
  - `EntityMetadataProvider.cs:8-10` holds the access evaluators in static properties that `WebModule.cs:128-129` sets.
  - `EmbeddingRegistry` and `MediaAnalysisRegistry` have `ResetForTesting`. (T5: both deleted. Each host composes an `EmbeddingPlan` and a `MediaAnalysisPlan` from its own Entity discovery; an assembly without the generator declares with `koan.Data.Embedding<T>()` / `koan.Data.MediaAnalysis<T>()`.)
  - Some tests change process environment variables, and `Configuration.cs:96-110` reads the environment before host configuration.

## 3. The fix, by owner and by shape

Step 1, measuring (Core). Record `KoanStartupTimeline` stages for one `Koan.Tests.Data.Core` spec, with and without `Default:Adapter=inmemory`. This shows how much of the boot is `TablesAtBoot`.

Step 2, the test host shape (`Koan.Testing.Hosting`). `KoanIntegrationHost.Builder.Build` gives each host a fresh temp content root and deletes it on dispose. The default store becomes InMemory unless the spec names a store. Background workers are off unless the spec asks for them. File routes then belong to one host by construction. InMemory does not keep transactions open, so `TablesAtBoot` does nothing.

Step 3, Data composition. `TablesAtBoot` takes its Entities from the host's `EntityCatalog` and computes the set once per host shape. The relational provider gets one `EnsureTables(bindings)` call that runs every table in one connection and one transaction.

Step 4, the host owns its scope (Core and the test harness). This is the step that makes parallel tests safe.
- Delete `_global`, the `Current` setter and `Attach`. Reading `AppHost` without a scope then throws `MissingHost`.
- The binder starts hosted services inside the host's scope.
- The app entry point (`RunAsync` or `StartKoan`) enters the scope for the root flow.
- `Builder.Start`, `KoanDataSpec.Boot` and `DataCoreRuntimeFixture.Create` copy the `KoanTestHost` shape: enter the scope in the caller's flow before awaiting start, and keep it until dispose.
- Deleting the setter turns all 322 test writes into compile errors, so the rule holds by the API's shape.

Step 5, the remaining statics move into the host.
- Delete the eight fallback catalogs, `CreateSeededFrom`, every static `Reset`/`ResetForTesting`, and `TestHooks`. `EntityLifecycleBuilder.cs:212-227` is the model: registration requires a composition scope.
- Delete the `KoanEnv` snapshot. Hostless reads compute from the process environment each time.
- The timeline and provenance state live in the composition session.
- The access evaluators become DI services.
- The bootstrap results and test seam live on the session.
- The environment variables that tests set are read only through host configuration.

Step 6, discovery once per process (Core). Keep the assembly closure and manifest scan in one lazy process-level object, keyed by the set of loaded assemblies. These are fixed facts about types, so this one is allowed to stay process-wide.

Step 7, one host per shape (tests). Use a class or assembly fixture per host shape, and keep tests apart by `EntityContext.Partition`. `EntityStreamingSpec` gets one fixture per capability profile, and resets that change only rows do not reboot. Each test enters the fixture's host through a base class.

Which projects can turn parallelism on:
- After steps 2 and 3: none yet. Boots are only cheaper.
- After step 4: `Koan.Tests.Data.Core` and the roughly 23 suites whose `AssemblyInfo` gives only `AppHost` as the reason, such as Tenancy.
- After step 5: AI unit (MediaAnalysisRegistry is gone; T6 kept `Ai.With` and `Ai.Scope` as flow-local scopes and `Ai.Sources.Reset` as the host's own election reset), Integration Bootstrap (the static seam), and the S3 and DynamoDb hermetic suites. The AI connector, Auth, CouchDb and Identity suites follow once they pass environment values through configuration.
- Stay serial for now: suites with fixed ports, which move to port 0 first, and suites limited by container CPU.
- Also remove step 3 of "Adding a suite" in `tests/README.md` and `docs/engineering/test-authoring.md:56`.

## 4. Expected gain

These are estimates. Today `Koan.Tests.Data.Core` boots about 264 hosts at about 4 s each, so roughly 17 minutes serially. Recorded lean boots take about 0.3 s, so steps 2 and 3 could bring a boot near 0.3 to 0.5 s and the suite to about 2 to 3 minutes. That figure is not yet confirmed; step 1 will confirm or refute it. Step 7 removes roughly 60 of the 64 Streaming boots and 36 of the 40 TransferDsl boots. Step 4 then divides wall-clock time by roughly the usable core count, perhaps 4 to 6 times on 8 cores. Step 6 saves tens to low hundreds of ms per boot.

## 5. How to prove each step

1. Timeline stage durations for one spec, with and without InMemory.
2. Boot time before and after for the same spec. Two hosts started in the same directory see different `ContentRootPath` values and do not see each other's rows.
3. The time spent in `TablesAtBoot` for a forced-SQLite host, and the number of tables it readies, which should equal the host's Entity count.
4. A red-then-green concurrency spec that copies R06-01: two hosts start at once, write the same Entity type, each reads only its own rows, and one stops while the other keeps working. Then the suite runs with the attribute removed, ten times in a row, all green.
5. The same overlap spec for each registry that moved: a handler registered in host A does not run in host B.
6. Per-boot time for the second and later boots.
7. Number of boots and total suite time from the trx durations.

## 6. Open questions

1. Should a hostless Entity call in a real app throw `MissingHost`, or should the app entry point always enter the scope so that case cannot happen?
2. Should the test default store be InMemory, or SQLite in memory per host so SQL paths stay tested?
3. Should `TablesAtBoot` cover every Entity the host composed, or only those on the default route that the app actually uses?
4. Should the `Koan.Testing.Hosting` changes be breaking changes for external users of `KoanIntegrationHost`?
5. Should R06's stop condition (`R06-foundation-capability-ring.md:91`) be formally lifted in an ADR?

