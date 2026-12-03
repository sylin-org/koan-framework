# Sylin.Koan.AI.Connector.OpenAI

OpenAI and OpenAI-compatible provider for Koan AI with dual Cloud HTTP (`openai`) and local Codex
subscription CLI (`openai-cli` via `codex`) endpoints: chat, streaming, embeddings, sandboxed
`AiAttachment` (`Vision` & `PdfIn`), tool calling, strict JSON Schema (`Ai.Understand<T>`), image
generation & editing (`IImagine` / `IEdit`), audio transcription, and text-to-speech.
The same package also serves **GLM (Zhipu AI / Z.ai)** as provider `glm` over the OpenAI chat-completions
wire.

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
- **Local Codex CLI (`openai-cli`, Priority 31):** outside Production (or with `AllowCliInProduction`, or when `Koan:Providers:Ai` names the CLI source), `openai-cli` is usable when `codex` resolves
  and is signed in by its own indicators (`~/.codex/auth.json`, or `OPENAI_API_KEY` in the process environment; a
  configured `Koan:Ai:OpenAI:ApiKey` is the child's credential and never signs it in); its node probes
  `codex --version` at reach. It serves `Chat`, `Vision`, `PdfIn`,
  `JsonSchema`, and `Imagine` (`IImagine`). Tools are offered through the instructed envelope.
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `openai-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside the
  repository and removes them on disposal.
- **Provider pinning:** pin `"openai"` or `"openai-cli"` globally via `Koan:Providers:Ai` or per
  verb via `Koan:Providers:Ai.Imagine` / `Koan:Providers:Ai.Chat`, or switch live via
  `Ai.Sources.Select(...)` / `POST /ai/sources/select`.

## GLM (Zhipu AI / Z.ai)

Provider `glm` activates when a key is present in `Koan:Ai:Glm:ApiKey`, else the `GLM_API_KEY`
environment variable, else `ZHIPU_API_KEY`. Without a key it stays inactive and publishes an
`Unavailable` endpoint with the setup hint. Every key is shown below with its default:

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

- **Endpoints:** the mainland endpoint `https://open.bigmodel.cn/api/paas/v4` is the default. Set
  `BaseUrl` to `https://api.z.ai/api/paas/v4` for the international Z.ai endpoint. Requests go to
  `{BaseUrl}/chat/completions` and `{BaseUrl}/embeddings`, and the `/api/paas/v4` segment is kept as
  configured.
- **Routing:** `glm` is a source of its own. Target it with `new ChatOptions { Source = "glm" }`,
  `using var scope = Ai.Scope("glm");`, `Koan:Providers:Ai = "glm"` (or per verb, for example
  `Koan:Providers:Ai.Chat`), or live with `Ai.Sources.Select("glm")` / `POST /ai/sources/select`.
  It appears in `GET /ai/sources` and in the startup facts (`AiGlm*` settings: base URL, models, and
  the *name* of the credential source, never the key).
- **Capabilities:** `Chat`, `Streaming`, `Tools`, and `Vision` are advertised. A request
  carrying images that names only the text `DefaultModel` is sent with `VisionModel`. `Embed`
  (`embedding-3`, 2048 dimensions) is advertised only on endpoints other than `api.z.ai`, because the
  Z.ai API reference lists no embeddings route. There the `glm` adapter does not embed at all, so an
  embedding request never routes to it.
- **Structured output:** GLM documents `response_format` `text` and `json_object` only. For
  `Ai.Chat<T>` / `Ai.Understand<T>`, `glm` sends `{"type":"json_object"}` and carries the JSON Schema
  as a system instruction. The schema is guidance and the provider does not enforce it, so `JsonSchema`
  is not advertised. `Ai.Understand<T>` validates the result and repairs it once.
- **Not served by `glm`:** image generation, editing, transcription, speech, and model listing.
  Its catalog (`GET /ai/models`) is the configured `DefaultModel` and, on the mainland endpoint,
  `EmbeddingModel`, reported without a network call.

## Runtime contract

- Startup performs zero blocking network calls.
- Each source (`openai`, `openai-cli`, and `glm`) is a node: its state, reason and correction show in
  `Ai.Sources.All()` and `GET /ai/sources`.
- When neither Cloud credentials nor an authenticated CLI is available, the provider logs inactive
  and leaves routing to other configured providers.
- Provider HTTP failures surface as `Koan.Core.Failures.AdapterFailureException`, which derives from
  `AdapterFailureException` and keeps `StatusCode` when a response arrived. Its `Kind` is one of
  `Unauthenticated`, `Forbidden`, `RateLimited`, `Overloaded`, `InvalidRequest`, `NotFound`,
  `Unreachable`, `Timeout`, `Transient` or `Unknown`, and it also
  carries `RetryAfter`. Its message names the configuration key or environment variable to set. It
  never contains the key or the upstream body. An `error` payload inside a 200 SSE stream raises the
  same exception mid-stream.
- A connection failure, 408, 429, 5xx and 529 are retried within `Koan:Ai:Retry` (`MaxAttempts` 3, `MaxDelaySeconds` 30),
  honouring `Retry-After`. Retries happen only before a response is returned, never after a stream
  has started. Cancellation and CLI subprocess errors propagate directly.
- Failure log lines carry the provider, status, kind, and redacted vendor code, never the upstream body.

## Boundaries

The provider does not manufacture API credentials, retry anything but HTTP 429/503 (bounded), or
guarantee non-OpenAI proxies implement every media endpoint beyond `/v1/chat/completions` and
`/v1/embeddings`. Streaming emits text deltas only: streamed tool-call deltas are not surfaced, and
tool calling is served by the non-streaming `Chat` path, which the agent runner uses.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping and capability details.
