# Sylin.Koan.AI.Connector.Gemini — technical contract

## Responsibility

This package owns Google Gemini REST protocol translation and its zero-network activation descriptor. `Sylin.Koan.AI` owns provider-plan compilation, category/protocol routing, and source election.

Referencing the package contributes two provider ids, `gemini` (Cloud HTTP) and `gemini-cli` (Gemini CLI), to the host's immutable AI provider plan. Both adapters are DI-owned singletons.

## Configuration and activation

- Options bind at `Koan:Ai:Gemini`.
- API key resolution order: `Koan:Ai:Gemini:ApiKey`, then `GEMINI_API_KEY`, then `GOOGLE_API_KEY`.
- Cloud activation performs zero network requests. When an API key resolves, the AI layer derives one `gemini` source (`Priority = options.Priority`, default `50`) advertising `Chat`, `Embedding`, `Vision`, `AudioIn`, `PdfIn`, `JsonSchema`, `Tools`, `Streaming`, `Imagine`, and `Edit`.
- CLI activation (`gemini-cli`, default `CliPriority = 30`) is gated by its profile (`KoanEnv.Gate`; consent is `AllowCliInProduction`, or configuration naming `gemini-cli`) and is usable at compose when `CliExecutable` (`"gemini"`, falling back to `agy` under `%LOCALAPPDATA%/agy/bin` when the default is not installed) resolves and is signed in by its own indicators (`~/.gemini/oauth_creds.json`, `~/.gemini/google_accounts.json`, or `GEMINI_API_KEY` / `GOOGLE_API_KEY` in the process environment; for agy `~/.gemini/antigravity`), read by the CLI sub-layer's `CliReadinessProbe.Check`, which starts no process; its node's probe also runs `--version` at reach, and a configured `Koan:Ai:Gemini:ApiKey` is the child's credential, never a sign-in. It advertises `Chat`, `Vision`, `PdfIn`, `JsonSchema` and `Imagine`. It has no native stream (the layer answers a stream request with the whole answer as one chunk) and does not advertise `Tools`; offered tools go through the layer's instructed envelope (`AiInstructed`). A non-zero exit fails with `AdapterFailureException` carrying the exit code and the redacted, bounded stderr; the adapter logs nothing.
- The AI layer declares one node per adapter; `Ai.Sources.All()` describes each from its slot and node status.

## Wire protocol behavior

- Every HTTP call sends `x-goog-api-key`.
- Chat posts `/v1beta/models/{model}:generateContent`; streaming posts `/v1beta/models/{model}:streamGenerateContent?alt=sse` and parses SSE `data:` frames.
- `system` messages are extracted into `systemInstruction.parts`. Multimodal parts (`image/*`, `audio/*`, `application/pdf`) map to `inlineData`; tool declarations map to `tools[0].functionDeclarations`; tool calls and results map to `functionCall` and `functionResponse`.
- When `AiPromptOptions.ResponseSchema` is present, `generationConfig.responseMimeType` is set to `application/json` and `generationConfig.responseJsonSchema` receives the JSON Schema verbatim.
- Reasoning ([AI-0048](../../../../docs/decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md)) fills `generationConfig.thinkingConfig` unless `VendorOptions` already carries `thinkingConfig`. For models starting with `gemini-3`, `Effort` becomes `thinkingLevel` (`MINIMAL`, `LOW`, `MEDIUM`, `HIGH`; `Max` sends `HIGH`), otherwise `ThinkingBudgetTokens` (from `-1`) becomes `thinkingBudget`. For other models `ThinkingBudgetTokens` wins, otherwise `Effort` becomes a `thinkingBudget` of 512, 1024, 8192, 16384, or 24576. `Think` is not sent.
- Embeddings post `/v1beta/models/{model}:batchEmbedContents` with `models/{embedModel}` per item.
- `Imagine` and `Edit` post `/v1beta/models/{imageModel}:generateContent` with `generationConfig.responseModalities = ["TEXT", "IMAGE"]`, extracting returned `inlineData` bytes and any accompanying text as `RevisedPrompt`.

- Streaming reads each SSE `data:` payload (LF or CRLF framing). `usageMetadata.candidatesTokenCount` is the running total of the response so far (Google's reference defines it as the "total number of tokens across all the generated response candidates"), so each emitted chunk's `TokensOutInc` is the increment since the last emitted count. The count is read from every event. A chunk with no text (for example a candidate that finished with `SAFETY` and no parts) is skipped and the stream continues; its token count is carried into the next text chunk. When the stream closes with a count no text chunk carried (Gemini commonly ends on a `finishReason`/`usageMetadata` event with no text), one final chunk with an empty `DeltaText` carries the remaining `TokensOutInc`, so the increments always add up to Gemini's final `candidatesTokenCount`; `Ai.Stream` and `POST /ai/chat/stream` drop empty deltas. Streaming emits text deltas only: a streamed `functionCall` part is not surfaced.

## HTTP client, failures, and retries

- `GeminiAiModule` hands the adapter a core `AdapterHttp` from `GeminiAdapter.CreateHttp`: the `AiFailure.Profile` with `Koan:Ai:Retry` and the host `TimeProvider`, the key resolved once (configured, `GEMINI_API_KEY`, then `GOOGLE_API_KEY`) and sent as `x-goog-api-key` to the configured base's origin only. A request whose route differs from the default uses `At(route)` over the same handler. `RequestTimeoutSeconds` bounds the whole call, retry waits included; a call that outlives it surfaces as `Timeout`.
- Every inference call is declared `RetryScope.Safe`. A connection failure, 408, 429, 5xx and 529 are retried while the request body is replayable, never after a success's headers, unless the body's own code is final (`API_KEY_INVALID`, `PERMISSION_DENIED`). The wait is the `Retry-After` header when present; Gemini usually reports its wait in the body (`error.details[].retryDelay`, `RetryInfo`), which the retry does not read, so it backs off from `Koan:Ai:Retry:BaseDelayMilliseconds` instead. The final `AdapterFailureException.RetryAfter` does carry the body's `retryDelay`.
- Every non-success answer goes through `AiFailure`: the Gemini error shape `{"error":{"code","message","status","details"}}` is classified by `details[].reason` (`API_KEY_INVALID` is `Unauthenticated`, even though Gemini sends it as HTTP 400 `INVALID_ARGUMENT`), then `status` (`UNAUTHENTICATED`, `PERMISSION_DENIED`, `RESOURCE_EXHAUSTED`, `UNAVAILABLE`), then the HTTP status (400 `INVALID_ARGUMENT` is `InvalidRequest`, 404 `NOT_FOUND` is `NotFound`). The message names the provider, status, and sanitized vendor code; credential failures name `Koan:Ai:Gemini:ApiKey`, `GEMINI_API_KEY`, and `GOOGLE_API_KEY`. Log lines carry only operation, status, kind, sanitized code, and attempt count, never the body or the key.
- An SSE payload whose root carries `error` throws the same classified exception (`error.code` is the status). A 200 answer with `promptFeedback.blockReason` and no candidates throws `AdapterFailureException` (`Kind = InvalidRequest`, `Meaning.FamilyKind = AiFailureKind.Blocked`, not retry-safe, `NativeCode` = the block reason) from both chat and streaming.

## Wire evidence

`tests/Suites/AI/Connectors/Koan.AI.Connector.Gemini.Tests` drives the adapter and a real `AddKoan()` host over loopback HTTP against a scripted Kestrel wire server and asserts what crossed the wire. Streaming token semantics and the blocked-prompt shape follow the Gemini API reference at <https://ai.google.dev/api/generate-content> (consulted 2026-11-28); error statuses follow <https://ai.google.dev/gemini-api/docs/troubleshooting>.

## Boundaries

Koan does not supply an API key, provision Google Cloud/AI Studio quotas, retry anything other than HTTP 429 and 503, surface streamed function calls, read `ConnectionStrings:Gemini`, or guarantee model behavior beyond Google's REST wire contract.
