OpenAI HTTP adapter | src/Connectors/AI/OpenAI (scope files only) | 2200 .cs lines (OpenAiAdapter 1490, Constants 179, WireDialect 165, StructuredOutputMode 12, Contributor 167, Module 118, Options 69)

Paths are relative to `src/Connectors/AI/OpenAI/`; shared paths are under `src/Koan.AI/`. OpenAiAdapter is a dialect-driven wire also reused by GlmAdapter (OpenAiAdapter.cs:20).

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(1490) | OpenAiAdapter.cs:24 | `OpenAiAdapter`, sealed, no base class; IChatAdapter, IEmbedAdapter, IImagineAdapter, IEditAdapter, ITranscribeAdapter, ISpeakAdapter, IAiSourceInspector, IDisposable. Includes ~14 private wire DTO classes (:1380-1489). |
| A1 | OWN(165) | Infrastructure/OpenAiWireDialect.cs:10 | `OpenAiWireDialect`, sealed class, no interfaces; per-provider record of paths, key vars, capabilities; holds the GLM dialect factory. |
| A1 | OWN(179) | Infrastructure/Constants.cs:3 | `Constants`, static; also carries Glm and Cli constants. |
| A1 | OWN(167) | Initialization/OpenAiAdapterContributor.cs:15 | `OpenAiAdapterContributor`, interface IAiProviderActivator. |
| A1 | OWN(118) | Initialization/OpenAiModule.cs:21 | `OpenAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>`; registers OpenAI, GLM and CLI adapters. |
| A2 | MIX | OpenAiAdapter.cs:24 | No base. Own members: Chat, Stream, Embed, Imagine, Edit, Transcribe, StreamTranscribe (null), Speak, StreamSpeak (null), ListModels, Inspect, Dispose, CanServe (always true), ModelManager (null). |
| A2 | OWN(118) | Initialization/OpenAiModule.cs:23 | Overrides `KoanModule.Register` and `Report`; Report publishes only GLM provenance items. |
| A3 | SHARED(IChatAdapter, IEmbedAdapter, IImagineAdapter, IEditAdapter, ITranscribeAdapter, ISpeakAdapter, IAiSourceInspector) | OpenAiAdapter.cs:25-31 | All implemented by OpenAiAdapter; activation via IAiProviderActivator by OpenAiAdapterContributor (Contributor.cs:15). |
| A4 | OWN(30) | Infrastructure/OpenAiWireDialect.cs:12 | Capability set by value: Chat, Embed, BatchEmbed, Vision, Streaming, Tools, JsonMode, JsonSchema, PdfIn, AudioIn, Imagine, Edit, Transcribe, Speak, ModelList. |
| A4 | OWN(20) | Initialization/OpenAiAdapterContributor.cs:131 | Source capability configs with models: Chat, "Embedding"(dims 3072/1536 by model name), Vision, PdfIn, Streaming, JsonSchema, Tools, Imagine, Edit, Transcribe, Speak. |
| A4 | OWN(1) | Infrastructure/OpenAiWireDialect.cs:45 | StructuredOutput = StrictJsonSchema; SendsAccountHeaders = true; StripVersionSuffix = true. |
| E1 | N/A | OpenAiAdapter.cs:96 | Hosted API; ModelManager is null, no model pull or provisioning. |
| E2 | N/A | - | No index concept. |
| E3 | N/A | - | No container validation. |
| E4 | OWN(50) | OpenAiAdapter.cs:486 | Health via `IAiSourceInspector.Inspect`: GET v1/models, Available true on success, false with ex.Message on any exception. No health-base class. |
| E5 | OWN(5) | OpenAiAdapter.cs:46 | `_endpointClients` ConcurrentDictionary keyed by normalized endpoint; unbounded; never invalidated; cleared on Dispose. |
| E6 | MIX | OpenAiAdapter.cs:1086 | Singleton adapter owns one `AiHttpClientFactory.Create` client (Module.cs:35) plus per-endpoint clients; retry from shared AiRetryOptions; disposed on Dispose. |
| F1 | ABSENT | OpenAiAdapter.cs:1068 | No EntityContext, tenant or partition reads. Only request.InternalConnectionString selects the endpoint. |
| F2 | N/A | - | No managed fields, soft delete or classification. |
| F3 | OWN(5) | OpenAiAdapter.cs:34 | System.Text.Json; static WireJsonOptions (case-insensitive read, ignore null on write); no custom converters; snake_case via DTO property names. |
| F4 | SHARED(AiProviderFailure.Create) | OpenAiAdapter.cs:1215 | Non-success becomes AiProviderException via shared helper; no message-text matching in adapter. |
| F5 | MIX | Initialization/OpenAiModule.cs:25 | AddKoanOptions<OpenAiOptions>("Koan:Ai:OpenAI"); connection string "OpenAI" via configuration; no "auto" discovery for HTTP; Transport "cli" disables HTTP (Contributor.cs:29). |
| F6 | MIX | Initialization/OpenAiAdapterContributor.cs:95 | KoanLog.BootInfo with endpoint and model; failure log has status, kind, vendor code, attempts, no body (Adapter.cs:1224). Endpoint from connection string is logged as-is. |
| F7 | OWN(3) | Infrastructure/OpenAiWireDialect.cs:156 | Environment.GetEnvironmentVariable for OPENAI_API_KEY (and GLM vars); duplicate read in Contributor.cs:129. No IsDevelopment reads. |
| I1 | OWN | OpenAiAdapter.cs:111 | Chat, Stream (text deltas only), Embed (batch), Imagine, Edit, Transcribe, Speak, ListModels. StreamTranscribe and StreamSpeak return null. |
| I1 | MIX | OpenAiAdapter.cs:136 | Tool calls on Chat only, not on Stream. Vision and PDF are message-part mapping (:843). |
| I1 | OWN | OpenAiAdapter.cs:600 | Structured output via response_format json_schema (strict) or json_object plus instruction (GLM dialect). |
| I2 | OWN(250) | OpenAiAdapter.cs:597 | BuildChatPayload builds Dictionary: model, stream, messages, tools, temperature, top_p, max_tokens, stop, seed, reasoning_effort, response_format, VendorOptions overlay. |
| I2 | OWN(80) | OpenAiAdapter.cs:763 | MapMessage: tool role to tool_call_id; assistant parts "tool-call" to tool_calls; parts to content array; plain role/content. System prompt is an ordinary system-role message. |
| I2 | OWN(110) | OpenAiAdapter.cs:843 | Attachments resolved inline: image to image_url data URI or URL; pdf to file/file_data data URI; other attachments to text with "--- name ---" header. Bytes base64-encoded in memory. |
| I3 | OWN(5) | OpenAiAdapter.cs:143 | FinishReason passed through raw from vendor (choices[0].finish_reason); no vocabulary mapping. Only choice 0 read. |
| I3 | OWN(3) | OpenAiAdapter.cs:144 | Chat reports TokensIn/TokensOut from usage.prompt_tokens/completion_tokens. Stream reports none: chunk DTO has no usage and AiChatChunk sets only DeltaText, Index, Model, AdapterId (:189). Stream does not send stream_options. |
| I4 | MIX | OpenAiAdapter.cs:1311 | SSE over HttpCompletionOption.ResponseHeadersRead; adapter parses lines `event:` and `data:` itself; `[DONE]` ends; malformed JSON chunk is skipped with debug log. |
| I4 | SHARED(AiProviderFailure.TryCreateFromStreamEvent) | OpenAiAdapter.cs:1357 | Error event inside 200 stream (data error or event: error) is detected by shared helper, logged and thrown as AiProviderException. |
| I4 | OWN(15) | OpenAiAdapter.cs:186 | Chunks without choices or with empty content are dropped; finish_reason and tool-call deltas on stream are ignored. |
| I5 | OWN(30) | OpenAiAdapter.cs:669 | Native json_schema, strict true, name default "koan_output"; ResponseFormat "json"/"json_object" to json_object, "text" to text; unknown values ignored. |
| I5 | ABSENT | OpenAiAdapter.cs:140 | No refusal field read and no truncation handling; a truncated or refused response returns content (or "") and raw finish_reason. |
| I5 | OWN(25) | OpenAiAdapter.cs:1180 | GLM dialect: schema inserted as a system instruction plus json_object. Not used by the openai dialect. |
| I6 | OWN(40) | OpenAiAdapter.cs:613 | Out: tools to function definitions (parameters parsed from schema string). In: tool_calls to AiToolCall; arguments string or object normalized to JSON text (:1044). Loop is not here (Chat returns calls). |
| I6 | UNSURE | OpenAiAdapter.cs:136 | Who owns the tool loop: not in this adapter; looked for loop code in the file, none. Caller location not read (out of scope). |
| I7 | SHARED(AiProviderFailure.Create) | OpenAiAdapter.cs:1215 | Non-success to AiProviderException with Kind; classified by shared helper; bounded body read (8 KiB) by shared code; adapter logs status, kind, vendor code, attempts only. |
| I7 | OWN(10) | OpenAiAdapter.cs:132 | Empty or no-image bodies throw InvalidOperationException; unsupported embeddings route throws NotSupportedException (:204); missing model throws InvalidOperationException (:1153). |
| I8 | SHARED(AiHttpClientFactory.Create) | Initialization/OpenAiModule.cs:35 | Client created with AiTransientRetryHandler; timeout = RequestTimeoutSeconds (default 120) over whole exchange incl. retries; per-endpoint clients same shape (Adapter.cs:1086). |
| I8 | SHARED(AiTransientRetryHandler) | OpenAiAdapter.cs:1086 | Retry is in shared handler: 429/503 and other transient statuses, only when request content is replayable (Resilience/AiTransientRetryHandler.cs:78,196). Adapter has no retry code. |
| I9 | MIX | Infrastructure/OpenAiWireDialect.cs:147 | Order: options ApiKey (trimmed), then OPENAI_API_KEY env; whitespace treated as empty; no key sends no Authorization header. |
| I9 | OWN(5) | Initialization/OpenAiAdapterContributor.cs:126 | Contributor re-implements the same resolution for activation; Org and Project headers sent when set (Adapter.cs:1130). |
| I10 | OWN(10) | Infrastructure/Constants.cs:20 | Defaults: gpt-4.1-mini chat, text-embedding-3-small, gpt-image-1, gpt-4o-mini-transcribe, gpt-4o-mini-tts, voice alloy. Request model wins, else option default, else throws (:1141). |
| I10 | SHARED(AiModelDescriptor) | OpenAiAdapter.cs:546 | Catalog from GET v1/models: Name=id, Family=owned_by; no per-model capability table. |
| I10 | OWN(20) | OpenAiAdapter.cs:263 | Per-model decisions by name prefix: gpt-image gets output_format, dall-e gets b64_json (Imagine, Edit); whisper for verbose_json (:383); o1/o3/o4 drop temperature/top_p (:713, Constants.cs:172). |
| I10 | OWN(8) | Initialization/OpenAiAdapterContributor.cs:152 | Embedding dimension from hardcoded model names: 3072, 1536; else 0. |
| I11 | ABSENT | OpenAiAdapter.cs:1068 | No concurrency gate or rate limiter in the adapter; 429 handled only by shared retry. CLI process launch not in scope. |
| I12 | ABSENT | OpenAiAdapter.cs:140 | Adapter references no AiReceipt; it fills only tokens, finish reason, model and AdapterId on response objects. Stream gives no token counts. |

### G. What is left

**G1 store-specific spelling**
- Chat wire shape and path: v1/chat/completions, messages, tools, response_format, reasoning_effort (OpenAiAdapter.cs:597-728; Constants.cs:39).
- Image routes and payloads: images/generations, images/edits, size "WxH", output_format vs response_format (OpenAiAdapter.cs:245-362).
- Audio routes: transcriptions multipart with verbose_json, speech with voice/instructions/speed (OpenAiAdapter.cs:364-477).
- Wire DTOs in snake_case for chat, chunk, embedding, image, transcription, models (OpenAiAdapter.cs:1380-1489).
- OpenAI-Organization and OpenAI-Project headers (OpenAiAdapter.cs:1130; Constants.cs:153).
- Mime mapping to OpenAI vocabulary: image_url, file/file_data, "opus" for Ogg (OpenAiAdapter.cs:843, 1249).
- Reasoning-model prefixes o1/o3/o4 and effort map Max to "high" (Constants.cs:172; OpenAiAdapter.cs:730).
- Embedding dimension table (Contributor.cs:152).
- SSE framing `data:`/`event:`/`[DONE]` (Constants.cs:125; OpenAiAdapter.cs:1311).

**G2 reads as generic**
- Base-URL normalization and `/v1` stripping; BuildUri (OpenAiAdapter.cs:1096-1114, ~20 lines).
- Per-endpoint HttpClient cache keyed by connection string (OpenAiAdapter.cs:1068-1094, ~25 lines).
- SSE line reader with event-name tracking (OpenAiAdapter.cs:1311-1378, ~65 lines).
- Message and attachment mapping with byte[]/ReadOnlyMemory/string to data-URI resolution (OpenAiAdapter.cs:763-1042, ~280 lines).
- Model resolution: requested, then default, else throw (OpenAiAdapter.cs:1141-1154, ~14 lines).
- VendorOptions overlay with null meaning remove, duplicated for chat and for image/speech (OpenAiAdapter.cs:697-709, 1290-1309, ~35 lines).
- API key resolution duplicated in dialect and contributor (OpenAiWireDialect.cs:147; Contributor.cs:126, ~25 lines).
- Source activation flow: existing source, no-credential inactive, endpoint pick, descriptor registration (Contributor.cs:17-104, ~90 lines).
- Capability to source-config map built per provider (Contributor.cs:131-150, ~20 lines).
- Audio container sniffing by magic bytes (OpenAiAdapter.cs:1257-1288, ~30 lines).
- Inspect probe turning exceptions into Available=false (OpenAiAdapter.cs:486-535, ~50 lines).
- Failure helper pair with logging that omits body (OpenAiAdapter.cs:1215-1233, ~20 lines).

**G3 surprises**
- The class is the shared wire for GLM too: dialect branches (VisionModel, StructuredOutput, ModelsPath null, `Constants.Glm.*` use) live in the OpenAI adapter (OpenAiAdapter.cs:490, 600, 1161, 1182).
- OpenAiModule.Report publishes only GLM provenance, none for OpenAI (OpenAiModule.cs:79-99); Register wires GLM and CLI adapters from this module (:26, :41-62).
- Constants.ResponseFormats (Json, Text, JsonSchema, DefaultSchemaName) mostly unused; adapter writes literals "json_schema", "koan_output", "json_object", "text" (OpenAiAdapter.cs:673, 677, 686-693).
- Stream drops tool-call deltas, finish_reason and usage, so tools and token counts are Chat-only (OpenAiAdapter.cs:186-196).
- Imagine/Edit/Transcribe/Speak error messages hardcode "OpenAI" instead of the dialect label (OpenAiAdapter.cs:288, 349, 401).
- OpenAiOptions carries CLI fields (CliPriority, CliModel, CliExecutable, CliTimeoutSeconds, AllowCliInProduction) read by the CLI adapter, not by this one (OpenAiOptions.cs:50-68).
- Contributor registers Chat with the same model for Vision, PdfIn, Streaming, JsonSchema, Tools as separate entries (Contributor.cs:134-145); the "Embedding" key is a literal, not an AiCapability member (:135).
- OpenAiAdapter.Dispose disposes the shared `_http` client it was handed (OpenAiAdapter.cs:542).
- A cached per-endpoint client keeps the options timeout from first creation; later option changes do not reach it (OpenAiAdapter.cs:1082-1090).
- Transcribe passes `verbose_json` only if model name contains "whisper" (OpenAiAdapter.cs:383).
