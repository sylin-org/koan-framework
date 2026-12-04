# Sylin.Koan.AI.Connector.OpenAI — technical contract

## Responsibility

This package owns the OpenAI and GLM rows of the AI layer's OpenAI wire (`Koan.AI.Adapters.OpenAiWire`), OpenAI's image and audio routes, and the Codex CLI adapter. The chat, stream, embeddings and model-listing wire is the layer's. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, health monitoring, and the shared failure and retry owner (`Koan.AI.Resilience`).

Referencing the package registers provider ids `openai` (Cloud HTTP), `openai-cli` (Codex CLI), and `glm` (GLM Cloud HTTP) (`[ProvidesCapability("koan.ai.provider.openai")]`) to the host. Each id has one adapter type (`OpenAiAdapter`, `OpenAiCliAdapter`, `GlmAdapter`), registered once with `AddAiProvider`.

## Configuration and activation

- Options bind from `Koan:Ai:OpenAI`, `Koan:Ai:Glm` and `Koan:Ai:OpenAiCli` (the Codex CLI: `Executable`, `Model`, `Priority`, `TimeoutSeconds`, `AllowInProduction`).
- A key has one path: the `CredentialResolver` on the source's node profile. OpenAI `ApiKey` falls back to `OPENAI_API_KEY`; GLM `ApiKey` falls back to `GLM_API_KEY`, then `ZHIPU_API_KEY`. Nothing else reads a key from the environment.
- Optional `Organization` and `Project` map to `OpenAI-Organization` and `OpenAI-Project` headers (OpenAI only; never sent to GLM).
- Each adapter states its `AiProfile` (transport, priority, route, credential, default models and limits); the AI layer derives the source, gates and elects it. The OpenAI Cloud source is usable when `ApiKey` resolves; with `ConnectionStrings:OpenAI` or a non-default `BaseUrl` the key is optional. No cloud source is probed; the `openai` node's validate step lists `GET /v1/models` once.
- The published `openai` source advertises `Chat`, `Embedding`, `Vision`, `PdfIn`, `Streaming`, `JsonSchema`, `Tools`, `Imagine`, `Edit`, `Transcribe`, and `Speak` with `Priority` (default `52`).
- GLM activation requires a key and nothing else. The published `glm` source (default `Priority = 49`) advertises the following:
  - `Chat`, `Streaming`, and `Tools` with `DefaultModel` (`glm-5.1`).
  - `Vision` with `VisionModel` (`glm-5.3-flash`).
  - `Embedding` with `EmbeddingModel` (`embedding-3`, `Dimensions = 2048`; `embedding-2` maps to `1024`). The dialect defines the embeddings route for the mainland endpoint and compatible hosts. `GlmAdapter.Create` uses that route to select the shape that implements `IEmbed`.
- CLI activation (`openai-cli`, default `Koan:Ai:OpenAiCli:Priority = 31`) does the following:
  - is gated by its profile (`KoanEnv.Gate`; consent is `Koan:Ai:OpenAiCli:AllowInProduction`, or configuration naming `openai-cli`);
  - is usable at compose when `Executable` (`"codex"`) resolves (on PATH, or where the adapter's profile says codex installs: the VS Code extension's `bin`, `%LOCALAPPDATA%/OpenAI/Codex/bin`, the Windows app, `Codex.app`) and is signed in (`~/.codex/auth.json`), read by the CLI sub-layer's `CliReadinessProbe.Check`, which starts no process; a configured `Koan:Ai:OpenAI:ApiKey` is passed to the child but never signs it in. Its node's probe also runs `--version`, at reach;
  - publishes `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema` and `Imagine`. It runs `codex exec - --json` and implements `IChatStream` over the JSONL events, read by the layer's `AiStreamReader` and assembled by `AiStreamAssembler`: `item.delta` / `agent_message_delta` are pieces, `item.completed` (an `agent_message`) a whole message (several join with a newline), `turn.completed` the usage. A schema, or the tool envelope's, goes as an `--output-schema` file, and such an answer is read whole. It does not advertise `Tools`; offered tools go through the layer's instructed envelope (`AiInstructed`);
  - `Imagine` turns on codex's image tool and reads the file from the sandbox or from `~/.codex/generated_images/<thread>`; the run is driven by the CLI's chat model, so the request's image model is not passed;
  - fails a terminal event or non-zero exit with `AdapterFailureException`. A reconnect notice is nonterminal and requires a completed turn. A clean exit with no answer or malformed JSON lines gives `InvalidResponse`. Diagnostics are bounded and redacted, and the adapter logs no process output.
- The AI layer declares one node per adapter; `Ai.Sources.All()` describes each from its slot and node status. GLM's node, without a key, is not in use and its correction names the key's sources ("Koan:Ai:Glm:ApiKey, or the GLM_API_KEY (alias ZHIPU_API_KEY) environment variable…").
- `OpenAiModule.Report` publishes `AiGlmBaseUrl`, `AiGlmDefaultModel`, `AiGlmVisionModel`, `AiGlmEmbeddingModel`, and `AiGlmCredentialSource`. The last one is the name of the source the node's own resolver finds the key in (`Koan:Ai:Glm:ApiKey`, `GLM_API_KEY`, `ZHIPU_API_KEY`, or `none`), never its value.

## Wire dialects

There is one wire, the layer's `OpenAiWireAdapterBase`, and one dialect type, the layer's `OpenAiWireDialect`. `OpenAiDialect.Row` and `GlmDialect.Row` are this package's two rows of it. What a provider serves is its adapter type's shape: `OpenAiAdapter` derives the wire and declares `INativeSchema`, `IEmbed`, `IAiModelCatalog` and the four media verbs it implements itself; `GlmAdapter` derives the wire and declares nothing more (chat, stream, tools), and `GlmEmbeddingAdapter` adds `IEmbed`. GLM is therefore no catalog: its models are its configured defaults, and that snapshot is not authoritative.

| | `openai` | `glm` |
|---|---|---|
| Base | `https://api.openai.com` (a trailing `/v1` is stripped) | `https://open.bigmodel.cn/api/paas/v4` or `https://api.z.ai/api/paas/v4` (kept intact) |
| Chat | `POST /v1/chat/completions` | `POST {base}/chat/completions` |
| Embeddings | `POST /v1/embeddings` | `POST {base}/embeddings` (mainland only) |
| Models | `GET /v1/models` | none documented, so not called; GLM is not an `IAiModelCatalog`, and the layer catalogs its profile's default models (`DefaultModel`, and `EmbeddingModel` on the mainland endpoint) without a call (see the evidence note on the undocumented `GET {base}/models`) |
| Health | the node's catalog step lists `GET /v1/models`; a bad key or unreachable endpoint fails it | no call: the catalog holds the declared defaults and is not authoritative. GLM health is never network-verified; a bad key surfaces on the first request as `AdapterFailureException` (`Unauthenticated`) |
| Auth | `Authorization: Bearer` + optional org/project headers | `Authorization: Bearer` only |
| `ResponseSchema` | `response_format: {type: json_schema, json_schema: {name, strict: true, schema}}` | `response_format: {type: json_object}` + the schema as a system instruction |
| Media | images, edits, transcription, speech | not exposed |

## Protocol mapping

- `Chat` and `Stream` post to the dialect's chat path. They map text, `image` (`image_url` data URIs), `pdf` (`file` data URIs), `tool_calls`/`tool` messages, `ResponseSchema` (per dialect), and `ResponseFormat`. Stream reads SSE `data:` chunks through `[DONE]`.
- `Effort` maps to `reasoning_effort` (`minimal`, `low`, `medium`, `high`; `Max` sends `high`) on `openai`. GLM documents no `reasoning_effort`, so its row does not send it; GLM `thinking` goes through `VendorOptions`. `ThinkingBudgetTokens` and `Think` are not sent. When `reasoning_effort` is present or the model is a reasoning family (`o1`, `o3`, `o4`), mapped `temperature` and `top_p` are dropped unless `VendorOptions` supplies them, and the catalog states the limit on those models' entries.
- Usage `prompt_tokens`/`completion_tokens` map to `TokensIn`/`TokensOut`. `AdapterId` is the provider id.
- `Stream` asks for usage (`stream_options.include_usage`) and goes through the layer's reader and assembler: text deltas, then one final chunk with the complete tool calls, the finish reason and the usage. GLM `reasoning_content` is not surfaced.
- `Embed` posts `{model, input[]}` to the dialect's embeddings path using `EmbeddingModel` by default, and reports the input tokens the provider counted. An answer with no vector is `InvalidResponse`. OpenAI's catalog entries carry documented model dimensions. The connector profiles also carry the documented dimension of their configured default model for embedding consumers.
- `Imagine` posts to `/v1/images/generations` using `ImageModel` (`gpt-image-1`). It decodes `b64_json` and falls back to downloading `url`.
- `Edit` posts `multipart/form-data` (`model`, `image`, optional `mask`, `prompt`) to `/v1/images/edits`.
- `Transcribe` posts `multipart/form-data` (`file`, `model`, optional `language`, `response_format`) to `/v1/audio/transcriptions`.
- `Speak` posts JSON (`model`, `input`, `voice`, `speed`, `response_format`) to `/v1/audio/speech` and returns raw audio bytes.
- On the OpenAI dialect, a trailing `/v1` on the configured base URL is normalized without stripping path prefixes such as `/api` (OpenRouter) or `/openai`.

## Failures and transient retry

- No adapter builds a client. Each states its node's HTTP in its profile (`OpenAiWireAdapterBase.Http`: `AiFailure.Profile` with the host's `Koan:Ai:Retry` policy, the bearer credential, the row's fixed headers and error codes), and compose binds the node's client to the route and key on the graph's clock. Per-endpoint calls use `At(endpoint)` over the same handler and pool. The image download goes to another origin, so it carries no credential, and is never captured.
- Every inference call is declared `RetryScope.Safe`. A connection failure, 408, 429, 5xx and 529 are retried up to `MaxAttempts` sends, except an answer whose body (at most 8 KiB) carries a vendor code that classifies as `Forbidden`, `Unauthenticated`, or `InvalidRequest`, which fails at once. Each wait is `Retry-After` (delta-seconds or HTTP-date, else `retry-after-ms`) or the doubling backoff, capped by `MaxDelaySeconds`. A success whose headers arrived, including an open stream, is never resent.
- Every non-2xx answer becomes `AdapterFailureException` through `AiFailure`. That covers chat, the stream before its first delta, embeddings, imagine, edit, transcribe, speak, model listing, and image download.
  - The exception carries `NodeId` (`ai:openai` or `ai:glm`), `Kind`, `RetryAfter`, and a bounded, redacted `NativeCode` (the vendor code, else the HTTP status); the status, the attempt count and the redacted vendor message are in its message. GLM numeric codes such as `1302` survive as the code.
  - The message names the connector's setup hint and never echoes a credential or the body.
- A `data: {"error":{...}}` event (or `event: error`) inside a 200 stream raises the same exception.
- A malformed stream line fails the stream (`InvalidResponse`); it is not skipped. The adapters log nothing: a failure is its exception, and the layer records it on the step receipt.
- GLM answers HTTP 429 for rate limits (`1302`), overload (`1305`), and exhausted balance (`1113`, `1316`, `1317`). The GLM row carries these codes in its `FailureMap` (`OpenAiWireDialect.Codes`), read from `error.code` before the status:
  - `1302` is `RateLimited`, and the 429 is retried within the bound;
  - `1305` is `Overloaded`, retried within the bound, and also `Overloaded` when it arrives inside a 200 stream;
  - `1113`, `1316`, and `1317` are `Forbidden`, and the 429 is returned at once without a retry, because an exhausted balance does not clear by waiting.

## GLM documentation evidence (verified 2026-11-28)

- Z.ai API introduction (international base `https://api.z.ai/api/paas/v4`, Bearer auth): <https://docs.z.ai/api-reference/introduction>
- Z.ai chat completion, which documents the following:
  - text models `glm-5.3`, `glm-5.2`, `glm-5.1`, `glm-5`, `glm-4.7`, `glm-4.6`;
  - vision models `glm-5.3-flash`, `glm-5.3-flashx`, `glm-5.3-flashx-legal`;
  - `response_format` `text`/`json_object`;
  - function `tools` with `tool_choice: "auto"` only;
  - `stream` ending in `data: [DONE]`, plus `tool_stream`;
  - `thinking`;
  - image input for the vision models only, as a `content` part `{"type":"image_url","image_url":{"url":…}}` whose `url` is an image URL or Base64 (jpg/png/jpeg, under 5 MB, at most 6000×6000). The text-model schema has no `image_url` part, which is why an image-bearing request that names only the text default is sent with `VisionModel`. A model the caller names explicitly is sent unchanged.
  - <https://docs.z.ai/api-reference/llm/chat-completion>
- Neither vendor page says whether `url` accepts the `data:<mime>;base64,` prefix the adapter sends (they document that prefix only for `file_data`). No hermetic cell can verify it, and no `LiveAi` vision cell exists yet, so GLM vision with inline bytes is unproven against the real endpoint.
- Z.ai error codes:
  - 401 with codes `1000`/`1001`/`1003`/`1005`;
  - 429 with codes `1302`, `1305`, `1113`, `1316`, `1317`;
  - body `{"error":{"code":"…","message":"…"}}`.
  - <https://docs.z.ai/api-reference/api-code>
- Z.ai page index, which lists no embeddings or model-listing route: <https://docs.z.ai/llms.txt>
- Model listing is undocumented but present. On 2026-11-28, `GET {base}/models` answered `200` with thirteen model ids on both `https://open.bigmodel.cn/api/paas/v4` and `https://api.z.ai/api/paas/v4`. No vendor page documents that route, so the GLM dialect does not call it: the catalog stays configuration-only.
- BigModel (mainland, server `https://open.bigmodel.cn/api/`, path `/paas/v4/chat/completions`). It documents the same `response_format` enum (`text`, `json_object`) and adds the text and vision models `glm-4.6v`, `glm-4.5-air`, and others:
  - <https://docs.bigmodel.cn/api-reference/%E6%A8%A1%E5%9E%8B-api/%E5%AF%B9%E8%AF%9D%E8%A1%A5%E5%85%A8>
- BigModel embeddings: `POST /paas/v4/embeddings`, `embedding-3` (default 2048; 256/512/1024/2048) and `embedding-2` (1024), at most 64 inputs:
  - <https://docs.bigmodel.cn/api-reference/%E6%A8%A1%E5%9E%8B-api/%E6%96%87%E6%9C%AC%E5%B5%8C%E5%85%A5>

## Boundaries

The package probes no cloud endpoint. It does not store credentials outside standard configuration and environment variables. GLM JSON Schema output is instruction-guided `json_object`, not provider-enforced. GLM `thinking`, web-search/retrieval tools, and async chat are reachable only through `AiPromptOptions.VendorOptions` passthrough or not at all.
