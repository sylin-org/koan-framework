# Agent instructions for Koan Framework

Work as a direct, constructive collaborator. Challenge architecture when a simpler owner or stronger
semantic boundary exists. Once a decision is accepted, carry it consistently through code, tests,
samples, facts, and documentation.

## Product objective

Koan is the opinionated meta-framework for agentic, data-driven .NET applications. It should help
humans and coding agents take an application from V0 to V1 in meaningful small steps. Application
code reads as business; framework pillars own composition, backend negotiation, lifecycle, and
explanation.

The canonical application grammar is:

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();
var app = builder.Build();
await app.RunAsync();
```

```csharp
public class Todo : Entity;
[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

## Architectural laws

- `Entity` is the first-class application language and IntelliSense discovery surface.
- References make capabilities available; `AddKoan()` compiles generated semantic modules once.
- Capability accessors (`.Job`, `.Ai`, `.Events`, `.Lifecycle`) follow one anatomy (ARCH-0135): C# 14 extension members
  delivering a stateless verb struct; verbs are short inside the facade, qualified in the flat
  namespace; an operation whose subject is the instance reads as the entity's own verb.
- `EntityDescriptor`, `AiWorkRegistry`, and `RegistrySourceGenerator` compile structural discovery,
  attribute metadata, and `KOAN001`–`KOAN009` compile-time checks so NativeAOT runs reflection-free.
- AI capability routing honors the unified `Koan:Providers` switchboard (`Data`, `Vector`, `Storage`,
  `Cache`, `Ai`, `Ai.Imagine`) across local (`Onnx`, `Ollama`, `LMStudio`, `LlamaCpp`, `ComfyUi`),
  zero-key subscription CLIs (`claude`, `codex`, `agy` / `gemini`), and Cloud HTTP (`OpenAI`,
  `Anthropic`, `Gemini`), recording step telemetry in `AiReceipt`.
- `[Mcp("...")]` projects Entities, domain-verb Entity methods, `AiPlaybook`, and `AiAgent` through
  the same `[Access]`, automatic scope-dimension isolation, and `[Classified]` rules as HTTP.
- A functional assembly normally owns one domain-named `KoanModule`. Identity derives from standard
  package/assembly identity; do not invent a second Koan ID.
- Contracts consumed across modules live in isolated Core, Abstractions, or Contracts assemblies
  without a functional module.
- Core owns generic composition law. Pillars own semantic policy and runtime chokepoints. Adapters own
  mechanics and capability declarations. Applications own business intent.
- Structural discovery, contribution ordering, and provider election compile once per host shape.
  Runtime operations consume immutable plans.
- Same syntax does not imply backend parity. When a store lacks a capability, a framework mechanism
  or contributor supplies it when possible, or the framework warns once and proceeds; it fails fast
  only when the caller or declaration marks it `Required` (for example `[Index(Required = true)]`,
  an explicit transaction/capability demand, or unsupported explicit configuration).
- Koan methods are async by nature: a method returning `Task`/`IAsyncEnumerable` keeps its plain
  name — the `Async` suffix is never used on Koan surfaces (`Save()`, `Query()`, `Recover()`;
  match `Entity`).
- Cross-cutting capabilities contribute to each affected pillar only when the functional module is active.
- Prefer standard .NET hosting, DI, options, health, assembly, MSBuild, and NuGet concepts before
  creating a Koan-specific part.
- Complexity centralized at one owner is acceptable; the same complexity distributed across consumers is not.
- Environment posture is a named decision, never a raw `IsDevelopment()` / `IsProduction()` read.
  A convenience that is risky only in production declares a `KoanMagic` and passes it to `KoanEnv.Gate`
  (Production is the gate, so it still runs in Staging, Test, and CI); a surface that must not exist
  outside development uses `KoanEnv.Gate.DevelopmentOnly`, which nothing unlocks. Diagnostics may read
  the environment directly. A guard spec enumerates every exception — see ARCH-0128.

## Application patterns

Prefer Entity statics and instance verbs:

```csharp
var todo = await new Todo { Title = "Ship it" }.Save();
var same = await Todo.Get(todo.Id);
var open = await Todo.Query(item => !item.Done);
await todo.Remove();
```

Jobs are Entities that own business work:

```csharp
public class Review : Entity, IKoanJob<Review>
{
    public static Task Execute(Review review, JobContext context, CancellationToken ct) => ...;
}
```

Communication expresses intent:

```csharp
await order.Events.Raise<OrderApproved>(ct);
await order.Transport.Send(ct);
```

Events mean something happened to the Entity. Transport distributes an isolated copy of current
Entity state. Persistence knows neither. Both terminals are local-first and lift pointwise over
finite Entity collections and lazy streams.

## Compatibility boundary

Koan 2.0 is the stable .NET 10 release train.

Koan 2.x is the compatibility train. Every active packable project sits on it and owns its own
published version on NuGet, derived statelessly from NuGet `.nuspec` commit provenance and the Git
DAG so a package advances only when its own sources, a shared build input, or one of its dependencies
changes ([BUILD-0075](docs/decisions/BUILD-0075-stateless-provenance-per-package-releases.md)).
Bounded dependency ranges, not matching version numbers, keep a package mix coherent. The generated
`docs/reference/product-surface.md` projects that inventory and remains the authority for capability
maturity and evidence; maturity labels do not select package publication.

Never hand-edit a package version. Merging to `main` (or running `Release` workflow dispatch) releases
only the packages changed since what `nuget.org` already holds; follow
[the release playbook](docs/engineering/nuget-publishing.md).

## Module authoring

Create a `KoanModule` only for real registration, one-time startup, or reporting responsibility:

```csharp
public sealed class BillingModule : KoanModule
{
    public override void Register(IServiceCollection services)
        => services.AddSingleton<InvoicePolicy>();
}
```

Do not add manual framework registration to application `Program.cs`, parallel activation metadata,
process-global service providers, repository/service ceremony around ordinary Entity operations, or
provider-specific behavior without a capability boundary.

## Evidence and diagnostics

- Use focused integration tests through a real `AddKoan()` host for composition behavior.
- Read startup facts before guessing.
- Use `/health/live` and `/health/ready` for liveness/readiness.
- `/.well-known/Koan/facts` and `koan://facts` project the same runtime decisions.
- `AiReceipt` projects per-step AI provider, model, token, and latency telemetry.
- `koan.lock.json` records static composition drift.
- Every active sample must reach one meaningful result and prove the projections it advertises.
- Run focused owner/consumer checks during a slice. Reserve the full release ratchet for an explicit
  certification boundary.

## Documentation authority

Current guidance is:

- `docs/MEMORY.md`, which indexes the rest and holds durable working conventions;
- `README.md` and `llms.txt`;
- `docs/toc.yml` and its linked pages;
- `samples/README.md` and graduated samples;
- `docs/reference/product-surface.md`;
- source and focused tests.

Initiatives, assessments, plans, proposals, and archives are engineering evidence, not alternate
application patterns. ADRs are dated records and remain unchanged unless the task explicitly owns a
decision update.

The application-facing skill surface is `.agents/skills`: `$koan` builds, extends, repairs, and
proves an application; `$koan-explain` explains one without changing anything; `$koan-upgrade` moves
an older application to current Koan. Choose by outcome — see
[agent skills](docs/guides/agent-skills.md).

Before changing production code, follow `.codex/skills/explore/SKILL.md`: map the business intent,
layers, existing contracts/options/constants, closest pattern, exact owner, failure boundary, and
focused proof before editing.
