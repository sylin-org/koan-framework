# Sylin.Koan.AI.Connector.Gemini

Google Gemini provider for Koan AI with dual Cloud HTTP (`gemini`) and local Gemini / Antigravity
CLI (`gemini-cli` via `gemini` or `agy`) endpoints: chat, SSE streaming, embeddings, sandboxed
`AiAttachment` (`Vision`, audio, `PdfIn`), native tool calling, strict JSON Schema
(`Ai.Understand<T>`), and Nano Banana (`gemini-2.5-flash-image`) image generation and editing
(`IImagine` / `IEdit`).

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns Gemini configuration and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Gemini
```

## Meaningful use

Reference the package and configure a Gemini API key or sign in to the local Gemini/Antigravity
CLI — `AddKoan()` composes the active endpoint automatically with zero network calls at startup:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize what changed in one sentence."));
byte[] poster = await Ai.Imagine("Warm morning botanical market stall, editorial illustration");
```

## Exact configuration

```json
{
  "Koan": {
    "Providers": {
      "Ai": "gemini",
      "Ai.Imagine": "gemini"
    },
    "Ai": {
      "Gemini": {
        "ApiKey": "your-gemini-api-key",
        "BaseUrl": "https://generativelanguage.googleapis.com",
        "DefaultModel": "gemini-2.5-flash",
        "EmbeddingModel": "gemini-embedding-001",
        "ImageModel": "gemini-2.5-flash-image",
        "Priority": 50,
        "CliPriority": 30,
        "AllowCliInProduction": false,
        "CliExecutable": "gemini",
        "CliModel": null
      }
    }
  }
}
```

### Dual Cloud + CLI endpoints and `Koan:Providers` routing

- **Cloud HTTP (`gemini`, Priority 50):** reads `Koan:Ai:Gemini:ApiKey`, `GEMINI_API_KEY`, or
  `GOOGLE_API_KEY`.
- **Local Gemini / Antigravity CLI (`gemini-cli`, Priority 30):** outside Production (or with `AllowCliInProduction`, or when `Koan:Providers:Ai` names the CLI source), `gemini-cli` is usable when `CliExecutable`
  (`gemini`, falling back to `agy` when default) resolves and is signed in by its own local credentials
  (`~/.gemini/oauth_creds.json`, `~/.gemini/google_accounts.json`, `~/.gemini/antigravity`, or API
  key env vars) and registers `gemini-cli` for `Chat`, `Vision`, `PdfIn`, `JsonSchema`, and
  `Imagine` (`IImagine`). Tools are offered through the instructed envelope.
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `gemini-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside the
  repository and removes them on disposal.
- **Provider pinning:** pin `"gemini"` or `"gemini-cli"` globally via `Koan:Providers:Ai` or per
  verb via `Koan:Providers:Ai.Imagine` (`Ai.Imagine`), or switch live via `Ai.Sources.Select(...)`
  / `POST /ai/sources/select`. Each source's state is its node's.

## What it provides

- **Chat & streaming** (`gemini-2.5-flash` by default) over
  `/v1beta/models/{model}:generateContent` and `:streamGenerateContent?alt=sse`.
- **Multimodal input**: images (`image/*`), audio (`audio/*`), and PDF documents
  (`application/pdf`) via `AiAttachment` / `inlineData`.
- **Native tool calling & strict JSON Schema**: `AiToolDefinition`/`AiToolCall` translation and
  `generationConfig.responseJsonSchema` for `Ai.Understand<T>`.
- **Embeddings** (`gemini-embedding-001` by default) via `:batchEmbedContents`.
- **Nano Banana image generation & editing** (`gemini-2.5-flash-image` by default) via
  `IImagine` and `IEdit` for `Ai.Imagine(...)` / `Ai.ImagineArtifact(...)` and
  `Ai.Edit(...)` (plus `Imagine` support via `gemini-cli`).

## Failures and retries

- Cloud HTTP calls go through the core `AdapterHttp` with the shared AI profile: a connection failure,
  408, 429 (`RESOURCE_EXHAUSTED`), 5xx and 503 (`UNAVAILABLE`) are retried with a bounded wait (`Koan:Ai:Retry:MaxAttempts`, default 3
  sends; `Koan:Ai:Retry:MaxDelaySeconds`, default 30; `Koan:Ai:Retry:Enabled`). The wait honours a
  `Retry-After` header; without one it backs off from `Koan:Ai:Retry:BaseDelayMilliseconds`. A
  streaming call is never retried once its response headers arrived.
- Every other non-success answer, and an exhausted retry, throws core's `AdapterFailureException` (its
  `NativeCode` is Google's status or reason, else the HTTP status) with `Kind`: `UNAUTHENTICATED` and
  `API_KEY_INVALID` are `Unauthenticated`, `PERMISSION_DENIED` is `Forbidden`, `RESOURCE_EXHAUSTED` is
  `RateLimited` (with `RetryAfter` read from the `RetryInfo.retryDelay` detail), `UNAVAILABLE` is
  `Overloaded`, `INVALID_ARGUMENT` is `InvalidRequest`, and `NOT_FOUND` is `NotFound`. Credential
  failures name `Koan:Ai:Gemini:ApiKey`, `GEMINI_API_KEY`, and `GOOGLE_API_KEY`. The key and the
  upstream body never appear in the message or in log lines.
- An `{"error":...}` event inside a 200 stream throws the same exception. A prompt Gemini's safety
  system blocks (`promptFeedback.blockReason`, no candidates) throws `AdapterFailureException` with
  `Kind = InvalidRequest` and `Meaning.FamilyKind = AiFailureKind.Blocked` rather than returning empty text.

## Boundaries

- Cloud HTTP requires a valid Google Gemini API key (`x-goog-api-key`) and network reachability to
  `BaseUrl`; CLI mode requires an authenticated `gemini` or `agy` installation.
- Model availability, rate limits, billing quotas, and content-safety filtering belong to Google's
  Gemini API.
- Streaming emits text deltas only. A `functionCall` part inside a stream is not surfaced; use
  non-streaming chat (or an `AiAgent`) for tool calling.
- Cancellation and CLI subprocess errors propagate directly to the caller.
- Endpoint placement is `Koan:Ai:Gemini:BaseUrl`; the connector does not read a
  `ConnectionStrings:Gemini` entry.

See [TECHNICAL.md](./TECHNICAL.md) for wire protocol and activation details.
