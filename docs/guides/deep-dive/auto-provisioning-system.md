---
type: GUIDE
domain: data
title: "Data Schema Provisioning and Adapter Readiness"
audience: [developers, module-authors, operators, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: verified
  scope: Core node graph, Data.Core document operation boundary, SQLite configuration and health tests
---

# Data schema provisioning and adapter readiness

Koan separates two promises that older documentation combined:

1. **readiness** decides whether an operation may enter a backend adapter;
2. **schema recovery** is a Data-owned retry available only where the selected provider implements the
   required instruction contract.

An application developer normally configures neither. `AddKoan()` composes the shared lifecycle, and a
referenced Data provider contributes its own defaults and creation behavior.

## Ownership

| Concern | Owner | Meaning |
|---|---|---|
| node state, initialization tiers, single flight, retry, readiness projection | `Sylin.Koan.Core` (`Koan.Core.Nodes`) | shared by Data, AI, Communication, and future backend families |
| whether this host may create storage | `Sylin.Koan.Core` (`ProvisioningGate`) | one answer, read by every family |
| Data option binding and default paging | `Sylin.Koan.Data.Core` | Data-specific configuration only |
| schema creation instruction | selected Data provider | provider knows which table, collection, bucket, or index it can create |
| entity-operation retry | `Sylin.Koan.Data.Core` | retries once only after a qualifying schema failure and successful instruction |
| health participation | Data runtime + selected provider | only selected/participating routes become application-critical |

Core does not know what a schema is, and a provider does not replace the shared node lifecycle.

## Operation flow

```mermaid
flowchart LR
    A[Entity operation] --> B[Node ready?]
    B -->|ready / degraded| C[Provider operation]
    B -->|unavailable| X[NodeNotReadyException with reason and correction]
    C -->|success| D[Result]
    C -->|qualifying schema failure| E{IInstructionExecutor<TEntity>?}
    E -->|no| F[Original provider failure]
    E -->|yes| G[EnsureCreated instruction]
    G -->|success| H[Retry operation once]
    G -->|failure| I[Provisioning failure with original context]
    H --> D
```

## Node states and readiness

Each provider source is a node in the host's `AdapterGraph`. A node is `Inactive`, `Pending`, `Ready`,
`Degraded`, or `Unavailable`; a node that cannot serve carries an `AdapterReason` (for example
`Unreachable`, `Unauthenticated`, `NotConfigured`) with a message and a correction.

- Startup composes every node before the startup report and runs the rest in the background; the host
  does not wait on a backend to start.
- A first use awaits the node's run, up to the node's timeout, and fails with what the failing step threw
  (a schema mismatch, for example) or `NodeNotReadyException` when it cannot serve. Callers that arrive
  while a run is in flight share it.
- Each table, container or database a source serves is a child node of the source's node. A target
  that cannot serve makes its source show as degraded, naming it, while the other targets keep serving.
- `/health/ready` is not ready while a required node is pending or unavailable. An optional node that
  cannot serve shows as degraded and leaves the host ready.
- A provision step asks `ProvisioningGate` before it creates anything: creation runs outside
  Production, and in Production only with the source's consent (`AllowProductionDdl`) or
  `Koan:AllowMagicInProduction`. A store that already holds what it needs serves without either.

Data connectors become nodes as the data family is rebuilt on this graph; until then they keep their
own health contributors.

## Provider implementation contract

A provider that supports on-demand creation implements the existing Data instruction boundary for the
entity type:

```csharp
public Task<TResult> Execute<TResult>(Instruction instruction, CancellationToken ct = default)
{
    if (instruction.Name == DataInstructions.EnsureCreated)
    {
        // Create only the storage structure this provider owns.
    }

    // Return the provider-specific result or reject unsupported instructions.
}
```

The provider remains responsible for idempotency, concurrency, authorization, and backend-specific
DDL/creation restrictions. Koan does not turn a provider without this instruction into a provisioning
provider by reflection or convention.

## What qualifies for recovery

The current document-store recovery boundary recognizes a bounded set of missing-structure signals,
including familiar missing table, collection, keyspace, relation, object, and index messages. This is
a pragmatic correction path, not a universal database-error taxonomy.

Consequences:

- unrelated provider failures are rethrown unchanged;
- a provider that does not implement `IInstructionExecutor<TEntity>` is not retried;
- provisioning is attempted once and the original operation is retried once;
- a provisioning failure is surfaced as an `InvalidOperationException` naming the entity type and
  retaining the provisioning exception as its inner exception;
- this path does not promise transactional DDL, rollback, fleet-wide migration ordering, or safe
  production schema evolution.

## Application use

For ordinary entities, there is no provisioning API to call:

```csharp
public class Todo : Entity
{
    public required string Title { get; init; }
}

await new Todo { Title = "Ship the meaningful slice" }.Save(ct);
```

The selected provider decides whether this operation needs creation, performs its supported behavior,
and reports its participation through the normal Data health and runtime-fact surfaces.

Use explicit migrations or backend administration when your deployment requires reviewed DDL,
cross-version coordination, destructive changes, data backfills, or a privilege boundary that forbids
application-owned creation.

## Inspection and correction

- The startup report lists each node with its state, and one warning block names the nodes that are not
  ready with their reasons and corrections.
- Data health reports inactive providers as non-critical and participating providers as critical.
- `/.well-known/Koan/facts` and the equivalent MCP facts projection describe the same composed runtime
  decisions; package presence alone is not evidence that a route is active.
- A node timeout, missing instruction support, or provider creation failure remains explicit.
  Koan does not silently switch providers or report an unqualified success.

## Related references

- [Data Core package](../../../src/Koan.Data.Core/README.md)
- [Core package](../../../src/Koan.Core/README.md)
- [Entity access and streaming](../data/entity-access-and-streaming.md)
- [Runtime facts](../../engineering/runtime-facts.md)
