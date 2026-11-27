# Sylin.Koan.AI.Connector.Ollama

Local and remote Ollama provider for Koan AI: chat, streaming, embeddings, `AiAttachment`
vision, tool calling, JSON Schema (`Ai.Understand<T>`), and model operations.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns Ollama setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Ollama
```

The package reference is the provider declaration. There is no Ollama-specific registration call:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("What makes a good domain model?"));
```

In Development, Koan looks for a healthy Ollama runtime at the conventional local or container
address. A ready runtime becomes an `ollama` AI source automatically. Startup reports whether the
provider is ready, inactive, or explicitly configured.

## Exact configuration

Use one of these placement forms, not both. Optionally pin `"ollama"` through `Koan:Providers:Ai`
or a per-verb key such as `Koan:Providers:Ai.Embed`:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "ollama"
    },
    "Ai": {
      "Ollama": {
        "Endpoints": ["http://localhost:11434"],
        "DefaultModel": "qwen3:4b",
        "MaxConcurrentRequests": 3
      }
    }
  }
}
```

For one endpoint, standard .NET connection-string configuration is also supported:

```json
{ "ConnectionStrings": { "Ollama": "http://localhost:11434" } }
```

Explicit placement is honored in every environment. Automatic discovery follows
`Koan:Ai:AutoDiscoveryEnabled` and, outside Development, `Koan:Ai:AllowDiscoveryInNonDev`.

## Runtime contract

- Endpoint order is preserved and duplicate endpoints are removed.
- Provider configuration contributes to the source it names, and only that one.
- Explicit configuration is intent: conflicting placement fails startup with a corrective error.
- No reachable auto-discovery candidate is normal inactivity; the application can still start and
  another provider may be elected.
- Requests can select a model explicitly; otherwise `DefaultModel` is used.
- Endpoint state is published to `IAiEndpointCatalog` for `Ai.Sources.All()` and `GET /ai/sources`.
- Cancellation and provider HTTP failures propagate to the caller.
- Runtime source inspection calls `/api/version`, `/api/tags`, and `/api/ps` inside this adapter.
  The provider-neutral result reports version, installed models, and resident models without exposing
  Ollama transport to the application. Each facet has its own availability flag, so an empty
  installed catalog or no resident models is not confused with an unavailable endpoint.

Koan does not install Ollama or pull the default model merely because this package is referenced.
Model pull and removal remain explicit operations.

## Boundaries

The provider requires a separately installed, reachable Ollama runtime. It does not promise model
availability, authentication, TLS termination, retries, or compatibility between every model and
every advertised protocol operation.

See [TECHNICAL.md](./TECHNICAL.md) for provider ownership and routing details.
