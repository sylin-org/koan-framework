# Sylin.Koan.AI.Connector.Anthropic — technical contract

## Responsibility

This package owns Anthropic Messages API REST/SSE translation and zero-network credential activation. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, and health monitoring.

Referencing the package contributes provider ids `anthropic` (Cloud HTTP) and `anthropic-cli` (Claude CLI) (`[ProvidesCapability("koan.ai.provider.anthropic")]`) to the host's AI provider plan. Both adapters are registered as DI singletons.

## Configuration and activation

- Options bind from `Koan:Ai:Anthropic`.
- `ApiKey` falls back to `ANTHROPIC_API_KEY` when empty or whitespace.
- Requests send `x-api-key` and `anthropic-version` (default `2023-06-01`) headers.
- The Cloud source is usable when `ApiKey` resolves (config or environment variable); nothing probes a network endpoint at startup. The AI layer derives the source from the adapter's `AiProfile` and elects it.
- The adapter implements `IChat`, `IChatStream`, `IToolCalls`, `INativeSchema` and `IAiModelCatalog`; its profile states `Sees`, `Reads`, `CallsTools` and `Constrains`, `Usage = Cumulative`, and `Priority` (default `51`). The names a source shows (`Chat`, `Vision`, `PdfIn`, ...) are derived from those (`AiCapabilities.Of`).
- The Claude CLI source (`anthropic-cli`) binds `AnthropicCliOptions` from `Koan:Ai:AnthropicCli`: `Executable` (`"claude"`), `Model`, `Priority` (`32`), `TimeoutSeconds` (`180`) and `AllowInProduction` (`false`). It is gated by its profile (`KoanEnv.Gate`; consent is `AllowInProduction`, or configuration naming `anthropic-cli`) and checked by the CLI sub-layer's `CliReadinessProbe`: at compose, `Check` reads that the executable resolves and one of the adapter's sign-in indicators is present (`~/.claude/.credentials.json`, `~/.claude.json`, or `ANTHROPIC_API_KEY` in the process environment), starting no process; at reach, the node's probe also runs `--version`. `Koan:Ai:Anthropic:ApiKey`, when set, is passed to the child as `ANTHROPIC_API_KEY` and is the node's optional credential; it never signs the CLI in, so with a key and a signed-out CLI the keyed `anthropic` wins.
- The AI layer declares one node per adapter; `Ai.Sources.All()` describes each from its slot and node status.

## Protocol mapping

- `Chat` and `Stream` post to `/v1/messages` with `max_tokens` defaulting to `DefaultMaxTokens` (`4096`). The payload is a `JsonObject` sent through the source-generated `AnthropicJson` context; answers and stream events are read through it too, so the adapter is NativeAOT-clean.
- The AI layer names the model: the request's, else the profile's `DefaultModel` (`AiModelCatalog.Resolve`). Called with none, the adapter refuses with `InvalidRequest`.
- `system` messages are extracted into the top-level `system` block array; blocks with length >= 1024 receive `cache_control: { type: "ephemeral" }` when `EnablePromptCaching` is true.
- Message parts map `text`, `tool-call` (`tool_use`), and `tool` / `tool-result` (`tool_result` in `user` turns with consecutive-turn coalescing). Media are read by the layer's `AiMedia.Of` (bytes, data URI, base64, a sniffed MIME type, an http(s) URL); the adapter writes an image as an `image` block (`base64`, or `url` for a link), a PDF as a `document` block, and anything else as labelled text.
- Reasoning ([AI-0048](../../../../docs/decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md)): `ThinkingBudgetTokens > 0` or `Think = true` sends `thinking: { type: "enabled", budget_tokens }`, using `1024` when no budget is given; `Think = false` suppresses it. `Effort` sends `output_config.effort` (`Minimal` and `Low` map to `low`, then `medium`, `high`, `max`) beside any structured-output `format`. The budget is not checked against `max_tokens` or Anthropic's minimum; an invalid pair is the API's 400. With thinking active, or on a sampling-restricted model, mapped `temperature` and `top_p` are dropped unless `VendorOptions` supplies them.
- When `ResponseSchema` is provided, the adapter sends native structured output (see the next section) and returns the text content as `AiChatResponse.Text`. Real `tool_use` blocks are still returned as `ToolCalls`.
- `Stream` is read by the layer's `AiStreamReader` (server-sent events) and built by `AiStreamAssembler`; the adapter maps Anthropic's event vocabulary only.
  - `message_start` names the model and the input tokens.
  - `content_block_start` of type `tool_use` opens a tool call; `input_json_delta` adds to its arguments.
  - `content_block_delta` with `text_delta` yields a text chunk.
  - `message_delta` carries `stop_reason` and the cumulative `usage.output_tokens`.
  - `message_stop` yields the final chunk: the complete tool calls, the finish reason with its native string, and the usage. A body that ends without it yields the same final chunk.
  - `ping` and `content_block_stop` are ignored.
- Before it is read, every event is passed to `AiFailure.TryCreateFromStreamEvent`. An `event: error` (or a payload whose root carries `error`) throws `AdapterFailureException`, and `overloaded_error` classifies as `Overloaded`. An event that is not Anthropic's JSON fails the stream with `InvalidResponse`. Chunks already yielded stand, and a cancelled stream throws `OperationCanceledException`.

## Structured output

The wire contract was checked on 2026-11-29 against Anthropic's documentation:
[Structured outputs](https://platform.claude.com/docs/en/build-with-claude/structured-outputs). The sections read were JSON outputs, JSON Schema limitations, how SDK transformation works, invalid outputs, schema complexity limits, migrating from the beta, and feature compatibility.

- The request carries `output_config: { format: { type: "json_schema", schema } }`. The schema comes from `AiPromptOptions.ResponseSchema`. No `anthropic-beta` header is sent: the docs say beta headers are no longer required, and the deprecated top-level `output_format` is not used.
- The model returns the JSON in an ordinary `text` content block, so `Chat` returns the concatenated text and `Stream` yields it as `text_delta` chunks.
- No tool is synthesized and `tool_choice` is never sent. Claude Opus 5.5, Claude Sonnet 5.5, and Claude Fable 5.1 and 5.2 (with their Mythos counterparts) reject a forced `tool_choice` with HTTP 400. The docs say the grammar applies only to Claude's direct output, not to tool use calls, tool results, or thinking. Grammar state resets between those sections, so native structured output composes with both thinking and tools.
- Real tools are declared beside `output_config`. The model may answer with `tool_use` (returned as `ToolCalls`) or with the schema-shaped text.
- The adapter makes one schema transformation, because the docs require `additionalProperties` to be `false` for objects. Every object schema that does not state `additionalProperties` gets `additionalProperties: false`. That covers a `type` of `"object"` (alone or in a type array) and any schema with `properties`, and it reaches `properties`, `$defs`, `definitions`, `items`, `prefixItems`, `anyOf`, `allOf`, and `oneOf`.
  - An explicit `additionalProperties: false` is kept. Any other explicit value (`true`, or a subschema) is unsupported by the docs ("`additionalProperties` set to anything other than `false`"), so the adapter throws `AdapterFailureException` with `Kind` `InvalidRequest` before sending. The message names the JSON Pointer of the offending schema (for example `#/properties/Tags`) and never carries schema content.
  - `JsonSchemaExporter` emits `additionalProperties: { <value schema> }` for a dictionary-typed member, and `AiShape<T>` closes only schemas that have `properties`. So `Ai.Chat<T>` / `Ai.Understand<T>` with a `Dictionary<,>` member of `T` fails on this provider with that corrective message, where the old non-strict tool `input_schema` accepted it.
  - No other keyword is stripped or rewritten.
  - The API answers HTTP 400 for unsupported features, and that surfaces as `AdapterFailureException` with `Kind` `InvalidRequest`. Unsupported features include recursive schemas, `oneOf`, `not`, numeric and string length constraints, and array constraints beyond `minItems` 0 or 1.
  - `AiShape<T>` closes objects that have `properties` and moves `[Range]`, `[MinLength]` and `[MaxLength]` into descriptions.
- A structured answer whose `stop_reason` is `refusal` or `max_tokens` "might not match your schema", in the docs' words. `model_context_window_exceeded` ("The response filled the model's context window", per [Handling stop reasons](https://platform.claude.com/docs/en/build-with-claude/handling-stop-reasons), checked 2026-11-29) also cuts the JSON short. The adapter does not throw for them: `Finishes` maps `refusal` to `Refused` and both `max_tokens` and `model_context_window_exceeded` to `Length`, with the native string on `NativeFinish`. The AI layer fails a typed call that finishes so with `AiFailureKind.Refused` or `Truncated` (Ai§3 Typed output).
  - The message never carries the model's text.
  - On a stream the finish arrives on the final chunk, after the text deltas already yielded.
  - Requests without a schema keep returning `FinishReason` unchanged.
- `VendorOptions` are laid over the payload by the layer's `VendorOptionsOverlay`: a value replaces, an object merges member by member (so `{ "output_config": { "effort": "low" } }` keeps the structured `format`), and null removes. `model` and `stream` are refused with `InvalidRequest`.
- `DefaultModel` stays `claude-sonnet-4-6`, which the docs list as a supported structured-output model.
- The docs list citations and assistant prefill as incompatible with `output_config.format`. The adapter sends neither.

## Failures and retries

- The adapter declares its HTTP on its profile (`AiFailure.Profile` with the host's `Koan:Ai:Retry`, sending the key as `x-api-key`); the AI layer declares node `ai:anthropic`, and the node holds the client, bound to the route and the key (configured or `ANTHROPIC_API_KEY`), which reaches the configured base's origin only. A source without a key is a node `unavailable (unauthenticated)`, and no request is sent.
  - Chat and stream wait for the node on first use. Model listing runs in the node's validate step, through its client.
  - Per-endpoint calls (`InternalConnectionString`) use `At(endpoint)` over the same handler, so they retry the same way.
  - Every inference call is declared `RetryScope.Safe`: a connection failure, 408, 429, 5xx and 529 are retried, honouring `Retry-After`, bounded by `Koan:Ai:Retry`, and only with a replayable body. A 200 whose stream fails later is never resent.
- Chat, stream (before the first chunk) and model listing fail with the `AdapterFailureException` that `AiFailure.Create(HttpFailure, ...)` builds from what `AdapterHttp` observed.
  - The exception carries `NodeId = "ai:anthropic"`, `Kind`, `RetryAfter`, and the redacted vendor `error.type` as `NativeCode`; the status and attempt count are in its message.
  - The setup hint names `Koan:Ai:Anthropic:ApiKey` and `ANTHROPIC_API_KEY`.
- The adapter logs nothing. The layer records each call on an `AiStepReceipt`, a failed one with its kind, and core's `AdapterHttp` logs a failure without its body.

## Claude CLI

`anthropic-cli` is the reference CLI adapter. The `Koan.AI.Cli` sub-layer hosts the process (`ICliProcessRunner`), sandboxes attachments, resolves the executable and probes it; the layer's `AiTranscript` renders the conversation, `AiInstructed` supplies the tool envelope and its parser, and `AiStreamReader` / `AiStreamAssembler` frame and build the stream. The adapter keeps only claude's own parts.

- It runs `claude -p --safe-mode --strict-mcp-config --no-chrome --tools "" --no-session-persistence --output-format stream-json --verbose --include-partial-messages`, with `--system-prompt` (the system messages), `--model` (unless the layer's model is `default`), and `--json-schema` (the request's schema, or the tool envelope's when tools are offered). The transcript goes on stdin; staged attachments are listed as `@file`.
- It implements `IChat`, `IChatStream` and `INativeSchema`. `Stream` reads the JSON lines as they arrive: `stream_event` `text_delta` events are text chunks, an `assistant` message adds only the text no delta carried, and the `result` line gives the finish, the tool calls read by `AiInstructed.TryReadToolCalls`, the usage (input counts `input_tokens`, `cache_creation_input_tokens` and `cache_read_input_tokens`) and the model (the first `modelUsage` key). A structured answer is read from the result's `structured_output`, never streamed as raw JSON. `Chat` is the same run read to its end.
- Failures are `AdapterFailureException` with `NodeId = "ai:anthropic-cli"`. A `stream_event` error or an `is_error` result classifies by its code (`authentication_error`, `permission_error`, `rate_limit_error`, `overloaded_error`, `invalid_request_error`, `not_found_error`, `api_error`, `error_max_turns`); a non-zero exit fails with the exit code as `NativeCode` and the child's stderr, bounded at `Redactor.CaptureLimit` and redacted of the key it was given; a clean exit without a result is `InvalidResponse`. A failure after the first chunk fails the stream while the chunks already yielded stand. Cancellation kills the process tree.
- The adapter logs nothing.

## Boundaries

- The package does not perform startup network probing, or store credentials outside standard configuration and environment variables.
- It does not mark `cache_control` on tools or messages, and does not surface cache usage tokens.
- The 1024-character system-block rule is a character heuristic. Anthropic's documented minimum cacheable prefix is a model-specific token count, and a marked block below it is not rejected.
- Anthropic's Messages API has no embeddings endpoint, so the adapter does not implement `IEmbed` or advertise `Embed`.

## Evidence

- `tests/Suites/AI/Connectors/Koan.AI.Connector.Anthropic.Tests` drives the adapter and a real `AddKoan()` host against a loopback Kestrel wire server: request shape, SSE framing, the tool loop, native structured output (`AnthropicStructuredOutputWireSpec`: `output_config.format`, no synthetic tool, real tools beside a schema, refusal and `max_tokens`), prompt-cache boundary, 429/529 retry, in-stream `overloaded_error`, 401 mapping and activation.
- `ClaudeCliConformance` runs core's conformance class on `anthropic-cli`; `ClaudeCliStreamSpec` replays a recorded claude stream-json transcript through `ScriptedCliRunner` (order, final chunk, cancellation, failures after a delta, stderr redaction); `ClaudeCliElectionSpec` covers `anthropic` and `anthropic-cli` on one switchboard entry, the signed-in rule (a key never signs the CLI in), that compose starts no process while the probe runs at reach, and that a failing run writes no secret to a log.
- Its `LiveAi` cells run only when `KOAN_AI_LIVE=1` and `ANTHROPIC_API_KEY` are both set.
