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
- Chat posts `/v1beta/models/{model}:generateContent`; streaming posts `/v1beta/models/{model}:streamGenerateContent?alt=sse`, read by the layer's `AiStreamReader` and assembled by `AiStreamAssembler`. The model is resolved through the layer's `AiModelCatalog`; a `models/` prefix is dropped once.
- `system` messages are extracted into `systemInstruction.parts`; consecutive turns of one role merge. Parts are classified by the layer's `AiMedia`: a URL becomes `fileData`, text becomes `text`, bytes become `inlineData` with their MIME type. Tool declarations map to `tools[0].functionDeclarations`; tool calls and results map to `functionCall` and `functionResponse` (a non-object result is wrapped as `{"result": ...}`).
- `VendorOptions` go through the layer's `VendorOptionsOverlay`: the request members `contents`, `tools`, `toolConfig`, `safetySettings`, `systemInstruction`, `generationConfig` and `cachedContent` lay at the root, every other key inside `generationConfig`; a null removes the mapped value, `model` and `stream` are refused with `InvalidRequest` before a request is sent, and an empty `generationConfig` is not sent.
- When `AiPromptOptions.ResponseSchema` is present, `generationConfig.responseMimeType` is set to `application/json` and `generationConfig.responseJsonSchema` receives the JSON Schema verbatim.
- Reasoning ([AI-0048](../../../../docs/decisions/AI-0048-ai-pipeline-middleware-reasoning-options-and-capability-election-facts.md)) fills `generationConfig.thinkingConfig` unless `VendorOptions` already carries `thinkingConfig`. For models starting with `gemini-3`, `Effort` becomes `thinkingLevel` (`MINIMAL`, `LOW`, `MEDIUM`, `HIGH`; `Max` sends `HIGH`), otherwise `ThinkingBudgetTokens` (from `-1`) becomes `thinkingBudget`. For other models `ThinkingBudgetTokens` wins, otherwise `Effort` becomes a `thinkingBudget` of 512, 1024, 8192, 16384, or 24576. `Think` is not sent.
- Embeddings post `/v1beta/models/{model}:batchEmbedContents` with `models/{embedModel}` per item. An empty input sends nothing; an answer with no vector is `InvalidResponse`; `usageMetadata.promptTokenCount`, when present, is the response's `TokensIn` (RA17).
- The catalog lists `GET /v1beta/models` page by page (`nextPageToken`). Each entry states its limits (RA10): a model whose `supportedGenerationMethods` name an embed method states its `Dimension` (from the adapter's table: `gemini-embedding-001` 3072, `text-embedding-004` and `embedding-001` 768) and `MaxBatch = 100`; any other states `MaxOutput = outputTokenLimit`. The listing runs at validation and is never awaited by a call.
- `Imagine` and `Edit` post `/v1beta/models/{imageModel}:generateContent` with `generationConfig.responseModalities = ["TEXT", "IMAGE"]`, extracting returned `inlineData` bytes and any accompanying text as `RevisedPrompt`. Reference and mask images go as `inlineData` with the MIME type `AiMedia` sniffs (else `image/png`). An answer with no image fails `Blocked` when Gemini gave a block reason or a blocked finish, otherwise `InvalidResponse`.
- Finish reasons: `STOP` is `Stop`, `MAX_TOKENS` is `Length`, and `SAFETY`, `RECITATION`, `BLOCKLIST`, `PROHIBITED_CONTENT`, `SPII` and the `IMAGE_*` safety reasons are `Blocked`. A prompt blocked with `promptFeedback.blockReason` and no candidate finishes `Blocked` with the block reason as `NativeFinish`, from chat and streaming alike; an answer carrying function calls finishes `ToolCalls`. An untyped chat returns that finish; the layer fails a typed answer that finished `Blocked` or `Length`.
- Streaming: `usageMetadata.candidatesTokenCount` is the running total (`AiProfile.Usage = Cumulative`), so the assembler emits increments that add up to Gemini's final count. Thought parts are skipped. A streamed `functionCall` is surfaced as a tool call; the final chunk carries the finish, usage, model version and tool calls. A malformed event is `InvalidResponse`.

## HTTP client, failures, and retries

- The adapter's node holds the client. `GeminiAdapter.Profile` declares the `AiFailure.Profile` (with `Koan:Ai:Retry`) carrying the credential (configured, `GEMINI_API_KEY`, then `GOOGLE_API_KEY`) as `x-goog-api-key`, sent to the configured base's origin only; every call sends through the node's `AdapterHttp` with a source-generated JSON context (`GeminiJson`). `RequestTimeoutSeconds` bounds the whole call, retry waits included; a call that outlives it surfaces as `Timeout`. The adapter logs nothing.
- Every inference call is declared `RetryScope.Safe`. A connection failure, 408, 429, 5xx and 529 are retried while the request body is replayable, never after a success's headers, unless the body's own code is final (`API_KEY_INVALID`, `PERMISSION_DENIED`). The wait is the `Retry-After` header when present; otherwise the `RetryInfo.retryDelay` Gemini states in the body (`HttpProfile.RetryWait`, R16), capped by `Koan:Ai:Retry:MaxDelaySeconds`; otherwise the backoff from `Koan:Ai:Retry:BaseDelayMilliseconds`. The final `AdapterFailureException.RetryAfter` carries the body's wait.
- Gemini's own codes (`GeminiFailures`, through `HttpProfile.ReadCodes` and a `FailureMap`): the error shape `{"error":{"code","message","status","details"}}` is classified by `details[].reason` (`API_KEY_INVALID` is `Unauthenticated`, even though Gemini sends it as HTTP 400 `INVALID_ARGUMENT`), then `status` (`UNAUTHENTICATED`, `PERMISSION_DENIED`, `RESOURCE_EXHAUSTED`, `UNAVAILABLE`, `INVALID_ARGUMENT`, `FAILED_PRECONDITION`, `NOT_FOUND`, `DEADLINE_EXCEEDED`, `INTERNAL`), then the HTTP status. The message names the provider, status, and sanitized vendor code; credential failures name `Koan:Ai:Gemini:ApiKey`, `GEMINI_API_KEY`, and `GOOGLE_API_KEY`.
- An SSE payload whose root carries `error` throws the same classified exception (`error.code` is the status).

## Wire evidence

`tests/Suites/AI/Connectors/Koan.AI.Connector.Gemini.Tests` drives the adapter and a real `AddKoan()` host over loopback HTTP against a scripted Kestrel wire server and asserts what crossed the wire. Streaming token semantics and the blocked-prompt shape follow the Gemini API reference at <https://ai.google.dev/api/generate-content> (consulted 2026-11-28); error statuses follow <https://ai.google.dev/gemini-api/docs/troubleshooting>.

## Boundaries

Koan does not supply an API key, provision Google Cloud/AI Studio quotas, retry a failure after a success's headers, read `ConnectionStrings:Gemini`, or guarantee model behavior beyond Google's REST wire contract.
