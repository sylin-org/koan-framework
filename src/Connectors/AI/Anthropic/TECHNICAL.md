# Sylin.Koan.AI.Connector.Anthropic — technical contract

## Responsibility

This package owns Anthropic Messages API REST/SSE translation and zero-network credential activation. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, and health monitoring.

Referencing the package contributes provider id `anthropic` (`[ProvidesCapability("koan.ai.provider.anthropic")]`) to the host's AI provider plan. The adapter is registered as a DI singleton and disposed with the host.

## Configuration and activation

- Options bind from `Koan:Ai:Anthropic`.
- `ApiKey` falls back to `ANTHROPIC_API_KEY` when empty or whitespace.
- Requests send `x-api-key` and `anthropic-version` (default `2023-06-01`) headers.
- Activation requires `ApiKey` (config or environment variable); otherwise activation returns `null` without probing any network endpoint.
- The published `anthropic` source advertises `Chat`, `Vision`, `PdfIn`, `JsonSchema`, `Tools`, and `Streaming` with `Priority` (default `50`).

## Protocol mapping

- `Chat` and `Stream` post to `/v1/messages` with `max_tokens` defaulting to `DefaultMaxTokens` (`4096`).
- `system` messages are extracted into the top-level `system` block array; blocks with length >= 1024 receive `cache_control: { type: "ephemeral" }` when `EnablePromptCaching` is true.
- Message parts map `text`, `image` (`base64` or `url`), `pdf` (`document` with `application/pdf` base64 source), `tool-call` (`tool_use`), and `tool` / `tool-result` (`tool_result` in `user` turns with consecutive-turn coalescing).
- When `ResponseSchema` is provided, the adapter injects tool `__koan_structured_output` with `input_schema`, sets `tool_choice: { type: "tool", name: "__koan_structured_output" }`, and returns the matched `tool_use.input` JSON as `AiChatResponse.Text` with `ToolCalls = null`.
- `Stream` parses Anthropic SSE `content_block_delta` events where `delta.type == "text_delta"`.

## Boundaries

The package does not perform startup network probing, store credentials outside standard configuration/environment variables, or add automatic retries.
