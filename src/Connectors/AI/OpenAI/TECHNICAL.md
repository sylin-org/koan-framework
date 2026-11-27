# Sylin.Koan.AI.Connector.OpenAI — technical contract

## Responsibility

This package owns OpenAI REST/SSE wire translation and zero-network credential activation. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, and health monitoring.

Referencing the package contributes provider ids `openai` (Cloud HTTP) and `openai-cli` (Codex CLI) (`[ProvidesCapability("koan.ai.provider.openai")]`) to the host's AI provider plan. Both adapters are registered as DI singletons.

## Configuration and activation

- Options bind from `Koan:Ai:OpenAI`.
- `ApiKey` falls back to `OPENAI_API_KEY` when empty or whitespace.
- Optional `Organization` and `Project` map to `OpenAI-Organization` and `OpenAI-Project` headers.
- Cloud activation requires `ApiKey`, `ConnectionStrings:OpenAI`, or a non-default `BaseUrl` (and `Transport != "cli"`); otherwise activation returns `null` without probing any network endpoint.
- The published `openai` source advertises `Chat`, `Embedding`, `Vision`, `PdfIn`, `Streaming`, `JsonSchema`, `Tools`, `Imagine`, `Edit`, `Transcribe`, and `Speak` with `Priority` (default `52`).
- CLI activation (`openai-cli`, default `CliPriority = 31`) checks `KoanEnv.Gate.Announce` (`AllowCliInProduction || Transport == "cli"`) and probes `CliExecutable` (`"codex"`) via `CliReadinessProbe` (`~/.codex/auth.json` or `OPENAI_API_KEY`), publishing `Chat`, `Streaming`, `Vision`, `PdfIn`, `JsonSchema`, and `Tools`.
- Both contributors publish `AiEndpointDescriptor` entries into `IAiEndpointCatalog`.

## Protocol mapping

- `Chat` and `Stream` post to `/v1/chat/completions`, mapping text, `image` (`image_url` data URIs), `pdf` (`file` data URIs), `tool_calls`/`tool` messages, `ResponseSchema` (`json_schema` with `strict: true`), `ResponseFormat`, and SSE `data:` chunks through `[DONE]`.
- `Embed` posts to `/v1/embeddings` using `EmbeddingModel` by default.
- `Imagine` posts to `/v1/images/generations` using `ImageModel` (`gpt-image-1`), decoding `b64_json` or downloading `url` fallback.
- `Edit` posts `multipart/form-data` (`model`, `image`, optional `mask`, `prompt`) to `/v1/images/edits`.
- `Transcribe` posts `multipart/form-data` (`file`, `model`, optional `language`, `response_format`) to `/v1/audio/transcriptions`.
- `Speak` posts JSON (`model`, `input`, `voice`, `speed`, `response_format`) to `/v1/audio/speech` and returns raw audio bytes.
- Trailing `/v1` on configured base URLs is normalized without stripping path prefixes such as `/api` (OpenRouter) or `/openai`.

## Boundaries

The package does not perform startup network probing, store credentials outside standard configuration/environment variables, or add automatic retries.
