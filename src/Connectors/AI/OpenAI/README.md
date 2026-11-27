# Sylin.Koan.AI.Connector.OpenAI

OpenAI and OpenAI-compatible cloud frontier provider for Koan AI: chat, streaming, embeddings, vision, PDF input, tool calling, strict JSON Schema (`Ai.Understand<T>`), image generation/editing, audio transcription, and text-to-speech.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support maturity;
this page owns OpenAI setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.OpenAI
```

The package reference is the provider declaration. There is no OpenAI-specific registration call:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize this release in one sentence."));
```

## Exact configuration

Set `OPENAI_API_KEY` in the environment, or configure `Koan:Ai:OpenAI`:

```json
{
  "Koan": {
    "Ai": {
      "OpenAI": {
        "ApiKey": "sk-...",
        "BaseUrl": "https://api.openai.com",
        "Organization": "org-...",
        "Project": "proj_...",
        "DefaultModel": "gpt-4.1-mini",
        "EmbeddingModel": "text-embedding-3-small",
        "ImageModel": "gpt-image-1",
        "TranscribeModel": "gpt-4o-mini-transcribe",
        "SpeakModel": "gpt-4o-mini-tts",
        "DefaultVoice": "alloy",
        "Priority": 52,
        "CliPriority": 31,
        "Transport": "auto",
        "AllowCliInProduction": false,
        "CliExecutable": "codex",
        "CliModel": null
      }
    }
  }
}
```

Compatible endpoints (OpenRouter `https://openrouter.ai/api`, Groq, Azure OpenAI, vLLM) are supported via `Koan:Ai:OpenAI:BaseUrl` or `ConnectionStrings:OpenAI`.

When `Transport` is `"auto"` or `"cli"` (and allowed outside Production or via `AllowCliInProduction`), Koan also probes the local Codex CLI (`codex`) and registers `openai-cli` (`Priority = 31`) for `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema`, and `Tools` when authenticated (`~/.codex/auth.json` or `OPENAI_API_KEY`).

## Runtime contract

- Startup performs zero blocking network calls.
- When `ApiKey` (config or `OPENAI_API_KEY`), a custom `BaseUrl`, or `ConnectionStrings:OpenAI` is present, the provider activates and publishes source `openai` (`Priority = 52`).
- When the Codex CLI is installed and authenticated, `openai-cli` activates at `CliPriority` (`31`); media/embedding capabilities remain on `openai`.
- Endpoint states (`openai` and `openai-cli`) are published to `IAiEndpointCatalog` for `/ai/sources` inspection.
- When none is configured, the provider logs `inactive (reason=api-key-not-configured)` and leaves routing to other configured providers.
- Cancellation, authentication, and HTTP errors propagate directly to the caller.

## Boundaries

The provider does not manufacture API credentials, retry failed requests, or guarantee non-OpenAI proxies implement every media endpoint beyond `/v1/chat/completions` and `/v1/embeddings`.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping and capability details.
