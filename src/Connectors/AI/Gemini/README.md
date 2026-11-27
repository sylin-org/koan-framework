# Sylin.Koan.AI.Connector.Gemini

Google Gemini provider for Koan AI: chat, SSE streaming, embeddings, vision, audio input, PDF input, native tool calling, strict JSON Schema structured output (`Ai.Understand<T>`), and Nano Banana (`gemini-2.5-flash-image`) image generation and editing.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support disposition; this page owns Gemini configuration and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Gemini
```

## Meaningful use

Reference the package and configure a Gemini API key — `AddKoan()` composes the `gemini` AI source automatically with zero network calls at startup:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize what changed in one sentence."));
```

## Exact configuration

```json
{
  "Koan": {
    "Ai": {
      "Gemini": {
        "ApiKey": "your-gemini-api-key",
        "BaseUrl": "https://generativelanguage.googleapis.com",
        "DefaultModel": "gemini-2.5-flash",
        "EmbeddingModel": "gemini-embedding-001",
        "ImageModel": "gemini-2.5-flash-image",
        "Priority": 50,
        "CliPriority": 30,
        "Transport": "auto",
        "AllowCliInProduction": false,
        "CliExecutable": "gemini",
        "CliModel": null
      }
    }
  }
}
```

When `Koan:Ai:Gemini:ApiKey` is not set, the connector reads `GEMINI_API_KEY` or `GOOGLE_API_KEY` from the environment. When `Transport` is `"auto"` or `"cli"` (and allowed outside Production or via `AllowCliInProduction`), Koan also probes the local Gemini CLI (`gemini`) and registers `gemini-cli` (`Priority = 30`) for `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema`, and `Tools` when authenticated (`~/.gemini/oauth_creds.json`, `~/.gemini/google_accounts.json`, `GEMINI_API_KEY`, or `GOOGLE_API_KEY`). Endpoint states are published to `IAiEndpointCatalog`.

## What it provides

- **Chat & streaming** (`gemini-2.5-flash` by default) over `/v1beta/models/{model}:generateContent` and `:streamGenerateContent?alt=sse`.
- **Multimodal input**: images (`image/*`), audio (`audio/*`), and PDF documents (`application/pdf`) via `inlineData`.
- **Native tool calling & strict JSON Schema**: `AiToolDefinition`/`AiToolCall` translation and `generationConfig.responseJsonSchema` for `Ai.Understand<T>`.
- **Embeddings** (`gemini-embedding-001` by default) via `:batchEmbedContents`.
- **Nano Banana image generation & editing** (`gemini-2.5-flash-image` by default) for `Ai.Imagine(...)` (with optional reference image) and `Ai.Edit(...)`.

## Boundaries

- Requires a valid Google Gemini API key (`x-goog-api-key`) and network reachability to `BaseUrl`.
- Model availability, rate limits, billing quotas, and content-safety filtering belong to Google's Gemini API.
- Cancellation and provider HTTP errors propagate directly to the caller.

See [TECHNICAL.md](./TECHNICAL.md) for wire protocol and activation details.
