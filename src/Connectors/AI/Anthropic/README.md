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
        "Priority": 51
      },
      "AnthropicCli": {
        "Executable": "claude",
        "Model": null,
        "Priority": 32,
        "TimeoutSeconds": 180,
        "AllowInProduction": false
      }
    }
  }
}
```

### Dual Cloud + CLI endpoints and `Koan:Providers` routing

- **Cloud HTTP (`anthropic`, Priority 51):** activates when `ApiKey` (config or `ANTHROPIC_API_KEY`)
  is present.
- **Local Claude CLI (`anthropic-cli`, Priority 32, options `Koan:Ai:AnthropicCli`):** outside Production (or
  with `AllowInProduction`, or when `Koan:Providers:Ai` names the CLI source), `anthropic-cli` is usable when
  `claude` resolves and is signed in by its own indicators (`~/.claude/.credentials.json`, `~/.claude.json`, or
  `ANTHROPIC_API_KEY` in the process environment); its node probes `claude --version` at reach. A configured
  `Koan:Ai:Anthropic:ApiKey` is passed to the child as its credential but never signs the CLI in. It serves `Chat`,
  `Streaming`, `Vision`, `PdfIn` and `JsonSchema`. With nothing configured, a signed-in CLI is elected before the
  API key. Tools are offered through the instructed envelope; the source does not advertise `Tools`.
- **Sandboxed attachments:** when `AiAttachment` (`Vision` or `PdfIn`) payloads route to
  `anthropic-cli`, `CliAttachmentSandbox` materializes them into an isolated temp directory outside
  the repository and deletes them when the invocation completes.
- **Provider pinning:** pin `"anthropic"` or `"anthropic-cli"` globally via `Koan:Providers:Ai` or
  per verb via `Koan:Providers:Ai.Chat`, or switch live via
  `Ai.Sources.Select(...)` / `POST /ai/sources/select`.

## Runtime contract

- Startup performs zero blocking network calls.
- Each source (`anthropic` and `anthropic-cli`) is a node: its state, reason and correction show in
  `Ai.Sources.All()` and `GET /ai/sources`.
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
- `stop_reason` maps to `AiChatResponse.Finish`: `refusal` is `Refused`; `max_tokens` and
  `model_context_window_exceeded` are `Length`. A typed call (`Ai.Understand<T>`, `Ai.Chat<T>`) that finishes
  so fails in the AI layer with `AiFailureKind.Refused` or `Truncated`, not with a result. For truncation, raise
  `ChatOptions.MaxTokens` or `DefaultMaxTokens`.
- Streaming yields text deltas in order, then a final chunk that carries the complete tool calls, the finish
  reason and the usage, as a plain chat answer does. A cancelled stream throws `OperationCanceledException`.
- `VendorOptions` lay over the request: a value replaces, an object merges member by member, null removes.
  `model` and `stream` are refused: name the model on the request, and call the stream verb to stream.

## Failures and retries

- Cloud HTTP calls go through the core `AdapterHttp` with the shared AI profile, so a connection
  failure, 408, 429, 5xx and Anthropic's 529 (`overloaded_error`) are retried. A retry honours
  `Retry-After` and is bounded by `Koan:Ai:Retry` (`MaxAttempts` 3, `MaxDelaySeconds` 30 by default).
  Nothing is retried once a stream has started.
- Every other failure throws core's `AdapterFailureException`
  with `StatusCode` when a response arrived. Its `Kind` is one of `Unauthenticated`, `RateLimited`,
  `Overloaded`, `InvalidRequest` and so on. A 401 `authentication_error` names
  `Koan:Ai:Anthropic:ApiKey` and `ANTHROPIC_API_KEY`, and never echoes the key.
- An SSE `error` event inside a 200 stream throws the same exception and does not end the stream
  silently. For example, `overloaded_error` throws with `Kind` set to `Overloaded`.
- The adapter logs nothing itself: each call's receipt carries its failure kind, and core's HTTP client logs the
  status, the redacted vendor code and the attempt count, never the upstream body or a request header.

## Boundaries

- The provider does not manufacture API credentials.
- It does not implement embeddings or media generation, because Anthropic's Messages API has no
  such endpoints. The adapter does not advertise `Embed`.
- Prompt caching marks only the system block, and only at 1024 characters or more. Anthropic caches
  by a model-specific token minimum, so a marked block below that minimum is simply sent uncached.
- Structured output accepts only the JSON Schema subset Anthropic documents. Objects must close with
  `additionalProperties: false`; the adapter adds it where a schema leaves it out. A schema that
  declares any other `additionalProperties` value is rejected before sending with an
  `AdapterFailureException` (`Kind` `InvalidRequest`) that names its location. A dictionary-typed member of `T` produces
  such an open object, so `Ai.Chat<T>` with a `Dictionary<,>` property fails on Anthropic; use a list
  of key/value records instead. Unsupported keywords, for example `minLength`, `minimum` or `oneOf`,
  are rejected with HTTP 400, which surfaces as `Kind` `InvalidRequest`. `AiShape<T>` already moves
  `[Range]` and length limits into descriptions.
- `Temperature` and `TopP` are dropped while thinking is on and for the models that refuse them
  (`claude-*-4-6`, whose catalog entries say so), unless `VendorOptions` set them; any other model takes
  them as given.

See [TECHNICAL.md](./TECHNICAL.md) for wire mapping details.
