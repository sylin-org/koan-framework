# Sylin.Koan.AI.Connector.Anthropic — technical contract

## Responsibility

This package owns Anthropic Messages API REST/SSE translation and zero-network credential activation. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, and health monitoring.

Referencing the package contributes provider ids `anthropic` (Cloud HTTP) and `anthropic-cli` (Claude CLI) (`[ProvidesCapability("koan.ai.provider.anthropic")]`) to the host's AI provider plan. Both adapters are registered as DI singletons.

## Configuration and activation

- Options bind from `Koan:Ai:Anthropic`.
- `ApiKey` falls back to `ANTHROPIC_API_KEY` when empty or whitespace.
- Requests send `x-api-key` and `anthropic-version` (default `2023-06-01`) headers.
- Cloud activation requires `ApiKey` (config or environment variable) and `Transport != "cli"`; otherwise activation returns `null` without probing any network endpoint.
- The published `anthropic` source advertises `Chat`, `Vision`, `PdfIn`, `JsonSchema`, `Tools`, and `Streaming` with `Priority` (default `51`).
- CLI activation (`anthropic-cli`, default `CliPriority = 32`) checks `KoanEnv.Gate.Announce` (`AllowCliInProduction || Transport == "cli"`) and probes `CliExecutable` (`"claude"`) via `CliReadinessProbe` (`~/.claude/.credentials.json`, `~/.claude.json`, or `ANTHROPIC_API_KEY`).
- Both contributors publish `AiEndpointDescriptor` entries into `IAiEndpointCatalog`.

## Protocol mapping

- `Chat` and `Stream` post to `/v1/messages` with `max_tokens` defaulting to `DefaultMaxTokens` (`4096`).
- `system` messages are extracted into the top-level `system` block array; blocks with length >= 1024 receive `cache_control: { type: "ephemeral" }` when `EnablePromptCaching` is true.
- Message parts map `text`, `image` (`base64` or `url`), `pdf` (`document` with `application/pdf` base64 source), `tool-call` (`tool_use`), and `tool` / `tool-result` (`tool_result` in `user` turns with consecutive-turn coalescing).
- When `ResponseSchema` is provided, the adapter injects tool `__koan_structured_output` with `input_schema`, sets `tool_choice: { type: "tool", name: "__koan_structured_output" }`, and returns the matched `tool_use.input` JSON as `AiChatResponse.Text` with `ToolCalls = null`.
- `Stream` reads SSE `event:` and `data:` fields per event (a blank line resets the event name).
  - `message_start` sets the model.
  - `content_block_delta` with `delta.type == "text_delta"` yields a text chunk.
  - `message_delta` with `usage.output_tokens` yields a text-free chunk whose `TokensOutInc` is the increment over what was already reported.
  - `message_stop` ends the stream.
  - `ping`, `content_block_start` and `content_block_stop` are ignored.
- Before parsing, every event is passed to `AiProviderFailure.TryCreateFromStreamEvent`. An `event: error` (or a payload whose root carries `error`) throws `AiProviderException`, and `overloaded_error` classifies as `Overloaded`.

## Failures and retries

- `AnthropicAiModule` builds the adapter's client with `AiHttpClientFactory.Create(sp, timeout)`. The chain is `AiTransientRetryHandler` over `SocketsHttpHandler`, with cookies off.
  - The adapter receives the host's `AiRetryOptions` and `TimeProvider`, so per-endpoint clients (`InternalConnectionString`) retry the same way.
  - The handler retries 429, 503 and 529 only. It honours `Retry-After`, is bounded by `Koan:Ai:Retry`, and resends only replayable `StringContent`. A 200 whose stream fails later is never resent.
- Chat, stream (before the first chunk) and model listing replace `EnsureSuccessStatusCode` with `AiProviderFailure.Create`.
  - The exception carries `Provider = "anthropic"`, `Kind`, `StatusCode`, `RetryAfter`, `Attempts`, and the redacted vendor `error.type` as `ProviderErrorCode`.
  - The setup hint names `Koan:Ai:Anthropic:ApiKey` and `ANTHROPIC_API_KEY`.
- Warning logs carry the operation, kind, status, vendor code and attempts. They never carry the error body.

## Boundaries

- The package does not perform startup network probing, or store credentials outside standard configuration and environment variables.
- It does not stream `tool_use` input (`input_json_delta`). Tool loops are non-streaming.
- It does not mark `cache_control` on tools or messages, and does not surface cache usage tokens.
- The 1024-character system-block rule is a character heuristic. Anthropic's documented minimum cacheable prefix is a model-specific token count, and a marked block below it is not rejected.
- Anthropic's Messages API has no embeddings endpoint, so the adapter does not implement `IEmbedAdapter` or advertise `Embed`.

## Evidence

- `tests/Suites/AI/Connectors/Koan.AI.Connector.Anthropic.Tests` drives the adapter and a real `AddKoan()` host against a loopback Kestrel wire server: request shape, SSE framing, the tool loop, structured output, prompt-cache boundary, 429/529 retry, in-stream `overloaded_error`, 401 mapping and activation.
- Its `LiveAi` cells run only when `KOAN_AI_LIVE=1` and `ANTHROPIC_API_KEY` are both set.
