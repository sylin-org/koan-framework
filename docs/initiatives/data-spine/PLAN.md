---
type: GUIDE
domain: architecture
title: "Data spine implementation plan"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-07
  status: reviewed
  scope: plan for ARCH-0152; implemented in adapter convergence phase 5 (M1 to M4 done, M3 in reduced form, M5 is the Z2, Z3 and C2 cards); the C2 pass proves the whole
---

# Data spine implementation plan

The decision is [ARCH-0152](../../decisions/ARCH-0152-data-kernel-one-binding-and-pillar-facets.md).
This plan turns it into bounded, provable units. It does not restate the decision.

## Ground rules

1. **Break and rebuild.** No forwarding type, no `[Obsolete]`, no dual path, no bridge kept for
   compatibility. A slice that cannot delete the old path is not finished.
2. **One bounded unit at a time.** Each slice has one owner set, one commit and one proof. No slice
   starts before the previous is green.
3. **Core commit isolation.** Any change under `src/Koan.Core*` or `src/Koan.Testing` is its own
   commit containing only those paths (ARCH-0151 HANDOFF §0.5).
4. **A rule is held by a shape.** Every milestone that states a boundary adds the mechanical guard
   that keeps it, not a paragraph.
5. **Work in a worktree when two sessions share the checkout.** Builds share one output path, so no
   two builds run at once.

## Starting measurements (M0)

Read, record, and do not change code in M0. Update the table when a later slice changes a number.

| Fact | Where | Count |
|---|---|---|
| Pillar uses of Core internals | `src/Koan.Data.Vector` (and any other pillar) | 5 types: `SourceBindings`, `SourceBinding`, `Lease`, `StorageVariants`/`StorageVariant`, `DataOperationContext` |
| `InternalsVisibleTo` grants from Core to pillars | `src/Koan.Data.Core/AssemblyInfo.cs` | 1 (`Koan.Data.Vector`) |
| `new SourceBinding(...)` outside Core | `VectorService.cs` | 1 |
| `RentFamily` callers | `VectorService`, 2 vector specs | 3 |
| `EntityDescriptor` fields by pillar | `src/Koan.Data.Core/Model/EntityDescriptor.cs` | to record per facet |
| Readers of the second ambient | `CurrentDataOperation` consumers | to record |
| Open consolidation register rows (vector) | `LEDGER.md` | 1 (`R69`) |

## Milestones

### M1 - Binding contracts and inversion (closes R69)

**M1a - contracts.**
- `src/Koan.Data.Abstractions`: add `StorageLocation(ContainerName Container, AdapterNode? Node)`.
- `src/Koan.Data.Core`: add `IBindingSource`, `IBindingLease`, `IBindingContext`,
  `IDataOperationContext`, `FamilyFactory`, `FamilyAttachment` as public ports. Implementations stay
  `internal` and implement them explicitly.
- No behavior change. Exit: solution builds; `Koan.Tests.Data.Core` green.
- Proof: build, full `Koan.Tests.Data.Core`, Tenancy, Axes, docker-free forge.

**M1b - inversion.**
- `SourceBindings.RentFamily` creates `SourceBinding` itself. The family callback receives
  `IBindingContext` and returns `FamilyAttachment` (slot, lifecycle, release).
- `VectorService` stops constructing `SourceBinding` and stops receiving `DataSourceNodes`.
- `SourceBindings` is exposed to pillars only through `IBindingSource` (registered in DI).
- Exit: no `new SourceBinding` outside Core; `RentFamily` has one shape.
- Proof: as M1a plus `VectorBindingSpec` and `VectorProvisioningAndVisibilitySpec`.

**M1c - vector adoption and grant deletion.**
- `VectorPipeline` consumes `IBindingContext` / `IDataOperationContext`; no internal Core type is
  named in `src/Koan.Data.Vector`.
- Delete `[assembly: InternalsVisibleTo("Koan.Data.Vector")]`.
- Add an architecture spec: `Koan.Data.Core` grants no `InternalsVisibleTo` to a pillar assembly.
- Exit: `R69` closes; the vector register has no open row.
- Proof: full vector matrix `11/11`, full `Koan.Tests.Data.Core`, Tenancy, Axes, GardenCoop C02,
  SnapVault, docker-free forge, docs-lint, skills.

### M2 - Entity descriptor facets

**M2a - facet contract and registry.** `IEntityFacet` with a pillar-owned `Compile(Type)`; the
descriptor exposes `Facet<T>()` and keeps its current members internally until the last facet moves.
- Exit: a facet can be registered and read without the monolith being touched.
- Proof: descriptor equality specs, mapping compiler, registry generator, AOT lint, Data core.

**M2b - move one pillar at a time**, in this order: Vector (freshest, fewest consumers), Search,
AI, Web/MCP, Classification, Data/Mapping. Each move changes one pillar's consumers to the facet and
deletes that pillar's fields from the monolith. One commit per pillar.
- Exit per move: the pillar's specs and one conformance suite green; no consumer reads another
  pillar's facet.
- Proof: the pillar's test suites, Data core, docker-free forge.

**M2c - delete the monolith's unused shell.** `EntityDescriptor` is identity plus registry.
- Exit: no facet field remains outside a facet type.
- Proof: full solution build, Data core, vector matrix, web/MCP suites, AOT lint.

### M3 - One operation plan at the entry

**M3a - plan type.** The operation context is the only frame: immutable facts captured once
(effect, source, scope, partition, filter, clock, variants). Stores and contributors take it
explicitly.
- Exit: a store can answer its operation without reading a static.

**M3b - migrate families** one at a time (record, vector, cache, storage, communication), keeping
each family's suites green. The `SourceBindings.Find` static fallback is deleted as its last reader
moves.

### M4 - Delete the second ambient

- Remove `CurrentDataOperation`, `LegacyStoreAmbient` and `LegacyPath` with zero callers.
- Delete the register rows that only their deletion closes.
- Exit: `rg "CurrentDataOperation|LegacyStoreAmbient" src tests` is empty.
- Proof: full solution build, Data core, every adapter family's docker-free set, the vector matrix.

### M5 - Close

- Re-measure the ARCH-0151 baseline (`BASELINE.md` removal counts, adapter sizes).
- Update adapter-authoring docs for humans and agents (`docs/engineering/adding-a-connector.md`,
  `adapter-standards.md`, the `koan-create-adapter` skill and references).
- Mark ARCH-0151 and ARCH-0152 implemented; update the product surface; archive both initiatives.
- Proof: `green-ratchet.ps1 -CoreOnly -FullDocs` or its successor, 9/9 legs.

## Slice table

| Slice | Owner paths | Proof | Exit |
|---|---|---|---|
| M0 | docs only | docs-lint | measurements recorded |
| M1a | `Koan.Data.Abstractions`, `Koan.Data.Core` | build, Data core, Tenancy, Axes, forge docker-free | contracts compile, no behavior change |
| M1b | `Koan.Data.Core`, `Koan.Data.Vector` | above + `VectorBindingSpec`, `VectorProvisioningAndVisibilitySpec` | Core creates bindings |
| M1c | `Koan.Data.Vector`, architecture spec | vector matrix, Data core, Tenancy, Axes, samples, docker-free, docs, skills | `R69` closed, guard green |
| M2a | descriptor + one test | descriptor specs, mapping, AOT lint | facet registry works |
| M2b (x6) | one pillar each | pillar suites + Data core + forge | pillar reads only its facet |
| M2c | descriptor | full build, Data core, vector matrix, web/MCP, AOT lint | monolith shell deleted |
| M3a | operation context | Data core | stores take the plan |
| M3b (x5) | one family each | family suites + forge | no static read below the entry |
| M4 | Core + all families | full build, Data core, docker-free, vector matrix | second ambient gone |
| M5 | docs + surface | green ratchet | ARCH-0151 and ARCH-0152 archived |

## Risks and how the plan absorbs them

- **Lease and disposal semantics** are the subtlest part of M1. Acceptance is the existing
  `VectorBindingSpec` in-flight/eviction specs, not new tests written after the change.
- **Descriptor split touches code generation and AOT trim roots.** M2a lands the registry before any
  facet moves; `aot-lint` and the AOT relational cell run on every M2 slice.
- **The ambient removal touches every store constructor.** M4 comes last, after every family has
  moved to the plan in M3.
- **A flaky matrix is not a red adapter.** Container-start failures are rerun alone and recorded;
  only a spec failure counts against a slice.

## Out of scope

- Adapter-internal convergence: ARCH-0151 owns it and its vector phase is closed.
- Package versions and release mechanics: BUILD-0075.
- Application grammar changes: `Entity`, `AddKoan()` and the facade methods stay as they are.

## Progress

- **M1a - done (2026-12-07).** `StorageLocation` added to `Koan.Data.Abstractions.Stores`; `IBindingContext` and
  `IDataOperationContext` added in `Koan.Data.Core.Routing`; `SourceBinding` and `DataOperationContext` implement
  them explicitly while staying internal. Proof: `Koan.sln` build 0 errors; full `Koan.Tests.Data.Core`
  **1,063/1,063**. No behavior change.
- **M1b - done (2026-12-07).** `SourceBindings.RentFamily` now creates the `SourceBinding`; a family returns a
  `FamilyBinding` (source, naming provider, names, plan, node factory, slot, release). `IBindingSource` /
  `IBindingLease` are the pillar-facing ports, registered over `SourceBindings`. `DataSourceNodes` gained the
  generic `FamilySource` / `DeclareFamilyDefault`, and the vector-specific `VectorSource` / `DeclareVectorDefault`
  methods are gone. `VectorService` no longer constructs a Core binding.
- **M1c - done (2026-12-07).** `VectorPipeline` and `VectorService` consume `IBindingContext` /
  `IDataOperationContext`; `[assembly: InternalsVisibleTo("Koan.Data.Vector")]` is deleted and
  `NoPillarInternalsSpec` guards it. Proof: `Koan.sln` 0 errors; vector matrix **11/11 GREEN** (45 methods each);
  `Koan.Tests.Data.Core` **1,064/1,064**; Tenancy **107/107**; Axes **22/22**; docker-free vector forge GREEN.
  **R69 is closed**: the vector consolidation register has no open row.
- **M1b finding, absorbed.** `DataSourceNodes.VectorSource` was vector-specific machinery inside Core. The family
  now declares its own node through the generic `FamilySource`, so Core carries no vector vocabulary in its
  readiness surface.
- **M2a - done (2026-12-07).** `IEntityFacet` (pillar-owned `Compile(EntityDescriptor)`) and
  `EntityDescriptor.Facet<T>()` with one cached instance per descriptor. Proof: `EntityDescriptorFacetSpec` +
  `EntityDescriptorEqualitySpec` **23/23**; `aot-lint` 0 hazards; solution builds.
- **M2b / Vector facet - done (2026-12-07).** `EntityDescriptor.VectorAdapter` is deleted; the vector pillar owns
  `VectorFacet` (`Koan.Data.Vector.Model`) compiled from `EntityDescriptor.Declaration<IVectorAdapterAttribute>()`.
  `VectorService` reads `descriptor.Facet<VectorFacet>().Adapter`. Proof: Docker-free vector `InMemory` 45/45 and
  `SqliteVec` 45/45, `RedisVector` 45/45, and `Koan.Tests.Data.Core` **1,066/1,066**.
- **M2b / Search facet - done (2026-12-07).** The search and lexical fold moved out of `EntityDescriptor` into
  `SearchFacet` (`Koan.Data.Core.Model`); the descriptor's `Search`, `Lexical` and `PortableSearchFields` properties
  now delegate to the facet. Proof: `Koan.Tests.Data.Core` **1,066/1,066**, Mongo connector **181/181**, MCP
  conformance **180/180**, Web SQLite adapter surface **118/118**.
- **M2b / AI facet - measured, no move (2026-12-07).** The AI pillar has no independent descriptor state: its only
  footprint is the `EntityMemberFlags.EmbeddingIgnored` flag, which is member metadata and is consumed by
  `SearchFacet` to exclude fields from text fallback. An `AiFacet` would either be empty or force Core's search to
  depend on the AI pillar, which inverts the dependency rule. **Decision requested:** the descriptor's state is
  concern-shaped (identity, members, policy, search, storage, routing), not pillar-shaped; approve facets by
  concern, with pillars as consumers, and amend ARCH-0152 §2 accordingly. Under that model the remaining moves are
  Policy/Classification, Storage/Mapping and the member table.
- **M2b / Policy facet - done (2026-12-07).** `EntityDescriptor.Policy` now delegates to `PolicyFacet`
  (`Koan.Data.Core.Model`); the `[Storage]` / `[FrameworkEntity]` / `[OptimizeStorage]` / `[RowConverter]` fold moved
  with it. Proof: `Koan.Tests.Data.Core` **1,066/1,066**, Relational **398/398**, Web SQLite adapter surface
  **118/118**.
- **M2b / Storage facet - done (2026-12-07).** `EntityDescriptor.Storage` and `.StorageOptimization` delegate to
  `StorageFacet`, which owns the storage-binding fold and the key-optimization rule. Proof:
  `Koan.Tests.Data.Core` **1,066/1,066**, Relational **398/398**, Web SQLite adapter surface **118/118**.
- **M2b / member table - measured, not a facet (2026-12-07).** `EntityMember` is nested in `EntityDescriptor`, and
  `_declared` / `_members` are built in the constructor before every fold and then read by every facet (Policy,
  Search, Storage) and by `MemberOf` / projection / mapping. A facet compiles *from* the descriptor, so a member
  facet would have to exist before the descriptor knows its members - the inversion runs the wrong way. The correct
  close of M2 is: **descriptor = identity + member table + facet registry**, with facets as derived views
  (Vector, Search, Policy, Storage). Mapping (`Indexes`, `Projection`) is derived from the member table and still
  reads member-table internals (`Identity`, `ScalarTypes`, `Indexes`), so it is a later mapping slice, not part of
  the member-table move. **M2c therefore amends ARCH-0152 §2 to this shape** rather than deleting a monolith shell
  that is still the foundation. Next is M3 (one operation plan).

- **M4 inventory - recorded (2026-12-07).** The second ambient is now one frame with these touch points:
  - **Writers:** `LegacyPath.Enter` sets the operation via `CurrentDataOperation.Enter`; the legacy store call sets the
    managed-field values via `ManagedFieldWriteScope.Enter` / `EnterOverrides`
    (`src/Koan.Data.Core/Stores/LegacyPath.cs:37`, `:178-179`).
  - **Readers:** `SourceBindings.Find` reads `CurrentDataOperation.Value.Variants` for the naming bridge
    (`src/Koan.Data.Core/Routing/SourceBindings.cs:158`); `ManagedFieldJsonInjector` reads
    `ManagedFieldWriteScope.Effective` (`:62`, `:65`); `RelationalStructuredValueCodec` falls back to it
    (`src/Koan.Data.Relational/RelationalStructuredValueCodec.cs:57`).
  - **Legacy path producers:** `EntityInterceptorPipeline` (`_path = new LegacyPath(...)`) and
    `SourceBinding.Path`` for a factory that is `IDataAdapterFactory` but not `IDataStoreFactory`.
  - **Specs encoding the bridge:** `SourceBindingSpec`'s
    `A_second_operation_on_the_same_entity_and_partition_composes_no_name_and_resolves_one_route` and
    `A_nested_operation_answers_from_its_own_binding_and_the_outer_one_is_restored` (they assert the route-resolution
    count the ambient branch saves); `VectorPipelineSpec` asserts the vector plane never touches the frame;
    `ValueKeyDispatchSpec` enters `ManagedFieldWriteScope` directly.
  - **Order:** migrate the two production readers to explicit values (the codec's `managedFields` parameter already
    exists), rewrite the two naming specs against explicit variants, then delete `LegacyPath`, the frame, and the
    record legacy adapter path. Only then can `SourceBindings.Find`'s ambient branch go.
- **M4 / operation frame - done (2026-12-07).** `CurrentDataOperation` is deleted; `SourceBindings.Find` reads only
  the binding; `LegacyPath.Enter` sets no frame. The managed-field write frame (`ManagedFieldWriteScope`) and
  `LegacyPath` itself remain for the next slice. Proof: `Koan.Tests.Data.Core` **1,066/1,066**, including
  `SourceBindingSpec` **6/6** (its two route-resolution assertions now measure the cost directly: 2 and 5
  resolutions, with a route-stamp cache recorded as the follow-up).
- **M4 / relational fallback - done (2026-12-07).** `RelationalStructuredValueCodec.Serialize` no longer falls back
  to `ManagedFieldWriteScope.Effective`; the `managedFields` argument is the only source (no caller passes
  `includeManagedFields` without it). Proof: solution builds 0 errors, Relational **398/398**.
- **M4 / write frame and second ambient - done (2026-12-07).** `ManagedFieldJsonInjector.Apply` takes managed-field
  values explicitly at `Apply` time (threaded through `EntityJsonSerialization.Apply`), `LegacyPath` installs no
  frame, and **`ManagedFieldWriteScope` and `LegacyStoreAmbient` are deleted**. Proof: solution builds 0 errors;
  `Koan.Tests.Data.Core` **1,066/1,066**; `ValueKeyDispatchSpec` **10/10**.
- **M4 / remaining:** `LegacyPath` itself and the test fakes implementing only `IDataAdapterFactory`. Migrated so
  far: the four selection-only DuckDb/SQLite fakes, the shared `NonIsolatingFakeAdapterFactory` (now a primitive
  `IDataStore` over a per-container dictionary), its host-spec dependents (`OverlappingHostEntrySpec`,
  `AggregateConfigHostOwnershipSpec`, `DataAdapterParticipationSpec`), and their registrations in
  `ValueKeyDispatchSpec`, `EntityPolymorphismRuntime.Spec` and `DataCoreRuntimeFixture`, `SourceBindingSpec`'s
  `ProbeFactory`, and the `DataProviderCatalogSpec`, `DataProviderSetupSpec` and `SourcePolicySpec` fakes.
  `EntityStreamingSpec` is green (**56/56**) after making its fixture reboot the host per capability shape; its fake
  is still legacy. The primitive-store wrapper (store + `IQueryRepository` facet with every capability forwarded)
  still fails **17/56**, so the next diagnostic is how `CapabilityBinding.Get<IQueryRepository<TEntity,TKey>>()`
  answers `SupportsBoundedPaging` relative to the store's live property at `PrimitivePath.cs:108`.
  Remaining fakes: `EntityStreamingSpec`, `EntityTransferDsl.Spec` and the packaging probe. Then `LegacyPath` and
  the legacy adapter contract go.

- **Remaining work is sequenced in one queue (2026-12-08).** The rest of M4, M3 and M5 are cards in
  [the phase 5 close](../../archive/adapter-convergence/tasks/phase-5-close.md): `S1`, `S2` and `Z1` finish M4 (the 17 of
  56 streaming failures were the fake moving from the legacy stream branch to the primitive one, which has
  different rules and no seek guard; not a capability-binding defect). M3 is reduced to card `M3`: the
  operation already reaches every store call explicitly through `PrimitivePath`, so what is left is the
  ambient reads below the entry (`MongoStore.cs:724,782` and a classification of the rest). M5 is `Z2`,
  `Z3` and `C2`. The amendment of ARCH-0152 §2 that M2c asked for is owner decision `O2` in the ledger.
- **M3 - closed in reduced form (2026-12-08, card `M3`).** No operation plan type was added: the operation context
  already reaches every store call through `PrimitivePath`. The five ambient reads below the entry are gone (two in
  `MongoStore`, two in the pipeline's conditional replace and delete, one in the Jobs lifecycle hook); a store binds a
  counterpart target from the container it is given. The remaining 67 reads are entries. Reads the reduced card
  cannot remove by passing a value are register rows `R90` (lifecycle hooks carry no operation) and `R91` (second
  captures at an entry) in the [convergence ledger](../../archive/adapter-convergence/LEDGER.md).
- **M4 and M5 - implemented (2026-12-09).** `S2` and `Z1` migrated the last fakes and deleted `LegacyPath`,
  `IDataAdapterFactory`, `IRecordStoreFactory` and `IDescribesCapabilities`; no bridge remains. `Z2` measured the
  adapters against the baseline (owner decision `O5`: accept the gap with revised estimates). `Z3` set ARCH-0151 and
  ARCH-0152 to Implemented, with §2 amended to "facets by concern" (owner decision `O2`) and §3 to its reduced form.
  The read rebuild that followed `C1` (cards `RW1` to `RW7`: the window as a contract axis, one read plan, one
  executor, deletions, sorted streams that seek) is recorded in [READ-WINDOW.md](READ-WINDOW.md) and the ledger. What
  remains is card `C2`: the clustered test pass over the final tree, then close and archive.

## Definition of done

- `Koan.Data.Core` grants no `InternalsVisibleTo` to a pillar.
- One ambient frame exists, at the entry; the bridge types are deleted.
- Each pillar reads only its own descriptor facet.
- Every family derives its one conformance class and the full run is green.
- ARCH-0151 and ARCH-0152 are marked implemented and archived, with the register empty.
