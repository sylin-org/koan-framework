---
type: ENGINEERING
domain: framework
title: "Adding a connector"
audience: [maintainers, contributors]
status: current
last_updated: 2026-12-09
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-09
  status: reviewed
  scope: rewritten onto the converged adapter contracts; every type named was checked with git grep against src on 2026-12-09; the build and test commands were not run in this pass
---

# Adding a connector

Wire a new external system (database, vector store, message broker, AI provider, storage backend, cache) into the Koan framework. The result is a NuGet-publishable adapter package that consumers enable by reference alone.

> Companion records:
> - [Adapter standards](adapter-standards.md): what every adapter must do and the owner it does it through. Read it first.
> - [ARCH-0151](../decisions/ARCH-0151-adapter-layers-publish-tools-and-specs.md) and [ARCH-0152](../decisions/ARCH-0152-data-kernel-one-binding-and-pillar-facets.md): the layer design.
> - ARCH-0049 (`[KoanService]` service metadata) and ARCH-0079 (integration tests as canon).
> - [ARCH-0124](../decisions/ARCH-0124-single-package-release-train.md): the release train.
> - [versioning.md](versioning.md) and [nuget-publishing.md](nuget-publishing.md): what version your connector ships at and how it reaches nuget.org.

---

## When to use this

You want to add a connector to a pillar that already exists (Data, Data.Vector, Cache, Communication, Storage, AI). The pillar defines the contract; you are filling it in for one provider.

**Out of scope:** a new *pillar* (a new abstraction layer with adapters of its own). Start with the [product proposal test](../architecture/product-constitution.md#proposal-decision-test): define the contract, functional and provider split, the activation boundary, facts, health, corrective failure and evidence before proposing an API.

**Prerequisites:** PowerShell 7+, the .NET 10 SDK, Docker for integration tests, and a working manual session with the external system.

---

## Mental model

An adapter is thin. The framework layers above it own the algorithms; the adapter says only what its store alone can say. A connector is these pieces:

1. **A factory** for its kind, decorated with `[KoanService]` (runtime discovery and facts describe the external dependency once) and `[ProviderPriority]` (tie-break among candidates the pillar already admitted). The factory declares a profile and builds the store.
2. **A store** that does the I/O. The framework runs operations, batching, scope, paging and filtering around it.
3. **A source node**: the route (`auto`, an endpoint or an intent), the probe that reaches it, the credential and the provisioning consent. HTTP-routed data factories take all of it from `HttpSource`.
4. **Options and a configurator** deriving `AdapterOptionsConfigurator<TOptions>`.
5. **One domain-named `KoanModule`**, discovered at build time and activated by `AddKoan()`.
6. **A failure map**: native error codes to meanings, never message text.
7. **Tests**: one conformance class for the chain, run on a real store (ARCH-0079).

| Kind | Factory and store contract | What the framework supplies |
|---|---|---|
| Relational (7 stores) | `IDataStoreFactory` (the provider class) + `IRelationalDialect` + `IRelationalDdl`; the store is `RelationalStore<TEntity, TKey>` | SQL plans, filters (`SqlFilterSpelling`), schema orchestration, sessions, the read executor |
| Document (CouchDB, Couchbase, MongoDB) | `IDataStoreFactory` + `IDataStore<TEntity, TKey>` + an `IFilterSpelling<TNode>` | `FilterWalker`, `StoredDocumentWriter`, `PrimitivePath` |
| Key-value (InMemory, Json, Redis, DynamoDB) | `IDataStoreFactory` + `IDataStore<TEntity, TKey>` | `PrimitivePath` filters and orders through the one read executor |
| Vector (11 stores) | `IVectorStoreFactory` + `IVectorStore<TKey>` + `IVectorSpaceShape` (+ `IFilteredNearest<TNode>`) | `VectorPipeline`, similarity, filter widening, storage ids |
| AI | `IAiProvider` + capability interfaces + `AiProfile` | election, usage, streams, failure |
| Storage | `IBlobStore` (+ `IRangedRead` and others) | keys, ranges, stream transfer |
| Cache | `ICacheStore` (+ `ITagIndex`, `IExpirySweep`) | codec, expiry, tags |
| Messaging | `ICommunicationAdapter` + `CommunicationProfile` | lanes, settlement, signing, inbox |
| Auth | `AuthProviderDefinition` | scheme seeding, plan, failure landing |

Most families publish as `Sylin.Koan.<Pillar>.Connector.<Name>`; existing pillar metadata is the naming authority. Every packable package inherits the root release-train version. A supported product claim decides whether a connector ships; presence in the repository does not.

Reference example for an HTTP-routed vector store: **Weaviate** (`src/Connectors/Data/Vector/Weaviate/`), whose factory is 130 lines because `HttpSource` holds the rest.

---

## Happy path

You are adding `Acme` as a vector connector. Pillar: `Data.Vector`. Package: `Sylin.Koan.Data.Vector.Connector.Acme`.

### Step 1: scaffold the project

```pwsh
mkdir src/Connectors/Data/Vector/Acme
```

```xml
<!-- src/Connectors/Data/Vector/Acme/Koan.Data.Vector.Connector.Acme.csproj -->
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <AssemblyName>Koan.Data.Vector.Connector.Acme</AssemblyName>
    <RootNamespace>Koan.Data.Vector.Connector.Acme</RootNamespace>
    <Description>Acme vector adapter for Koan: nearest-neighbour search and filter pushdown.</Description>
    <PackageTags>$(CommonPackageTags);data;vector;acme;ann</PackageTags>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\..\..\Koan.Data.Abstractions\Koan.Data.Abstractions.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Data.Vector.Abstractions\Koan.Data.Vector.Abstractions.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Data.Core\Koan.Data.Core.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Core\Koan.Core.csproj" />
  </ItemGroup>
</Project>
```

MSBuild walks up to the root `Directory.Build.props`, which gives the project the `Sylin.*` package id and SourceLink. Copy the sibling's references rather than this sketch when they differ.

### Step 2: the failure map

Declare what the store's native codes mean. The framework classifies and raises `AdapterFailureException`; the adapter never reads a message.

```csharp
internal static readonly FailureMap Failures = new FailureMap(
    ("401", AdapterFailureKind.Unauthenticated),
    ("404", AdapterFailureKind.NotFound),
    ("409", AdapterFailureKind.Conflict),
    ("429", AdapterFailureKind.RateLimited),
    ("503", AdapterFailureKind.Overloaded));
```

For an HTTP store, set the map on the `HttpProfile` (`Failures = Failures`, and `ReadCodes` when the store's error body carries its own code) so `AdapterHttp` classifies a response by status and body code. For a driver, add `.For<TDriverException>(readCodes, entries)` and read the driver's numeric code (see `FirebirdProvider.Dialect.cs`). Model the shape on `WeaviateHttp` (`Runtime/WeaviateStore.cs`). Where the store gives no code, ask a question before acting (list, then create) instead of catching and reading text.

### Step 3: the factory

```csharp
[ProviderPriority(10)]
[KoanService(ServiceKind.Vector, shortCode: "acme", name: "Acme",
    ContainerImage = "acme/acme", DefaultTag = "1.0", DefaultPorts = new[] { 8080 },
    Capabilities = new[] { "protocol=http", "vector-search=true" },
    AppEnv = new[] { "Koan__Data__Acme__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = "/health", HealthIntervalSeconds = 5, HealthTimeoutSeconds = 2, HealthRetries = 12,
    Scheme = "http", Host = "acme", EndpointPort = 8080, UriPattern = "http://{host}:{port}",
    LocalScheme = "http", LocalHost = "localhost", LocalPort = 8080, LocalPattern = "http://{host}:{port}")]
public sealed class AcmeVectorAdapterFactory : IVectorStoreFactory, IDataSourceNodeFactory
{
    private readonly AcmeOptions _options;
    private readonly HttpSource _source;

    public AcmeVectorAdapterFactory(IConfiguration configuration, DataSourceRegistry sources, IOptions<AcmeOptions> options)
    {
        _options = options.Value;
        _source = new HttpSource(this, configuration, sources, Source(_options));
        StoreProfile = new StoreProfile(maxMetadataBytes: _options.MaxMetadataBytesPerPoint, failures: AcmeHttp.Failures);
        VectorProfile = new VectorProfile(
            maxBatchPoints: _options.MaxBatchPoints,
            maxSearchCandidates: _options.MaxSearchCandidates,
            idForm: StorageIdForm.Uuid,
            accuracy: VectorSearchAccuracy.Approximate);
    }

    public string Provider => "acme";
    public IReadOnlyCollection<string> Aliases => ["acme-vector"];
    public NameGrammar Names => Grammar;
    public StoreProfile StoreProfile { get; }
    public VectorProfile VectorProfile { get; }

    public DataSourceNodeDescriptor DeclareSource(IServiceProvider services, DataSourcePlan plan)
        => _source.Declare(services, plan);

    public IVectorStore<TKey> CreateStore<TEntity, TKey>(
        IServiceProvider services, IDataStoreBinding binding, VectorSpacePlan plan)
        where TEntity : class, IEntity<TKey> where TKey : notnull
    {
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        return new AcmeStore<TKey>(() => _source.Http(binding, plan.Source, time), _options, time);
    }

    internal static HttpSourceDeclaration Source(AcmeOptions o) => new(
        "Acme", "Koan:Data:Acme", o.Endpoint, o.ApiKey, AcmeHttp.CreateProfile(o), "/ready", Grammar);
}
```

`Provider` is the one canonical id and `Aliases` the complete set of other names; Koan validates collisions when it compiles the host catalog, and derives reference identities from the factory assembly (declare `ReferenceIdentities` only when the shipped package identity differs). A directly referenced connector takes part in automatic selection; a transitive one stays inert. `[ProviderPriority]` orders only candidates the pillar already admitted and never overrides an explicit provider name. An explicit id or alias resolves exactly or fails with a correction.

What `HttpSource` holds, so the factory does not: the route (a configured endpoint, `auto`, or an explicit intent such as `zen-garden://acme`), the credential through `CredentialResolver`, the source node with its probe, the provisioning consent, and the client. `AdapterGraph.Reach` resolves `auto` and an explicit intent through discovery; the factory never parses either. Keep in the factory only what is yours: identity, naming, profiles, numeric limits, `CreateStore`, and a native probe or sign-in if the store has one (see Milvus and CouchDB).

For a record store the factory implements `IDataStoreFactory` instead (a `StoreProfile`, and `Create<TEntity, TKey>(services, IDataStoreBinding)` returning an `IDataStore<TEntity, TKey>`). Model it on `JsonAdapterFactory` (key-value), `CouchDbAdapterFactory` (document over HTTP), or a relational provider such as `PostgresProvider` (see scenarios below). For a store without HTTP, declare the node yourself through `IDataSourceNodeFactory.DeclareSource` returning a `DataSourceNodeDescriptor` (route, probe owner, `AdapterProfile`, lifecycle steps), as `RedisAdapterFactory` and `MongoAdapterFactory` do.

### Step 4: the store

Implement the kind's contract and nothing beyond it.

- **Record store:** the five primitives of `IDataStore<TEntity, TKey>` (`Read`, `Write`, `Remove`, `Scan`, `Clear`), then every capability interface the store can serve natively (`IBulkRead`, `IBulkWrite`, `IBulkRemove`, `IStoreQuery`, `IFastCount`, `IFastClear`, `INativeExpiry`, `IRevisionedWrite`, `IAtomicBatch`, `IIndexStore`, `ILexicalStore`). A capability the store lacks is not declared: the framework supplies it or warns once. A store that answers a window declares `IStoreQuery.Window` as a `WindowSupport` per order, with null placement (`NullPlacement.Low`, `High` or `Undeclared`); a store that does not judge an order returns `WindowSupport.None` for it.
- **Vector store:** `IVectorStore<TKey>` (`Write`, `Read`, `Remove`, `Nearest`, `Clear`, `ToCanonical`) and `IVectorSpaceShape`; `IFilteredNearest<TNode>` with an `IFilterSpelling<TNode>` for metadata pushdown; `IVisibilityBarrier` if writes are not visible at once.
- **Filter language:** an `IFilterSpelling<TNode>` consumed by `FilterWalker`. Never write your own walk.

Pool an expensive native client per physical route in a `BoundedMemo<TKey, TValue>`, leased and disposed, not per request or Entity. Do not register an optional connector client as a global eager initializer; a referenced but unelected connector is available and connection-free.

### Step 5: options and configurator

```csharp
public sealed class AcmeOptions
{
    public string Endpoint { get; set; } = "auto";   // "auto" = the node graph resolves it
    public string? ApiKey { get; set; }
    public int MaxBatchPoints { get; set; } = 1_000;
    // other provider limits
}

internal sealed class AcmeOptionsConfigurator(IConfiguration configuration, ILogger<AcmeOptionsConfigurator> logger)
    : AdapterOptionsConfigurator<AcmeOptions>(configuration, logger)
{
    protected override string ProviderName => "Acme";
    protected override void ConfigureProviderSpecific(AcmeOptions options) { /* read Koan:Data:Acme:* */ }
}
```

### Step 6: the module

```csharp
public sealed class AcmeVectorModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<AcmeOptions>("Koan:Data:Acme");
        services.AddSingleton<IConfigureOptions<AcmeOptions>, AcmeOptionsConfigurator>();
        services.AddSingleton<AcmeVectorAdapterFactory>();
        services.AddSingleton<IVectorAdapterFactory>(static services =>
            services.GetRequiredService<AcmeVectorAdapterFactory>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration configuration, IHostEnvironment environment)
    {
        module.Describe(Version);
        // AddSetting for the endpoint (redacted with Redactor.DeIdentify) and the main bounds.
    }
}
```

Register a record store factory as `IDataStoreFactory`, a blob store as `IBlobStore`, a cache store as `ICacheStore` (`TryAddEnumerable`), a messaging adapter as `ICommunicationAdapter`. The class name is business-facing; it must be the assembly's single concrete `KoanModule`, and identity derives from the package and assembly. Do not require applications to call a `services.AddAcme()`: Reference = Intent.

There is no per-connector health contributor. Readiness is the node's: the probe the source declares answers `ProbeResult`, the graph runs it at reach, and `/health` and facts read the graph. Discovery of an HTTP-routed store is `HttpSource` (the `DiscoveryService` is the factory's `Provider`). A server relational store whose route is a connection string keeps one discovery adapter that fills the connection parameters, deriving `ServiceDiscoveryAdapterBase` (see `FirebirdDiscoveryAdapter`, `PostgresDiscoveryAdapter`), registered with `TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, ...>())`. AI and RabbitMQ connectors keep a discovery adapter for their own endpoint search; follow the sibling in your kind.

### Step 7: tests

Scaffold the test project beside its siblings, for example `tests/Suites/Data/VectorAdapterSurface/Koan.Data.VectorAdapterSurface.Acme.Tests/`. The adapter's test project derives **one** conformance class for its chain and supplies a fixture; it does not opt into individual specs:

| Kind | Derive |
|---|---|
| Relational | `RelationalConformance<TFixture>` |
| Document, key-value | `DataAdapterConformance<TFixture>` |
| Vector | `VectorConformance<TFactory>` (see `WeaviateConformance`) |
| AI | `AiConformance` (CLI providers `AiCliConformance`) |
| Storage | `StorageProviderConformance` |
| Cache | `CacheAdapterConformanceSpecs` |
| Messaging | `CommunicationAdapterConformance` |
| Auth | `ProviderConformance` |

Each derives `AdapterConformance` (`ProbeContract`, `SecretRedaction`, `HostClock`). Add focused unit specs beside it for the factory (options validation, the failure map, the filter spelling). A failing mandate or capability spec is a defect in the adapter, never a reason to skip.

Two fixture facts that cost this tree a 27-minute silent hang: if the engine image ships **no HEALTHCHECK** (the official `firebirdsql/firebird`, for one), the default `Wait.ForUnixContainer().UntilContainerIsHealthy()` waits forever; wait on the internal port (`UntilInternalTcpPortIsAvailable`) or a real endpoint instead. And when a suite stalls with no output, stack the test process (`dotnet-stack report -p <pid>`): an idle process with no test thread means the fixture never finished. A test that can fail to end needs a timeout in the test, not in the person running it.

### Step 8: verify

```pwsh
dotnet build src/Connectors/Data/Vector/Acme/Koan.Data.Vector.Connector.Acme.csproj -c Release
dotnet pack  src/Connectors/Data/Vector/Acme/Koan.Data.Vector.Connector.Acme.csproj -c Release -o /tmp/test

# The conformance run for this adapter and plane (Docker):
pwsh scripts/forge-verify.ps1 -Adapter Acme -Plane vector

dotnet run --project tools/Koan.Packaging -- inventory
#   the package appears with complete metadata

# Regenerate the evaluated truth your package changed:
dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json
pwsh scripts/build-connector-matrix.ps1
pwsh scripts/docs-lint.ps1
pwsh scripts/skills-verify.ps1 -Structure
```

`-Plane` is `record` or `vector`. The matrix gains the provider with the unassessed marker; a new connector ships **not assessed** until a maintainer decides otherwise (ARCH-0120).

### Step 9: open a pull request to `dev`

Development and review do not publish packages. The pull request validates repository coherence; run the connector's focused behaviour and provider-boundary tests as its evidence. Every active packable connector joins the release inventory and needs its own `version.json`: the packaging tool rejects a packable project that inherits an ancestor's. Git height owns the patch. When a maintainer later fast-forwards `main` from `dev`, the workflow publishes the connector only if its version is not already on nuget.org. See [versioning.md](versioning.md) and the [release playbook](nuget-publishing.md).

---

## Scenarios

| If you want to... | Approach |
|---|---|
| Add a relational store | Provider class implementing `IDataStoreFactory`, `IRelationalDialect`, `IRelationalDdl` and the relational capability interfaces it serves; the store is `RelationalStore<TEntity, TKey>`, which you do not subclass. A source inspector derives `RelationalInspector`. Model it on `Sqlite` (local) or `Postgres` (server, over `Koan.Data.Relational.Npgsql`). Derive `RelationalConformance<TFixture>`. |
| Add a document store | `IDataStoreFactory` and an `IDataStore<TEntity, TKey>` with an `IFilterSpelling<TNode>` for the store's query language. Model it on `Koan.Data.Connector.Mongo` (own client route) or `CouchDb` (HTTP, over `HttpSource`). |
| Add a key-value store | The five primitives and the bulk and expiry capabilities the store has natively; filters and ordering come from `PrimitivePath`. Model it on `Redis` or `DynamoDb`. |
| Implement store identity | `ResolveStoreIdentity` from the route the store opens (file, server database and schema) so transfers can tell two spellings of one store apart from two stores ([DATA-0125](../decisions/DATA-0125-transfer-endpoints-are-compared-as-physical-places.md)); `ProveDistinctStores` from the stores themselves without writing ([DATA-0143](../decisions/DATA-0143-a-move-needs-proof-its-endpoints-are-different-stores.md)); `ReadStoreMarker` over a reserved `__koan_store` object in the source's namespace, created only under the source's DDL consent and hidden from every listing ([DATA-0148](../decisions/DATA-0148-every-store-holds-a-koan-store-marker.md)). |
| Add a vector connector | This workbook. Model after Weaviate (HTTP) or SqliteVec or PgVector (over a relational connector). |
| Add an AI provider | `IAiProvider` with an `AiProfile`, the verb interfaces it serves, and `OpenAiWireAdapterBase` (OpenAI-compatible HTTP) or `CliAdapterBase` with a `CliProfile` (subscription CLI). Model after `Koan.AI.Connector.Ollama`. |
| Add a messaging transport | `ICommunicationAdapter` and a `CommunicationProfile`; the framework owns settlement, lanes, the payload limit and signing. Model after `Koan.Communication.Connector.RabbitMq`. |
| Add a storage backend | `IBlobStore` with `StorageNames` and `StorageFailures`; add `IRangedRead` and the others you can serve natively. Model after `Koan.Storage.Connector.Local`; remote providers need their own truthful capability and support evidence. |
| Add a cache store | `ICacheStore` with a placement and a failure map, plus `ITagIndex` and `IExpirySweep` if the store can. Model after `Koan.Cache.Adapter.Sqlite` or `Redis`. |
| Add an auth provider | An `AuthProviderDefinition` registered by the provider's module; derive `ProviderConformance`. |
| Share a physical backend with another connector | Reference the backend owner and consume its inert contract or ecosystem-standard client. Redis adapters reference `Koan.Redis`; MongoDB adapters take the pool from `Koan.Mongo`. They do not activate Data to borrow a connection. |

---

## Failure and recovery

### Symptom: `AddKoan()` does not pick up the connector

The capability package is absent from the application's reference manifest, or the assembly does not contain exactly one constructible `KoanModule`.

```pwsh
dotnet list <consumer.csproj> reference
rg "class .*Module : KoanModule" src/Connectors/Data/Vector/Acme/
dotnet build <consumer.csproj> -c Release
```

If the assembly is present but discovery still misses it, read what the host composed: call `AddKoan()` in a small console app and resolve `IKoanRuntimeFacts`, or read `/.well-known/Koan/facts` in a web host. The module should appear.

### Symptom: the source node is not ready

Read the node's state in `/.well-known/Koan/facts` and `/health/ready`. A node reports an `AdapterReason`: `Unreachable`, `Unauthenticated`, `NotInstalled`, `MissingDependency`, `Misconfigured`, `NotConfigured`, `Disabled` or `Stopping`, each with a correction. `Misconfigured` for an explicit `zen-garden://` intent means discovery could not resolve it; set an endpoint or start the service the intent names. Koan connectors discover and use infrastructure; they do not own the container lifecycle. Author the resource in an Aspire AppHost, Compose file or Testcontainers fixture and pass the endpoint to the application.

### Symptom: pack succeeds but the package id lacks the `Sylin.` prefix

The prefix comes from the root `Directory.Build.props` when the project is packable and names no `PackageId`. A csproj that sets its own `PackageId`, or another `Directory.Build.props` between it and the root, defeats it.

### Symptom: integration tests cannot connect to the container

Docker is not running, Testcontainers' Ryuk reaper is blocking, or the port mapping changed. Run `docker ps`; set `TESTCONTAINERS_RYUK_DISABLED=true` to isolate Ryuk; start the container by hand and `curl` its health endpoint. Test fixtures set the endpoint explicitly rather than relying on `auto`.

### Symptom: package verification flags a missing description or tags

Add `<Description>` and `<PackageTags>$(CommonPackageTags);...</PackageTags>` to the csproj's first `PropertyGroup`, then re-run the inventory.

---

## Anti-patterns

- **Do not require applications to call `services.AddYourConnector()`.** Reference = Intent.
- **Do not copy an algorithm a sibling holds.** A walk over a filter, a window, a retry, a client memo, an escaping rule, a stream reader: each has a layer owner. Call it.
- **Do not classify a failure by message text.** Declare a `FailureMap` of native codes.
- **Do not parse an `auto` route or an intent in a factory.** The node graph resolves them at reach.
- **Do not retry a write that is not idempotent.** `RetryScope.Never` is the default for every verb but `GET` and `HEAD`; declare `Safe` only for a call that repeats harmlessly.
- **Do not read the environment or a connection string ambiently.** A store receives its route, credential and names as values.
- **Do not use factory-form `TryAddEnumerable(ServiceDescriptor.Singleton<I>(factory))` for repeated services.** Use the two-generic `ServiceDescriptor.Singleton<TService,TImplementation>()` form.
- **Do not re-register a shared backend.** If the connector talks to Redis, reference `Koan.Redis` and consume `IConnectionMultiplexer` or `IRedisConnectionProvider`.
- **Do not ship without a conformance run on a real store.** A unit test against a mock is not a substitute.
- **Do not put the connector under `samples/` or `tests/`.** Those are `IsPackable=false` by inheritance. It lives under `src/Connectors/<Pillar>/<Name>/`.

---

## References

- [adapter-standards.md](adapter-standards.md): the standards and their owners
- [Weaviate connector](../../src/Connectors/Data/Vector/Weaviate/): the HTTP vector pattern
- [Mongo connector](../../src/Connectors/Data/Mongo/): document store with its own client route
- [Sqlite connector](../../src/Connectors/Data/Sqlite/): relational store
- [Redis backend](../../src/Koan.Redis/) and [Data Redis connector](../../src/Connectors/Data/Redis/): backend-owned lifecycle with a thin pillar adapter
- [Adapter convergence](../initiatives/adapter-convergence/README.md): the design record and the per-kind specs in its `specs` folder
- [Koan.Packaging](../../tools/Koan.Packaging/README.md): evaluated inventory and release proof
- [versioning.md](versioning.md), [nuget-publishing.md](nuget-publishing.md)
