---
type: REFERENCE
domain: ai
title: "Add model-powered operations"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-11-28
framework_version: v2.0.0
validation:
  date_last_tested: 2026-11-27
  status: demonstrated
  scope: Wave 8 Ai facade, declarative IAiWork verbs, dual Cloud/CLI endpoints, Koan:Providers switchboard, and HTTP/SSE projection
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

`ConnectionStrings:Ollama` is the single-endpoint alternative. Configuring both forms fails startup
with a corrective error rather than guessing precedence.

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
`anthropic-cli`, `gemini-cli`), `CliAttachmentSandbox` materializes attachments into an isolated
temporary directory outside the repository, passes safe sandbox paths to the CLI subprocess, and
deletes the temporary directory on disposal.

## Declarative AI work (`IAiWork<TIn, TOut>`)

Declare typed extraction targets, judges, image/speech generators, tool-calling agents, and
playbooks as ordinary C# types using `[Prompt("...")]` and `Ai` work base classes:

### Typed understanding and `[AiCache]`

`Ai.Understand<T>` (and `entity.Understand<T>`) projects a compiled JSON Schema (`AiShape<T>`),
validates the result against data annotations and `IValidatedAiOutput`, and runs one bounded repair
retry if validation fails. Add `[AiCache(seconds)]` to cache deterministic `Understand<T>` or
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
    public override Task<HarvestPackage> ExecuteAsync(Produce produce, CancellationToken ct = default)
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
| `Sylin.Koan.AI.Connector.OpenAI` | `openai` (Priority 52) + `openai-cli` via `codex` (Priority 31) | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, Embed, `Imagine`/`Edit`, Transcribe, Speak (`codex` supports Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, `Imagine`) |
| `Sylin.Koan.AI.Connector.Anthropic` | `anthropic` (Priority 51) + `anthropic-cli` via `claude` (Priority 32) | Chat, Streaming, Vision, PdfIn, JsonSchema, Tools |
| `Sylin.Koan.AI.Connector.Gemini` | `gemini` (Priority 50) + `gemini-cli` via `gemini` or `agy` (Priority 30) | Chat, Streaming, Vision, AudioIn, PdfIn, JsonSchema, Tools, Embed, Nano Banana `Imagine`/`Edit` (`gemini`/`agy` CLI supports Chat, Streaming, Vision, PdfIn, JsonSchema, Tools, `Imagine`) |
| `Sylin.Koan.AI.Connector.ComfyUi` | `comfyui` (Priority 55) | Local workflow `Imagine` and `Edit`; auto-probes port `8188` |
| `Sylin.Koan.AI.Connector.Onnx` | `onnx` (Priority 60) | In-process `Embed`, System-1 `Evaluate`, and `Rerank`; requires `Koan:Ai:Onnx:ModelPath` |
| `Sylin.Koan.AI.Connector.Ollama` | `ollama` | Local/container `Chat`, `Streaming`, `Embed`, `Vision`, `Tools`, `JsonSchema`, model management |
| `Sylin.Koan.AI.Connector.LMStudio` | `lmstudio` | Local LM Studio OpenAI-compatible `Chat`, `Streaming`, `Embed` |
| `Sylin.Koan.AI.Connector.LlamaCpp` | `llamacpp` | Local `llama-server` `Chat`, `Streaming`, `Embed` |

CLI endpoints (`openai-cli`, `anthropic-cli`, `gemini-cli`) are gated in Production unless
`AllowCliInProduction = true` (or `Transport = "cli"`). When `Transport = "auto"` (default),
authenticated local CLIs activate automatically outside Production so developers can run with zero
API keys.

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
Ai.Sources.Reset();                     // restore baseline priorities and clear overrides

using (Ai.Scope(chat: "ollama", imagine: "comfyui"))
{
    var answer = await Ai.Chat("Keep this request local.");
}
```

Explicit source/model/endpoint intent wins. Koan does not promise automatic retry, budget
enforcement, rate limiting, or cost routing unless a separately documented capability implements it.

### Operate a changing source catalog

When an application manages runtime endpoint catalogs directly, resolve `IAiSourceControl` and
inspect before applying:

```csharp
var inspection = await sourceControl.InspectAsync(new AiSourceCandidate
{
    Provider = "lmstudio",
    Endpoint = candidateEndpoint
});

if (inspection.Available)
    sourceControl.Apply(candidateSource);
```

## HTTP projection (`Sylin.Koan.AI.Web`)

Add `Sylin.Koan.AI.Web` and keep the same `AddKoan()` bootstrap. The reference exposes:

- `GET /ai/health`, `GET /ai/adapters`, `GET /ai/models`, `GET /ai/capabilities`
- `GET /ai/sources` and `POST /ai/sources/select` (runtime Cloud/CLI/local endpoint discovery and live selection)
- `POST /ai/chat`, `POST /ai/chat/stream`, `POST /ai/embeddings`, `POST /ai/ocr`, and adapter model-management routes
- `this.StreamAiTrace(...)` on `ControllerBase` for streaming `AiTraceEvent` progress over SSE

The projection adds no authorization, quotas, retry policy, CORS policy, or universal error
translation. Compose those through ASP.NET Core / Koan Web policies before exposing AI routes
outside a trusted boundary.

## Startup and failures

- A referenced but unreachable local or unauthenticated CLI provider stays cleanly inactive. Invalid
  explicit placement fails startup.
- `Ai.IsAvailable` and `Ai.TryResolve()` are optional host probes. Required operations without an
  active capable source fail correctively.
- Provider HTTP, CLI subprocess, and cancellation failures remain visible to the caller.
- `Koan:Ai` never automatically redacts, authorizes, or encrypts prompts, attachments, or outputs.

## Related reading

- [Entity data](../data/index.md)
- [Vector search](vector.md)
- [MCP and agent-facing surfaces](../agents/index.md)
- [GardenCoop Market Day sample](../../../samples/journeys/GardenCoop/04-MarketDay/README.md)
- [OpenAI package](../../../src/Connectors/AI/OpenAI/README.md) · [Anthropic package](../../../src/Connectors/AI/Anthropic/README.md) · [Gemini package](../../../src/Connectors/AI/Gemini/README.md)
- [ComfyUI package](../../../src/Connectors/AI/ComfyUi/README.md) · [ONNX package](../../../src/Connectors/AI/Onnx/README.md) · [Ollama package](../../../src/Connectors/AI/Ollama/README.md)
