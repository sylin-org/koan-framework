# Sylin.Koan.AI.Connector.Gemini — technical contract

## Responsibility

This package owns Google Gemini REST protocol translation and its zero-network activation descriptor. `Sylin.Koan.AI` owns provider-plan compilation, category/protocol routing, and source election.

Referencing the package contributes one provider id, `gemini`, to the host's immutable AI provider plan. `GeminiAdapter` is a DI-owned singleton disposed with the host.

## Configuration and activation

- Options bind at `Koan:Ai:Gemini`.
- API key resolution order: `Koan:Ai:Gemini:ApiKey`, then `GEMINI_API_KEY`, then `GOOGLE_API_KEY`.
- Activation performs zero network requests. When an API key is present, it publishes one `gemini` source (`Priority = options.Priority`, default `50`) advertising `Chat`, `Embedding`, `Vision`, `AudioIn`, `PdfIn`, `JsonSchema`, `Tools`, `Streaming`, `Imagine`, and `Edit`.
- When no API key is configured, activation returns `null` (`inactive`) so `gemini` is not registered for routing.

## Wire protocol behavior

- Every HTTP call sends `x-goog-api-key`.
- Chat posts `/v1beta/models/{model}:generateContent`; streaming posts `/v1beta/models/{model}:streamGenerateContent?alt=sse` and parses SSE `data:` frames.
- `system` messages are extracted into `systemInstruction.parts`. Multimodal parts (`image/*`, `audio/*`, `application/pdf`) map to `inlineData`; tool declarations map to `tools[0].functionDeclarations`; tool calls and results map to `functionCall` and `functionResponse`.
- When `AiPromptOptions.ResponseSchema` is present, `generationConfig.responseMimeType` is set to `application/json` and `generationConfig.responseJsonSchema` receives the JSON Schema verbatim.
- Embeddings post `/v1beta/models/{model}:batchEmbedContents` with `models/{embedModel}` per item.
- `Imagine` and `Edit` post `/v1beta/models/{imageModel}:generateContent` with `generationConfig.responseModalities = ["TEXT", "IMAGE"]`, extracting returned `inlineData` bytes and any accompanying text as `RevisedPrompt`.

## Boundaries

Koan does not supply an API key, provision Google Cloud/AI Studio quotas, retry failed API requests, or guarantee model behavior beyond Google's REST wire contract.
