---
type: REFERENCE
domain: ai
title: "Add model-powered operations"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-28
  status: demonstrated
  scope: Wave 8 Ai facade, declarative IAiWork verbs, dual Cloud/CLI endpoints, GLM provider, Koan:Providers switchboard, transient retry and provider failure shape, HTTP/SSE projection, and dual-tier (hermetic wire plus opt-in live) connector verification
---

# Add model-powered operations

Use Koan AI when application code needs chat, structured extraction, evaluation, embedding, OCR,
image generation, speech, reranking, or multi-step agents and playbooks — while referenced providers
own native protocol, CLI subprocess, and model mechanics. `AddKoan()` compiles the provider topology,
probes available local and CLI runtimes, and reports which sources became active.

## Shortest path

Install `Sylin.Koan.AI` and one or more AI connectors. Local Ollama, in-process ONNX, and local
subscription CLIs (`claude`, `codex`, `gemini` / `agy`) work without API keys; Cloud HTTP endpoints
activate when an API key is configured:

```powershell
dotnet add package Sylin.Koan.AI
dotnet add package Sylin.Koan.AI.Connector.Ollama
```

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize today's orders."));
```

With Ollama listening on its conventional endpoint (or an authenticated CLI in Development), no
provider registration or manual endpoint wiring is required. To pin an explicit Ollama placement:

```json
{
  "Koan": {
    "Ai": {
      "Ollama": {
        "Endpoints": ["http://ollama.internal:11434"],
        "DefaultModel": "llama3.2"
      }
    }
  }
}
```

`ConnectionStrings:Ollama` is the alternative form for one server. `Endpoints` may list several servers: each is a
child of the `ai:ollama` node, the source serves while any of them does, and a call goes to the first that serves, in
the order listed. `auto` is allowed only alone. Both forms, or `auto` in a list, is refused rather than guessed at: the
host still starts, and the `ai:ollama` node is Misconfigured with a correction. A leftover `Koan:Ai:Sources` entry is
refused the same way, its correction naming the list setting: the named provider's node is Misconfigured, or, if it names no known provider, the
`ai.sources.refused` fact is rejected with the correction.

## The `Ai` facade

`Ai` (`Koan.AI.Ai`) is the application entry point across text, structured extraction, evaluation,
embeddings, vision, speech, and generative media:

```csharp
string answer = await Ai.Chat("Which orders need attention?", ct);
float[] vector = await Ai.Embed("priority customer escalation", ct);

await foreach (var delta in Ai.Stream("Explain the fulfillment delay.", ct))
    Console.Write(delta);

var draft = await Ai.Understand<DraftReply>(ticketNotes, ct: ct);
var verdict = await draft.CustomerMessage.Verify(against: ticketNotes, ct: ct);

byte[] poster = await Ai.Imagine("Warm morning botanical market stall, editorial illustration", ct);
```

Additional verbs on `Ai` include `ChatResult`, `ImagineArtifact`, `Edit`, `Speak` / `SpeakArtifact`,
`Transcribe`, `Ocr`, `Describe`, `Classify`, `Rerank`, `Translate`, `Moderate`, and `Render`.
Availability depends on an active source advertising that capability; Koan fails unsupported verbs
correctively rather than faking support.

For Entity-aware embeddings and nearest-neighbor retrieval, continue to
[Vector search](vector.md). `[Embed]` adds automatic vector synchronization to Entity saves,
`Entity.Ai` provides type-scoped `Search`, `SearchScored`, and `Embed`, and `[Searchable]` /
`Entity.Search` (`Entity.Where(...).Search`) provides progressive full-text and hybrid search.

### Rerank documents (`Ai.Rerank`)

`Ai.Rerank` scores documents against a query and returns them highest first. The in-process ONNX
connector is the shipped provider that implements it, so with `Koan:Ai:Onnx:ModelPath` set it runs on
the local CPU with no extra configuration
([AI-0049](../../decisions/AI-0049-in-process-cpu-rerank-in-the-onnx-connector.md)):

```csharp
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

RankedDocument[] ranked = await Ai.Rerank(
    "domestic feline pets",
    ["Quarterly tax filing", "Cats and kittens as indoor pets", "Bread fermentation"],
    new RerankOptions { TopN = 2, Threshold = 0.2 },
    ct);
// Each RankedDocument carries Index (position in the input), Document, and Score (0..1 on ONNX).
```

`RerankOptions` also carries `Source`, `Model`, and `VendorOptions`; `Ai.RerankResult(...)` returns the
same documents with `Model` and `Latency`. Select the source with `RerankOptions.Source`,
`Ai.Scope(rerank: "onnx")`, or `"Ai.Rerank": "onnx"` under `Koan:Providers`. Without a dedicated model,
ONNX re-scores with the embedding model (cosine similarity); set `Koan:Ai:Onnx:RerankModelPath` (plus
`RerankVocabPath` and `RerankMaxTokens`, default `512`) to a WordPiece cross-encoder for sharper
relevance. Each call records one `Rerank` step in `AiReceipt` with provider, model, and latency, and no
token counts. See the [ONNX package](../../../src/Connectors/AI/Onnx/README.md) for model limits.

### Reasoning effort and thinking budgets

`ChatOptions` carries two provider-neutral reasoning controls beside `Think`
([AI-0048](../../decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md)):
`Effort` (`AiReasoningEffort`: `Minimal`, `Low`, `Medium`, `High`, `Max`) and `ThinkingBudgetTokens`.
No `VendorOptions` are needed:

```csharp
using Koan.AI;
using Koan.AI.Contracts.Options;

string plan = await Ai.Chat("Plan the warehouse move step by step.", new ChatOptions
{
    Effort = AiReasoningEffort.High,
    ThinkingBudgetTokens = 4096
}, ct);
```

Each hosted adapter translates what its API accepts and ignores the rest:

| Provider | `Effort` | `ThinkingBudgetTokens` / `Think` |
|---|---|---|
| `anthropic` | `output_config.effort`: `Minimal` and `Low` send `low`, then `medium`, `high`, `max` | A budget above 0, or `Think = true`, sends `thinking` `{ type: enabled, budget_tokens }` (1024 when no budget is given); `Think = false` suppresses it |
| `openai`, `glm` | `reasoning_effort`: `minimal`, `low`, `medium`, `high` (`Max` sends `high`) | Ignored |
| `gemini` | `gemini-3*` models: `thinkingConfig.thinkingLevel` (`MINIMAL` to `HIGH`, `Max` sends `HIGH`). Other models, when no budget is given: `thinkingBudget` 512, 1024, 8192, 16384, 24576 | `thinkingConfig.thinkingBudget` (values from `-1`); on `gemini-3*` only when no `Effort` is given. `Think` is ignored |

When thinking or reasoning effort is active, Anthropic and OpenAI drop mapped `Temperature` and `TopP`
unless you pass them in `VendorOptions`. A `VendorOptions` `thinkingConfig` replaces Gemini's mapping,
and a vendor `output_config` member wins over Anthropic's. Ollama maps only `Think`; CLI endpoints and
the other local engines ignore all three.

## Sandboxed multimodal attachments (`AiAttachment`)

Pass images, PDFs, audio, or text payloads uniformly through `AiAttachment`:

```csharp
var photo = AiAttachment.FromFile("receipt.png");
var doc = AiAttachment.FromBytes(pdfBytes, "application/pdf", "invoice.pdf");

string summary = await Ai.Chat("Extract total and vendor.", [photo, doc], ct: ct);
var invoice = await Ai.Understand<InvoiceSummary>("Parse this invoice.", [doc], ct: ct);
```

Entities backed by `MediaEntity` (`Sylin.Koan.Media.Core`) or `IStorageObject` (`Sylin.Koan.Storage`)
also expose `.ToAttachment(ct)` and `.Understand<T>(ct)` via `Sylin.Koan.Data.AI`.

When a request with `Vision` or `PdfIn` attachments routes to a local CLI adapter (`openai-cli`,
`anthropic-cli`, `gemini-cli`, `agy`), `CliAttachmentSandbox` materializes attachments into an isolated
temporary directory outside the repository, passes safe sandbox paths to the CLI subprocess, and
deletes the temporary directory on disposal.

## Declarative AI work (`IAiWork<TIn, TOut>`)

Declare typed extraction targets, judges, image/speech generators, tool-calling agents, and
playbooks as ordinary C# types using `[Prompt("...")]` and `Ai` work base classes:

### Typed understanding and `[AiCache]`

`Ai.Understand<T>` (and `entity.Understand<T>`) projects a compiled JSON Schema (`AiShape<T>`),
validates the result against data annotations and `IValidatedAiOutput`, and runs one bounded repair
retry if validation fails. An answer that finished `Refused`, `Blocked` or `Length` is not repaired: it fails with
that `AiFailureKind` (`Length` is `Truncated`). One that still does not parse after the repair fails as
`InvalidResponse`. Add `[AiCache(seconds)]` to cache deterministic `Understand<T>` or
`AiJudge` results:

```csharp
using Koan.AI;

[AiCache(300)]
[Prompt("Draft a concise triage summary and reply for the support ticket.")]
public record DraftReply(string Summary, string CustomerMessage);

var draft = await Ai.Understand<DraftReply>(ticketBody, ct: ct);
var fromEntity = await ticket.Understand<DraftReply>(ct: ct);
```

### Grounded evaluation (`AiJudge` and `.Verify(against:)`)

Evaluate outputs with `Ai.Judge(...)`, the fluent `candidate.Verify(against: reference)` helper, or
declarative `AiJudge` / `AiJudge<TIn>` classes:

```csharp
[Prompt("Evaluate whether support ticket '{Subject}' is safe customer correspondence.")]
[AiEvaluator(PassAbove = 0.75, RejectBelow = 0.25)]
public class SafetyGate : AiJudge<Ticket>;

JudgeVerdict gate = await SafetyGate.Judge(ticket, ct);
JudgeVerdict grounding = await draft.CustomerMessage.Verify(against: ticket.Description, ct: ct);
// grounding.Disposition: Passed | Rejected | Uncertain
```

When an in-process ONNX adapter (`Sylin.Koan.AI.Connector.Onnx`) is active, `Ai.Judge` runs local
System-1 evaluation first (using a configured cross-encoder `EvaluatorModelPath`, or bi-encoder
Joint-Embedding Verification over the loaded embedding session). If System-1 returns
`JudgeDisposition.Uncertain` and `EscalateUncertain` is enabled (the default), Koan automatically
escalates to System-2 structured LLM evaluation when a Chat adapter is active.

### Media generation (`AiImage<T>`, `AiSpeech<T>`, and `.SaveTo(...)`)

Declare reusable image and speech generators and persist artifacts straight into a `MediaEntity`:

```csharp
[Prompt("Vibrant farmer's market illustration for {Name}: {Description}")]
[AiMedia(AspectRatio = "16:9")]
public class ProducePoster : AiImage<Produce>;

PosterAsset saved = await ProducePoster.Render(produce, ct).SaveTo(new PosterAsset
{
    Name = $"{produce.Id}.png",
    Title = produce.Name
}, ct);
```

`Ai.ImagineArtifact(...)` and `AiSpeech<T>.Speak(...)` follow the same `AiMediaArtifact` /
`.SaveTo<TMedia>(...)` pattern.

### Tool-calling agents (`AiAgent`, `[Tools<...>]`, `.InSession(...)`)

Bind an `AiAgent` to governed Entity tools (supplied by `Sylin.Koan.Mcp` via `IAiToolProvider`)
and run bounded multi-step loops with optional `AiSession` persistence:

```csharp
[Tools<Plot, Reminder, Produce>]
[Prompt("You are the Garden Steward. Answer member questions using live garden state.")]
public class GardenSteward : AiAgent, IConfiguredAi
{
    public static void Configure() => MaxSteps<GardenSteward>(6);
}

string reply = await GardenSteward.Ask("Which beds need watering?", User, ct);
AiTraced<string> traced = await GardenSteward.InSession(sessionId).AskTraced(prompt, User, ct);
```

Agents execute tools through the same `[Access]` and tenant gates as external MCP clients.

### Receipts, usage, and concurrency

The AI layer records one `AiStepReceipt` around every adapter call, plain `Ai.Chat` and `Ai.Stream` included:
the provider, the model, tokens in and out when the provider reports them, and the latency. `Kind` is the verb
(`Chat`, `Stream`, `Embed`, `Imagine`, ...) and `Name` is what the call was for (`Understand<T>`, `Judge`), or
the verb when nothing named it.

- A provider that reports no usage (Ollama) declares it, and its receipts carry `UsageReported = false` with
  empty counts, never zero.
- A failed call's receipt carries `Failure`: the most specific failure kind (`Truncated`, `RateLimited`,
  `Unauthenticated`, ..., or `Cancelled`).
- Each source admits at most `MaxConcurrent` calls at once (a CLI 2, Ollama `MaxConcurrentRequests`); a stream holds
  its place until it ends or its reader stops.

### Models, vendor options, and media

- A request that names no model runs the source's default model for the verb (`Koan:Ai:<Provider>:DefaultModel`).
  A signed-in CLI with no default answers with its own.
- `VendorOptions` lay over the provider's request: a value replaces the member of the same name, an object merges
  member by member, and null removes the member. `model` and `stream` are refused with `InvalidRequest`: name the
  model on the request, and call `Ai.Stream` to stream.
- Media in a message are read once for every provider (`AiMedia.Of`): bytes, a `data:` URI, base64 on an image or
  PDF part, or an http(s) link passed through to a provider that fetches it. A missing or generic MIME type is
  sniffed from the bytes (PNG, JPEG, GIF, WebP, PDF).

### Playbooks, durable checkpoints, and live tracing (`AiPlaybook<TIn, TOut>`, `RunDurable`, `Ai.Traced`, `StreamAiTrace`)

Compose multi-step workflows in `AiPlaybook<TIn, TOut>` with `AiPlaybook.Step(...)` and capture
step-level provider, model, token, and latency receipts (`AiReceipt`), or stream live progress over
SSE via `Sylin.Koan.AI.Web`. Through `AmbientStepBridge`, `AiPlaybook.Step(...)` emits `step.started`
and `step.completed` trace events, automatically updates durable progress and checkpoints on any
enclosing `JobContext.Step(...)` execution, and participates in crash-resumable `AiPlaybook.RunDurable(runId, ...)`
(persisting `PlaybookRunRecord` step checkpoints when `Sylin.Koan.Data.AI` is referenced so restarted
runs resume from completed steps):

```csharp
[Mcp("Prepare a harvest listing, grounding check, and poster")]
public class HarvestListingStudio : AiPlaybook<Produce, HarvestPackage>
{
    public override Task<HarvestPackage> Execute(Produce produce, CancellationToken ct = default)
        => Run(produce, ct);

    public static async Task<HarvestPackage> Run(Produce produce, CancellationToken ct = default)
    {
        var listing = await AiPlaybook.Step("understand", token => produce.Understand<MarketListing>(ct: token), ct);
        var check = await AiPlaybook.Step("verify", token => listing.Story.Verify(against: produce.Description, ct: token), ct);
        var poster = await AiPlaybook.Step("render", token => ProducePoster.Render(produce, token).SaveTo<PosterAsset>(ct: token), ct);
        return new HarvestPackage(listing, check, poster.Id);
    }
}

AiTraced<HarvestPackage> traced = await AiPlaybook.RunTraced(
    token => HarvestListingStudio.Run(produce, token), ct);

// Or run crash-resumably with PlaybookRunRecord checkpoints:
var durable = await AiPlaybook.RunDurable($"harvest-{produce.Id}",
    token => HarvestListingStudio.Run(produce, token), ct);

// In an ASP.NET Core controller (Sylin.Koan.AI.Web):
// return this.StreamAiTrace(token => HarvestListingStudio.Run(produce, token), ct);
```

### Sensitivity boundaries (`[Privileged]`, `[AllowClassifiedAi]`, `[Secret]`)

By default, Koan excludes `[Privileged]` and `[Classified]` (`[Pii]`, `[Phi]`, `[Pci]`, `[Secret]`)
Entity properties from `[Prompt]` templates, `Understand<T>`, and `[Embed]`/`[Embedding]` payloads.
Declare `[AllowClassifiedAi]` on a property, entity, or AI work type to opt non-`WriteOnly`
classified/privileged fields into AI workflows; `[Secret]` (`WirePolicy.WriteOnly`) is forbidden
unconditionally even with `[AllowClassifiedAi]`. Both compile-time analyzers (`KOAN006` and `KOAN012`)
and runtime execution enforce this exact rule — see
[Field classification and cross-surface access](../identity/field-classification-and-access.md).

## Connectors: Cloud HTTP, local CLI, and local engines

| Package | Endpoint(s) | Capabilities & activation |
|---|---|---|
| `Sylin.Koan.AI.Connector.OpenAI` | `openai` (Priority 52) + `openai-cli` via `codex` (Priority 31) | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, Embed, `Imagine`/`Edit`, Transcribe, Speak (`codex` supports Chat, Streaming, Vision, PdfIn, JsonSchema, `Imagine`) |
| `Sylin.Koan.AI.Connector.OpenAI` (same package) | `glm` (Priority 49): GLM from Zhipu AI / Z.ai | Chat, Streaming, Vision, Tools, and Embed on the mainland endpoint only; requires a GLM key, otherwise inactive |
| `Sylin.Koan.AI.Connector.Anthropic` | `anthropic` (Priority 51) + `anthropic-cli` via `claude` (Priority 32, options `Koan:Ai:AnthropicCli`) | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools (`claude` supports Chat, Streaming, Vision, PdfIn, JsonSchema) |
| `Sylin.Koan.AI.Connector.Gemini` | `gemini` (Priority 50) + `gemini-cli` via `gemini` (Priority 30, options `Koan:Ai:GeminiCli`) + `agy` via `agy` (Priority 29, options `Koan:Ai:Agy`) | Chat, Streaming, Vision, AudioIn, PdfIn, JsonSchema, Tools, Embed, Nano Banana `Imagine`/`Edit` (`gemini-cli` supports Chat, Streaming, Vision, PdfIn, `Imagine`; `agy` supports Chat, Vision, PdfIn, JsonSchema, `Imagine`) |
| `Sylin.Koan.AI.Connector.ComfyUi` | `comfyui` (Priority 55) | Local workflow `Imagine` and `Edit`; auto-probes port `8188` |
| `Sylin.Koan.AI.Connector.Onnx` | `onnx` (Priority 60) | In-process `Embed`, System-1 `Evaluate`, and `Rerank`; requires `Koan:Ai:Onnx:ModelPath` |
| `Sylin.Koan.AI.Connector.Ollama` | `ollama` | Local/container `Chat`, `Streaming`, `Embed`, `Vision`, `Tools`, `JsonSchema`, model management |
| `Sylin.Koan.AI.Connector.LMStudio` | `lmstudio` | Local LM Studio on the OpenAI wire: `Chat`, `Streaming`, `JsonSchema`, `Embed` |
| `Sylin.Koan.AI.Connector.LlamaCpp` | `llamacpp` | Local `llama-server` on the OpenAI wire: `Chat`, `Streaming`, `JsonSchema`, `Embed` |

CLI endpoints (`openai-cli`, `anthropic-cli`, `gemini-cli`, `agy`) are gated in Production unless their consent is set
(`Koan:Ai:OpenAiCli:AllowInProduction`, `Koan:Ai:AnthropicCli:AllowInProduction`,
`Koan:Ai:GeminiCli:AllowInProduction`, `Koan:Ai:Agy:AllowInProduction`) or the switchboard names the CLI source (`Koan:Providers:Ai` or
`Koan:Providers:Ai.<Verb>`). Outside Production an installed, signed-in CLI is usable, so developers can run with
zero API keys. A CLI is signed in only by a sign-in file it keeps; a key, configured or in the process environment,
is passed to the CLI as its credential but never signs it in, so with a key and a signed-out CLI the keyed cloud source wins.

The `Koan.AI.Cli` sub-layer owns what every CLI shares: the process (`ICliProcessRunner` starts it and hands back
stdout as lines, then the exit with its code and its stderr, bounded at `Redactor.CaptureLimit` and redacted of
the secrets passed to the child; cancellation kills the process tree), the attachment sandbox, executable
resolution, the static check compose reads (`CliReadinessProbe.Check`: the executable resolves and one of the
sign-in indicators its adapter declares is present; it starts no process) and the readiness probe at reach (the
same, and the executable answers `--version`). A CLI adapter declares its vendor's install directories and sign-in
indicators on a `CliProfile` (a `~/` there is the host's CLI home: `Koan:Ai:Cli:Home`, else the host's
`USERPROFILE`/`HOME` setting, else the process's profile folder; a child started for another home receives it as its
home variable), and renders its prompt with the layer's `AiTranscript` (role-labelled turns) and
`AiInstructed` (the tool envelope, its parser and the schema instruction). CLI sources offer tools through that
instructed envelope and do not advertise `Tools`; `claude`, `codex` and `gemini` stream their JSON-lines output,
while `agy` prints its answer whole, so the layer answers a stream request to it with one chunk. A non-zero exit is an
`AdapterFailureException` carrying the exit code and the redacted stderr; CLI adapters log nothing. Register an
`ICliProcessRunner` (for example `Koan.AI.Testing.ScriptedCliRunner`) to replace the real process in specs.

### Election

Each verb (`Chat`, `Embed`, `Imagine`, `Edit`, `Transcribe`, `Speak`, `Rerank`, `Evaluate`, `Ocr`, `Render`) elects
one source at startup, in this order:

1. Configuration: `Koan:Providers:Ai.<Verb>`, else `Koan:Providers:Ai` for every verb the named source supports.
   These are the only keys; `<Verb>` is one of the verbs above, matched case-insensitively. A
   `Koan:Providers:Ai.<Name>` whose name is not a verb is a `Rejected` `ai.elected.<name>` fact listing the verbs,
   and elects nothing. The removed keys `Koan:Ai:Provider`, `Koan:Ai:Providers:*`, `Koan:Ai:{Chat,Embed,Ocr}:Source`
   and `Koan:Providers:Ai:<Name>` are each a `Rejected` `ai.configuration.refused` fact naming the key that
   replaced it, and elect nothing.
   An unknown source, or one that does not support the verb, leaves that verb without a source: its fact is
   `Rejected` with a correction naming the sources that do, and a call of the verb fails with it. A named source that
   cannot be reached stays elected, and its node reports unhealthy.
2. A local check of static facts: a required key resolves, a route is configured or discovered, a CLI's
   executable resolves and it is signed in by its own indicators. Compose starts no CLI process; the CLI's probe
   runs at reach.
3. Among usable sources, a signed-in subscription CLI first, then the highest `Priority`.

There is no `Transport` option: the switchboard names the source.

### GLM (Zhipu AI / Z.ai)

`glm` is a second provider id inside the OpenAI package: no extra package, its own options, its own source,
and its own `AiEndpointDescriptor`, so it appears in `GET /ai/sources` and in the startup facts. It is
inactive until a key exists, looked up in this order: `Koan:Ai:Glm:ApiKey`, the `GLM_API_KEY`
environment variable, then `ZHIPU_API_KEY`. Every key, with its default:

```json
{
  "Koan": {
    "Ai": {
      "Glm": {
        "ApiKey": "<your GLM key>",
        "BaseUrl": "https://open.bigmodel.cn/api/paas/v4",
        "DefaultModel": "glm-5.1",
        "VisionModel": "glm-5.3-flash",
        "EmbeddingModel": "embedding-3",
        "Priority": 49,
        "RequestTimeoutSeconds": 120
      }
    }
  }
}
```

- **Endpoints.** The mainland endpoint is `https://open.bigmodel.cn/api/paas/v4` (default). For the
  international Z.ai endpoint set `BaseUrl` to `https://api.z.ai/api/paas/v4`. Requests go to
  `{BaseUrl}/chat/completions` and `{BaseUrl}/embeddings`; the `/api/paas/v4` segment is kept as configured.
- **Capabilities are only what GLM documents.** `Chat`, `Streaming`, `Tools`, and `Vision`
  (an image-bearing request that names only the text default is sent with `VisionModel`). `Embed`
  (`embedding-3`, 2048 dimensions) exists only off `api.z.ai`, whose API reference lists no embeddings
  route: there the `glm` adapter does not embed, so embedding never routes to it. `JsonSchema` is not advertised: GLM documents `response_format` `text` and `json_object` only, so a
  requested schema is sent as `json_object` plus an instruction, guided but not provider-enforced.
  Image generation, editing, transcription, speech, and model listing are not served.
- **Routing.** Target it per call with `ChatOptions.Source`, per async flow with `Ai.Scope`, or for the
  whole host with `Koan:Providers:Ai`:

```csharp
using Koan.AI;
using Koan.AI.Contracts.Options;

string reply = await Ai.Chat("Summarize today's orders.", new ChatOptions { Source = "glm" }, ct);

using (Ai.Scope("glm"))
{
    DeliveryPlan plan = await Ai.Chat<DeliveryPlan>("Plan tomorrow's delivery route.", ct);
}

public sealed record DeliveryPlan(string Route, int Stops);
```

```json
{ "Koan": { "Providers": { "Ai": "glm" } } }
```

The model ids, response formats, and documentation links GLM's capabilities rest on are recorded, with the date
they were verified, in the [OpenAI package technical notes](../../../src/Connectors/AI/OpenAI/TECHNICAL.md).

## Routing and the `Koan:Providers` switchboard

Pin a default AI source or per-verb overrides in configuration using the unified `Koan:Providers`
switchboard (both dotted `Ai.Imagine` and nested `Ai:Imagine` forms are supported):

```json
{
  "Koan": {
    "Providers": {
      "Ai": "anthropic-cli",
      "Ai.Understand": "openai",
      "Ai.Imagine": "gemini",
      "Ai.Judge": "onnx"
    }
  }
}
```

Inspect and switch active sources at runtime through `Ai.Sources` or per async call flow with
`Ai.Scope`:

```csharp
var endpoints = Ai.Sources.All();       // all Cloud, CLI, and local endpoints + states
Ai.Sources.Select("gemini", "Imagine"); // pin Imagine to gemini at runtime
Ai.Sources.Reset();                     // return every verb to the source startup elected

using (Ai.Scope(chat: "ollama", imagine: "comfyui"))
{
    var answer = await Ai.Chat("Keep this request local.");
}
```

Explicit source/model/endpoint intent wins. Koan retries only the transient hosted-provider statuses
described under [Transient retry and provider failures](#transient-retry-and-provider-failures); it does
not promise budget enforcement, rate limiting, or cost routing unless a separately documented capability
implements it.

## Pipeline middleware (`IAiMiddleware`)

Wrap chat, streaming, and embedding calls with cross-cutting policy (redaction, quota checks, prompt
audit, test interception) without replacing the pipeline. Implement only the methods you need; the
others pass through:

```csharp
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

public sealed class AuditMiddleware(ILogger<AuditMiddleware> log) : IAiMiddleware
{
    public async Task<AiChatResponse> Prompt(
        AiChatRequest request,
        Func<AiChatRequest, CancellationToken, Task<AiChatResponse>> next,
        CancellationToken ct = default)
    {
        var response = await next(request, ct);
        log.LogInformation("AI chat answered by {Adapter}", response.AdapterId);
        return response;
    }
}

public sealed class AuditModule : KoanModule
{
    public override void Register(IServiceCollection services) => services.AddAiMiddleware<AuditMiddleware>();
}
```

`AddAiMiddleware<T>()` registers a singleton; the first registered is outermost, and registering the same
type twice has no effect. Middleware wraps `IAiPipeline.Prompt`, `Stream`, and `Embed` outside the
built-in cache, trace, and routing, so `Ai.Chat`, `Ai.Stream`, `Ai.Embed`, and `Ai.Understand<T>` pass
through it. Protocol verbs that call adapters directly (`Ai.Rerank`, `Ai.Imagine`, `Ai.Transcribe`,
`Ai.Speak`, `Ai.Judge` System-1) do not.

## Transient retry and provider failures

Every hosted HTTP connector (`openai`, `glm`, `anthropic`, `gemini`) builds its `HttpClient` through one
owner in `Sylin.Koan.AI` (`Koan.AI.Resilience`): a retry handler over `SocketsHttpHandler`. Policy binds
from `Koan:Ai:Retry`; every key is shown with its default:

```json
{
  "Koan": {
    "Ai": {
      "Retry": {
        "Enabled": true,
        "MaxAttempts": 3,
        "MaxDelaySeconds": 30,
        "BaseDelayMilliseconds": 1000
      }
    }
  }
}
```

- **What retries.** Only HTTP `429`, `503`, and Anthropic's `529`. No other status and no network exception
  is retried. `MaxAttempts` counts total sends (3 means one send plus at most two retries; range 1 to 10).
- **How long it waits.** The provider's `Retry-After` (delta-seconds or HTTP-date), then `retry-after-ms`;
  without a hint, `BaseDelayMilliseconds` doubled per retry. Every wait is capped by `MaxDelaySeconds`.
  Waits run through the host `TimeProvider` and observe cancellation. `RequestTimeoutSeconds` on a connector
  bounds the whole exchange, waits included.
- **When it does not retry.** `Enabled = false`; a request body that cannot be replayed; and never once
  response headers of a success have been returned, so a stream that has started is never resent and a
  failure inside it is not retried.
- **Failure shape.** Every non-2xx answer, and an `error` event inside a `200` SSE stream, becomes a
  `Koan.Core.Failures.AdapterFailureException`, the failure type every adapter family shares. It carries `Kind`
  (the core `AdapterFailureKind`), `Meaning.FamilyKind` (an `AiFailureKind` where the AI family refines the kind),
  `NativeCode` (the bounded, redacted vendor code, else the HTTP status), `RetrySafe`, `RetryAfter`, and `NodeId`
  (the provider's node, for example `ai:openai`). Its message is corrective: it names the HTTP status, the attempt
  count where retry applies, and the configuration key or environment variable to set, and never contains a
  credential or the upstream body.

| `Kind` | Meaning |
|---|---|
| `Unauthenticated` | The provider rejected this application's credentials (401 or a vendor "invalid key" code) |
| `Forbidden` | Credentials understood but the account, key, or quota may not do this (403, quota or billing codes) |
| `RateLimited` | 429, or a vendor rate-limit code |
| `Overloaded` | 503, 529, or a vendor overloaded/unavailable code |
| `InvalidRequest` | 400, 409, 413, 415, 422 |
| `InvalidResponse` | A success that breaks its contract: an empty body, no embedding or image, or a typed answer that does not parse |
| `NotFound` | 404, for example an unknown model |
| `Unknown` | Any other failure, including unrecognized stream errors |

The AI family refines `InvalidRequest` with `AiFailureKind` in `Meaning.FamilyKind`: `Blocked` (the provider's
safety filter stopped the prompt or the answer), `Refused` (the model declined) and `Truncated` (the answer stopped
at the output limit; raise `ChatOptions.MaxTokens` or shorten the prompt). Repeating the same request does not
help, so none is retry-safe; none means the credential was refused.

```csharp
using Koan.AI;
using Koan.AI.Resilience;
using Koan.Core.Failures;

try
{
    string answer = await Ai.Chat("Summarize today's orders.", ct);
}
catch (AdapterFailureException failure) when (failure.Kind == AdapterFailureKind.RateLimited)
{
    // failure.NodeId and failure.RetryAfter say which provider and how long to wait.
}
```

Deliberately not done: no retry after a stream has started, and no retry of any other status or of a network
exception. A stream from the OpenAI wire (LM Studio, llama.cpp) ends with a final `AiChatChunk` that
carries complete `ToolCalls`, `Finish` and usage; the other adapters move onto the same stream tools as they are
rebuilt. Tool calling, including the `AiAgent` multi-turn loop, runs through non-streaming `Chat`. GLM answers HTTP 429 for both rate
limits and an exhausted balance, and the shared classifier reads the status, so both surface as `RateLimited`.

## HTTP projection (`Sylin.Koan.AI.Web`)

Add `Sylin.Koan.AI.Web` and keep the same `AddKoan()` bootstrap. The routes, all under `/ai`:

| Method and route | Purpose |
|---|---|
| `GET /ai/health` (anonymous), `GET /ai/adapters`, `GET /ai/models`, `GET /ai/capabilities` | Projection state, active adapters, model inventory, capabilities |
| `GET /ai/sources`, `POST /ai/sources/select` | Runtime Cloud/CLI/local endpoint discovery (including `glm`) and live selection or reset; selecting an unregistered source answers `404` (word `absent`), a source whose node does not serve or that lacks the verb answers `409` (word `unready`) |
| `POST /ai/chat`, `POST /ai/chat/stream` | Chat; the stream carries text deltas over server-sent events |
| `POST /ai/embeddings` | Provider-neutral embeddings (there is no `/ai/embed` route) |
| `POST /ai/ocr` | Multipart image OCR, bounded by `Koan:AI:Web:MaxOcrFileBytes` |
| `POST /ai/adapters/{adapterId}/models/{install\|refresh\|flush}` | Explicit model management, off unless enabled |

`this.StreamAiTrace(...)` on `ControllerBase` streams `AiTraceEvent` progress over SSE.

Authentication is required in Production unless `Koan:AI:Web:AllowAnonymousInProduction` or
`Koan:AI:Web:RequireAuthentication` decides otherwise, and `Policy` and `ModelManagementPolicy` name optional
authorization policies. The projection adds no quotas, rate limiter, or CORS policy; compose those through
ASP.NET Core / Koan Web policies before exposing AI routes outside a trusted boundary.

A hosted provider failure on `POST /ai/chat`, `POST /ai/embeddings`, or before the first byte of
`POST /ai/chat/stream` answers one Problem. A credential failure is a `502`, not a `401`: the caller did
nothing wrong, the server is misconfigured.

| `AdapterFailureException.Kind` | Status | Problem word |
|---|---|---|
| `Unauthenticated`, `Forbidden` | `502` | `provider-unauthenticated`, `provider-forbidden` |
| `RateLimited` | `429` with `Retry-After` (the provider's hint, else `Koan:Ai:Retry:MaxDelaySeconds`) | `provider-rate-limited` |
| `Overloaded` | `503`, with `Retry-After` when the provider sent one | `provider-overloaded` |
| `InvalidRequest` | `400` | `provider-invalid-request` |
| `NotFound`, `Unknown` | `502` | `provider-not-found`, `provider-failed` |

The corrective detail (which key to set, the attempt count), the node (`node`) and the vendor error code
(`providerCode`) appear only in Development (`KoanEnv.Gate.DevelopmentOnly`); elsewhere the Problem carries one generic sentence. No
credential or upstream body ever reaches the response. A failure after a stream has opened ends the stream, because
its status line is already sent. Other exceptions are not mapped.

## Verifying against live providers

Hosted connectors are certified in two tiers, so the claim "OpenAI, Anthropic, Gemini, and GLM work" rests on
evidence rather than on a stub of the code's own making:

1. **Hermetic wire suites, on every ratchet, no key.** One project per connector under
   `tests/Suites/AI/Connectors` (`Koan.AI.Connector.OpenAI.Tests`, which also holds GLM,
   `Koan.AI.Connector.Anthropic.Tests`, `Koan.AI.Connector.Gemini.Tests`) talks real HTTP to a loopback Kestrel
   server and asserts what crossed the wire (method, path, headers, exact JSON, SSE framing) and what came back:
   chat, streaming, tool-call loop, structured output, embeddings, `429`/`503` retry with recorded delays, the
   `401` failure shape, and activation through a real `AddKoan()` host. `Koan.AI.Web.Tests` proves the Problem
   mapping above.

   ```powershell
   dotnet test tests/Suites/AI/Connectors/Koan.AI.Connector.OpenAI.Tests/Koan.AI.Connector.OpenAI.Tests.csproj -p:NuGetAudit=false
   pwsh -NoProfile -File scripts/green-ratchet.ps1 -CoreOnly
   ```

2. **Opt-in live cells, with your own keys (the Live tier, on demand only).** The same projects hold `[Trait("Category","LiveAi")]` cells that
   self-skip unless `KOAN_AI_LIVE=1` and the provider key are both present, so the ratchet never spends a token
   even on a machine whose environment holds real keys. Each cell sends a one-line prompt with at most 64 output
   tokens. `scripts/verify-ai-live.ps1` runs them, one provider at a time:

   ```powershell
   pwsh scripts/set-ai-live-keys.ps1                           # writes the git-ignored local/.env.ai
   pwsh scripts/verify-ai-live.ps1                             # every provider that has a key
   pwsh scripts/verify-ai-live.ps1 -Provider glm,anthropic -NoBuild
   pwsh scripts/verify-ai-live.ps1 -RecordSanitizedFixtures    # also writes and scans sanitized fixtures
   ```

   Keys come from `OPENAI_API_KEY`, `ANTHROPIC_API_KEY`, `GEMINI_API_KEY` (or `GOOGLE_API_KEY`), and
   `GLM_API_KEY` (or `ZHIPU_API_KEY`), in the process environment or in `local/.env.ai`; the script refuses an
   env file that git does not ignore and never prints a key. It prints which providers were skipped, then a table
   of provider, operation, model, latency, tokens in and out, and result, and exits non-zero when a provider
   with a key fails. With `-RecordSanitizedFixtures` each cell routes through the loopback server's recording
   proxy, which writes one JSON fixture per exchange under
   `tests/Suites/AI/Connectors/<project>/Fixtures/Recorded/<provider>` with credential, organization, project,
   and cookie headers removed and IP addresses and key-shaped tokens replaced; the script then scans them and
   fails if anything key-shaped remains. For a Z.ai international key set `Koan__Ai__Glm__BaseUrl` to
   `https://api.z.ai/api/paas/v4`; the GLM embedding cell skips there because that endpoint documents no
   embeddings route. Create dedicated low-limit keys and revoke them afterwards.

Run these scripts alone: every project builds into one shared output path.

## Startup and failures

- Each source is a node `ai:<id>` in the host's adapter graph. A referenced source that election did not choose
  shows as inactive; an elected one counts for readiness. An explicit placement that cannot be satisfied leaves the
  source's node unavailable with the reason.
- Startup records which source won each verb as `Election` facts `ai.elected.<verb>` (for example
  `ai.elected.chat`, `ai.elected.embed`, readable at `/.well-known/Koan/facts` and `koan://facts`), each with its
  reason (`configured`, `signed-in-cli`, `priority`), and logs one `ai.election` boot line. `AddInMemoryAi()`
  elects its double through `Koan:Providers:Ai`, so its reason is `configured`. A
  configured source that is unknown or lacks the verb does not stop startup: the verb's fact is `Rejected` with the
  correction, and a call of that verb fails with it.
- Every call goes through its source's node `ai:<id>`: a source whose node does not serve (no credential, refused by
  the environment gate) refuses the call with the node's reason and correction, before the adapter is called.
- `Ai.IsAvailable` and `Ai.TryResolve()` are optional host probes. Required operations without an
  active capable source fail correctively.
- Hosted provider HTTP failures surface as `AdapterFailureException` after bounded transient retry (see above).
  A CLI subprocess failure is an `AdapterFailureException` naming its source's node; a cancellation stays an
  `OperationCanceledException`.
- `Koan:Ai` never automatically redacts, authorizes, or encrypts prompts, attachments, or outputs.

## Related reading

- [Entity data](../data/index.md)
- [Vector search](vector.md)
- [MCP and agent-facing surfaces](../agents/index.md)
- [GardenCoop Market Day sample](../../../samples/journeys/GardenCoop/04-MarketDay/README.md)
- [OpenAI package](../../../src/Connectors/AI/OpenAI/README.md) · [Anthropic package](../../../src/Connectors/AI/Anthropic/README.md) · [Gemini package](../../../src/Connectors/AI/Gemini/README.md)
- [ComfyUI package](../../../src/Connectors/AI/ComfyUi/README.md) · [ONNX package](../../../src/Connectors/AI/Onnx/README.md) · [Ollama package](../../../src/Connectors/AI/Ollama/README.md)
