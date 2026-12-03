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

Category configuration can constrain source or model without leaking provider mechanics into business code. An
application needs only a provider reference and, when conventions cannot locate it, that provider's own endpoint
configuration. A source with several servers lists them in its connector's own route setting (Ollama, LM Studio and
llama.cpp take a list of `Endpoints`); a call goes to the first that serves. A leftover `Koan:Ai:Sources` entry is
refused and does not stop startup: the named source's node is Misconfigured with a correction naming the connector's
own setting; an entry that names no known provider is a rejected `ai.sources.refused` fact.

When one request must select both, the choices compose:

```csharp
var response = await Ai.Conversation()
    .WithUser("Summarize the deployment.")
    .WithSource("ollama")
    .WithModel("qwen3:8b")
    .Send();
```

Reasoning depth is provider-neutral: `ChatOptions.Effort` (`AiReasoningEffort.Minimal` to `Max`) and
`ChatOptions.ThinkingBudgetTokens` reach each hosted adapter, which maps what its API accepts (see the
[AI reference](../../docs/reference/ai/index.md#reasoning-effort-and-thinking-budgets)). Cross-cutting
policy around `Chat`, `Stream`, and `Embed` is an `IAiMiddleware` registered with
`services.AddAiMiddleware<T>()` in a `KoanModule`; the first registered runs outermost, and every middleware
wraps the built-in cache, trace, and routing rather than replacing them.

An explicit source is authoritative. Koan preserves it with the explicit model or rejects a missing or
capability-incompatible choice with usable alternatives; it never silently elects another source. Without
`WithSource`, normal capability and priority election remains unchanged.

`Ai.Sources.All()` lists every composed source with its node's state, `Ai.Sources.Select` pins a verb to a source
at runtime, and `Ai.Sources.Reset()` returns every verb to the source startup elected. A source's installed models are
its catalog, which the node reads; an unreachable server leaves the node degraded.

## Host and failure contract

- `Ai.IsAvailable` and `Ai.TryResolve()` are optional probes. They return absence for a missing or disposed
  host.
- Required operations throw `KoanHostContextException` when no live composed AI pipeline exists.
- Referencing the AI runtime without a usable provider is allowed; invoking an unsupported operation is not.
- Each verb elects one source at startup: the source `Koan:Providers:Ai.<Verb>` (else `Koan:Providers:Ai`) names,
  else a signed-in subscription CLI, else the usable source with the highest priority. These two keys are the only
  configuration; `<Verb>` is an `AiVerb` name, matched case-insensitively. An unknown named source, or one without
  the verb, does not stop startup: that verb has no source, its `ai.elected.<verb>` fact is `Rejected` with the
  correction, and a call of the verb fails with the same reason. A `Koan:Providers:Ai.<Name>` that names no verb is
  a `Rejected` `ai.elected.<name>` fact listing the verbs, and a removed key (`Koan:Ai:Provider`,
  `Koan:Ai:Providers:*`, `Koan:Ai:{Chat,Embed,Ocr}:Source`, `Koan:Providers:Ai:<Name>`) is a `Rejected`
  `ai.configuration.refused` fact naming the key that replaced it; neither elects anything. Startup records an
  `ai.elected.<verb>` fact for each decided verb, with its reason, and one `ai.election` boot line.
- A subscription CLI is signed in only by a sign-in file it keeps. A key, configured or in the process environment,
  is passed to the CLI as its credential and never makes it signed in, so with a key and a signed-out CLI the keyed cloud source wins.
- `AddInMemoryAi()` elects the test double through configuration: it names it in `Koan:Providers:Ai` beneath the
  host's own configuration, so a source the test configures still wins, and the reason is `configured`.
- Each source is a node `ai:<id>` in the host's adapter graph and reports through core readiness. An elected
  source is required; a referenced source election did not choose shows as inactive.
- Provider HTTP/model errors and cancellation remain visible to the caller. Hosted connectors surface a refusal as
  core's `AdapterFailureException`, naming the provider's node (`NodeId`), with the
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
