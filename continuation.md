# Continuation

You are continuing ARCH-0151 "adapter convergence" in Koan Framework (.NET 10): rebuilding every adapter family
(data, AI, auth, vector, relational, document, key-value) on shared layers. You act as the consultant: you rule on
design questions, review, merge, and run worker subagents (cheaper models) for the cards.

## Read, in this order

1. `CLAUDE.md` (project laws) and `docs/MEMORY.md`.
2. `docs/initiatives/adapter-convergence/HANDOFF.md`: §0 rules every worker inherits, §2 the numbered prompts in
   order, §3 the merge procedure. Its tables mark what is done.
3. The State section below; it is newer than HANDOFF.md.
4. For any card: `BOOTSTRAP.md`, the card in `tasks/`, the cited `specs/`, the `LEDGER*.md` rows.

## How to work

- Quality bar: lean, greenfield, break and rebuild, no shims, one home for state, limit by shape rather than by
  guards. No `Async` suffix on Koan surfaces. One commit per slice, Core-only commits isolated under §0.5, no
  attribution lines, never push.
- Proof per slice is light: build plus the touched projects' fast suites. Docker matrix, forge and docs-lint at
  merge points and major family milestones.
- Never run concurrent `dotnet build` commands in the same checkout (shared output paths).

## Current checkpoint (2026-12-06)

All adapter-convergence work is coalesced onto local `dev`. Active checkout is on `dev`.

- **Phase 1 (Core C1–C8):** Complete.
- **Phase 2 (Data D1–D9 + closeout):** Complete.
  - D1–D5g, D6 (`DataCaps` deleted, `DataCapabilities` bound from `CapabilityBinding`), D7 (data tools),
    D8 (27-method `DataAdapterConformance<TFixture>` across 14 record stores), D9 (full data source node,
    `DataLifecyclePipeline`, `ProviderElections`), R46 (`CanonRelationshipMetadataSpec` IVT removed), and
    R75 (`KoanProviderPreferences` restricted to the two spec forms) have all landed.
- **Phase 4 (AI, Auth, Cache, Messaging, Storage):** Complete.
  - **AI14 (R47)** landed in `d3e5d7cde` (Data/AI) + `2b6d22cb7` (Core-only generator cleanup): `[Embedding]`,
    `[Embed]`, and `[EmbeddingIgnore]` implement `IEntityDeclaration` markers and fold in `EntityDescriptor`;
    all name-based matching deleted from `EntityDescriptor.Reflect` and `RegistrySourceGenerator`.
  - **Auth A9** landed in `ce18fc2f1`: `AuthProviderDefinition.Dependencies` attaches `IDataDefaultSource`
    to `auth:atproto`, `AtprotoAuthModule.Start` throw removed, `AtprotoProtocol.Ready` reports
    `AdapterReason.MissingDependency` when `AtprotoSession`'s store lacks `ConditionalReplace`, host starts
    cleanly with `/health/ready` healthy.
- **Phase 3 · Key-Value (`KV1`–`KV3b`):** Complete.
  - `KV1` (`6e8a60a95`, `InMemory` 27/27 + `Json` 27/27 GREEN; R65 closed via `LocalRoute.Replace`),
    `KV2` (`92529fd8e`, `Redis` 27/27 verify + 3/3 scale GREEN),
    `KV3a`/`KV3b` (`31b7c3c58` + child, `DynamoDb` 27/27 verify + 3/3 scale GREEN).
- **Phase 3 · Relational (`RL0`–`RL6`):** In progress.
  - `RL0`–`RL5`: conformance kit (`36` methods across 7 relational stores), unified `IRelationalDialect`,
    `SqlFilterSpelling`, `IRelationalDdl.Describe` + `SchemaValidation`, `RelationalStampStore` + index drift
    (R55 closed), `RelationalInspector` + `SqlLiteral`.
  - `RL6` (`01b766cc2` Core + `3a2032ade` Data/Relational/SQLite): `ICapabilitySource` + `CapabilityBinding.Build`
    in Core; `ContainerName`-explicit store contracts (zero `AsyncLocal` on `PrimitivePath`); `ColumnsLayout` /
    `SchemaInvestigation` on `StoreProfile` (zero `IDataRepositoryTraits` on `PrimitivePath`/`RelationalStore`);
    `[RowConverter]` (R51) and `[Stored]`/`[StoredValue]` (R52) folded into `EntityDescriptor`; `RelationalStore`
    + `RelationalStatementCompiler` + `RelationalGuardedWrite` + `RelationalBulkWriter` on SQLite (**33/33 verify**
    + **3/3 scale GREEN**, `Sqlite.Tests` 365/365, `Relational.Tests` 391/391).
  - Transition note: `RelationalStoreOperations` in `src/Koan.Data.Relational/Execution/RelationalStore.cs` is the
    RL6→RL7 transport hook struct to delete when `IRelationalConnector` lands in `RL7`.
- **Resume at `RL7`:** `Connection, units of work and the source node, on SQLite` per
  `docs/initiatives/adapter-convergence/tasks/phase-3-relational.md#rl7--connection-units-of-work-and-the-source-node-on-sqlite`.
  Followed by `RL8`–`RL14`, Phase 3 Document, Phase 3 Vector, and Phase 5 (remove bridges: `LegacyPath`,
  `LegacyStoreAmbient`, `CurrentDataOperation`, `IRecordStoreFactory` slimming R78, full matrix run).
- Known pre-existing failures (not regressions): Firebird R57, Postgres shared-container table accumulation R74;
  Milvus skipped.
- Keep untracked `AGY-Q01-Trial2.ps1` in the repo root untouched and unstaged.
