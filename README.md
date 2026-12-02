# Koan

**Write with intent. Koan makes it real.**

[![Release](https://github.com/sylin-org/koan-framework/actions/workflows/release.yml/badge.svg?branch=main)](https://github.com/sylin-org/koan-framework/actions/workflows/release.yml)
[![NuGet](https://img.shields.io/nuget/v/Sylin.Koan.App.svg?label=NuGet&color=004880)](https://www.nuget.org/packages/Sylin.Koan.App)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4)

**The opinionated .NET 10 meta-framework for agentic, data-driven applications—convention over ceremony for humans and coding agents alike.**

What normally explodes into 18 files of `.NET` glue (`DbContext`, migrations, repository interfaces, DTO mappers, manual tenant query filters, vector sync, raw LLM SDK wrappers, and duplicate MCP tool classes) is **one 15-line `Entity` and `AddKoan()`**:

```csharp
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

```csharp
using Koan.Core;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddKoan();

var app = builder.Build();
await app.RunAsync();
```

**A package reference is the intent.** Reference Koan's web bundle and SQLite connector, and `Todo` becomes a persisted, queryable HTTP API at `/api/todos`—no repository layer, no `DbContext`, no manual endpoint mapping, no provider wiring.

---

## 30-Second Run (Zero `.csproj`, Zero Docker, Zero API Keys)

You only need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

### Option A — Single-file API (no `.csproj` at all)

```powershell
dotnet run samples/quickstart/app.cs -- --urls http://localhost:5000
```

Create a `Todo` and read it back in another shell:

```powershell
Invoke-RestMethod -Method Post -Uri http://localhost:5000/api/todos `
  -ContentType application/json -Body '{"title":"Ship something useful"}'

Invoke-RestMethod http://localhost:5000/api/todos
```

Stop the app, start it again, and repeat the `GET`. Your `Todo` is still there in SQLite, with `[Required]` validation and `[Version]` optimistic concurrency (`ETag` / `If-Match`) active out of the box—see [the single-file quickstart](samples/quickstart/README.md).

### Option B — Full-stack Agentic App (Zero-Key CLI + Local ONNX + DuckDB)

```powershell
dotnet run --project samples/journeys/GardenCoop/04-MarketDay
```

[GardenCoop Market Day](samples/journeys/GardenCoop/04-MarketDay/README.md) boots a multi-tenant cooperative app with SQLite, local in-process `ONNX` embeddings and System-1 grounding verification, `SqliteVec` semantic search, `DuckDB` analytics, `Koan.Media` poster storage, governed MCP tools, and an AI switchboard that automatically detects any already signed-in subscription CLI (`claude`, `codex`, `agy` / `gemini`), local `Ollama` / `ComfyUI`, or configured cloud API key—with zero Docker and zero API keys required to start.

### Option C — Scaffold your own project

```powershell
dotnet new install Sylin.Koan.Templates
dotnet new koan-web -o TodoApi      # or koan-agent, koan-semsearch, koan-console
cd TodoApi
dotnet run -- --urls http://localhost:5000
```

Already have an ASP.NET Core app? [Bring Koan into an existing ASP.NET Core application](docs/getting-started/adopt-existing-app.md) at one boundary without touching the rest.

---

## Watch One Idea Grow

Today it is a local SQLite API. Tomorrow it needs semantic and keyword search, tenant isolation, governed agent tools, and multimodal AI workflows. **The code keeps saying `Todo` (or `Produce`)**—never rewriting into a second architecture.

### 1. Persistence, Hygiene, Search & Relationships

```csharp
[Searchable]
public class Todo : Entity, IConfiguredEntity
{
    [Trim, Required, Unique]
    public string Title { get; set; } = "";
    public bool Done { get; set; }
    public TodoStatus Status { get; set; } = TodoStatus.Open;

    [Parent<Project>(OnDelete = DeleteBehavior.Cascade)]
    public string? ProjectId { get; set; }

    [Ttl, ExpiresAfter("30d")]
    public DateTimeOffset ExpiresAt { get; set; }

    public static void Configure() => Lifecycle
        .Rule(t => t.Title, t => t.Title.Length >= 3, "Title must be at least 3 characters.")
        .States(t => t.Status, s => s
            .Initial(TodoStatus.Open)
            .On("complete", from: TodoStatus.Open, to: TodoStatus.Done, stamp: t => t.Done = true)
                .Emits(ctx => new TodoCompleted(ctx.Current.Id)));
}
```

```csharp
var todo = await new Todo { Title = "  Ship it  " }.Save();
var open = await Todo.Where(item => !item.Done);
var titles = await Todo.Where(item => !item.Done).Select(item => new { item.Id, item.Title });
var anyOpen = await Todo.Where(item => !item.Done).Exists();
var next = await Todo.Where(item => !item.Done).Sort("-CreatedAt").Page(1, 20);
await Todo.Mutate(todo.Id, m => m.Set(t => t.Done, true));
await EntityContext.Atomic(async ct => await todo.Transition("complete", ct: ct));
```

### 2. Add Semantic (`[Embed]`) + Progressive Full-Text (`[Searchable]`) Search

Add `Sylin.Koan.Data.AI`, an embedding runtime (`Onnx`, `Ollama`, `OpenAI`, or `Gemini`), and a vector store (`SqliteVec`, `InMemory`, `PgVector`, `RedisVector`, `MongoAtlasVector`, `Qdrant`, `Milvus`, `Weaviate`, `Chroma`, `Elasticsearch`, or `OpenSearch`) — or keep `[Searchable]` on `Sylin.Koan.Data.Core` alone for 3-tier progressive search (`hybrid` → `native-fts` on SQLite `FTS5`, PostgreSQL `tsvector`, MySQL/MariaDB `FULLTEXT`, and MongoDB `` `$text` `` → `portable-filter` with `SearchQueryParser` phrase/prefix/exclusion syntax, weighted BM25, and 12-word `<mark>` snippets across all 14 adapters):

```csharp
[Embed("{Title}")]
public class Todo : Entity
{
    [Searchable]
    public string Title { get; set; } = "";
    public bool Done { get; set; }
}
```

Query by meaning or exact ranked keywords using the Entity's own vocabulary:

```csharp
var byMeaning = await Todo.Ai.Search("something quick to finish before lunch", s => s.Top(5));
var byWords = await Todo.Search("\"finish before\" lunch* -weekend", limit: 5);
var openMatches = await Todo.Where(t => !t.Done).Search("lunch", limit: 5);
```

With `Sylin.Koan.Web`, `TodosController` automatically exposes `GET /api/todos/search?q=...`, `POST /api/todos/{id}/{verb}` for `Lifecycle.States(...)` transitions, selective `?with=project` expansion, a zero-build live typed browser client (`GET /_koan/client.mjs` & `/_koan/client.d.ts`, plus C# `KoanEntityClient<TEntity>`), the Unified Development Studio (`GET /_koan` via `Sylin.Koan.Web.Admin`), and truthful [OpenAPI 3.1](docs/capabilities/web/openapi.md) contracts via `Sylin.Koan.Web.OpenApi` — with `[Access]` and `EntityAccess<T>` rules enforced on every hit.

### 3. One Entity Spine, Two Governed Doors (HTTP + MCP)

Add `Sylin.Koan.Mcp`, `Sylin.Koan.Tenancy`, and `[Access]` / `[Mcp]` (plus `[Command]` for idempotent command endpoints with `Idempotency-Key` protection):

```csharp
[CurrentTenant]
[Access(read: Access.Authenticated, write: "steward")]
[Mcp("Work the team intends to finish", Name = "todo")]
public class Todo : Entity
{
    [Searchable]
    public string Title { get; set; } = "";
    public bool Done { get; set; }

    [Privileged]
    public decimal InternalEstimateHours { get; set; } // plaintext & queryable; hidden from MCP/SSE/AI

    [Secret]
    public string? WebhookSecret { get; set; }         // encrypted at rest; write-only, never echoed on REST

    [Pii]
    public string? AssigneeEmail { get; set; }         // encrypted at rest; authorized REST only unless [AllowClassifiedAi]

    [Mcp("Mark a todo item complete with an optional completion note")]
    public Task<Todo> Complete(string? note = null, CancellationToken ct = default)
    {
        Done = true;
        return this.Save(ct);
    }
}

[Command("POST /api/todos/{TodoId}/escalate"), Access(write: "steward"), Mcp("Escalate a todo item")]
public record EscalateTodo(string TodoId, string Reason) : ICommand<Todo>
{
    public async Task<Outcome<Todo>> Run(CancellationToken ct) { /* EntityContext.Atomic / Hold */ }
}
```

Now both HTTP callers and MCP clients (`STDIO` or Streamable HTTP `POST /mcp`) share the exact same model, `[CurrentTenant]` isolation, `[Access]` authorization, `EntityAccess<T>` row parity (across REST, MCP domain verbs, Analytics, Vector, and SSE), `[Privileged]` / `[Classified]` (`[Pii]`, `[Secret]`) wire policies, and domain-verb or state-machine tool projection (`todo_complete`, `todo_search`, `todo_semantic_search`, `[Command]` routes, and governed CRUD)—no mirrored DTOs and no duplicate MCP handler classes. See [State machines](docs/capabilities/data/state-machines.md), [Commands and atomicity](docs/capabilities/data/commands-and-atomicity.md), and the [MCP recipe](docs/recipes/let-an-agent-use-my-app.md).

### 4. Declarative AI Playbooks, System-1/2 Verification, Images & Agents

Add `Sylin.Koan.AI` and declare typed AI workflows directly against your Entities:

```csharp
[Prompt("Vibrant farmer's market chalkboard illustration for {Name}: {Description}")]
public class ProducePoster : AiImage<Produce>;

public record MarketListing(string Headline, string Story, decimal SuggestedPriceUsd);

[Mcp("Prepare a grounded Market Day listing and chalkboard poster")]
public class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public override async Task<HarvestPackage> ExecuteAsync(Produce item, CancellationToken ct = default)
    {
        var listing = await item.Understand<MarketListing>(ct: ct);
        var check = await listing.Story.Verify(against: item.Description, ct: ct);
        var poster = await ProducePoster.Render(item, ct).SaveTo(new PosterAsset { Title = item.Name }, ct);
        return new HarvestPackage(listing, check, poster.Id);
    }
}

[Tools<Plot, Reading, Reminder, Produce>]
[Mcp("Ask the Garden Steward about plots, moisture readings, reminders, and harvest produce")]
[Prompt("You are the co-op Garden Steward helping members prepare for Market Day.")]
public class GardenSteward : AiAgent;
```

- `item.Understand<MarketListing>()` extracts schema-validated structured outputs without prompt boilerplate.
- `story.Verify(against: item.Description)` runs fast local System-1 `ONNX` evaluation (~2 ms, zero token cost) and escalates only `Uncertain` cases to a configured System-2 LLM, recording both steps in `AiReceipt`.
- `GardenSteward.InSession(sessionId).AskTraced(prompt, User)` maintains `Entity`-backed multi-turn `AiSession` memory over governed `[Tools<...>]` and domain-verb `[Mcp]` methods.
- **Dual Cloud + Zero-Key Subscription CLI Transports & `Koan:Providers` Switchboard:** `Sylin.Koan.AI.Connector.Anthropic`, `.OpenAI`, and `.Gemini` each contribute both Cloud HTTP endpoints (`Priority` 50–52) and sandboxed local CLI endpoints (`claude`, `codex`, `agy` / `gemini` at `Priority` 30–32), alongside local `Onnx`, `Ollama`, `LMStudio`, `LlamaCpp`, and `ComfyUi`. Switch providers per pillar or AI capability in configuration with zero code changes:

```json
{
  "Koan": {
    "Providers": {
      "Data": "postgres",
      "Vector": "qdrant",
      "Storage": "local",
      "Ai": "anthropic-cli",
      "Ai.Imagine": "gemini"
    }
  }
}
```

---

## Why Koan Works (For Humans and Coding Agents)

1. **10:1 Context-Window Compression = Reliability.** Instead of scattering one concept across 18 files of repository interfaces, DI setup, mappers, tenant filters, and tool wrappers, the whole intent fits on one screen. Humans review diffs in business language; coding agents hit first-pass accuracy without blowing their context budget.
2. **One `Entity` Spine, Two Governed Doors.** HTTP (`EntityController<T>` + OpenAPI 3.1 + `[Command]`) and MCP (`[Mcp]`) project from the same compiled shape. `[Access]`, `EntityAccess<T>` row parity (across REST, MCP domain verbs, Analytics, Vector, and SSE), `[CurrentTenant]`, `[Version]`, and `[Privileged]` / `[Classified]` (`[Pii]`, `[Secret]`) field policies are defined once and enforced everywhere.
3. **Sovereign-to-Cloud Continuum & Full Entity Lifecycle.** Start with zero keys and zero containers (`SQLite`, `SqliteVec`, `DuckDB`, in-process `ONNX`, and signed-in `claude` / `codex` / `agy` CLIs), declare `Lifecycle.States(...)`, `[RenamedFrom]` schema evolution, `[Unique]`, `[Ttl]`/`[ExpiresAfter]`, `Entity.Schedule.Every(...)`, transactional-outbox side effects (`KoanOutboxEntry`), crash-resumable `JobContext.Step` / `AiPlaybook.RunDurable` checkpoints, and auto-GC `BlobRef` / `MediaRef` attachments, then flip `Koan:Providers` (`Data`, `Vector`, `Storage`, `Ai`, `Ai.Imagine`) to PostgreSQL/MongoDB/SQL Server, PgVector/Qdrant/Milvus, and Cloud HTTP LLMs without rewriting application code.
4. **Compile-Time Guardrails & NativeAOT.** `KOAN001`–`KOAN016` Roslyn analyzers catch invalid `[Classified]` prompt/embedding leaks (`KOAN006`, `KOAN012`), conflicting sensitivity attributes (`KOAN013`), invalid `[Ttl]` or `DeleteBehavior.SetNull` declarations (`KOAN014`–`KOAN015`), invalid `[RenamedFrom]` aliases (`KOAN016`), missing `[Mcp]` on `[Tools<T>]` (`KOAN008`), and broken `{Property}` templates (`KOAN009`) at compile time. Source-generated `EntityShapeRegistry` (`GeneratedEntityShapeSpec<T>`), `AiWorkRegistry`, and `RegistrySourceGenerator` keep startup compiled and NativeAOT-ready ([NativeAOT deployment boundary](docs/reference/operations/native-aot.md)), while `KoanWebTestHost` exercises the real HTTP + data pipeline in milliseconds.
5. **Magic With Receipts.** Every automatic composition decision is inspectable at build time (`koan.lock.json`), at boot, in the Unified Development Studio (`GET /_koan`), over HTTP (`/.well-known/Koan/facts`), over MCP (`koan://facts`), on probes (`/health/live`, `/health/ready`), and per AI workflow (`AiReceipt` step trace, provider, tokens, latency).

---

## How Koan Compares

| Stack | Strength | Trade-off vs. Koan |
|---|---|---|
| **ASP.NET Core + Aspire + `Microsoft.Extensions.AI` + MCP C# SDK** | Unopinionated, composable Microsoft wire primitives and local orchestration. | You assemble `DbContext`, repositories, tenant filters, vector sync, `[Access]` parity, and MCP tool wrappers yourself across every feature. Koan runs *inside* ASP.NET Core and compiles those conventions once from `Entity`. |
| **Wolverine (+ Marten)** | Terse .NET vertical slices, CQRS message handlers, and strong Postgres/Marten integration. | Optimized around message pipelines and PostgreSQL/Marten; Koan centers a store-portable `Entity` spine across 12+ data/vector stores with integrated HTTP + MCP governance, `[Pii]` crypto, Canon intake, and multimodal `IAiWork` (`Understand<T>`, `Verify`, `AiImage`, `AiAgent`, `AiPlaybook`). |
| **ABP Framework** | Mature enterprise modular templates, permissions, and multi-tenancy over EF Core/DDD. | Heavy 6–8 project solution scaffolding and repository/app-service ceremony; Koan keeps a single-project (or single-file `.cs`) domain footprint that coding agents and small teams can hold in one view. |
| **Encore (`Encore.ts` / `Encore.go`)** | Clean TypeScript/Go backend framework with declarative infra primitives and local tracing. | Targets TS/Go infra primitives rather than a rich `.NET 10` Entity ActiveRecord spine with `[Pii]` field encryption, Canon record reconciliation, dual HTTP+MCP governance, and System-1/2 AI verification. |
| **Convex** | Reactive TypeScript functions and built-in document DB with instant developer velocity. | Hosted, proprietary cloud runtime and lock-in; Koan gives comparable developer velocity in sovereign, self-hosted, NativeAOT-capable `.NET 10` over standard databases you own. |

---

## State Your Need, Not Package IDs

Tell Koan (or your coding agent) what the application should do — *"search by meaning"*, *"let people sign in"*, *"bind the SQL tables we already have"*, *"store photos on S3"*. The [Outcome Quick-Router](docs/reference/capability-map.md#outcome-quick-router-start-here) turns that need into recipes, a **Recommended Default Stack**, and the **Additional Supported Engines** you can swap in without touching Entity code. The same routing ships as data in [`docs/reference/outcomes.json`](docs/reference/outcomes.json), and a running app shows it in the Development Studio (`GET /_koan`) under **Capabilities & Needs**: what this host composed, which recipes are active, partial, or available, and the install lines and agent prompt for the next step.

One Entity grammar spans paradigms: flat SQL tables you already own through the Columns layout (CoreOnly-proven on SQLite and DuckDB), document stores, vector indexes, and AI and agent surfaces. Moving between them changes a package reference, configuration, and at most the Entity's storage declaration (data moves through verified Cutover), with each backend's real guarantees negotiated and reported rather than assumed. [Read the overview](docs/getting-started/overview.md).

---

## Explore Capabilities

| You want to… | Explore… |
|---|---|
| Store, query (`Where`, `[Searchable]`), relate (`[Parent<T>]`), transition (`Lifecycle.States`), or run atomic commands | [Data capabilities](docs/capabilities/data.md) · [Search](docs/capabilities/data/search.md) · [State machines](docs/capabilities/data/state-machines.md) · [Commands & atomicity](docs/capabilities/data/commands-and-atomicity.md) |
| Expose REST APIs, `[Command]` routes, or truthful OpenAPI 3.1 contracts | [Web capabilities](docs/capabilities/web.md) · [OpenAPI 3.1](docs/capabilities/web/openapi.md) |
| Search by meaning (`[Embed]`), keywords (`[Searchable]`), or compose AI workflows | [AI capabilities](docs/capabilities/ai.md) · [Semantic search](docs/capabilities/ai/semantic-search.md) |
| Run background work (`Entity.Schedule.Every`), or exchange commit-safe events | [Work and integration](docs/capabilities/work.md) |
| Establish identity, `[Access]`, `EntityAccess<T>` parity, `[CurrentTenant]`, or `[Privileged]` / `[Pii]` / `[Secret]` protection | [Trust and isolation](docs/capabilities/trust.md) |
| Cache data, attach `BlobRef` / `MediaRef` files with post-commit GC, or produce media derivatives | [State and content](docs/capabilities/state.md) |
| Let agents discover and use entities, state transitions, `[Command]` tools, and playbooks via MCP | [Agent surfaces](docs/capabilities/agents.md) |
| Reconcile messy arrivals from several sources into trusted records | [Trusted records (Canon)](docs/capabilities/records.md) |
| Verify (`KoanWebTestHost`), observe, publish NativeAOT, and harden for production | [Operations](docs/capabilities/operations.md) |

---

## Agents Can Help You Build It

Koan publishes coding-agent workflows for building, extending, repairing, explaining, and upgrading applications (`koan`, `koan-explain`, `koan-upgrade`, and `koan-create-adapter`).

Start with a business outcome:

> Add semantic search over task titles and expose a governed `todo_complete` MCP tool. Keep existing HTTP routes.

Or ask for a read-only explanation:

> Why was this data or AI provider selected?

```text
Business outcome
  → capability and constraints
  → exact Sylin.Koan.* packages and deployment choices
  → working recipe
  → observable proof (/.well-known/Koan/facts + tests)
```

The [capability tree](docs/capabilities/index.md) routes from outcomes to actionable recipes. Installed packages ship version-matched docs on disk, and [Koan’s agent workflows](docs/guides/agent-skills.md) keep coding agents anchored to exact package IDs and live runtime proof.

---

## Shared Platform Foundations

Platform teams can package approved capabilities, compatible versions, lifecycle policies, and diagnostics into internal Koan bundles and `KoanModule`s. New contributors get clean patterns; architects get executable conventions; coding agents get one consistent application vocabulary—while the organization retains ownership of its contracts, extension points, and compatibility promises.

---

## Magic With Receipts: Inspect What Composed

| Evidence | What it tells you |
|---|---|
| `koan.lock.json` | Referenced-module composition and drift recorded at build time |
| Startup output | Runtime provider selections, AI endpoint probes, and dependency failures |
| `/.well-known/Koan/facts` | Redacted runtime composition decisions and active providers |
| `koan://facts` | The same composition evidence projected through MCP |
| `/health/live` & `/health/ready` | Process liveness and required dependency readiness |
| `AiReceipt` | Step-by-step AI playbook/agent provider, model, token, and latency trace |

```powershell
Invoke-RestMethod http://localhost:5000/.well-known/Koan/facts
```

---

## Evaluate & Next Steps

Koan 2.0 is the stable .NET 10 release train. Capabilities and connectors carry individual maturity assessments—consult the [evaluated product surface](docs/reference/product-surface.md) when choosing a production baseline.

- [Build your first application](docs/getting-started/quickstart.md)
- [Explore capabilities](docs/capabilities/index.md)
- [Find a working recipe](docs/recipes/index.md)
- [Compose a whole solution](docs/capabilities/solutions.md)
- [Run complete applications](samples/README.md) ([FirstUse](samples/FirstUse/README.md) · [GardenCoop](samples/journeys/GardenCoop/README.md) · [PulseDesk](samples/applications/PulseDesk/README.md))
- [Understand the architecture](docs/architecture/index.md)
- [Find exact packages](docs/reference/capability-map.md)
- [Navigate documentation as an agent](llms.txt)

Koan is licensed under [Apache 2.0](LICENSE).

[Contributing](CONTRIBUTING.md) · [Support](SUPPORT.md) · [Security](SECURITY.md) · [Code of Conduct](CODE_OF_CONDUCT.md)
