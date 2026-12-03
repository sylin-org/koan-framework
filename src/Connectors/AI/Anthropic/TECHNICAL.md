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
- Reasoning ([AI-0048](../../../../docs/decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md)): `ThinkingBudgetTokens > 0` or `Think = true` sends `thinking: { type: "enabled", budget_tokens }`, using `1024` when no budget is given; `Think = false` suppresses it. `Effort` sends `output_config.effort` (`Minimal` and `Low` map to `low`, then `medium`, `high`, `max`) beside any structured-output `format`. The budget is not checked against `max_tokens` or Anthropic's minimum; an invalid pair is the API's 400. With thinking active, or on a sampling-restricted model, mapped `temperature` and `top_p` are dropped unless `VendorOptions` supplies them.
- When `ResponseSchema` is provided, the adapter sends native structured output (see the next section) and returns the text content as `AiChatResponse.Text`. Real `tool_use` blocks are still returned as `ToolCalls`.
- `Stream` reads SSE `event:` and `data:` fields per event (a blank line resets the event name).
  - `message_start` sets the model.
  - `content_block_delta` with `delta.type == "text_delta"` yields a text chunk.
  - `message_delta` with `usage.output_tokens` yields a text-free chunk whose `TokensOutInc` is the increment over what was already reported.
  - `message_stop` ends the stream.
  - `ping`, `content_block_start` and `content_block_stop` are ignored.
- Before parsing, every event is passed to `AiProviderFailure.TryCreateFromStreamEvent`. An `event: error` (or a payload whose root carries `error`) throws `AiProviderException`, and `overloaded_error` classifies as `Overloaded`.

## Structured output

The wire contract was checked on 2026-11-29 against Anthropic's documentation:
[Structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs). The sections read were JSON outputs, JSON Schema limitations, how SDK transformation works, invalid outputs, schema complexity limits, migrating from the beta, and feature compatibility.

- The request carries `output_config: { format: { type: "json_schema", schema } }`. The schema comes from `AiPromptOptions.ResponseSchema`. No `anthropic-beta` header is sent: the docs say beta headers are no longer required, and the deprecated top-level `output_format` is not used.
- The model returns the JSON in an ordinary `text` content block, so `Chat` returns the concatenated text and `Stream` yields it as `text_delta` chunks.
- No tool is synthesized and `tool_choice` is never sent. Claude Opus 5.5, Claude Sonnet 5.5, and Claude Fable 5.1 and 5.2 (with their Mythos counterparts) reject a forced `tool_choice` with HTTP 400. The docs say the grammar applies only to Claude's direct output, not to tool use calls, tool results, or thinking. Grammar state resets between those sections, so native structured output composes with both thinking and tools.
- Real tools are declared beside `output_config`. The model may answer with `tool_use` (returned as `ToolCalls`) or with the schema-shaped text.
- The adapter makes one schema transformation, because the docs require `additionalProperties` to be `false` for objects. Every object schema that does not state `additionalProperties` gets `additionalProperties: false`. That covers a `type` of `"object"` (alone or in a type array) and any schema with `properties`, and it reaches `properties`, `$defs`, `definitions`, `items`, `prefixItems`, `anyOf`, `allOf`, and `oneOf`.
  - An explicit `additionalProperties: false` is kept. Any other explicit value (`true`, or a subschema) is unsupported by the docs ("`additionalProperties` set to anything other than `false`"), so the adapter throws `InvalidOperationException` before sending. The message names the JSON Pointer of the offending schema (for example `#/properties/Tags`) and never carries schema content.
  - `JsonSchemaExporter` emits `additionalProperties: { <value schema> }` for a dictionary-typed member, and `AiShape<T>` closes only schemas that have `properties`. So `Ai.Chat<T>` / `Ai.Understand<T>` with a `Dictionary<,>` member of `T` fails on this provider with that corrective message, where the old non-strict tool `input_schema` accepted it.
  - No other keyword is stripped or rewritten.
  - The API answers HTTP 400 for unsupported features, and that surfaces as `AiProviderException` with `Kind` `InvalidRequest`. Unsupported features include recursive schemas, `oneOf`, `not`, numeric and string length constraints, and array constraints beyond `minItems` 0 or 1.
  - `AiShape<T>` closes objects that have `properties` and moves `[Range]`, `[MinLength]` and `[MaxLength]` into descriptions.
- A structured answer whose `stop_reason` is `refusal` or `max_tokens` "might not match your schema", in the docs' words. `model_context_window_exceeded` ("The response filled the model's context window", per [Handling stop reasons](https://platform.claude.com/docs/en/build-with-claude/handling-stop-reasons), checked 2026-11-29) also cuts the JSON short. For all three, `Chat` throws `InvalidOperationException` and does not return that text. This matches how `Ai.Chat<T>` and `Ai.Understand<T>` report parse failures.
  - The message names the stop reason. For `max_tokens` it also names `MaxOutputTokens` / `ChatOptions.MaxTokens` and `Koan:Ai:Anthropic:DefaultMaxTokens`; for `model_context_window_exceeded` it says to shorten the input or use a larger-context model.
  - The message never carries the model's text.
  - `Stream` reads `stop_reason` from `message_delta`, and throws the same failure at `message_stop` or end of stream, after the text deltas already yielded.
  - Requests without a schema keep returning `FinishReason` unchanged.
- A `VendorOptions["output_config"]` object (for example `{ "effort": "low" }`) is merged member by member into the structured `output_config`. A vendor member of the same name wins.
- `DefaultModel` stays `claude-sonnet-4-6`, which the docs list as a supported structured-output model.
- The docs list citations and assistant prefill as incompatible with `output_config.format`. The adapter sends neither.

## Failures and retries

- `AnthropicAiModule` hands the adapter a core `AdapterHttp` from `AnthropicAdapter.CreateHttp`: the `AiProviderFailure.Profile` with the host's `Koan:Ai:Retry` and `TimeProvider`, the key (configured or `ANTHROPIC_API_KEY`) resolved once and sent as `x-api-key` to the configured base's origin only.
  - Per-endpoint calls (`InternalConnectionString`) use `At(endpoint)` over the same handler, so they retry the same way.
  - Every inference call is declared `RetryScope.Safe`: a connection failure, 408, 429, 5xx and 529 are retried, honouring `Retry-After`, bounded by `Koan:Ai:Retry`, and only with a replayable body. A 200 whose stream fails later is never resent.
- Chat, stream (before the first chunk) and model listing fail with the `AiProviderException` that `AiProviderFailure.Create(HttpFailure, ...)` builds from what `AdapterHttp` observed.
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

- `tests/Suites/AI/Connectors/Koan.AI.Connector.Anthropic.Tests` drives the adapter and a real `AddKoan()` host against a loopback Kestrel wire server: request shape, SSE framing, the tool loop, native structured output (`AnthropicStructuredOutputWireSpec`: `output_config.format`, no synthetic tool, real tools beside a schema, refusal and `max_tokens`), prompt-cache boundary, 429/529 retry, in-stream `overloaded_error`, 401 mapping and activation.
- Its `LiveAi` cells run only when `KOAN_AI_LIVE=1` and `ANTHROPIC_API_KEY` are both set.
