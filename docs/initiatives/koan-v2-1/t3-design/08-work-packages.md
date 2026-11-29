---
type: GUIDE
domain: framework
title: "T3 implementation contract 08 - work packages for T3a and T3b"
audience: [maintainers, architects, ai-agents]
status: current
last_updated: 2026-11-29
framework_version: v2.0
validation:
  date_last_tested: 2026-11-29
  status: reviewed
  scope: implementation contract for T3a and T3b under accepted DATA-0183; not implemented; globs and owners verified with git ls-files at 0aae5ab73
---

# 08 - Work packages

## Rules for every package

- **Two commits, in order.** T3a is built, verified and committed before any T3b package starts. Each commit is atomic.
- **No editor builds or tests.** Workers cannot compile. A single gatekeeper builds once per wave
  (`-p:NuGetAudit=false`, never `--no-incremental`), runs the suites in [07](07-test-plan.md)'s order, performs each
  **[R]** revert once, then runs `green-ratchet -CoreOnly -FullDocs`, cleaning `samples/**/.koan` before the ratchet and
  before `git status`.
- **Ownership is strict.** A file not listed in a package is owned by nobody in that commit. A package that believes it
  needs one stops and reports; it does not edit. Within one commit the globs below are pairwise disjoint.
- **Verify before writing.** Every member a package uses is read in the tree first (`git ls-files` is the authority);
  anything not verifiable is listed in the package's report.
- **Regenerated, never hand-edited (gatekeeper only):** `docs/recipes/index.md` (`scripts/build-recipe-index.ps1`),
  `.agents/skills/koan/references/generated/**` (`scripts/update-agent-skills.ps1`), `docs/reference/product-surface.md`
  (`dotnet run --project tools/Koan.Packaging -- product-surface`).
- **Laws.** No `Async` suffix on new members, no `dynamic`, no `MetadataToken`, no `Expression.Compile`, no reflection emit,
  no `MakeGenericType`; no optional parameter added to an existing public member; one public top-level type per file;
  constants, not literals; environment posture only through `KoanEnv.Gate`; preserve BOM and line endings; Edit/Write for
  C#, never regex rewrites; package READMEs do not restate maturity words.

## Where the traps land

| Trap (ADR rule) | Package | Member |
|---|---|---|
| 1 `inherit: false` (an Entity root; a family variant takes its root's policy, F0e) | T3a-2 | `EffectiveStoragePolicy.Resolve`; `EntityStoragePolicies.For`/`RefuseVariantDeclaration` |
| 2 shielding and startup failure | T3a-1 (attribute), T3a-2 (44 marks, Outbox, Jobs and variant checks), T3a-5 (`AgentAction` mark) | `FrameworkEntityAttribute`; `KoanDataCoreModule.Start`; `KoanJobsModule.Start` |
| 3 chokepoint, cascades, TTL purge | T3a-2 | `GuardAsync`, `IDataOperationGate.Demand/Preflight`, `DemandDeleteAdmissible` (source ceiling, then `DemandWritable`, then `DemandWritableCascade`), `PurgeExpiredAsync` |
| 4 bound 405 | T3a-5 | `ReadOnlyStorageFilter`, `EntityWriteSurface` |
| 5 SQLite rowid, identity alignment | T3a-4 (`SqliteDdlExecutor.DescribeCatalog`), T3a-3 (`IdentityIsStoreGenerated`), T3a-2 (pipeline, `ValidateModel`, `DataService`) | 03b L.1, 03a 3.3, 03b P3 |
| 6 Guid text key paging | T3a-3 (traits), T3a-4 (spec) | `Choose` |
| 7 `[Classified]` traits none | T3a-3 | `Choose` |
| 8 empty SET, `UpsertMany` W1, no empty INSERT | T3a-3 | `ReplaceCore`, `UpsertMany`, `RouteOf`/`GuardForeignInsert` (W6 for every route) |
| 9 enum underlying type, `_generatedSetter` | T3a-3 | `enum-integer` codec; `RelationalEntityPlan` constructor (`EntityShape<TEntity>.Current.SetIdBoxed`); `RelationalEntityPlanAotSourceSpec` |

---

# T3a

**Order:** T3a-1 alone; then T3a-2 and T3a-3 in parallel; then T3a-4 (after T3a-3) and T3a-5 (after T3a-2) in parallel.
T3a-5's cutover and MCP specs go green only once T3a-3 and T3a-4 land.

## T3a-1 - Contracts (finishes before anything else starts)

**Owns:**
- `src/Koan.Data.Abstractions/**`
- `src/Koan.Data.Relational.Abstractions/**`

**Delivers:** [02](02-public-surface.md) sections 2 and 4 exactly: `StorageLayout`; `StorageAttribute.Layout`/`ReadOnly`; the
deletion of `Annotations/ReadOnlyAttribute.cs`; `FrameworkEntityAttribute`; `DataSourcePlan.Layout`/`EntityReadOnly`;
`StorageReadOnlyException`; `IStoreGeneratedIdentity`; the seven report types (one file each); `SchemaInvestigationCodes` and
`StoragePolicyCodes` with every T3a constant of [04](04-failures-and-facts.md) section 1; `DataInstructions.SchemaInvestigate`
and its effect; `DataCaps.Schema`; `RelationalColumnFamily`, `RelationalTableOwnership`, `RelationalColumnState.Family`/`HasDefault`,
`RelationalSchemaPolicy.TableOwnership`, the `DescribeCatalog` DIM, `RelationalForeignValueRules`, the `ForeignValues` DIM;
`README.md`/`TECHNICAL.md` of both projects.

**Consumes:** nothing.

**Checklist:** init properties only on `RelationalColumnState` and `DataSourcePlan`; both DIMs have bodies; report records
are non-positional; XML docs everywhere; confirm a neighbour uses a primary-constructor attribute before using one.

## T3a-2 - Core: storage policy, chokepoint, shielding, investigation entry points

**Owns:**
- `src/Koan.Data.Core/**`
- `src/Koan.Jobs/**`
- `tests/Suites/Data/Core/Koan.Tests.Data.Core/**`
- `tests/Suites/Jobs/Adapter.Sqlite/**`
- the `[FrameworkEntity]` mark (one attribute line plus `using Koan.Data.Abstractions.Annotations;`) on exactly these files:
  - `src/Connectors/Web/Auth/Atproto/Storage/AtprotoAuthorizationState.cs`, `src/Connectors/Web/Auth/Atproto/Storage/AtprotoSession.cs`
  - `src/Koan.Canon/Model/CanonAuditLog.cs`, `src/Koan.Canon/Model/CanonIndex.cs`, `src/Koan.Canon/Model/CanonStage.cs`
  - `src/Koan.Data.AI/AiSession.cs`, `EmbedJob.cs`, `EmbeddingState.cs`, `MediaAnalysisJob.cs`, `MediaAnalysisState.cs`,
    `PlaybookJob.cs`, `PlaybookRunRecord.cs`, `VectorModelRegistry.cs` (all under `src/Koan.Data.AI/`)
  - `src/Koan.Identity.Tenancy/Deprovisioning/DeprovisioningReceipt.cs`, `src/Koan.Identity.Tenancy/Invitations/TenantInvite.cs`
  - `src/Koan.Identity/AuditEvent.cs`, `Erasure/IdentityErasureReceipt.cs`, `ExternalIdentityLink.cs`, `Identity.cs`,
    `IdentityEmail.cs`, `Impersonation/ImpersonationGrant.cs`, `Roles/PermissionOverwrite.cs`, `Roles/Role.cs`,
    `Roles/RoleMember.cs`, `Session.cs` (all under `src/Koan.Identity/`)
  - `src/Koan.Media.Web/Routing/MediaDerivation.cs`
  - `src/Koan.Tenancy/ControlPlane/Membership.cs`, `TenantAuditEntry.cs`, `TenantRecord.cs`
  - `src/Koan.Web.Auth.Server/Keys/IssuerSigningKeyRecord.cs`, `src/Koan.Web.Auth.Server/Protocol/AuthorizationCode.cs`,
    `ConsentRequest.cs`, `DeviceCode.cs`, `OAuthClient.cs`, `RefreshToken.cs`, `RememberedConsent.cs`
  - inside the globs above: `src/Koan.Data.Core/Outbox/KoanOutboxEntry.cs`, `src/Koan.Data.Core/Authorization/AgentGrant.cs`,
    `src/Koan.Jobs/JobGateRecord.cs`, `JobMetric.cs`, `JobRecord.cs`, `WakeStamp.cs`, `WorkerNode.cs`

  That is 43 types here plus `AgentAction` in T3a-5: 44. Not marked: the application bases `StorageEntity`, `MediaEntity`,
  `CanonEntity`. (`SocialCardBuilder<T>` matched the scan only through a `where T : Entity` constraint and is not an Entity.)

**Delivers:**
- `Storage/EffectiveStoragePolicy.cs`, `Storage/EntityStoragePolicies.cs` (pure route resolution, variant to root, F0e),
  `Storage/StorageFacts.cs`, `Data.StoragePolicy.cs` (03a section 1); `EntityShape.InvestigateSchemaUntyped` and the
  `IEntityTransitionOps.InvestigateSchema` member (05 section 2). No storage-policy member on `EntityShape` or
  `IEntityTransitionOps`.
- `DataSourceRegistry.cs` and `Infrastructure/ConfigurationConstants.cs` source keys (03a section 1.4).
- The chokepoint, cascade check, identity probe and TTL rule in `Pipeline/Interceptors/EntityInterceptorPipeline.cs`,
  `.Mutations.cs`, `.Batch.cs`, `WriteEnvelopePipeline.cs`, and the investigation carve-outs in `.Facets.cs` (03b P).
- `DataService.cs` (policy, facts, identity argument); `Initialization/KoanDataCoreModule.cs` variant scan and outbox check;
  `src/Koan.Jobs/KoanJobsModule.cs` `Start` override.
- `ProjectionResolver.TryExplicitColumnName` and the corrected class comment; `Mapping/Runtime/MappingPlanCompiler.cs`
  (`ExpandStructuredBindings` skips non-root collections: add `&& (binding.LogicalPath.IsRoot || !IsCollection(binding.LogicalType))`
  to the filter at `:265-268`; do not add `init` properties to `MappingDescriptor`, which `:283-284` rebuilds);
  `Mapping/Runtime/MappingValueConversion.cs` read cases.
- `Model/EntitySchemaStatics.cs` `Investigate`; `Data.Schema.cs`; `EntitySchemaInvestigation.cs`;
  `Diagnostics/SchemaInvestigationFallback.cs`; `Composition/DataApplicationManifest.cs` accessor `Investigate` (06 section 2.1).
- `README.md`/`TECHNICAL.md` of `Koan.Data.Core` and `Koan.Jobs`: the source keys, the policy precedence, the chokepoint.
- The specs of 07 under `Koan.Tests.Data.Core` and `Koan.Jobs.Adapter.Sqlite.Tests`.

**Exposes:** `EffectiveStoragePolicy.Resolve(Type, DataSourcePlan?)`; `EntityStoragePolicies.For(Type)`;
`Data<TEntity, TKey>.StoragePolicy`; `ProjectionResolver.TryExplicitColumnName(PropertyInfo, out string?)`;
`EntitySchemaStatics<TEntity>.Investigate`; `Data<TEntity, TKey>.InvestigateSchema`; `EntitySchemaInvestigation.{Investigate,TryResolve}`;
`IDataEntityRootAccessor.Investigate` (internal; Cutover has IVT).

**Consumes:** T3a-1. From T3a-3 by contract only: relational repositories implement `IStoreGeneratedIdentity`.

**Checklist:** `DemandWritable` precedes every `ApplyAll`; `DemandDeleteAdmissible` (source ceiling, `DemandWritable`,
`DemandWritableCascade`, in that order) is the first statement of each delete member, ahead of `EnterOnDeleteHorizonIfNeeded`;
the `SchemaInvestigate` instruction's `Guard` passes `ensureReadiness: false` (03b P5); `EntityStoragePolicies.For` never
touches `Data<,>.Repo` or `IDataService.GetRepository` and resolves a variant's `RootType`; the outbox check runs outside
`EnsureOutboxBootReadyAsync`'s swallowing `catch`; the new pipeline constructor parameters are trailing; `ValidateModel`
reads `_storeGeneratedId` with `Volatile.Read`; no `MakeGenericType` in `EntityStoragePolicies`; the Core `DateTime` to
`DateTimeOffset` read conversion accepts `DateTimeKind.Utc` only.

## T3a-3 - Relational spine

**Owns:**
- `src/Koan.Data.Relational/**`
- `tests/Suites/Data/Relational/**`

**Delivers:** 03a sections 2-7 and 10 and 03b sections A (base sites), B, C, D (1-7, 10-15), F, G, H, I, J; new files
`Execution/RelationalRepositoryBase.Schema.cs`, `Mapping/RelationalLayoutDecision.cs`, `Mapping/RelationalColumnsMapping.cs`,
`Mapping/RelationalColumnsBinding.cs`, `Mapping/RelationalColumnCodecs.cs`, `Mapping/RelationalColumnNames.cs` (Fold, tiers,
suggestion naming), `Infrastructure/RelationalFacts.cs`; edits to `RelationalRepositoryBase{,.Queries,.Aggregates,.Analytics,.Batch,.Lexical}.cs`,
`RelationalEntityPlan.cs`, `Linq/SqlFilterTranslator.cs`, `Orchestration/RelationalSchemaOrchestrator.cs` (including
`CompileProjections`, ruling Q1), `Orchestration/RelationalSchemaFinding.cs`, `Initialization/RelationalModule.cs` (a note line
per source whose `Layout` is set), `README.md`, `TECHNICAL.md` (two-phase plan, ownership law, codec table, oracles not run
under Columns and why). The Relational.Tests specs of 07.

**Exposes (to T3a-4):** the protected members of 02 section 5.1; `IStoreGeneratedIdentity` on the base; the executor DIM;
`RelationalForeignValueRules` semantics. **(to T3a-5):** `ExecuteAsync(SchemaInvestigate)` returns `SchemaInvestigationReport`
with `Layout` in `SchemaInvestigationCodes.Layout*`, `Columns[].BoundTo` null for unmapped columns, `Container` in catalog spelling.

**Consumes:** T3a-1; from T3a-2 by signature: `EffectiveStoragePolicy.Resolve`, `ProjectionResolver.TryExplicitColumnName`,
the read conversions, the `ExpandStructuredBindings` skip.

**Checklist:** partial headers omit base list and constraints (copy `RelationalRepositoryBase.Lexical.cs`); `:280` is deleted,
not moved; the translator overload is internal; `Parameter`/`Filter()` keep the Document expression textually; codecs are
non-generic with `LogicalType` equal to the property type; `IsScalarValue` copies `IsScalar` verbatim; the `enum-integer`
decode converts through `Enum.GetUnderlyingType` first and no codec message carries the value; `_generatedSetter` uses
`EntityShape<TEntity>.Current.SetIdBoxed` (fallback `MethodInfo.Invoke`) and the `System.Linq.Expressions` using is gone;
`RouteOf` and `GuardForeignInsert` refuse W6 before any other rule, generated keys included; a `DateTimeOffset` on an
Unknown column is refused `naive-timestamp-zone-required`.

## T3a-4 - Relational adapters

**Owns:**
- `src/Connectors/Data/Sqlite/**`, `src/Connectors/Data/DuckDb/**`, `src/Connectors/Data/MySql/**`,
  `src/Connectors/Data/SqlServer/**`, `src/Connectors/Data/Firebird/**`
- `src/Koan.Data.Relational.Npgsql/**`
- `tests/Suites/Data/Connector.Sqlite/**`, `tests/Suites/Data/Connector.DuckDb/**`, `tests/Suites/Data/Connector.Postgres/**`,
  `tests/Suites/Data/Connector.Cockroach/**`, `tests/Suites/Data/Connector.MySql/**`, `tests/Suites/Data/Connector.SqlServer/**`,
  `tests/Suites/Data/Connector.Firebird/**`
- `tests/Fixtures/AotRelational/**`

**Delivers:** 03b sections A (adapter sites), D8, D9, E, L and L.1; both capability tokens in each `*Features.Describe`;
`SqliteDialect`/`NpgsqlDialect.ForeignValues` as `static readonly` instances; the specs of 07 for these projects (container
specs compile and skip cleanly without Docker, following each suite's fixture pattern); the AOT fixture entity.

**Internal order:** SQLite; DuckDb; Npgsql (`DdlDialect` first); MySql; SqlServer; Firebird; the AOT fixture; the final
`git grep -n "Plan()"` audit.

**Exposes:** six `DescribeCatalog` executor overrides and six repository overrides. **Consumes:** T3a-1, T3a-3.

**Checklist:** `DescribeCatalog` uses the executor's own connection, unit and non-creating rules and never changes
`Describe`; SQLite's rowid rule (trap 5) and `WITHOUT ROWID` exclusion; Firebird only through `OpenAsync`; no new
`StoreFeatures` override.

## T3a-5 - Outward surfaces, consumers and documentation

**Owns:**
- `src/Koan.Web/**` (includes the `[FrameworkEntity]` mark on `src/Koan.Web/Authorization/AgentAction.cs`)
- `src/Koan.Web.OpenApi/**`, `src/Koan.Mcp/**`, `src/Koan.Mcp.Operations/**`, `src/Koan.Web.Admin/**`, `src/Koan.Data.Cutover/**`
- `tests/Suites/Web/Koan.Web.Extensions.Tests/**`, `tests/Suites/Web/Koan.Web.OpenApi.Tests/**`, `tests/Suites/Web/Koan.Web.Admin.Tests/**`,
  `tests/Suites/Mcp/Koan.Mcp.Verbs.Tests/**`, `tests/Suites/Mcp/Koan.Mcp.Operations.IntegrationTests/**`, `tests/Suites/Data/Cutover/**`
- `docs/recipes/adopt-and-migrate-legacy-databases.md` (new), `docs/capabilities/data/brownfield-columns.md` (new),
  `docs/capabilities/data/store-cutover.md`, `docs/capabilities/data/named-sources.md`, `docs/guides/data/default-route-cutover.md`,
  `docs/reference/capability-map.md`, `product/claims.json`, `docs/initiatives/koan-v2-1/PROGRESS.md`

**Delivers:**
- **Read-only projection** (03b section Q): `Filters/ReadOnlyStorageFilter.cs`, `Endpoints/EntityWriteSurface.cs`, the
  registration in `Extensions/ServiceCollectionExtensions.cs`, `Endpoints/EntityEndpointService.cs` (`Koan-Access`),
  `Client/KoanClientSurfaceBuilder.cs`; `Koan.Web.OpenApi/Initialization/OpenApiModule.cs`; `Koan.Mcp/Execution/McpStoragePolicy.cs`,
  `McpVerbVisibility.cs`, `EndpointToolExecutor.cs`, `McpErrorCodes.cs`, `Resources/EntityCatalogResourceProvider.cs`,
  `Resources/SelfResourceProvider.cs`; README/TECHNICAL of Koan.Web, Koan.Web.OpenApi and Koan.Mcp.
- **Investigation surfaces** ([05](05-investigation.md) sections 5-6) and **Cutover** ([06](06-cutover.md) section 2).
- **Recipe** `adopt-and-migrate-legacy-databases.md`: frontmatter copied from `docs/recipes/expire-and-evolve-records.md`
  (`type: RECIPE`, `recipe:`, `title:`, `domain: data`, `status: current`, `audience`, `framework_version: v2.0.0`, `validation`
  naming the verified files). Sections: bind an EF table (External source, `[Storage(Name, Layout = StorageLayout.Columns)]`,
  `[Column]`); make it read-only (`[Storage(ReadOnly = true)]`, the source key, the 405 and its projections); read
  `Customer.Schema.Investigate()`; cut over SQLite to SQLite (CoreOnly-proven) and to Mongo/Postgres (Docker-lane-proven) with
  acknowledgements and `ReadOnly=false` on the target. Limits stated plainly: string keys only for Cutover; SQL Server not a
  Cutover source; no Koan-created flat tables; DateTimeOffset-as-TEXT comparisons and naive timestamps refused; managed
  fields, TTL, lexical and analytics refused; `[Stored]` and the row converter arrive in T3b. Only shipped `Sylin.Koan.*`
  packages as ingredients; a dollar sign in prose is written `\$`.
- **Capability docs:** `brownfield-columns.md`; the `Layout` and `ReadOnly` source keys in `named-sources.md`; the Columns
  source row, acknowledgements and DuckDb as an eligible endpoint in `store-cutover.md` and `default-route-cutover.md`; one
  capability-map row "Bind an existing SQL table (no Json column)" ("Also needs": a relational adapter).
- **`product/claims.json`:** evidence entries for the CoreOnly specs; promote nothing; Docker-lane claims pending.
- **`PROGRESS.md`:** the T3a entry, the [R] reverts performed, and 07's certifies / does-not-certify text.

**Consumes:** T3a-1; T3a-2's `EntityStoragePolicies`, investigation entry points and accessor; T3a-3/T3a-4 behaviour by contract.

**Checklist:** the 405 filter is global and a resource filter; `Allow` is a constant; `Hides` runs before the STDIO
shortcut; `KoanStudioEndpoints.SchemaUrl` and the cutover additions are `init` with defaults; the two test projects that
gain an InMemory `ProjectReference` (`Koan.Web.OpenApi.Tests`, `Koan.Web.Admin.Tests`) reference
`src/Connectors/Data/InMemory/Koan.Data.Connector.InMemory.csproj`.

## T3a contract handoff

| From | To | Contract |
|---|---|---|
| T3a-1 | all | public types of 02 sections 2 and 4; every T3a constant |
| T3a-2 | T3a-3 | `EffectiveStoragePolicy.Resolve`; `TryExplicitColumnName`; read conversions; collection skip |
| T3a-2 | T3a-5 | `EntityStoragePolicies.For`; `Data<,>.StoragePolicy`; `EntitySchemaInvestigation`; `IDataEntityRootAccessor.Investigate` |
| T3a-3 | T3a-2 | the base implements `IStoreGeneratedIdentity` |
| T3a-3 | T3a-4 | protected base members; executor DIM; `RelationalForeignValueRules` |
| T3a-3 | T3a-5 | the `SchemaInvestigate` report shape and layout words |

---

# T3b

**Order:** T3b-1 alone; then T3b-2; T3b-3 may write specs after T3b-1 and goes green after T3b-2.

## T3b-1 - Contracts

**Owns:** `src/Koan.Data.Abstractions/**`

**Delivers:** [02](02-public-surface.md) section 3: `StoredAttribute` (with `[DynamicallyAccessedMembers(PublicParameterlessConstructor)]`
on `Codec`), `StoredEpoch`, `StoredEnumForm`, `StoredValueAttribute`, `EntityRowConverter<TEntity>`, `IRowConverterColumns`,
`RowConverterAttribute`, `RowConverterAttribute<TConverter>`, `StoredValueException`; the T3b constants of 04 section 1;
`SchemaBindingState.Converted = 7`; README/TECHNICAL.

**Checklist:** `RowConverterAttribute`'s constructor is `private protected`; both attribute types carry the same
`AttributeUsage`; `StoredValueException` truncates and escapes in its constructor and never interpolates `storedValue` into
its message (04 sections 2 and 8); it does not override `ToString()`.

## T3b-2 - Relational encodings and the row-transform seam

**Owns:**
- `src/Koan.Data.Relational/**`
- `tests/Suites/Data/Relational/**`
- `src/Koan.Data.Core/DataService.cs` and `src/Koan.Data.Core/Storage/StorageFacts.cs` (the converter fact only)

**Delivers:** 03a sections 8 and 9 (new `Mapping/RelationalStoredCodecs.cs`; the `bool-integer`/`enum-integer` upgrade to
`StoredValueDecodeException`); 03b sections M and N (new `Mapping/RelationalRowTransform.cs`, `Mapping/IRelationalRowWriter.cs`;
edits to `RelationalEntityPlan.cs`, `Mapping/RelationalCommandPlanner.cs`, `RelationalPlanGuard.cs`, `Linq/SqlFilterTranslator.cs`
via `RefuseField`, `Execution/RelationalRepositoryBase.Queries.cs` and `.Aggregates.cs`); the report additions of 05 section 3;
the B22/B24 correction suffixes; the converter fact; TECHNICAL.md; the Relational.Tests specs of 07 T3b.

**Exposes:** the seam; the encoding table. **Consumes:** T3b-1; T3a in full.

**Checklist:** the guard overload is internal and skips only the transform's ids; `Roots` is extended before `Select` is
first built; claimed properties never reach `Mapping.Use`; no reflection beyond `GetCustomAttribute`, `Enum.*` and the
custom codec's parameterless constructor; the 03b N wrap passes a fresh `MappingValueException` with no inner chain;
`StoredValueDecodeException`'s message is a constant; `stored-zone` accepts Timestamp and Unknown columns.

## T3b-3 - Adapter proofs and documentation

**Owns:**
- `tests/Suites/Data/Connector.Sqlite/**`, `tests/Suites/Data/Connector.DuckDb/**`, `tests/Suites/Data/Connector.Postgres/**`,
  `tests/Suites/Data/Connector.SqlServer/**`
- `tests/Suites/Web/AdapterSurface/Koan.Web.AdapterSurface.Sqlite.Tests/**`, `tests/Suites/Mcp/Koan.Mcp.Verbs.Tests/**`
  (the two redaction specs only)
- `docs/recipes/adopt-and-migrate-legacy-databases.md`, `docs/capabilities/data/brownfield-columns.md`, `product/claims.json`,
  `docs/initiatives/koan-v2-1/PROGRESS.md`

**Delivers:** the SQLite, DuckDb and container-lane specs of 07 T3b, including `StoredValueRedactionHttpSpec` and
`StoredValueRedactionMcpSpec` (no Koan.Web or Koan.Mcp production change: the redaction is the message rule); the recipe and capability-page sections for declared
encodings, decode errors and fallbacks, and the row converter; evidence entries; the T3b PROGRESS entry.

**Consumes:** T3b-1, T3b-2. No production file: a driver fact that needs an adapter edit is reported to the orchestrator.

## T3b contract handoff

| From | To | Contract |
|---|---|---|
| T3b-1 | T3b-2, T3b-3 | the public types of 02 section 3 and the T3b constants |
| T3b-2 | T3b-3 | the encoding table (03a section 8), F6, `StoredValueException` text (row key and column; value only in `StoredValue`), the converter seam |
