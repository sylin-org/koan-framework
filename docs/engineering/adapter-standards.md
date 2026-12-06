---
type: ENGINEERING
domain: data
title: "Adapter standards"
audience: [maintainers, framework-authors, ai-agents]
status: current
last_updated: 2026-12-05
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-05
  status: reviewed
  scope: reflects ARCH-0151 through Core (C1-C8), Data root (D1-D9), Key-Value (KV1-KV3b), and Relational RL0-RL3; Relational RL4-RL15, Document (X1-X4), Vector (V1-V16), and Phase 4 families remain in progress with LegacyPath bridging unported record stores
---

# Adapter standards

What every adapter in a family must do, and the owner it must do it through. An adapter that needs a rule or
an algorithm a sibling also needs does not write it; it calls the owner.

These standards implement [ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md): each
layer in an adapter's chain publishes tools the adapter uses and specs it passes, and a capability is an
implemented interface rather than a boolean flag or token bag. When a store lacks a capability, a framework
mechanism or contributor supplies it when possible, or the framework warns once per route and proceeds; it
fails fast only when the caller or declaration marks the capability `Required` (such as
`[Index(Required = true)]` or an explicit transaction demand).

Track phase-by-phase convergence progress in the
[convergence ledger](../initiatives/adapter-convergence/LEDGER.md) and the original audit in the
[adapter convergence findings](../initiatives/adapter-convergence/FINDINGS.md).

## Convergence status

| Layer / Family | State | Bridge / Remaining work |
|---|---|---|
| **Core** (`C1`–`C8`) | **Landed** | `AdapterNode`, `AdapterGraph`, `ProvisioningGate`, `BoundedMemo`, `FailureMap`, `Secret`, `AdapterHttp`, `IAdapterProbe`, and `AdapterConformance` are live. |
| **Data root** (`D1`–`D9`) | **Landed** | `EntityDescriptor`, `IDataStore<TEntity, TKey>`, `PrimitivePath`, `CachedPath`, `FilterWalker`, `DataCapabilities`, and `DataAdapterConformance<TFixture>` are live. `LegacyPath` bridges unported record stores. |
| **Key-Value** (`KV1`–`KV3b`) | **Landed** | InMemory, Json, Redis, and DynamoDB run on `IDataStore<TEntity, TKey>`, `PrimitivePath`, and `AdapterNode` (27/27 conformance specs green). |
| **Relational** (`RL0`–`RL15`) | **Phase 3 in progress (`RL0`–`RL3` landed)** | `RelationalConformance<TFixture>`, `IRelationalDialect`, `SqlFilterSpelling`, and `IRelationalDdl.Describe` are live; `RL4`–`RL15` complete index-stamp drift, `RelationalStore`, provider ports, and `LegacyPath` removal. |
| **Document** (`X1`–`X4`) | **Phase 3 pending** | CouchDB, Couchbase, `Koan.Mongo`, and Mongo store ports (`X1`–`X4`) move onto `IDataStore<TEntity, TKey>` and `AdapterNode`; currently bridged via `LegacyPath`. |
| **Vector** (`V1`–`V16`) | **Phase 3 pending** | `VectorConformance`, `IVectorStore<TKey>`, `IFilteredNearest<TNode>` over `FilterWalker`, canonical similarity, and the 11 store ports (`V1`–`V16`). |
| **AI, Storage, Cache, Messaging, Auth** | **Phase 4 pending** | AI already shares `OpenAiWireAdapterBase`, `CliAdapterBase`, and `AiFailure` over `AdapterHttp`; Phase 4 completes node/conformance adoption and retires `IDescribesCapabilities`. |

## Every adapter (Core layer)

| Standard | Owner | State |
|---|---|---|
| No Koan-owned member carries the `Async` suffix. | `AsyncSuffixConformanceSpec` | Enforced |
| Environment posture is a named decision, never a raw environment read. | `KoanEnv.Gate`; `EnvironmentGateConformanceSpec` | Enforced |
| Every source participates in the host's `AdapterGraph` (`AdapterNode`) 5-tier lifecycle (`Compose`, `Reach`, `Validate`, `Provision`, `Verify`); automatic creation passes through `ProvisioningGate`. | `AdapterNode` (`src/Koan.Core/Nodes/AdapterNode.cs`), `AdapterGraph` (`src/Koan.Core/Nodes/AdapterGraph.cs`), `ProvisioningGate` (`src/Koan.Core/Nodes/ProvisioningGate.cs`) | Enforced on ported nodes (`ProbeContract`, `HostClock`); Phase 3/4 for remaining families |
| Discovery, reach, and health share one non-throwing probe returning `ProbeResult`. | `IAdapterProbe` (`src/Koan.Core/Routes/IAdapterProbe.cs`) | Enforced via `AdapterConformance.ProbeContract` (`src/Koan.Testing/AdapterConformance.cs`) |
| Per-route client holders, catalogs, and variants use bounded single-flight caching with lease disposal. | `BoundedMemo<TKey, TValue>` (`src/Koan.Core/Concurrency/BoundedMemo.cs`) | Enforced in Core and ported adapters; Phase 3/4 for remaining client caches |
| Failures classify from native codes via `FailureMap` into `AdapterFailureKind` and `AdapterFailureException`; adapters never classify by message text. | `FailureMap` (`src/Koan.Core/Failures/FailureMap.cs`) | Enforced on Key-Value and hosted AI; Phase 3/4 elsewhere |
| Credentials resolve into `Secret` (fixed-time equality, redacted `ToString()`/`[secret]`) and captures pass through `Redactor`; secrets never appear in logs, facts, or exceptions. | `Secret` (`src/Koan.Core/Security/Secret.cs`) | Enforced via `AdapterConformance.SecretRedaction` |
| HTTP adapters use `AdapterHttp` with `HttpProfile` and explicit `RetryScope` (`Safe` vs `Never`); writes are never retried on transport or gateway errors. | `AdapterHttp` (`src/Koan.Core/Http/AdapterHttp.cs`) | Enforced on hosted AI; Phase 3/4 for Vector/Document/Storage/Auth |
| Every adapter test suite derives its chain's conformance class once rather than opting into individual specs. | `AdapterConformance` (`src/Koan.Testing/AdapterConformance.cs`) | Enforced on Data record stores; Phase 3/4 elsewhere |

## Data root (record stores)

| Standard | Owner | State |
|---|---|---|
| Type metadata, member tables, declarations (`IEntityDeclaration`), indexes, and traits compile once into `EntityDescriptor` and host `EntityCatalog`; operations never reflect per call. | `EntityDescriptor` (`src/Koan.Data.Core/Model/EntityDescriptor.cs`) | Enforced |
| Record stores implement the five primitives (`Read`, `Write`, `Remove`, `Scan`, `Clear`) on `IDataStore<TEntity, TKey>` with `StoreProfile`; operations, batching, streaming, scope, and revision retries execute once in `PrimitivePath`, decorated once by `CachedPath`. | `IDataStore<TEntity, TKey>` (`src/Koan.Data.Abstractions/Stores/IDataStore.cs`), `PrimitivePath` (`src/Koan.Data.Core/Stores/PrimitivePath.cs`), `CachedPath` (`IStorePathDecorator`) | Enforced on InMemory, Json, Redis, DynamoDB (`KV1`–`KV3b`); `LegacyPath` (`src/Koan.Data.Core/Stores/LegacyPath.cs`) bridges unported stores during Phase 3 |
| Capabilities bind once per store path as `DataCapabilities` from implemented interfaces (`IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IQueryRepository`, `IFastCount`, `IFastClear`, `INativeExpiry`, `IPartialWrite`, `IRevisionedWrite`, `IAtomicBatch`, `IIndexStore`, etc.); `DataCaps` is retired. | `DataCapabilities`, `PrimitivePath` | Enforced (`CapabilityFallbackParitySpec` and `DataAdapterConformance<TFixture>`) |
| Filter pushdown splits once through `FilterWalker`, folding empty groups, splitting `In`/`Nin` over `null`, and handing typed operands to `IFilterSpelling<TNode>`. | `FilterWalker` (`src/Koan.Data.Core/Filtering/FilterWalker.cs`) | Enforced (`DataToolsSpec`, Relational `SqlFilterSpelling`); Document (`X1`–`X4`) and Vector (`V6`) completing Phase 3 |
| Container, index, and field names (`ContainerName`, `IndexName`, `FieldName`) and long-key hashes are issued by the framework under the node's grammar. | `StorageNameGenerator`, `SourceBinding`, `StorageVariants` | Enforced on Data record plane (`NameLimitsSpec`); Relational/Mongo index names complete in `RL4`/`X4` |
| Every record store test project derives `DataAdapterConformance<TFixture>` (27 specs, zero skips for missing capabilities). | `DataAdapterConformance<TFixture>` (`tests/Suites/Data/AdapterSurface/Koan.Data.AdapterSurface.TestKit/DataAdapterConformance.cs`) | Enforced across all 14 record stores |

## Relational adapters

| Standard | Owner | State |
|---|---|---|
| One dialect contract (`IRelationalDialect`) replaces `ILinqSqlDialect`, `IRelationalMappingDialect`, `IRelationalRepositoryDialect`, and `IRelationalStoreFeatures`; capabilities bind from relational interfaces (`IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalSetParameter`, `IRelationalJsonPaths`, `IRelationalFullText`, `IRelationalFastCount`, `IRelationalFastClear`, `IRelationalDatabaseCreation`, `IRelationalMutationOutcome`). | `IRelationalDialect` (`src/Koan.Data.Relational.Abstractions/IRelationalDialect.cs`) | Enforced (`RL1`) |
| Relational query and conditional predicates compile through `FilterWalker` + `SqlFilterSpelling` with parameterized values and qualified columns (no post-build `Replace("koan_row.", ...)` rewrites). | `SqlFilterSpelling` (`src/Koan.Data.Relational/Linq/SqlFilterSpelling.cs`) | Enforced (`RL2`) |
| Schema inspection uses one depth (`IRelationalDdl.Describe` returning presence, `RelationalColumnFamily`, nullability, and key membership) evaluated by `RelationalSchemaOrchestrator`. | `IRelationalDdl` (`src/Koan.Data.Relational.Abstractions/Orchestration/IRelationalDdl.cs`), `RelationalSchemaOrchestrator` | Enforced (`RL3`, `SchemaValidation` green on all 7 relational stores) |
| Every relational test project derives `RelationalConformance<TFixture>`. | `RelationalConformance<TFixture>` (`tests/Suites/Data/Relational/Koan.Data.Relational.TestKit/RelationalConformance.cs`) | Enforced (`RL0`) |
| Index naming and drift via stamp table, `SqlLiteral` unification, statement compiler, `RelationalStore` over `IDataStore<TEntity, TKey>`, and removal of `RelationalRepositoryBase` / `LegacyPath`. | `Koan.Data.Relational`, Npgsql sub-layer, and the 7 providers | Completing in `RL4`–`RL15` |

## Document and vector adapters (Phase 3 completing)

| Standard | Owner | State |
|---|---|---|
| Document stores (`CouchDB`, `Couchbase`, `Mongo`) port onto `IDataStore<TEntity, TKey>`, `FilterWalker` + `IFilterSpelling<TNode>`, `StoredDocumentWriter`, `IRevisionedWrite`, `AdapterNode`, and `ProvisioningGate`, publishing the shared `Koan.Mongo` client per route. | `Koan.Data.Core` data tools + `Koan.Mongo` | Completing in `X1`–`X4` (`LegacyPath` bridges until each card lands) |
| Vector stores (`11` adapters) derive `VectorConformance`, port onto `IVectorStore<TKey>`, `IVectorSpaceShape`, `FilterWalker` + `IFilteredNearest<TNode>`, canonical similarity (`ToCanonical`), and `AdapterHttp` / sibling driver tools. | `Koan.Data.Vector` + `VectorConformance` | Completing in `V1`–`V16` |

## AI, storage, cache, messaging, and auth adapters (Phase 4)

| Standard | Owner | State |
|---|---|---|
| OpenAI-compatible HTTP providers share one wire and dialect profile (`OpenAiWireDialect`); CLI providers share process hosting, sandboxing, and `AdapterFailureException` mapping without bypassing concurrency gates. | `OpenAiWireAdapterBase` (`src/Koan.AI/Adapters/OpenAiWire/OpenAiWireAdapterBase.cs`), `CliAdapterBase` (`src/Koan.AI/Cli/CliAdapterBase.cs`) | Enforced on OpenAI wire (`OpenAiWireAdapterBase`) and CLI base (`CliAdapterBase`); full AI layer tools (`AiStreamReader`, `AiStreamAssembler`, `AiModelCatalog`, `AiFailure`) complete in Phase 4 |
| Hosted AI HTTP clients build through `AdapterHttp` via `AiFailure.Profile`, mapping native error codes and stream error events without logging upstream bodies or credentials. | `AiFailure`, `AdapterHttp` | Enforced for Anthropic, Gemini, OpenAI, and GLM; remaining AI adapters complete in Phase 4 |
| Storage key normalization/containment, cache codecs/sweeps, messaging lanes/settlement, and auth constant-time checks (`Secret`) / `AdapterHttp` adoption complete with `IDescribesCapabilities` retirement. | Owning family pillars + `Koan.Core` | Completing in Phase 4 |

## Adding or changing an adapter

1. Find the sibling adapters and the layer owner before writing anything; reuse `AdapterNode`, `BoundedMemo`, `FailureMap`, `AdapterHttp`, `FilterWalker`, and `EntityDescriptor` instead of writing a local copy.
2. Express optional behavior as an implemented capability interface with its own member and limits, never as a `Supports*` flag or token bag.
3. Derive the deepest family conformance class (`AdapterConformance`, `DataAdapterConformance<TFixture>`, or `RelationalConformance<TFixture>`) once in the adapter's test project; a failing mandate or capability spec is a defect in the adapter, never a reason to skip or weaken the kit.
