---
type: REFERENCE
domain: framework
title: "What you can make with Koan today"
audience: [developers, architects, technical-leads, ai-agents]
status: current
last_updated: 2026-11-27
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: reviewed
  scope: human-readable outcome map over the generated 2.0 product surface
---

# One Entity. A lot of places to go.

Koan 2.0 is the stable release train behind every claim below.

Start with the idea:

```csharp
public class Todo : Entity;

[Route("api/todos")]
public class TodosController : EntityController<Todo>;
```

With the web application bundle and SQLite connector, those declarations become a durable,
queryable HTTP API. From there, add only what the application asks for. The code can keep talking
about `Todo`.

## Make it persistent and reachable

Entities can save, query, page, stream where the provider supports it, and travel through
conventional HTTP APIs. Start with durable local SQLite, or bring PostgreSQL, SQL Server,
CockroachDB, MySQL, MongoDB, CouchDB, Couchbase, Firebird, DuckDB (embedded analytics), or Redis
when the application needs their reach. Swap active pillar backends via `Koan:Providers` (`Data`,
`Vector`, `Storage`, `Cache`) without changing domain code.

[Explore data](data/index.md) · [Explore HTTP APIs](web/index.md)

## Give it work to do

Run Entity-owned jobs with progress, retries, cancellation, and schedules. Raise a business event or
send an Entity snapshot without beginning with a queue topology. Keep it in-process, or use RabbitMQ
when the message must cross a process boundary.

[Explore jobs, events, and communication](work/index.md)

## Let it recognize people—and boundaries

Add sign-in, authorization, durable identities, OAuth token issuance, tenant isolation (`[CurrentTenant]`),
and classified-field encryption (`[Pii]` / `[Classified]`). Google, Microsoft, and Discord providers
are available, along with a deterministic local identity provider for development and tests.

The same `[Access]` declaration governs what HTTP callers, MCP clients, and `AiAgent` tool calls are
allowed to see and do—and `KOAN006` prevents `[Classified]` properties from leaking into AI prompts.

[Explore identity and isolation](identity/index.md)

## Teach it to understand meaning—and act

Declare semantic (`[Embed]`) and full-text (`[Searchable]`) search directly on Entities (`Todo.Ai.Search`,
`Todo.Search`, `Todo.Where(...).Search(...)`), or compose typed AI workflows:

- **Structured extraction & grounding:** `await item.Understand<MarketListing>()` and
  `await story.Verify(against: item.Description)` (fast local System-1 `ONNX` evaluation cascading
  only `Uncertain` cases to System-2 LLMs).
- **Images, agents & playbooks:** `AiImage<T>` + `.Render(...).SaveTo(...)`, `AiAgent` with
  `[Tools<...>]` and `.InSession(...)`, and traced/SSE-streamed `AiPlaybook<TIn, TOut>` with
  step-level `AiReceipt` telemetry.
- **Dual Cloud + CLI + Local AI:** Local `Onnx`, `Ollama`, `LMStudio`, `LlamaCpp`, and `ComfyUi`
  compose alongside Cloud HTTP (`OpenAI`, `Anthropic`, `Gemini`) and zero-key signed-in subscription
  CLIs (`claude`, `codex`, `agy` / `gemini`), switched via `Koan:Providers:Ai` and `Koan:Providers:Ai.Imagine`.
- **Vector stores:** Start in memory or with embedded `sqlite-vec`; move to Qdrant, Milvus, Weaviate,
  Chroma, Elasticsearch, or OpenSearch when external reach makes sense.

[Explore AI and vector search](ai/index.md)

## Invite an agent in

```csharp
[Mcp("Work the team intends to finish", Name = "todo")]
public class Todo : Entity
{
    public string Title { get; set; } = "";
    public bool Done { get; set; }

    [Mcp("Mark a todo item complete")]
    public Task<Todo> Complete(CancellationToken ct = default)
    {
        Done = true;
        return this.Save(ct);
    }
}
```

Now an MCP client can discover and work with the same Entity, its domain-verb `[Mcp]` methods, and
any `[Mcp]` `AiPlaybook` or `AiAgent`. No mirrored agent model. No handwritten CRUD tool handlers.
Koan advertises only the operations and fields that caller is allowed to use.

[Explore agents and MCP](agents/index.md)

## Give it files, images, and memory

Bind Entities to local file storage, transform and serve images through named media recipes (`MediaEntity`,
`EntityReadController<PosterAsset>`), or add typed caching without changing ordinary Entity operations.
Cache can stay local, survive restart through the supported SQLite adapter, or move to another engine
after checking its current support status.

[Explore storage, media, and cache](state-content/index.md)

## Turn arrivals into trusted records

Canon can normalize and reconcile imperfect customer, device, account, or other arrivals into a
trusted Entity. Your code names the identity and business rules; Koan runs the deterministic
pipeline, persistence, lineage, audit, and optional HTTP projection.

[Explore Canon](canon/index.md)

## See what the application became

Health endpoints (`/health/live`, `/health/ready`), runtime facts (`/.well-known/Koan/facts`,
`koan://facts`), `AiReceipt` traces, OpenTelemetry, `koan.lock.json`, and `KoanTestHost` conformance
tests make Koan's choices visible. You can keep the short application code without treating the
framework as a black box.

[Explore testing and operations](operations/index.md)

## The honest edges

Koan 2.x is the .NET 10 compatibility train. It does not provision production infrastructure, promise
general cross-provider transactions or transparent failover, or manage backups and disaster recovery.
Provider-specific consistency, query, durability, and deployment limits still matter.

NativeAOT is supported and verified through compiled `EntityShape<T>`, `AiWorkRegistry`,
`RegistrySourceGenerator`, and `KOAN001`–`KOAN009` analyzers—see the
[NativeAOT deployment boundary](operations/native-aot.md) for the nightly-verified connector and
platform matrix.

This page is the human map. For exact package ownership, maturity, evidence, and support status, use
the generated [Koan product surface](product-surface.md).
