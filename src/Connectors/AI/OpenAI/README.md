# Sylin.Koan.AI.Connector.OpenAI

OpenAI and OpenAI-compatible provider for Koan AI with dual Cloud HTTP (`openai`) and local Codex
subscription CLI (`openai-cli` via `codex`) endpoints: chat, streaming, embeddings, sandboxed
`AiAttachment` (`Vision` & `PdfIn`), tool calling, strict JSON Schema (`Ai.Understand<T>`), image
generation & editing (`IImagineAdapter` / `IEditAdapter`), audio transcription, and text-to-speech.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns OpenAI setup and limits.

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

Set `OPENAI_API_KEY` in the environment, authenticate the local Codex CLI (`codex login`), or
configure `Koan:Ai:OpenAI`:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "openai",
      "Ai.Imagine": "openai"
    },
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

Compatible endpoints (OpenRouter `https://openrouter.ai/api`, Groq, Azure OpenAI, vLLM) are supported
via `Koan:Ai:OpenAI:BaseUrl` or `ConnectionStrings:OpenAI`.

### Dual Cloud + CLI endpoints and `Koan:Providers` routing

- **Cloud HTTP (`openai`, Priority 52):** activates when `ApiKey` (config or `OPENAI_API_KEY`), a
  custom `BaseUrl`, or `ConnectionStrings:OpenAI` is present.
- **Local Codex CLI (`openai-cli`, Priority 31):** when `Transport` is `"auto"` or `"cli"` (outside
  Production unless `AllowCliInProduction` is `true`), Koan probes `codex` and activates `openai-cli`
  when authenticated (`~/.codex/auth.json` or `OPENAI_API_KEY`) for `Chat`, `Streaming`, `Vision`,
  `PdfIn`, `JsonSchema`, `Tools`, and `Imagine` (`IImagineAdapter`).
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `openai-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside the
  repository and removes them on disposal.
- **Provider pinning:** pin `"openai"` or `"openai-cli"` globally via `Koan:Providers:Ai` or per
  verb via `Koan:Providers:Ai.Imagine` / `Koan:Providers:Ai.Understand`, or switch live via
  `Ai.Sources.Select(...)` / `POST /ai/sources/select`.

## Runtime contract

- Startup performs zero blocking network calls.
- Endpoint states (`openai` and `openai-cli`) are published to `IAiEndpointCatalog` for
  `Ai.Sources.All()` and `GET /ai/sources` inspection.
- When neither Cloud credentials nor an authenticated CLI is available, the provider logs inactive
  and leaves routing to other configured providers.
- Cancellation, authentication, CLI subprocess, and HTTP errors propagate directly to the caller.

## Boundaries

The provider does not manufacture API credentials, retry failed requests, or guarantee non-OpenAI
proxies implement every media endpoint beyond `/v1/chat/completions` and `/v1/embeddings`.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping and capability details.
