# Sylin.Koan.Testing.Hosting

**Boot the application composition you actually want to test.** `KoanIntegrationHost` wraps a real
.NET generic host without taking a dependency on xUnit or choosing which Koan modules to activate.
Use it when a test needs DI, hosted-service lifecycle, and Koan's normal compiled composition path.

## Install

```powershell
dotnet add package Sylin.Koan.Testing.Hosting
```

## Start a host in 3 lines (`KoanTestHost`)

For standard `AddKoan()` integration tests that want ambient `AppHost.Current` flow isolation and a one-line test principal:

```csharp
using Koan.Testing.Integration;

await using var host = await KoanTestHost.Start();
var principal = KoanTestHost.CreatePrincipal("alice", roles: ["admin"], tenantId: "acme");
var service = host.GetRequiredService<MyApplicationService>();
```

`KoanTestHost.Start` boots `KoanIntegrationHost` with `AddKoan()`, pushes `AppHost.PushScope(host.Services)` for the calling async flow, and releases it on `DisposeAsync()`.

## Start a custom host (`KoanIntegrationHost`)

```csharp
using Koan.Core;
using Koan.Testing.Integration;
using Microsoft.Extensions.DependencyInjection;

await using var host = await KoanIntegrationHost.Configure()
    .WithSetting("Koan:Data:Sources:Default:Adapter", "inmemory")
    .ConfigureServices(services => services.AddKoan())
    .Start();

var service = host.Services.GetRequiredService<MyApplicationService>();
```

A test host is hermetic: discovery is off (`KoanTestDiscovery`) and its periodic workers are held
(`KoanTestWorkers`: `Koan:BackgroundServices:Enabled=false`), so no job worker, outbox sweeper, TTL purge,
embedding worker or refresh loop races a spec. A spec that waits on a worker opts in with `.WithWorkers()` (or
`WithSettings([KoanTestWorkers.Enabled])`, which `KoanWebTestHost` and `KoanDataSpec` settings accept too);
a spec that drives the work itself (`TtlPurgeService.PurgeOnce`, `JobsHarness.Drain`) needs nothing.

The default environment is `Test`. In-memory settings are applied first; configuration sources added
through `ConfigureAppConfiguration` can override them. `ConfigureServices` is additive and may be
called more than once.

The helper deliberately does not call `AddKoan()` for you. Tests can choose full discovery, a smaller
Core composition, or entirely custom registrations without the hosting package inferring intent from
assemblies it does not own.

## Meaningful result: one owned host

The returned `IntegrationHost` exposes the real service provider and hosted-service lifecycle, so
composition assertions exercise the same `AddKoan()` discovery path as the application.

## Ownership contract

- `Build()` transfers an unstarted host to the caller, who must dispose it.
- `Start()` owns the built host until startup succeeds. If startup fails, it disposes the host
  before rethrowing the original startup exception.
- A successfully returned host belongs to the caller and should be used with `await using`.
- Disposal asks hosted services to stop, always attempts the host's asynchronous disposal path, and
  fails the test if either phase fails; dual failures are reported together.

## Choose it when

- a focused integration test needs the same generic-host lifecycle as the application;
- a module or adapter test needs explicit configuration and service overrides;
- an agent needs a small, inspectable composition seam instead of recreating bootstrap wiring.

## Boundaries

Do not use it for pure unit tests or as an application runtime abstraction. Real Koan hosts in the
same test process should remain sequential: owner-safe teardown prevents an older host from clearing
a newer owner, but simultaneous static Entity operations still share the process-default binding.

See [`TECHNICAL.md`](./TECHNICAL.md) for the lifecycle and failure contract.
