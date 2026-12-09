---
type: ENGINEERING
domain: data
title: "Adapter standards"
audience: [maintainers, framework-authors, ai-agents]
status: current
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: reviewed
  scope: every contract named here was checked with git grep against src on 2026-12-09, after adapter convergence phases 0 to 5 were implemented; the whole-tree proof of the last cards is owed to the C2 certification pass
---

# Adapter standards

What every adapter in a family must do, and the owner it must do it through. An adapter that needs a rule or
an algorithm a sibling also needs does not write it; it calls the owner. An adapter holds only what its store
alone can say: how the store spells a thing, how it fails, and what it can do.

These standards implement [ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md) and
[ARCH-0152](../decisions/ARCH-0152-data-kernel-one-binding-and-pillar-facets.md). Each layer of an adapter's
chain publishes tools the adapter uses and specs it passes. A capability is an implemented interface with its own
members, never a boolean flag or a token bag. When a store lacks a capability, a framework mechanism or contributor
supplies it when possible, or the framework warns once per route and proceeds; it fails fast only when the caller or
declaration marks the capability `Required` (such as `[Index(Required = true)]` or an explicit transaction demand).

The nine adapter kinds and where each is built:

| Kind | Contract an adapter implements | Conformance class |
|---|---|---|
| Relational | `IDataStoreFactory` over `RelationalStore<TEntity, TKey>`; `IRelationalDialect`, `IRelationalDdl` | `RelationalConformance<TFixture>` |
| Document | `IDataStoreFactory`, `IDataStore<TEntity, TKey>`, an `IFilterSpelling<TNode>` | `DataAdapterConformance<TFixture>` |
| Key-value | `IDataStoreFactory`, `IDataStore<TEntity, TKey>` | `DataAdapterConformance<TFixture>` |
| Vector | `IVectorStoreFactory`, `IVectorStore<TKey>`, `IVectorSpaceShape`, optional `IFilteredNearest<TNode>` | `VectorConformance<TFactory>` |
| AI | `IAiProvider` with its `AiProfile` and the capability interfaces it serves (`IChat`, `IEmbed`, ...) | `AiConformance` |
| Storage | `IBlobStore`, optional `IRangedRead` | `StorageProviderConformance` |
| Cache | `ICacheStore`, optional `ITagIndex` and `IExpirySweep` | `CacheAdapterConformanceSpecs` |
| Messaging | `ICommunicationAdapter` with its `CommunicationProfile` | `CommunicationAdapterConformance` |
| Auth | an `AuthProviderDefinition` (data over the ASP.NET handlers); not an adapter family with a backend | `ProviderConformance` |

Every conformance class derives `AdapterConformance` (`src/Koan.Testing/AdapterConformance.cs`), so each adapter test
project derives one class and runs its chain's mandate and capability specs together. Record history is in the
[convergence ledger](../initiatives/adapter-convergence/LEDGER.md); the audit that started it, with every row's
status checked against the code, is in the
[findings](../initiatives/adapter-convergence/FINDINGS.md).

## Every adapter (Core layer)

| Standard | Owner | Proof |
|---|---|---|
| No Koan-owned member carries the `Async` suffix. | `AsyncSuffixConformanceSpec` | enforced |
| Environment posture is a named decision (`KoanMagic` to `KoanEnv.Gate`), never a raw environment read. | `KoanEnv.Gate`; `EnvironmentGateConformanceSpec` | enforced |
| A source is one `AdapterNode` of the host's `AdapterGraph`. The graph runs five tiers in order: compose, reach, validate, provision, verify. Automatic creation passes through `ProvisioningGate` and the source's consent. | `AdapterNode`, `AdapterGraph`, `ProvisioningGate` (`src/Koan.Core/Nodes`) | `AdapterConformance` |
| A route is `auto`, an explicit endpoint, or an explicit intent such as `zen-garden://weaviate`. `AdapterGraph.Reach` resolves `auto` and an intent through discovery; an unresolved intent makes the node `Misconfigured` and never reaches the adapter's probe. A factory never parses an intent itself. | `AdapterGraph.Reach`, `ServiceIntent` (`src/Koan.Core/Orchestration`) | `ServiceIntentReachSpec` |
| Discovery, reach and health share one non-throwing probe returning `ProbeResult`. | `IAdapterProbe` | `AdapterConformance.ProbeContract` |
| Per-route clients, catalogs and variants live in a bounded single-flight memo with lease disposal. | `BoundedMemo<TKey, TValue>` | `BoundedMemoSpec` |
| Failure is classified by native code, never by message text: the adapter declares a `FailureMap` of native codes to `FailureMeaning` (an `AdapterFailureKind`, plus the family kind where one exists); the framework raises `AdapterFailureException`. Where a store gives no code, the adapter asks a question before it acts (for example `FT._LIST` before `FT.CREATE` in RedisVector) rather than reading a message. | `FailureMap` (`src/Koan.Core/Failures`) | `Message.Contains` finds nothing in connector source |
| Credentials resolve into `Secret` (fixed-time equality, redacted `ToString()`) through `CredentialResolver`; secrets never appear in logs, facts or exceptions. | `Secret`, `CredentialResolver` (`src/Koan.Core/Security`) | `AdapterConformance.SecretRedaction` |
| HTTP adapters send through `AdapterHttp` with an `HttpProfile` and an explicit `RetryScope`: `Safe` is for a call that repeats harmlessly (a read, a search, an id-keyed upsert), `Never` is for any other write and is the default for every verb but `GET` and `HEAD`. | `AdapterHttp` (`src/Koan.Core/Http`) | `NodeHttpSpec` |
| Time comes from `TimeProvider`; background work is an `AdapterWorker`. | `AdapterWorker` (`src/Koan.Core/Nodes`) | `AdapterConformance.HostClock` |
| Every adapter test project derives its chain's one conformance class. A failing mandate or capability spec is a defect in the adapter, never a reason to skip or weaken the kit. | `AdapterConformance` | meta-suite in `Koan.Testing.Tests` |

## Data adapters (relational, document, key-value)

| Standard | Owner |
|---|---|
| Type metadata, member tables, declarations, indexes and traits compile once into `EntityDescriptor` and the host's catalog; an operation never reflects per call. | `EntityDescriptor` (`src/Koan.Data.Core/Model`) |
| A store implements the five primitives on `IDataStore<TEntity, TKey>`: `Read`, `Write`, `Remove`, `Scan`, `Clear`. Everything else (operations, batching, streaming, scope, revision retry) runs once in `PrimitivePath`, decorated once by `CachedPath`. A factory implements `IDataStoreFactory`: a `StoreProfile` and `Create<TEntity, TKey>(services, IDataStoreBinding)`. | `IDataStore`, `IDataStoreFactory` (`src/Koan.Data.Abstractions/Stores`), `PrimitivePath` |
| `StoreProfile` declares the facts about the store that the framework cannot discover: largest key (`MaxKeyBytes`, at least 72), whether one writer owns the file (`SingleWriterProcess`), memory residency, the `FailureMap`, `MaxParameters`, request and metadata size limits, `ColumnsLayout`, `SchemaInvestigation`. | `StoreProfile` |
| Capabilities bind once per store path as `DataCapabilities` from the interfaces the store implements: `IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IStoreQuery`, `IBoundedStoreQuery`, `IFastCount`, `IFastClear`, `INativeExpiry`, `IPartialWrite`, `IRevisionedWrite`, `IConditionalRemove`, `IConditionalReplace`, `IInsertOnly`, `IAtomicBatch`, `IIndexStore`, `ILexicalStore`. A limit is a member of the interface, never a flag. | `DataCapabilities`, `PrimitivePath` |
| A store that answers a windowed query declares the window per order: `IStoreQuery.Window` is a `WindowSupport`. `Judges(order)` covers the order, the seek and the take together, with no partial sort. Null placement is declared once, `WindowSupport.Nulls` (`Low`, `High` or `Undeclared`); `Undeclared` means Koan judges any order whose seek can meet a null. A store that does not judge an order returns `WindowSupport.None` for it and Koan applies the window. | `WindowSupport` (`src/Koan.Data.Abstractions/Sorting`) |
| Every Entity read (List, Page, Keyset, Top, Count, Stream) runs through one read executor over one read plan. A store neither plans a read nor pages one itself; it answers the query it is sent and reports the window it applied, and the executor validates the receipt. | `ReadExecutor`, `ReadPlan` (`src/Koan.Data.Core/Pipeline/Reads`) |
| Filter pushdown splits once through `FilterWalker`, which folds empty groups, splits `In` and `Nin` over `null`, and hands typed operands to the store's `IFilterSpelling<TNode>`. A store's filter language is its spelling; it owns no walk. | `FilterWalker` (`src/Koan.Data.Core/Filtering`), `IFilterSpelling<TNode>` |
| Container, index and field names are issued by the framework under the node's `NameGrammar`; an adapter receives them as values and never builds one. | `StorageNameGenerator`, `NameGrammar` |
| A stored document (a body, its revision and its managed fields) is written through one writer. | `StoredDocumentWriter` (`src/Koan.Data.Core/Stores`) |
| A store whose factory is HTTP-routed declares an `HttpSourceDeclaration` and takes its route, credential, source node, probe and client from `HttpSource` (`src/Koan.Data.Core/HttpSource.cs`). The factory keeps its identity, aliases, naming, profiles and numeric limits. A native probe or sign-in (Milvus's coded probe, CouchDB's `_up`) stays the factory's own. | `HttpSource`, `HttpSourceProbe` |
| Provider options derive from `AdapterOptionsConfigurator<TOptions>` (`src/Koan.Data.Core/Adapters/Configuration`); `auto` handling is the node graph's. | `AdapterOptionsConfigurator<TOptions>` |

### Relational

| Standard | Owner |
|---|---|
| One dialect contract. A provider implements `IRelationalDialect` plus the capability interfaces it can serve (`IRelationalHoldLock`, `IRelationalSavepoints`, `IRelationalFullText`, `IRelationalFastCount`, `IRelationalFastClear`, `IRelationalDatabaseCreation`, `IRelationalMutationOutcome`, `IRelationalJsonPaths`, `IRelationalSetParameter`). It declares an `UpsertShape`, the locking read, quoting and the type map. | `IRelationalDialect` (`src/Koan.Data.Relational.Abstractions`) |
| SQL for queries and guards compiles through `FilterWalker` and `SqlFilterSpelling` with parameterised values and qualified columns. No rewrite over finished SQL. A literal is spelled by `SqlLiteral`, an identifier by the dialect's `Quote`. | `SqlFilterSpelling`, `SqlLiteral` (`src/Koan.Data.Relational`) |
| Schema inspection has one depth: `IRelationalDdl.Describe` returns presence, `RelationalColumnFamily`, nullability and key membership, and `RelationalSchemaOrchestrator` compares it. Index names come from the variant's plan; drift is a stamp in `RelationalStampStore`. | `IRelationalDdl`, `RelationalSchemaOrchestrator` |
| One store class, `RelationalStore<TEntity, TKey>`, and one read-only session; a provider never reimplements either. A source inspector derives `RelationalInspector`. PostgreSQL and CockroachDB share `Koan.Data.Relational.Npgsql`. | `RelationalStore`, `RelationalInspector` |

### Document and key-value

| Standard | Owner |
|---|---|
| A document store spells filters in its own language through an `IFilterSpelling<TNode>` (`CouchDbMangoSpelling`, `CouchbaseN1qlSpelling`, `MongoBsonSpelling`). A dictionary key is addressed verbatim and escaped by the spelling. Scalars encode through `ComparableScalarEncoding`, and the JSON options come from `EntityJsonSerialization.CreateOptions`. | `Koan.Data.Core`, `Koan.Data.Abstractions` |
| Per-route clients are a `BoundedMemo`; MongoDB shares one client pool (`IMongoClientProvider`) across the data adapter and MongoAtlasVector. | `Koan.Mongo`, `BoundedMemo` |
| A key-value store (`InMemory`, `Json`, `Redis`, `DynamoDb`) implements the five primitives and the bulk and expiry capabilities it has. It has no query engine: `PrimitivePath` filters and orders through the one read executor. | `PrimitivePath` |

## Vector adapters

| Standard | Owner |
|---|---|
| A factory implements `IVectorStoreFactory`: a `StoreProfile`, a `VectorProfile` (metrics, `MaxDimensions`, `MaxBatchPoints`, `MaxSearchCandidates`, `IdForm`, `IndexedValueForm`, `BatchAtomic`, `Accuracy`, `ReportsWriteOutcomes`) and `CreateStore<TEntity, TKey>(services, binding, VectorSpacePlan)`. | `IVectorStoreFactory`, `VectorProfile` (`src/Koan.Data.Vector.Abstractions/Stores`) |
| A store implements `IVectorStore<TKey>` (`Write`, `Read`, `Remove`, `Nearest`, `Clear`, `ToCanonical`) and `IVectorSpaceShape`. Metadata filters are `IFilteredNearest<TNode>` over `FilterWalker`; a store that cannot push a filter down is widened and the residual applied by the coordinator. Similarity scores are canonical through `ToCanonical`. A store whose writes are not visible at once declares an `IVisibilityBarrier`. | `VectorPipeline`, `VectorFilterCoordinator` (`src/Koan.Data.Vector`) |
| Storage identities, batching, embedding checks, reserved metadata keys and the search orchestration are tools in `Koan.Data.Vector`: `VectorStorageIds`, `VectorBatching`, `VectorEmbeddings`, `VectorCanonicalValues`, `VectorSearchOrchestrator`, `VectorVisibilityPoll`. | `src/Koan.Data.Vector/Tools` |
| An HTTP-routed vector store takes its route and client from `HttpSource`; Elasticsearch and OpenSearch share `Koan.Data.Vector.SearchEngine`. | `HttpSource` |

## AI adapters

| Standard | Owner |
|---|---|
| A provider implements `IAiProvider` and one interface per verb it serves (`IChat`, `IChatStream`, `IEmbed`, `IImagine`, `ITranscribe`, ...), declares an `AiProfile` (transport, priority, gate, routes, concurrency, usage shape, node profile, default limits and models), and is election-eligible only through activation. | `IAiProvider`, `AiProfile` (`src/Koan.AI/Contracts`) |
| OpenAI-compatible HTTP providers share one wire; CLI providers share process hosting, sandboxing and one gate. | `OpenAiWireAdapterBase`, `CliAdapterBase` with a `CliProfile` |
| Streams are read and assembled once. Finish reasons map through a declared `FinishMap`; a truncated typed answer is a failure, not a result. | `AiStreamReader`, `AiStreamAssembler`, `FinishMap` |
| Hosted HTTP clients build through `AdapterHttp`; failures classify through `AiFailure`; model catalogs are `AiModelCatalog`; attachments resolve in `AiMedia`. | `src/Koan.AI` |

## Storage, cache, messaging and auth adapters

| Kind | Standard | Owner |
|---|---|---|
| Storage | A provider implements `IBlobStore` (`Write`, `OpenRead`, `Head`, `Delete`) and, where it can, `IRangedRead`, `IListOperations`, `IPresignOperations`, `IServerSideCopy`, `IContentHashes`, `IContainerProvisioning`. Keys and containers are the `ObjectKey` and `ContainerName` values, lower case on every store; a not-found and a range mean the same on every store; transfer is `BlobStreams`. The provider declares its `StorageNames` and `StorageFailures`. | `src/Koan.Storage` |
| Cache | A store implements `ICacheStore` (`Read`, `Write`, `Expire`, `Remove`) with a `CacheStorePlacement` (`Local` or `Remote`) and a `FailureMap`; tags are `ITagIndex`, expiry sweeping is `IExpirySweep`. Record codec, expiry arithmetic and namespace are the cache layer's. | `src/Koan.Cache.Abstractions/Stores` |
| Messaging | An adapter implements `ICommunicationAdapter` (`Open`, `Bind`, `Publish`, `Settle`, `Close`) with a `CommunicationProfile` (lanes, delivery assurance, ingress trust, `MaxPayloadBytes`, `FailureMap`, name grammar). The framework owns lanes, settlement policy, the payload limit, redelivery, `BoundedInbox` and envelope signing. | `src/Koan.Communication` |
| Auth | A provider is data: an `AuthProviderDefinition` over the ASP.NET OIDC or OAuth handler, with at most one extension point. Secrets are `Secret`, PKCE is `Pkce`, and the node `auth:{id}` is not a required node. | `src/Koan.Web.Auth` |

## Adding or changing an adapter

1. Find the sibling adapters and the layer owner before writing anything. Reuse `AdapterNode`, `BoundedMemo`, `FailureMap`, `AdapterHttp`, `HttpSource`, `FilterWalker` and `EntityDescriptor` rather than writing a local copy.
2. Express optional behavior as an implemented capability interface with its own members and limits, never as a `Supports*` flag or token bag.
3. Derive the deepest family conformance class once in the adapter's test project. A failing spec is a defect in the adapter.
4. Follow [adding a connector](adding-a-connector.md) for package placement and the standing gates.
