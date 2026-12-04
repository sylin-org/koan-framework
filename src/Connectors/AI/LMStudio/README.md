# Sylin.Koan.AI.Connector.LMStudio

LM Studio provider for Koan AI on the AI layer's OpenAI wire: chat, streaming, native tool calls, `json_schema`
structured output, embeddings, model listing, and readiness.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support maturity;
this page owns LM Studio setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.LMStudio
```

The reference activates the provider through the normal Koan boot path; no provider-specific setup method exists:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Client.Chat("Summarize this release in one sentence."));
```

In Development, Koan discovers a healthy LM Studio server at its conventional local address. LM Studio is modeled
honestly as an external runtime: Koan does not claim to install or launch the desktop application.

## Exact configuration

```json
{
  "Koan": {
    "Ai": {
      "LMStudio": {
        "Endpoints": ["http://localhost:1234"],
        "DefaultModel": "qwen3-4b",
        "ApiKey": "optional-token",
        "RequestTimeoutSeconds": 120
      }
    }
  }
}
```

`ConnectionStrings:LMStudio` is supported instead of `Endpoints` for one server. `Endpoints` may list several servers,
tried in order: a call goes to the first that serves, and the source serves while any does. Both forms, or `auto` in a
list, leaves the `ai:lmstudio` node Misconfigured with a correction.
Environment configuration uses ordinary .NET key mapping, for example
`Koan__Ai__LMStudio__ApiKey` and `ConnectionStrings__LMStudio`.

Explicit placement works in every environment. Automatic discovery follows `Koan:Ai:AutoDiscoveryEnabled` and,
outside Development, `Koan:Ai:AllowDiscoveryInNonDev`. Discovery validates `/v1/models` and, when a default model is
declared, requires that model to appear in the catalog.

## Runtime contract

- A ready provider is one source named `lmstudio` at one server.
- When `DefaultModel` is absent, requests must supply a model.
- A configured default model that is unavailable produces degraded readiness; an explicit per-request model may
  still work.
- Authentication, serialization, HTTP, and cancellation failures surface to the caller as an
  `AdapterFailureException` naming `ai:lmstudio`; an embeddings answer with no vector is an `InvalidResponse` failure.
- Embeddings report the input tokens LM Studio counted.
- No reachable automatic candidate is normal inactivity, allowing another AI provider to serve the application.
- Conflicting explicit placement and unresolved explicit Zen Garden intent fail startup correctively.

## Boundaries

The provider requires a separately installed and running LM Studio server. Koan does not launch the desktop app,
load a model, manufacture credentials, or guarantee OpenAI compatibility beyond the operations the
wire implements. Whether a model calls tools depends on the model loaded, so the `Tools` capability is not claimed. Inference is retried only within `Koan:Ai:Retry`.

See [TECHNICAL.md](./TECHNICAL.md) for discovery, ownership, and readiness details.
