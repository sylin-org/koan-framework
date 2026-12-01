---
type: REFERENCE
domain: operations
title: "Testing and operations"
audience: [developers, operators, support-engineers, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-07-22
  status: verified
  scope: application conformance, health, facts, diagnostics, and troubleshooting
---

# Testing and operations

Use this pillar to prove one application guarantee, inspect the runtime decision that implements it,
and correct failures without reconstructing composition from logs or source code.

## Test application behavior

Reference `Sylin.Koan.Testing` and express a valid Entity fixture (using `EntityConformanceSpecs<T>` for
string-keyed entities, or `EntityConformanceSpecs<TEntity, TKey>` for explicit `Guid`/`int`/`long` keys):

```csharp
public class TodoConformance : EntityConformanceSpecs<Todo>
{
    protected override Todo NewValid() => new() { Title = "A valid business example" };
}

public class OrderConformance : EntityConformanceSpecs<Order, Guid>
{
    protected override Order NewValid() => new() { Total = 42m };
}
```

For HTTP endpoint, authorization, and TTL integration tests without opening a TCP port, reference
`Sylin.Koan.Testing.Hosting` and boot `KoanWebTestHost`:

```csharp
await using var host = await KoanWebTestHost.Start(ct: ct);
using var alice = host.AsUser("alice", roles: ["approver"], tenantId: "t-1");
var response = await alice.PostAsJsonAsync("/api/orders", new { total = 42m }, ct);

host.AdvanceTime(TimeSpan.FromHours(2)); // drives FakeTimeProvider (host.Time) for [Ttl] / clock specs
```

`KoanWebTestHost` wraps an in-memory `TestServer` around `AddKoan()`, manages `AppHost` scope isolation,
wires a `FakeTimeProvider` (`host.Time` / `host.Clock` + `host.AdvanceTime(...)`), and supplies
per-caller authenticated clients via `.AsUser(...)` and `.CreateClientAs(...)` (`X-Koan-Test-Principal`).

Koan owns the real host, isolated test state, and Entity binding. Capability traits skip only when the
provider does not declare that behavior; a skip is not certification.

## Inspect the running application

| Question | Surface |
|---|---|
| Is the process alive? | `/health/live` |
| Are selected dependencies ready? | `/health/ready` |
| What modules, providers, and schema aliases resolved? | startup report, `/.well-known/Koan/facts` (`koan.data.search.mode`, `koan.data.schema.{aliases,drift,backfill}`), and Unified Development Studio (`GET /_koan` via `Sylin.Koan.Web.Admin`: `StudioEnabled`, `StudioRoute`) |
| What can an MCP client see? | `koan://facts`, `koan://entities`, `koan://self` |
| Did referenced composition drift? | `koan.lock.json` |

These surfaces project the same runtime decisions. They do not independently select providers or
change configuration.

## Correct failures

Start with the named intent, provider, capability, and corrective action in the failure. Check
participation-aware readiness and redacted facts before adding configuration or registration code.
An available but unused provider may remain non-critical; an elected or first-used provider becomes
part of readiness according to its capability contract.

## Deeper contracts

- [Testing an application](../../guides/testing-your-app.md)
- [Composition lockfile](../../guides/composition-lockfile.md)
- [Troubleshooting](../../support/troubleshooting.md)
- [Optional OpenTelemetry integration](observability.md)
- [External infrastructure boundary](external-topology.md)
- [NativeAOT deployment boundary](native-aot.md)
- [Performance and multi-replica behavior](performance-and-scale.md)
- [Product and package surface](../product-surface.md)
