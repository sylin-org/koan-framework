---
id: ARCH-0150
slug: nativeaot-value-key-dispatch-and-scheduled-aot-floor
type: ARCHITECTURE
domain: architecture
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-01
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-01
  status: reviewed
  scope: accepted decision record from the v2.1 Principal Release Review (Decision A); sites and anchors verified by reading the tree at 21cbb4980; implemented by WP-S1 through WP-S5 of the v2.1 Stabilization Wave
title: Dispatch value-keyed Entities through one static generic root and key-erased EntityShape operations, ban runtime generic closure over keys, and put the AOT floor on a schedule
related:
  - ARCH-0093
  - ARCH-0147
  - ARCH-0149
  - DATA-0172
  - DATA-0176
  - WEB-0092
---

# ARCH-0150: Dispatch value-keyed Entities through one static generic root and key-erased EntityShape operations, ban runtime generic closure over keys, and put the AOT floor on a schedule

> **Status: accepted on 2026-12-01** as Decision A of the v2.1 Principal Release Review. It is
> v2.1 release-blocking. `WP-S1` (Koan.Core JSON), `WP-S2` (Koan.Data.Core spine), `WP-S3`
> (Web, MCP, Cache, Analytics, AI consumers), `WP-S4` (expanded `AotRelational` fixture) and `WP-S5`
> (`aot-lint`, ratchet and PR gate wiring) carry it out.

## Context

`ARCH-0147` and `ARCH-0149` made Entity shapes compile-time: every compilation's generated
`[ModuleInitializer]` calls `EntityShapeRegistry.Register<TEntity, TKey>(...)`
(`src/Koan.Data.Core/Model/EntityShapeRegistry.cs`), which statically instantiates
`EntityOperations<TEntity, TKey>`. Under NativeAOT that static call is what makes ILC compile the
`(TEntity, TKey)` code.

Code that closes a generic at run time with `MakeGenericMethod` or `MakeGenericType` gets no such
guarantee. When every type argument is a reference type the closed generic shares the canonical
`System.__Canon` body and runs. When any argument is a value type, ILC must have compiled that exact
instantiation ahead of time, and nothing told it to. `Entity<long>`, `Entity<int>` and
`Entity<Guid>` are value-keyed, so every site that closes over `(TEntity, TKey)` or
`(TChild, TChildKey)` fails with missing native code for those Entities. String-keyed applications
never see it, which is why the floor stayed green.

T7 fixed only the boot path: `TablesAtBoot` now calls `EntityShape.EnsureRepositoryReadyUntyped`,
forwarded to the internal `IEntityRepositoryReadiness` that `EntityOperations<TEntity, TKey>`
implements (`src/Koan.Data.Core/Model/EntityShape.cs`). The Principal audit of all 85
`MakeGenericMethod` / `MakeGenericType` sites in `src/**/*.cs` found 25 sites in 20 files that still
close over a key type, and 8 more that close over a non-key value type. The ones that matter most:

- `src/Koan.Data.Core/Axes/DataAxisPreflight.cs` closes `GetScopeDiagnostics<TEntity, TKey>` and wraps
  the evaluation in a bare `catch`. Under NativeAOT the Production read-scope leak check therefore
  swallows the missing-code failure and passes vacuously: a tenant isolation gate that reports green
  because it could not run.
- `src/Koan.Web/Endpoints/EntityEndpointService.cs` closes `TypedEntityEndpointService<,>` over
  `(TEntity, keyType)`, so every HTTP and MCP endpoint of a value-keyed Entity fails under NativeAOT.
- `src/Koan.Data.Core/Pipeline/TtlPurgeService.cs` closes `PurgeEntityAsync<TEntity, TKey>` and logs any
  failure at Debug, so TTL silently never purges.
- `DataAxis.Explain`, `DataService` variant repositories and root scope diagnostics,
  `DataServiceExecuteExtensions`, the Restrict / Cascade / SetNull child operations in
  `EntityInterceptorPipeline.Mutations.cs`, relationship child loading (`EntityShape`,
  `RelationshipGraphLoader`), the `LexicalRoutes` health probe, and the reflective fallback constructor
  of `EntityShape<TEntity>` (`typeof(EntityOperations<,>).MakeGenericType(typeof(TEntity), KeyType)`).
- Outside Data.Core: `GovernedRelationshipExpander`, `KoanWebHelpers`, `GenericControllers`,
  `EndpointToolExecutor`, `McpAiWorkExecutor`, `RequestTranslator` (`PatchPayload<TKey>`),
  `EntityCacheEvictionCoordinator`, `CacheRepositoryDecorator`, `AnalyticsRepositoryResolver`, and
  `AiCache`.
- Non-key value types: `KoanEnumJsonConverterFactory` (`KoanEnumJsonConverter<TEnum>`),
  `KoanAdditiveCollectionConverterFactory`, `ManagedFieldJsonInjector`
  (`typeof(Nullable<>).MakeGenericType`), and `StructuredValuePlan`.

`MEMORY.md` already records the lesson this repeats: `ARCH-0093` certified the NativeAOT single
binary, nothing re-ran the proof, and the claim stood false for weeks. T3a certified AOT by a JIT
smoke, and the claim was false for one track. An AOT claim with no scheduled proof expires.

## Decision

1. **One static generic root (`Koan.Data.Core`).** `EntityShapeRegistry.Register<TEntity, TKey>`, which
   statically creates `EntityOperations<TEntity, TKey>`, stays the sole `(TEntity, TKey)` generic
   instantiation root. `RegistrySourceGenerator` is not coupled to Web, MCP, Cache, or Analytics
   types: pillars do not get their own generated per-entity delegates.

2. **Key-erased dispatch on `EntityShape` / `IEntityOperations<TEntity>`.** Each operation a
   non-generic or single-generic caller needs is a key-erased member implemented once on
   `EntityOperations<TEntity, TKey>` (where `TKey` is statically known) and forwarded from
   `EntityShape`, following the T7 pattern (`IEntityRepositoryReadiness` +
   `EnsureRepositoryReadyUntyped`). The review named the operations by use (key parsing, scope
   diagnostics, TTL purge, lexical probe, parent-edge checks and loads, variant views, cache eviction
   and wrapping, analytics resolution, domain-verb lookup). `WP-S2` ships them as one mechanism
   rather than one member per pillar:
   - **Internal, inside Koan.Data.Core.** `EntityOperations<TEntity, TKey>` implements the internal
     `IEntityKeyErasedOperations` (`src/Koan.Data.Core/Model/EntityOperations.KeyErased.cs`:
     repository, scope diagnostics, lexical probe, `HasAnyByParentIds`, `CascadeByParentIds`,
     `SetNullByParentIds`, `LoadByParentIds`) and `IEntityVariantRepositoryFactory<TKey>` (variant
     views), reached through `EntityShape.KeyErased` / `EntityShape.KeyedOperations`.
   - **Public, for the other pillars.** Koan.Web, Koan.Mcp, Koan.Cache and Koan.Data.Analytics have
     no `InternalsVisibleTo` into Koan.Data.Core, so the seams they need are public and marked
     `[EditorBrowsable(EditorBrowsableState.Never)]`, as `EntityShapeRegistry` is, to keep them out
     of application IntelliSense: `EntityShape.ParseKeyBoxed(string)`,
     `EntityShape.ParseKeyBoxed(object)`, `EntityShape.GetRepositoryUntyped(IDataService)`,
     `EntityShape<TEntity>.SupportsConditionalReplace`, `EntityShape<TEntity>.Hold(string, CancellationToken)`,
     and the visitor `EntityShape.Accept<TResult>(IEntityKeyVisitor<TResult>)` with the public
     `IEntityKeyVisitor<out TResult>`.
   - **The visitor is the general replacement** for `MakeGenericMethod(entityType, keyType)` and
     `MakeGenericType(definition, entityType, keyType)`. A pillar implements
     `Visit<TEntity, TKey>()` with the work the reflective call did. The instantiation is reached from
     the generated `EntityOperations<TEntity, TKey>`, so its native code exists for a value-type key.
     Cache eviction and wrapping, analytics resolution and domain-verb lookup use the visitor or the
     public seams above; they do not get dedicated members.

3. **The reflective fallback refuses correctively.** The `MakeGenericType` fallback constructor in
   `EntityShape<TEntity>` is removed from the NativeAOT path: when `KeyType.IsValueType` and
   `!RuntimeFeature.IsDynamicCodeSupported`, it throws a refusal that names the missing
   source-generator wiring for that Entity. The fallback may remain only behind
   `RuntimeFeature.IsDynamicCodeSupported`, for dynamically constructed test types.

4. **Key-generic consumers collapse to single-generic.**
   - `TypedEntityEndpointService<TEntity, TKey>` becomes `TypedEntityEndpointService<TEntity>`
     (reference-type `TEntity` shares canonical code) and routes key-parsed CRUD, query, patch and
     transition calls through `EntityShape<TEntity>.Current.Ops`, with
     `EntityShape<TEntity>.SupportsConditionalReplace` and `EntityShape<TEntity>.Hold` for the
     `DATA-0184` transition contract. `RequestTranslator`'s `PatchPayload` holds a boxed or string
     `Id` instead of `PatchPayload<TKey>`. Where a two-type class is simpler to keep, it is closed
     statically inside an `IEntityKeyVisitor<TResult>` passed to `EntityShape.Accept` rather than
     with `MakeGenericType`.
   - `GenericControllers` closes an arbitrary controller definition over `(entity, key)`. It uses a
     visitor that switches over the known generic definitions and constructs each closed type
     statically. A definition the visitor does not know is not registered when
     `!RuntimeFeature.IsDynamicCodeSupported`, and the controller registration reports that.
   - The same collapse applies to the MCP, Cache, Analytics and AI cache sites listed in Context.
   - `KoanEnumJsonConverter<TEnum>` is replaced by one non-generic `JsonConverter<object>` that
     handles every enum, and `ManagedFieldJsonInjector` stops constructing `Nullable<>` at run time.

5. **Never swallow a missing-code failure.** `DataAxisPreflight` and `TtlPurgeService` no longer
   treat a missing-code failure (`NotSupportedException`, `MemberAccessException`,
   `TypeLoadException`, or one wrapped in another exception) as "skip this entity". In the preflight
   it is a leak that Production refuses at boot, never a pass. Any other evaluation failure is still
   skipped, because the runtime fail-closed backstops it, but it is reported at boot. In the TTL purge it
   is logged once at Error with the correction, and purging stops for that Entity. A transient purge
   failure is logged at Warning and retried. The corrective refusal of decision 3 is a
   `NotSupportedException` for exactly this reason.

6. **Static guard.** `scripts/aot-lint.ps1` rejects every `MakeGenericMethod` / `MakeGenericType` in
   `src/**/*.cs` that is not on a small explicit allowlist. Each allowlisted site carries a comment
   saying why every type argument is a reference type and `System.__Canon` applies. A Roslyn analyzer
   was considered and deferred (see Alternatives).

7. **Scheduled AOT floor.** `tests/Fixtures/AotRelational` gains an `Entity<Guid>` variant exercising
   the Document layout, `[Ttl]`, `[SoftDelete]`, `[Parent]` Restrict and Cascade, an enum property,
   `DataAxisPreflight`, `DataAxis.Explain`, and the `EntityController<T>` HTTP `GET` / `POST` path.
   `pwsh -NoProfile -File scripts/aot-verify.ps1 -Connectors Sqlite` runs in
   `.github/workflows/pr-gate.yml`, and `green-ratchet.ps1` gains a `-VerifyAot` switch.

### Ratified v2.1 bounds and manifest precedence

- **`IConfiguredEntity` compile-time registration precedence.** In `RegistryManifestLoader`, compile-time
  registrations generated for `IConfiguredEntity` entries take precedence over reflective fallback discovery
  so NativeAOT binaries preserve static configuration and `(TEntity, TKey)` instantiation without runtime
  reflection. `tests/Fixtures/AotRelational` exercises this path directly alongside `Entity<Guid>` HTTP
  state transitions.
- **Ratified non-Entity open-generic hazards (`v2.1` warnings, `v2.2` fixes).** Every Entity and value-key
  dispatch site is strictly enforced as a hard failure by `scripts/aot-lint.ps1`. Seven bounded non-Entity
  open-generic framework sites (`CommandEndpointController<TCommand, TResult>` in `AccessGateRegistrar.cs`
  and `CommandEndpointRegistry.cs`, `IEntityTransformer<TEntity, TShape>` in `WebTransformersBootstrap.cs`,
  `PlaybookJob.cs`, `MediaAnalysisExecutor.cs`, `AccessProjection.Envelope<T>` in `AccessProjection.cs`, and
  `ServiceCollectionDecoratorExtensions.TryDecorate` in `ServiceCollectionDecoratorExtensions.cs`) are
  ratified in `v2.1` as known non-Entity value-type hazards: `aot-lint.ps1` prints them as warnings without
  failing the gate, and closing them is scheduled for `v2.2`.

### v2.2 closure of bounded non-Entity hazards

- **`$knownHazards` closed in `v2.2`.** All seven bounded `v2.1` non-Entity open-generic sites have been
  closed or explicitly guarded against runtime value-type closure when `!RuntimeFeature.IsDynamicCodeSupported`,
  so `scripts/aot-lint.ps1` runs with zero `$knownHazards` warnings (`$knownHazards = @()`).
- **Consolidated static guard.** `scripts/aot-lint.ps1` is the single static enforcement owner for
  `MakeGenericMethod` / `MakeGenericType` across `src/`; the five duplicate per-suite C# source-scanner
  specs (`ReflectiveGenericGuardSpec`, `AiReflectiveGenericGuardSpec`, `CacheReflectiveGenericGuardSpec`,
  `AnalyticsReflectiveGenericGuardSpec`, `McpReflectiveGenericGuardSpec`) have been retired.

## Failure boundary

- A value-keyed Entity whose assembly did not run `RegistrySourceGenerator` (no generated
  `Register<TEntity, TKey>` call) is refused at shape creation under NativeAOT with a message naming
  the missing generator wiring. It never reaches a half-working state.
- A key-erased operation or an `IEntityKeyVisitor<TResult>` passed to `EntityShape.Accept` is the
  only path from untyped code to `(TEntity, TKey)` work. A new pillar that needs another one writes a
  visitor, or adds a member on `EntityOperations<TEntity, TKey>` with an `EntityShape` forwarder; it
  does not close a generic itself, and `aot-lint` refuses it if it tries.
- Closing a generic over reference types only (for example `EntityShape<>` over `TEntity` alone)
  remains allowed when allowlisted with its reason.
- Non-Sqlite AOT cells and Docker-backed adapters are not covered by the scheduled cell. Their AOT
  claims keep the dated receipts `MEMORY.md` already lists.

## Consequences

- **Positive:** `Entity<long>`, `Entity<int>` and `Entity<Guid>` applications publish and run as a
  NativeAOT single binary across Data, Web, MCP, Cache, and Analytics, not only at boot.
- **Positive:** The Production read-scope leak check is truthful under NativeAOT; it can no longer pass
  because it failed to run.
- **Positive:** One generic root keeps the generator's coupling where it is. Pillars depend on
  `EntityShape`, not on generated code shaped for them.
- **Positive:** The AOT claim has a scheduled proof and a static guard, so a regression turns a gate
  red instead of sitting in an accepted ADR.
- **Negative / Neutral:** `EntityOperations<TEntity, TKey>` grows by one internal member per
  key-erased operation. Complexity is centralized at one owner, which the architectural laws accept.
- **Negative / Neutral:** The PR gate pays for one Sqlite NativeAOT publish on every run.
- **Neutral:** `TypedEntityEndpointService<TEntity, TKey>` and `PatchPayload<TKey>` are internal; their
  collapse changes no public surface.

## Red-without-fix proof

Publishing and running the expanded `AotRelational` fixture (`Entity<Guid>` with an HTTP
`EntityController`, `[Parent]`, `[Ttl]`, and `DataAxisPreflight`) under `PublishAot=true` on the tree
before the `WP-S2` / `WP-S3` edits exits non-zero on missing native code. With the key-erased spine
it exits zero. Separately, adding an un-allowlisted `MakeGenericMethod` to any file under `src/` fails
`aot-lint` (green-ratchet Leg F).

## Alternatives considered

- **Generator-emitted typed delegates per entity for every pillar.** Rejected: `RegistrySourceGenerator`
  would have to know Web, MCP, Cache, and Analytics types, coupling the core generator to every
  pillar and to each pillar's internal signatures. One static root plus key-erased forwarders gives
  the same native code with the generator unchanged.
- **Forbid value-type keys outside an allowlist.** Rejected: `Entity<long|int|Guid>` is documented,
  multi-key conformance (`TEST-0003`) proves it, and `DATA-0176` relies on cross-key edges. Shrinking
  the language to hide a dispatch bug inverts the architecture.
- **Keep per-site fixes as T7 did, without a guard.** Rejected: T7 fixed one path and left 25 sites; a
  rule with no static check regresses on the next pillar that reaches for `MakeGenericMethod`.
- **A `KOAN` Roslyn analyzer instead of `aot-lint`.** Deferred: the ban applies to framework `src/`,
  not to application code, so the script-level lint in the existing ratchet leg is the cheaper owner.
  An analyzer can follow if applications need the same rule.
- **Certify AOT on milestones only.** Rejected: `MEMORY.md` records twice that a proof nothing re-runs
  expires. The cell runs on every PR.
