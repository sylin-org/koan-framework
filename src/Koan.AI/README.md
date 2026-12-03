# Sylin.Koan.AI

The AI capability ring for Koan: one business-facing client, capability-aware routing, provider composition, source
health, and startup inspection.

The generated [product surface](../../docs/reference/product-surface.md) owns support maturity. This
page owns AI runtime setup, routing behavior, and limits.

## Smallest meaningful use

Install this runtime and one provider, for example:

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

`AddKoan()` is the complete application bootstrap. Referenced provider modules describe their capabilities; Koan
compiles the host's provider topology, activates what is actually usable, and reports the result at startup. There is
no provider registration list for the application to maintain.

## The application surface

`Ai` (`Koan.AI.Ai`) exposes semantic operations such as `Chat`, `Stream`, `Embed`, `Ocr`, `Imagine`, `Transcribe`, `Speak`,
`Rerank`, `Translate`, and `Moderate`. The application asks for an operation; the AI pipeline elects a source and
adapter that truthfully advertise that capability.

```csharp
string answer = await Ai.Chat("Which orders need attention?");
float[] meaning = await Ai.Embed("priority customer escalation");
```

Prompts are inspectable, immutable values and do not activate Data:

```csharp
using Koan.AI.Prompt;

var prompt = Prompt.Create(p => p
    .System("You summarize orders for an operations team.")
    .Instruct("Summarize order {orderId} in one sentence.")
    .Constrain("State uncertainty explicitly."));

string summary = await Ai.Chat(prompt, new { orderId = order.Id });
```

Category configuration can constrain source or model without leaking provider mechanics into business code. Named
sources under `Koan:Ai:Sources` are the advanced routing surface; ordinary applications normally need only a provider
reference and, when conventions cannot locate it, that provider's exact endpoint configuration.

When one request must select both, the choices compose:

```csharp
var response = await Ai.Conversation()
    .WithUser("Summarize the deployment.")
    .WithSource("local-gpu") // or "local-gpu::secondary" to pin one member
    .WithModel("qwen3:8b")
    .Send();
```

Reasoning depth is provider-neutral: `ChatOptions.Effort` (`AiReasoningEffort.Minimal` to `Max`) and
`ChatOptions.ThinkingBudgetTokens` reach each hosted adapter, which maps what its API accepts (see the
[AI reference](../../docs/reference/ai/index.md#reasoning-effort-and-thinking-budgets)). Cross-cutting
policy around `Chat`, `Stream`, and `Embed` is an `IAiMiddleware` registered with
`services.AddAiMiddleware<T>()` in a `KoanModule`; the first registered runs outermost, and every middleware
wraps the built-in cache, trace, and routing rather than replacing them.

An explicit source or member is authoritative. Koan preserves it with the explicit model or rejects a
missing, disabled, or capability-incompatible choice with usable alternatives; it never silently elects
another source. Without `WithSource`, normal capability and priority election remains unchanged.

Applications that operate a changing endpoint catalog can request `IAiSourceControl`. Inspect an endpoint through
its provider protocol before applying it, then enable, disable, or remove the logical source without rebuilding the
host:

```csharp
var inspection = await sourceControl.Inspect(new AiSourceCandidate
{
    Provider = "ollama",
    Endpoint = "http://model-host:11434"
});

if (inspection.Available)
{
    Console.WriteLine(inspection.Version ?? "version unavailable");
    Console.WriteLine($"Installed: {string.Join(", ", inspection.Models)}");
    Console.WriteLine(inspection.ResidentModelsAvailable
        ? $"Resident: {string.Join(", ", inspection.ResidentModels)}"
        : "Residency unavailable");
}

sourceControl.Disable("maintenance-pool");
sourceControl.Remove("retired-pool", expectedOrigin: "runtime");
```

`Available` means at least one provider-owned inspection facet answered. `VersionAvailable`,
`ModelsAvailable`, and `ResidentModelsAvailable` distinguish unavailable facts from successful empty values;
`Models` is the installed-model catalog. Ollama inspection owns its version, tags, and process APIs. LM Studio
inspection owns its OpenAI-compatible models API and reports only the facets that protocol can inspect. Inspection
does not register the endpoint. Disabled and removed sources leave routing and health probing immediately.

## Host and failure contract

- `Ai.IsAvailable` and `Ai.TryResolve()` are optional probes. They return absence for a missing or disposed
  host.
- Required operations throw `KoanHostContextException` when no live composed AI pipeline exists.
- Referencing the AI runtime without a usable provider is allowed; invoking an unsupported operation is not.
- Startup records the winning source for chat, embedding, and judging as `ai.elected.chat`,
  `ai.elected.embed`, and `ai.elected.judge` facts and one `ai.election` boot line.
- Explicit provider configuration is intent and fails startup when invalid. Automatic candidates may be absent
  without making the application unhealthy.
- AI source health is always present alongside other Koan readiness components once AI is active. It is noncritical
  by default: an unavailable provider remains visible as `Koan.AI` without taking an otherwise healthy application
  offline. Members that have not completed a probe report `unknown`; they are never counted as healthy.
- Provider HTTP/model errors and cancellation remain visible to the caller. Hosted connectors surface a refusal as
  `AiProviderException` (an `AdapterFailureException`, with the HTTP `StatusCode` when a response arrived) with the
  core `AdapterFailureKind` as its `Kind` (`Unauthenticated`, `Forbidden`, `RateLimited`, `Overloaded`,
  `InvalidRequest`, `NotFound`, `Unreachable`, `Timeout`, `Transient` for another 5xx, or `Unknown`), the
  provider's `RetryAfter`, and a corrective message that names the key to set and never contains a credential.
- Hosted connectors retry a connection failure, 408, 429, 5xx and 529, honoring `Retry-After`, with bounded attempts
  and waits. A failure that reports an exhausted quota or balance, a rejected credential or an invalid request is not retried:

```json
{ "Koan": { "Ai": { "Retry": { "Enabled": true, "MaxAttempts": 3, "MaxDelaySeconds": 30, "BaseDelayMilliseconds": 1000 } } } }
```

Provider packages document their exact discovery, configuration, and guarantee boundaries. See
[TECHNICAL.md](./TECHNICAL.md) for the compilation and routing model.
