---
type: REFERENCE
domain: ai
title: "Add model-powered operations"
audience: [developers, architects, ai-agents]
status: current
last_updated: 2026-08-29
framework_version: v1.0.0
validation:
  date_last_tested: 2026-07-18
  status: demonstrated
  scope: AI runtime, prompt semantics, local provider composition, and HTTP projection
---

# Add model-powered operations

Use Koan AI when application code needs chat, embedding, OCR, image generation, speech, reranking, or another
declared capability—while referenced providers own native protocol and model mechanics. `AddKoan()` compiles the
provider topology and reports which providers and sources became active.

> **Maturity:** The provider-neutral runtime/contracts and the Ollama, LM Studio, llama.cpp, and ONNX providers are supported
> within the capability and deployment boundaries below. Prompt persistence and the HTTP projection
> remain separately demonstrated surfaces.

## Shortest path

Install the runtime and one provider. Ollama is the smallest conventional local example:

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

Console.WriteLine(await Client.Chat("Summarize today's orders."));
```

With Ollama listening on its conventional endpoint, no provider registration or configuration is required. If the
runtime is elsewhere, declare that exact placement:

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

`ConnectionStrings:Ollama` is the single-endpoint alternative. Configuring both forms is corrective startup failure,
not precedence guessing. See each provider package for its native runtime and model boundaries.

## Business-facing operations

`Client` is the application facade:

```csharp
string answer = await Client.Chat("Which orders need attention?");
float[] embedding = await Client.Embed("priority customer escalation");

await foreach (var delta in Client.Stream("Explain the fulfillment delay."))
    Console.Write(delta);
```

Other operations include OCR, image generation/editing, transcription, speech, description, classification,
structured extraction, reranking, translation, moderation, and video rendering. Availability depends on an active
provider that declares and implements the requested capability. Koan fails an unsupported operation; it does not
pretend every referenced provider supports every verb.

For Entity-aware embeddings and nearest-neighbor retrieval, continue to
[Vector search](vector.md). `[Embedding]` adds vector synchronization to ordinary Entity saves;
the `Entity.Ai` gateway delivers type-scoped `Search`, `SearchScored`, and `Embed` to every
Entity kind, and `Media.Ai.Embed(media)` remains the explicit one-off transformation. AI inference
and vector storage are separate provider choices even when one application workflow uses both.

## Declarative AI work and typed outputs

Declare AI judges, tool-calling agents, structured understanding targets, and composed playbooks directly over
domain types using `[Prompt("...")]` and `AiWork` primitives (`AiJudge`, `AiAgent`, `AiPlaybook`, and
`Ai.Understand<T>`):

```csharp
using Koan.AI;

[Prompt("Evaluate whether support ticket '{Subject}' is safe customer correspondence.")]
[AiEvaluator(PassAbove = 0.75, RejectBelow = 0.25)]
public sealed class SafetyGate : AiJudge<Ticket>;

[Prompt("Draft a concise triage summary and reply for the support ticket.")]
public sealed record DraftReply(string Summary, string CustomerMessage);

var verdict = await SafetyGate.Judge(ticket, ct);
var draft = await ticket.Understand<DraftReply>(ct: ct);
```

Compose multi-step workflows in `AiPlaybook<TIn, TOut>` and execute them with `AiPlaybook.RunTraced(...)` to capture
step-level provider, model, token, and latency receipts (`AiReceipt`).

> **Note:** Prompt composition value helpers (`Prompt.Create`, `Prompt.Parse`) remain available under `Koan.AI.Prompt`
> inside `Sylin.Koan.AI`. Database-persisted prompt catalogs are not part of the current surface.

## Multiple providers and explicit routing

Providers contribute adapters and logical sources to one compiled runtime plan. When one eligible route is obvious,
Koan uses it. Applications can constrain a category through configuration or an explicit call scope when multiple
routes express materially different intent:

```csharp
using (Client.Scope(chat: "ollama"))
{
    var answer = await Client.Chat("Keep this request on the local chat source.");
}
```

Explicit source/model/endpoint intent wins. Koan does not promise automatic retry, provider fallback, budget
enforcement, rate limiting, or cost routing unless a separately documented capability implements it.

### Operate a changing source catalog

Ordinary applications should keep automatic composition. When an application genuinely owns a runtime endpoint
catalog, resolve `IAiSourceControl` and inspect before applying:

```csharp
var inspection = await sourceControl.InspectAsync(new AiSourceCandidate
{
    Provider = "lmstudio",
    Endpoint = candidateEndpoint
});

if (inspection.Available)
    sourceControl.Apply(candidateSource);
```

`Enable`, `Disable`, and `Remove` change routing immediately. Applying a same-origin source replaces it and resets
health; late probes from the previous revision are discarded. Provider packages own inspection grammar. A provider
that does not implement inspection is rejected with the package/configuration correction rather than a guessed
generic probe.

## HTTP projection

To expose the same runtime through HTTP, add the Web projection:

```powershell
dotnet add package Sylin.Koan.AI.Web
```

Keep the same `AddKoan()` bootstrap. The reference exposes `/ai/health`, `/ai/adapters`, `/ai/models`,
`/ai/capabilities`, `/ai/chat`, `/ai/chat/stream`, `/ai/embeddings`, `/ai/ocr`, and explicit provider model-management
routes.

The projection adds no authorization, quotas, retry policy, CORS policy, or universal error translation. Compose
those through their owning Koan/ASP.NET Core concerns before exposing AI routes outside a trusted boundary.

## Startup and failures

- A referenced but automatically undiscovered local provider is normal inactivity. Invalid explicit placement fails
  startup.
- `Client.IsAvailable` and `Client.TryResolve()` are optional host probes. Required operations without a live host fail
  correctively.
- Provider HTTP/model failures and cancellation remain visible to the caller.
- AI startup reporting projects the compiled provider/source decision. Framework health reports source-member state;
  `/ai/health` reports whether the HTTP projection has an active provider.
- Provider credentials, prompts, model output, and embeddings may be sensitive. Koan AI does not automatically redact,
  authorize, or encrypt application content.

## Related reading

- [Entity data](../data/index.md)
- [Vector search](vector.md)
- [MCP and agent-facing surfaces](../agents/index.md)
- [GardenCoop local discovery sample](../../../samples/journeys/GardenCoop/02-LocalDiscovery/)
- [Ollama package](../../../src/Connectors/AI/Ollama/README.md)
- [LM Studio package](../../../src/Connectors/AI/LMStudio/README.md)
- [ONNX package](../../../src/Connectors/AI/Onnx/README.md)
