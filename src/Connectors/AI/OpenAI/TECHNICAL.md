# Sylin.Koan.AI.Connector.OpenAI — technical contract

## Responsibility

This package owns OpenAI REST/SSE wire translation and zero-network credential activation. `Sylin.Koan.AI` owns provider-plan compilation, source election, capability routing, and health monitoring.

Referencing the package contributes provider id `openai` (`[ProvidesCapability("koan.ai.provider.openai")]`) to the host's AI provider plan. The adapter is registered as a DI singleton and disposed with the host.

## Configuration and activation

- Options bind from `Koan:Ai:OpenAI`.
- `ApiKey` falls back to `OPENAI_API_KEY` when empty or whitespace.
- Optional `Organization` and `Project` map to `OpenAI-Organization` and `OpenAI-Project` headers.
- Activation requires `ApiKey`, `ConnectionStrings:OpenAI`, or a non-default `BaseUrl`; otherwise activation returns `null` without probing any network endpoint.
- The published `openai` source advertises `Chat`, `Embedding`, `Vision`, `JsonSchema`, `Tools`, `Imagine`, `Edit`, `Transcribe`, and `Speak` with `Priority` (default `50`).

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
