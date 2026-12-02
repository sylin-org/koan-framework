---
type: ENGINEERING
domain: framework
title: "Adding a connector"
audience: [maintainers, contributors]
status: current
last_updated: 2026-08-29
framework_version: v1.0.0
validation:
  date_last_tested: 2026-08-17
  status: reviewed
  scope: front matter normalized against the docs lint; prose not re-verified
---

# Adding a connector

Wire a new external system (database, vector store, message broker, AI provider, storage backend) into the Koan framework. The result is a NuGet-publishable adapter package that consumers enable by reference alone.

> Companion ADRs:
> - [ARCH-0049 — `[KoanService]` service metadata](../decisions/) (runtime discovery and inspectability)
> - [ARCH-0079 — Integration tests as canon](../decisions/) (every connector ships at least one integration spec)
> - [ARCH-0080 — Shared transport ownership](../decisions/ARCH-0080-shared-transport-ownership.md) (historical context; shared backends now have their own functional owner)
> - [ARCH-0124 — Release train](../decisions/ARCH-0124-single-package-release-train.md) (one root version and one release inventory)
>
> Companion workbooks:
> - [versioning.md](versioning.md) — what version your connector ships at and when it bumps
> - [nuget-publishing.md](nuget-publishing.md) — how it reaches nuget.org

---

## When to use this

You want to add a new connector to a pillar that already exists (Data, Data.Vector, Cache, Communication, Storage, AI, etc.). The pillar defines the contract; you're filling it in for a specific provider.

**Out of scope:** creating an entirely new *pillar* (a new abstraction layer with multiple adapters
of its own). Start with the [product proposal test](../architecture/product-constitution.md#proposal-decision-test),
then define the contract/functional/provider split, activation boundary, facts, health, corrective
failure, and evidence before proposing an API. That review is about ownership and value, not
permission to create scaffolding.

**Prerequisites:**

- PowerShell 7+, .NET 10 SDK, Docker (for integration tests)
- You know which **pillar** your connector belongs to (Data, Cache, etc.)
- You know which **abstraction interfaces** you need to implement (e.g., `IVectorAdapterFactory`, `IDataAdapterFactory`, `ICommunicationAdapter`)
- You have a working example connection to the external system (you've talked to it manually)

---

## Mental model (30 seconds)

A Koan connector is **just** a few standard pieces:

1. **Adapter factory** — implements the pillar's factory interface, decorated with `[KoanService]` so runtime discovery and facts describe its external dependency once. Decorated with `[ProviderPriority]` for tie-breaking when multiple adapters can handle the same provider name.
2. **Repository / client** — does the actual I/O. Data caches the selected repository per
   Entity/key/provider/source route; the connector pools expensive native clients at the narrow physical-source owner.
3. **Options + configurator** — strongly-typed config bound from `Koan:Data:<Provider>:*` (or equivalent).
4. **One domain-named `KoanModule`** — discovered at build time and activated by `AddKoan()`. Registers everything above.
5. **Autonomous discovery adapter** — answers "where is the service?" for local/container/Aspire environments. Optional but expected.
6. **Health contributor** — reports readiness for elected or runtime-participating routes. Package availability alone
   is non-critical and must not open a connection.
7. **Tests** — at minimum, one integration spec hitting a real container via Testcontainers (ARCH-0079).

Most connector families publish as `Sylin.Koan.<Pillar>.Connector.<Name>`, but existing pillar
metadata is the naming authority; Cache and other families may use a different established noun.
Every packable package inherits the root release-train version. A supported product claim determines
whether the connector ships; repository presence and packability alone do not.

Reference example to model after: **Weaviate** (`src/Connectors/Data/Vector/Weaviate/`) — clean, modern, all the standard pieces.

---

## Happy path

You're adding `Acme` as a new vector connector. Pillar: `Data.Vector`. Target package: `Sylin.Koan.Data.Vector.Connector.Acme`.

### Step 1 — Scaffold the csproj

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
    <Description>Acme vector adapter for Koan: ANN search, filter pushdown, health checks.</Description>
    <PackageTags>$(CommonPackageTags);data;vector;acme;ann</PackageTags>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\..\..\Koan.Data.Abstractions\Koan.Data.Abstractions.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Data.Vector.Abstractions\Koan.Data.Vector.Abstractions.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Data.Core\Koan.Data.Core.csproj" />
    <ProjectReference Include="..\..\..\..\Koan.Core\Koan.Core.csproj" />
    <!-- Your connector's HTTP/driver dependencies here. -->
  </ItemGroup>
</Project>
```

MSBuild walks up for `Directory.Build.props`, so the project reaches the repository root one and receives the
`Sylin.*` PackageId prefix and SourceLink configuration from there.

### Step 2 — Implement the adapter factory with `[KoanService]`

```csharp
// src/Connectors/Data/Vector/Acme/AcmeVectorAdapterFactory.cs
using Koan.Data.Abstractions;
using Koan.Data.Vector.Abstractions;
using Koan.Core.Services;

namespace Koan.Data.Vector.Connector.Acme;

[ProviderPriority(10)]
[KoanService(
    ServiceKind.Vector,
    shortCode: "acme",
    name: "Acme",
    ContainerImage = "acme/acme",
    DefaultTag = "1.0",
    DefaultPorts = new[] { 8080 },
    Capabilities = new[] { "protocol=http", "vector-search=true" },
    AppEnv = new[] { "Koan__Data__Acme__Endpoint=http://{serviceId}:{port}" },
    HealthEndpoint = "/health",
    HealthIntervalSeconds = 5, HealthTimeoutSeconds = 2, HealthRetries = 12,
    Scheme = "http", Host = "acme", EndpointPort = 8080,
    UriPattern = "http://{host}:{port}",
    LocalScheme = "http", LocalHost = "localhost", LocalPort = 8080,
    LocalPattern = "http://{host}:{port}")]
public sealed class AcmeVectorAdapterFactory : IVectorAdapterFactory
{
    public string Provider => "acme";
    public IReadOnlyCollection<string> Aliases => ["acme-vector"];
    // ARCH-0103 §4.1 — the source parameter is the routed Moniker (Database-mode placement); honor it for per-source
    // physical isolation where the backend supports it, else accept it and document the deferral.
    public IVectorSearchRepository<TEntity, TKey> Create<TEntity, TKey>(IServiceProvider sp, string source = "Default") => ...
}
```

`Provider` is the one canonical ID. `Aliases` is the complete declarative set of additional names;
do not add a matching predicate or derive identity from the factory class name. Koan validates ID/alias
collisions when it compiles the host catalog. It derives normal project/package reference identities from
the factory assembly; declare `ReferenceIdentities` only when the shipped package identity genuinely differs.

A directly referenced connector participates in automatic selection. A connector that is merely present
transitively stays inert unless its pillar defines a typed layered-capability rule. `[ProviderPriority]`
orders only the candidate set already admitted by that pillar—it never overrides an explicit provider name,
lane capability, cache placement, or other typed guarantee. An explicit ID/alias resolves exactly or fails
with a correction; Koan does not substitute an unrelated provider.

The `[KoanService]` attribute supplies one service description for runtime discovery, diagnostics, and external tooling
that chooses to inspect Koan facts. It does not cause Koan to start a container. Model the exact field set after
[`WeaviateVectorAdapterFactory.cs`](../../src/Connectors/Data/Vector/Weaviate/WeaviateVectorAdapterFactory.cs).

### Step 3 — Implement Options + Configurator

```csharp
// AcmeOptions.cs
public sealed class AcmeOptions
{
    public string Endpoint { get; set; } = "auto";   // "auto" = autonomous discovery
    public string? ApiKey { get; set; }
    // ... provider-specific knobs
}

// AcmeOptionsConfigurator.cs — binds from configuration
public sealed class AcmeOptionsConfigurator(IConfiguration cfg) : IConfigureOptions<AcmeOptions>
{
    public void Configure(AcmeOptions options) { /* read Koan:Data:Acme:* */ }
}
```

### Step 4 — Repository + client + health contributor

Connector-specific. Keep the repository thin around the native dialect and let the adapter factory own route
construction. Pool expensive clients by physical placement, not by request or Entity. For Data connectors, derive
health from `DataAdapterHealthContributorBase` so default election and runtime source participation decide criticality;
probe each participating route through the same factory decision used by repositories.

Do not register an optional connector client as a global eager initializer merely to make health work. A directly
referenced but unelected connector is available, non-critical, and connection-free. Selected first use may initialize
the client lazily; health becomes critical once Data records participation.

### Step 5 — Discovery adapter (optional but expected)

```csharp
// Discovery/AcmeDiscoveryAdapter.cs
public sealed class AcmeDiscoveryAdapter(IConfiguration cfg) : IServiceDiscoveryAdapter
{
    // Probes container DNS, then localhost, then Aspire env vars
    // Returns the first endpoint that answers a health check
}
```

If you skip this, users must always set `Endpoint` explicitly. With it, `Endpoint=auto` Just Works in dev/container/Aspire contexts.

### Step 6 — the module

```csharp
// Initialization/AcmeVectorModule.cs
public sealed class AcmeVectorModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<AcmeOptions>();
        services.AddSingleton<IConfigureOptions<AcmeOptions>, AcmeOptionsConfigurator>();
        services.AddSingleton<IVectorAdapterFactory, AcmeVectorAdapterFactory>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHealthContributor, AcmeHealthContributor>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IServiceDiscoveryAdapter, AcmeDiscoveryAdapter>());
    }

    public override void Report(ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        module.AddNote("Acme vector adapter");
        module.Capability("ANN search").Capability("Filter pushdown");
    }
}
```

The class name is business-facing, not conventional magic. It must be the assembly's single concrete `KoanModule`; identity is derived from the standard `PackageId`/assembly name. The source generator rejects multiple activation owners.

### Step 7 — Tests (ARCH-0079 mandate)

Scaffold the test project. Model after [`tests/Suites/Data/Connector.Sqlite/`](../../tests/Suites/Data/Connector.Sqlite/).

```pwsh
mkdir tests/Suites/Data/Connector.Acme/Koan.Data.Connector.Acme.Tests
```

Standard layout:

```
tests/Suites/Data/Connector.Acme/Koan.Data.Connector.Acme.Tests/
├── GlobalUsings.cs
├── Koan.Data.Connector.Acme.Tests.csproj
├── testsuite.yaml
├── Specs/
│   └── AcmeConnectorSpec.cs          ← round-trip + capability matrix
└── Support/
    └── AcmeConnectorFixture.cs       ← Testcontainers + DI bootstrap
```

The fixture:

```csharp
public sealed class AcmeConnectorFixture : IAsyncLifetime
{
    public IServiceProvider Services { get; private set; } = default!;
    public string ConnectionString { get; private set; } = "";
    public bool SkipTests { get; private set; }
    public string? SkipReason { get; private set; }

    public async Task InitializeAsync()
    {
        var probe = await DockerEnvironment.Probe();
        if (!probe.Available) { SkipTests = true; SkipReason = probe.Message; return; }

        // Spin up the container via Testcontainers
        // Configure ConnectionString
        // Build the DI container via KoanIntegrationHost.Configure().ConfigureServices(s => s.AddKoan())
    }
}
```

Two fixture facts that cost this tree a 27-minute silent hang: if the engine image ships **no
HEALTHCHECK** (the official `firebirdsql/firebird`, for one), the default
`Wait.ForUnixContainer().UntilContainerIsHealthy()` waits forever — wait on the internal port
(`UntilInternalTcpPortIsAvailable`) or a real endpoint instead. And when a suite stalls with no
output, stack the test process (`dotnet-stack report -p <pid>`): an idle process with no test thread
means the fixture never finished. `dotnet test` buffers everything; running the xunit v3 test exe
directly (under the shared output root) streams results live.

The specs:

```csharp
public sealed class AcmeConnectorSpec(AcmeConnectorFixture fx) : IClassFixture<AcmeConnectorFixture>
{
    [Fact] public async Task Round_trip_vector_insert_and_search() { /* ... */ }
    [Fact] public async Task Distance_metric_cosine() { /* ... */ }
    [Fact] public async Task Filter_pushdown_metadata() { /* ... */ }
    // One spec per declared Capability in the [KoanService] attribute.
}
```

### Step 8 — Verify

```pwsh
# Builds + metadata + version inclusion
dotnet build src/Connectors/Data/Vector/Acme/Koan.Data.Vector.Connector.Acme.csproj -c Release
dotnet pack src/Connectors/Data/Vector/Acme/Koan.Data.Vector.Connector.Acme.csproj -c Release -o /tmp/test
unzip -p /tmp/test/Sylin.Koan.Data.Vector.Connector.Acme.*.nupkg '*.nuspec' | grep -E '<id>|<description>'
#   id should be `Sylin.Koan.Data.Vector.Connector.Acme`, description present.

dotnet run --project tools/Koan.Packaging -- inventory
#   Your new package should appear with complete metadata. Claims document its capability evidence.

dotnet test tests/Suites/Data/Connector.Acme/Koan.Data.Connector.Acme.Tests/Koan.Data.Connector.Acme.Tests.csproj
#   At least one passing spec.

# Regenerate the evaluated truth your package just changed:
dotnet run --project tools/Koan.Packaging -- quality --output docs/reference/package-quality.json
pwsh scripts/build-connector-matrix.ps1
pwsh scripts/skills-verify.ps1 -Structure
#   The inventory must list the new package; the matrix gains the provider with the ⚠ (unassessed)
#   marker; the skills gate must pass before the PR.
```

### Step 9 — Open a pull request to `dev`

Development and review do not publish packages. The pull request validates repository coherence; run
the connector's focused behavior and provider-boundary tests as its owning evidence.

Every active packable connector joins the release inventory, and needs its own `version.json` to do so
— the packaging tool rejects a packable project that inherits an ancestor's. Git height owns the
patch, so the connector advances when its own sources change and holds still when they do not. When a
maintainer later fast-forwards `main` from `dev`, the workflow publishes the connector only if its
version is not already on nuget.org. Only a deliberate compatibility change edits a `version` field.
See [versioning.md](versioning.md) and the [release playbook](nuget-publishing.md).

---

## Scenarios

| If you want to... | Approach |
|---|---|
| Add a new data store connector (SQL / NoSQL / document) | Same as above, pillar = `Data`, factory interface = `IDataAdapterFactory`. Model after `Koan.Data.Connector.Mongo`. Implement `ResolveStoreIdentity` from the route the repository opens (file, server database and schema), so transfers can tell two spellings of one store apart from two stores ([DATA-0125](../decisions/DATA-0125-transfer-endpoints-are-compared-as-physical-places.md)), and `ProveDistinctStores` from the stores themselves without writing, or a `Move` between two of its stores is refused ([DATA-0143](../decisions/DATA-0143-a-move-needs-proof-its-endpoints-are-different-stores.md)). Implement `ReadStoreMarker` over a reserved `__koan_store` object in the source's namespace, created only under the source's DDL consent and hidden from every container listing ([DATA-0148](../decisions/DATA-0148-every-store-holds-a-koan-store-marker.md)). |
| Add a new vector connector | This workbook. Model after Weaviate. |
| Add a new AI provider | Pillar = `AI`, model after `Koan.AI.Connector.Ollama`. |
| Add a new communication transport | Pillar = `Communication`, model after `Koan.Communication.Connector.RabbitMq`. |
| Add a new storage backend | Pillar = `Storage`, model after the supported `Koan.Storage.Connector.Local`; remote providers require their own truthful capability and support evidence. |
| Add a connector that shares a physical backend with another | Reference the backend owner and consume its inert contract or ecosystem-standard client. Redis adapters reference `Koan.Redis`; they do not activate Data to borrow a connection. |

---

## Failure → recovery

### Symptom: `services.AddKoan()` doesn't pick up my connector

**Why it happens:** the capability package is absent from the application's reference manifest, or the implementation assembly does not contain exactly one constructible `KoanModule`.

**Recovery:**

```pwsh
# 1. Confirm the project reference / package reference is in place in the consuming project.
#    `dotnet list <consumer.csproj> reference` should show your connector.

# 2. Confirm the assembly has one module.
rg "class .*Module : KoanModule" src/Connectors/Data/Vector/Acme/
#    Expect: public sealed class AcmeVectorModule : KoanModule

# 3. Build the consumer in Release mode (Debug-only references can be skipped on Release runs).
dotnet build <consumer.csproj> -c Release

# 4. Verify your assembly actually ends up in the consumer's bin/Release/.
ls <consumer>/bin/Release/net10.0/ | grep Koan.Data.Vector.Connector.Acme
```

If the assembly is present but discovery still misses it, read what the host actually composed: run a small console app that calls `services.AddKoan()` and resolve `IKoanRuntimeFacts`, or read the same envelope from `/.well-known/Koan/facts` in a web host. Your module should appear among the composed modules.

### Symptom: local infrastructure is not running

**Why it happens:** Koan connectors discover and use infrastructure; they do not own the local container lifecycle.

**Recovery:** author the resource in a standard Aspire AppHost, Compose file, Testcontainers fixture, or other topology
owner, then pass the resulting connection string or service endpoint to the application. For Aspire, use its standard
resource integration and `WithReference` so the AppHost injects configuration automatically.

### Symptom: pack succeeds but the package ID is `Koan.Data.Vector.Connector.Acme` not `Sylin.Koan.Data.Vector.Connector.Acme`

**Why it happens:** the `Sylin.` prefix comes from the repository root `Directory.Build.props`, which sets
`PackageId` to `Sylin.$(MSBuildProjectName)` when the project is packable and names no id of its own. A csproj that
sets its own `PackageId`, or that sits outside the tree the root props govern, never receives it.

**Recovery:** check whether your csproj declares `PackageId` itself, and that nothing between it and the repository
root introduces another `Directory.Build.props` that stops the walk. Then re-pack and re-check.

### Symptom: integration tests can't connect to the container

**Why it happens:** Docker isn't running, OR Testcontainers' Ryuk reaper is blocking, OR the container port mapping changed.

**Recovery:**

```pwsh
# 1. Verify Docker is up.
docker ps

# 2. Check the test output for Ryuk-related warnings.
$env:TESTCONTAINERS_RYUK_DISABLED = "true"
dotnet test <test-project>

# 3. Verify the container starts manually first.
docker run --rm -p 8080:8080 acme/acme:1.0
#    Then in another terminal: curl http://localhost:8080/health
```

If discovery in the connector picks the wrong endpoint (container DNS vs localhost), test fixtures should explicitly set `Endpoint` rather than relying on `"auto"`.

### Symptom: package verification flags missing description or tags

**Why it happens:** csproj was scaffolded without them.

**Recovery:** add to the csproj's first `<PropertyGroup>`:

```xml
<Description>One sentence describing what this connector does.</Description>
<PackageTags>$(CommonPackageTags);data;vector;<provider>;<key-capabilities></PackageTags>
```

Re-run package inventory and the focused package checks for the connector.

---

## Anti-patterns

- **Don't require applications to call `services.AddYourConnector()`** — the package's `KoanModule` should call its concern-owned registration internally. Reference = Intent means adding the package is sufficient.
- **Don't leave discovery ownerless** — a standalone connector owns its discovery; a shared physical backend owns it once for every consuming pillar. Without one owner, every application must configure an endpoint explicitly.
- **Don't use factory-form `TryAddEnumerable(ServiceDescriptor.Singleton<I>(factory))` for repeated services** — standard DI cannot distinguish identical descriptors reliably. Use the two-generic `ServiceDescriptor.Singleton<TService,TImplementation>()` form.
- **Don't re-register shared backends** — if your connector talks to Redis, reference `Koan.Redis`. Consume `IConnectionMultiplexer` for the default endpoint or `IRedisConnectionProvider` for source-aware routing; do not create a second owner.
- **Don't ship without an integration test** — ARCH-0079 makes integration tests canonical. A unit test against a mock is not a substitute. Even a single round-trip spec against a real container is enough to start.
- **Don't put your connector under `samples/` or `tests/`** — those folders are `IsPackable=false` by inheritance. Your connector lives under `src/Connectors/<Pillar>/<Name>/`.

---

## References

- [adapter-standards.md](adapter-standards.md) — what every adapter in a family must do and the owner it must do it through; read before writing logic a sibling adapter already has
- [Weaviate connector](../../src/Connectors/Data/Vector/Weaviate/) — canonical example for the full pattern
- [Mongo connector](../../src/Connectors/Data/Mongo/) — example for data store pillar
- [Redis backend](../../src/Koan.Redis/) and [Data Redis connector](../../src/Connectors/Data/Redis/) — example of backend-owned lifecycle with a thin pillar adapter
- [tests/Suites/Data/Connector.Sqlite/](../../tests/Suites/Data/Connector.Sqlite/) — test layout template
- [Koan.Packaging](../../tools/Koan.Packaging/README.md) — evaluated inventory and release proof
- [versioning.md](versioning.md) — when your connector bumps
- [nuget-publishing.md](nuget-publishing.md) — how it reaches nuget.org
- [ARCH-0049](../decisions/) — `[KoanService]` orchestration metadata
- [ARCH-0079](../decisions/) — integration tests as canon
- [ARCH-0080](../decisions/ARCH-0080-shared-transport-ownership.md) — shared transport ownership
- [ARCH-0082](../decisions/ARCH-0082-versioning-strategy.md) — versioning
- [ARCH-0083](../decisions/ARCH-0083-operational-workbooks.md) — workbook standard this follows
