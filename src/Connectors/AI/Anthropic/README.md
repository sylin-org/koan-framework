# Sylin.Koan.AI.Connector.Anthropic

Anthropic Claude provider for Koan AI with dual Cloud HTTP (`anthropic`) and local Claude Code
subscription CLI (`anthropic-cli` via `claude`) endpoints: chat, streaming, sandboxed `AiAttachment`
(`Vision` & `PdfIn`), tool calling, prompt caching, and strict JSON Schema (`Ai.Understand<T>`).

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns Anthropic setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Anthropic
```

The package reference is the provider declaration. There is no Anthropic-specific registration call:

```csharp
using Koan.AI;
using Koan.Core;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddKoan();
using var app = builder.Build();
await app.StartAsync();

Console.WriteLine(await Ai.Chat("Summarize this design document."));
```

## Exact configuration

Set `ANTHROPIC_API_KEY` in the environment, authenticate the local Claude Code CLI (`claude login`),
or configure `Koan:Ai:Anthropic`:

```json
{
  "Koan": {
    "Providers": {
      "Ai": "anthropic-cli",
      "Ai.Understand": "anthropic"
    },
    "Ai": {
      "Anthropic": {
        "ApiKey": "sk-ant-...",
        "BaseUrl": "https://api.anthropic.com",
        "AnthropicVersion": "2023-06-01",
        "DefaultModel": "claude-sonnet-4-6",
        "DefaultMaxTokens": 4096,
        "EnablePromptCaching": true,
        "Priority": 51,
        "CliPriority": 32,
        "Transport": "auto",
        "AllowCliInProduction": false,
        "CliExecutable": "claude",
        "CliModel": null
      }
    }
  }
}
```

### Dual Cloud + CLI endpoints and `Koan:Providers` routing

- **Cloud HTTP (`anthropic`, Priority 51):** activates when `ApiKey` (config or `ANTHROPIC_API_KEY`)
  is present.
- **Local Claude CLI (`anthropic-cli`, Priority 32):** when `Transport` is `"auto"` or `"cli"`
  (outside Production unless `AllowCliInProduction` is `true`), Koan probes `claude` and activates
  `anthropic-cli` when authenticated (`~/.claude/.credentials.json`, `~/.claude.json`, or
  `ANTHROPIC_API_KEY`) for `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema`, and `Tools`.
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `anthropic-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside
  the repository and deletes them when the invocation completes.
- **Provider pinning:** pin `"anthropic"` or `"anthropic-cli"` globally via `Koan:Providers:Ai` or
  per verb via `Koan:Providers:Ai.Understand` / `Koan:Providers:Ai.Chat`, or switch live via
  `Ai.Sources.Select(...)` / `POST /ai/sources/select`.

## Runtime contract

- Startup performs zero blocking network calls.
- Endpoint states (`anthropic` and `anthropic-cli`) are published to `IAiEndpointCatalog` for
  `Ai.Sources.All()` and `GET /ai/sources` inspection.
- When neither Cloud credentials nor an authenticated CLI is available, the provider logs inactive
  and leaves routing to other configured providers.
- System messages map to Anthropic's top-level `system` blocks with automatic ephemeral prompt
  caching for blocks of 1024+ characters when `EnablePromptCaching` is enabled.
- Consecutive `"tool"` result messages are coalesced into a single `"user"` turn to satisfy
  Anthropic's alternating-role specification.
- `ResponseSchema` (`Ai.Understand<T>`, `Ai.Chat<T>`) uses Anthropic's native structured output.
  The request carries `output_config.format` (`json_schema`), and the JSON comes back as ordinary text
  in `AiChatResponse.Text`. No tool is synthesized and `tool_choice` is never forced, so real tools
  and thinking still work beside a schema.
- A structured answer that stops on `refusal`, `max_tokens` or `model_context_window_exceeded` throws a corrective
  `InvalidOperationException` and is not returned as a result. For truncation, raise
  `MaxOutputTokens` or `DefaultMaxTokens`.
- Streaming yields text deltas in order. The output token count from `message_delta` arrives as
  `AiChatChunk.TokensOutInc` on a final chunk that carries no text.

## Failures and retries

- Cloud HTTP calls go through the core `AdapterHttp` with the shared AI profile, so a connection
  failure, 408, 429, 5xx and Anthropic's 529 (`overloaded_error`) are retried. A retry honours
  `Retry-After` and is bounded by `Koan:Ai:Retry` (`MaxAttempts` 3, `MaxDelaySeconds` 30 by default).
  Nothing is retried once a stream has started.
- Every other failure throws `Koan.AI.Resilience.AiProviderException`, an `AdapterFailureException`
  with `StatusCode` when a response arrived. Its `Kind` is one of `Unauthenticated`, `RateLimited`,
  `Overloaded`, `InvalidRequest` and so on. A 401 `authentication_error` names
  `Koan:Ai:Anthropic:ApiKey` and `ANTHROPIC_API_KEY`, and never echoes the key.
- An SSE `error` event inside a 200 stream throws the same exception and does not end the stream
  silently. For example, `overloaded_error` throws with `Kind` set to `Overloaded`.
- Failure log lines carry the status, the redacted vendor code and the attempt count. They never
  carry the upstream body or a request header.

## Boundaries

- The provider does not manufacture API credentials.
- It does not implement embeddings or media generation, because Anthropic's Messages API has no
  such endpoints. The adapter does not advertise `Embed`.
- Streaming emits text only. Streamed `tool_use` input (`input_json_delta`) is not surfaced, so
  tool-calling loops run on non-streaming `Chat`.
- Prompt caching marks only the system block, and only at 1024 characters or more. Anthropic caches
  by a model-specific token minimum, so a marked block below that minimum is simply sent uncached.
- Structured output accepts only the JSON Schema subset Anthropic documents. Objects must close with
  `additionalProperties: false`; the adapter adds it where a schema leaves it out. A schema that
  declares any other `additionalProperties` value is rejected before sending with an
  `InvalidOperationException` that names its location. A dictionary-typed member of `T` produces
  such an open object, so `Ai.Chat<T>` with a `Dictionary<,>` property fails on Anthropic; use a list
  of key/value records instead. Unsupported keywords, for example `minLength`, `minimum` or `oneOf`,
  are rejected with HTTP 400, which surfaces as `Kind` `InvalidRequest`. `AiShape<T>` already moves
  `[Range]` and length limits into descriptions.
- `Temperature` and `TopP` are sent as given, so a model that rejects sampling parameters answers
  400 with `Kind` `InvalidRequest`.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping details.
