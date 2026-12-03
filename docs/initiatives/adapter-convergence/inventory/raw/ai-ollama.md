Ollama (adapter `ollama`), directory `src/Connectors/AI/Ollama`, 1394 `.cs` lines across 9 files (bin/obj excluded). Family AI, sections A, E, F, G, I.

## A. Shape

| Q | Code | Where | Note |
|---|---|---|---|
| A1 OllamaAdapter | OWN(849) | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Class, base object; implements IChatAdapter, IEmbedAdapter, IAiSourceInspector, IDisposable. Includes nested DTOs. |
| A1 OllamaAdapterContributor | OWN(234) | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:17 | Base object; implements IAiProviderActivator. |
| A1 OllamaModelManager | OWN(167) | src/Connectors/AI/Ollama/OllamaModelManager.cs:19 | Base object; implements IAiModelManager. |
| A2 repository base | N/A | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Main type has no base class and overrides nothing; interfaces only. |
| A2 factory | OWN(4) | src/Connectors/AI/Ollama/Initialization/OllamaAiModule.cs:21 | Module lambda constructs OllamaAdapter with a new HttpClient; no factory base. |
| A3 IChatAdapter | SHARED(Koan.AI.Contracts.Adapters.IChatAdapter) | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Implemented by OllamaAdapter. |
| A3 IEmbedAdapter | SHARED(Koan.AI.Contracts.Adapters.IEmbedAdapter) | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Implemented by OllamaAdapter. |
| A3 IAiSourceInspector | SHARED(Koan.AI.Contracts.Adapters.IAiSourceInspector) | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Implemented by OllamaAdapter (Inspect). |
| A3 IAiModelManager | SHARED(Koan.AI.Contracts.Adapters.IAiModelManager) | src/Connectors/AI/Ollama/OllamaModelManager.cs:19 | Implemented by OllamaModelManager, exposed via OllamaAdapter.ModelManager (OllamaAdapter.cs:56). |
| A3 IAiProviderActivator | SHARED(Koan.AI.Providers.IAiProviderActivator) | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:17 | Implemented by OllamaAdapterContributor. |
| A3 IServiceDiscoveryAdapter | SHARED(Koan.Core.Orchestration.ServiceDiscoveryAdapterBase) | src/Connectors/AI/Ollama/Discovery/OllamaDiscoveryAdapter.cs:12 | Inherited through the discovery base class. |
| A4 Capabilities set | OWN(14) | src/Connectors/AI/Ollama/OllamaAdapter.cs:41 | Eleven AiCapability values: Chat, Embed, Vision, Streaming, Tools, JsonMode, JsonSchema, Pull, ModelRemove, ModelList, Serve.GGUF. Same for every model. |
| A4 contributor descriptor | OWN(8) | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:203 | Model map sets Chat and Embedding entries to the default model name. |
| A4 service descriptor | OWN(1) | src/Connectors/AI/Ollama/OllamaServiceDescriptor.cs:9 | Capabilities string list: protocol=http, chat=true, embeddings=true. |

## E. Schema and lifecycle

| Q | Code | Where | Note |
|---|---|---|---|
| E1 container provisioning | ABSENT | src/Connectors/AI/Ollama/OllamaModelManager.cs:35 | No startup provisioning. Model pull runs only on explicit EnsureInstalled. |
| E2 index creation | N/A | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | No index concept for chat or embedding. |
| E3 validation of existing model | ABSENT | src/Connectors/AI/Ollama/OllamaModelManager.cs:44 | EnsureInstalled pulls unconditionally; it does not check whether the model is already installed. |
| E4 readiness and health | MIX | src/Connectors/AI/Ollama/Discovery/OllamaDiscoveryAdapter.cs:19 | Health probe overridden on ServiceDiscoveryAdapterBase, GET /api/tags. No Koan health check in this directory. |
| E5 caches and memos | OWN(12) | src/Connectors/AI/Ollama/OllamaAdapter.cs:33 | Per-connection-string HttpClient dictionary, unbounded, cleared on Dispose. Lazy ModelManager at :56. |
| E6 client lifetime and retry | OWN(10) | src/Connectors/AI/Ollama/Initialization/OllamaAiModule.cs:22 | One HttpClient with infinite timeout. No retry policy in the directory. |

## F. Cross-cutting

| Q | Code | Where | Note |
|---|---|---|---|
| F1 scoping | OWN(9) | src/Connectors/AI/Ollama/OllamaAdapter.cs:528 | Reads request.InternalConnectionString to choose endpoint. No tenant, partition or context read. |
| F2 managed fields, soft delete | N/A | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | Not a data store; no field handling. |
| F3 serialization | OWN(8) | src/Connectors/AI/Ollama/OllamaAdapter.cs:22 | System.Text.Json with own options (case-insensitive, omit nulls). No converters. Non-string parts serialized at :673. |
| F4 failure mapping | OWN(6) | src/Connectors/AI/Ollama/OllamaAdapter.cs:155 | Non-success calls EnsureSuccessStatusCode, so HttpRequestException escapes. No message matching. |
| F5 options and resolution | MIX | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:19 | Options bound via AddKoanOptions (OllamaAiModule.cs:19). Resolution own; discovery and gate shared. |
| F5 meaning of auto | MIX | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:73 | No auto keyword. Discovery runs when no endpoint is configured and AiOptions.AutoDiscoveryEnabled is true. |
| F6 logs and facts | OWN(12) | src/Connectors/AI/Ollama/OllamaAdapter.cs:152 | Non-success warnings log the upstream body verbatim (:152, :209, :375, :472, :501). Endpoint list in descriptor detail (contributor:118). |
| F7 direct environment reads | SHARED(Koan.Core.KoanEnv.Gate.Allows) | src/Connectors/AI/Ollama/Initialization/OllamaAdapterContributor.cs:214 | No IsDevelopment or IsProduction read. Also reads SHARED(Koan.Core.KoanEnv.OrchestrationMode) at :190. |

## I. AI only

| Q | Code | Where | Note |
|---|---|---|---|
| I1 chat | OWN(12) | src/Connectors/AI/Ollama/OllamaAdapter.cs:90 | Uses /api/generate; /api/chat when tools supplied. |
| I1 stream | OWN(60) | src/Connectors/AI/Ollama/OllamaAdapter.cs:293 | /api/generate with stream true. No tool support. |
| I1 embeddings | OWN(35) | src/Connectors/AI/Ollama/OllamaAdapter.cs:354 | One POST to /api/embeddings per input string. |
| I1 structured output | OWN(10) | src/Connectors/AI/Ollama/OllamaAdapter.cs:137 | format from ResponseSchema element or ResponseFormat string. |
| I1 tool calls | OWN(40) | src/Connectors/AI/Ollama/OllamaAdapter.cs:174 | Native via /api/chat in Chat only. |
| I1 vision or attachments | OWN(15) | src/Connectors/AI/Ollama/OllamaAdapter.cs:127 | Images sent as base64 in an images array. |
| I1 image generation | ABSENT | src/Connectors/AI/Ollama/OllamaAdapter.cs:37 | No image generation call in the directory. |
| I1 model listing | OWN(7) | src/Connectors/AI/Ollama/OllamaAdapter.cs:390 | GET /api/tags; also OllamaModelManager.ListManagedModels (:104). |
| I2 request building | OWN(33) | src/Connectors/AI/Ollama/OllamaAdapter.cs:604 | Single user message sent as raw prompt. Multi-message sent as [system]/[user]/[assistant] tagged text. |
| I2 system prompt | OWN(8) | src/Connectors/AI/Ollama/OllamaAdapter.cs:621 | Flat prompt tags it; /api/chat keeps role. No separate system field. |
| I2 attachments | OWN(49) | src/Connectors/AI/Ollama/OllamaAdapter.cs:638 | byte[] to base64; a string over 100 chars with no spaces treated as base64 image (:662). |
| I3 finish reason | OWN(2) | src/Connectors/AI/Ollama/OllamaAdapter.cs:163 | Returns done_reason string unchanged on chat and generate. |
| I3 token usage | ABSENT | src/Connectors/AI/Ollama/OllamaAdapter.cs:160 | TokensIn and TokensOut never set. Response DTOs have no eval count fields (:790-804). |
| I3 stream usage | ABSENT | src/Connectors/AI/Ollama/OllamaAdapter.cs:350 | Chunks carry DeltaText only; no finish reason and no token count. |
| I4 transport and parse | OWN(26) | src/Connectors/AI/Ollama/OllamaAdapter.cs:763 | NDJSON line reader; adapter parses each line itself. |
| I4 error event in stream | OWN(4) | src/Connectors/AI/Ollama/OllamaAdapter.cs:781 | Lines that fail to parse are skipped silently. An error object yields null text and is skipped at :345. |
| I4 cancellation in stream | OWN(1) | src/Connectors/AI/Ollama/OllamaAdapter.cs:767 | Loop ends on cancellation without throwing. |
| I5 structured output result | OWN(4) | src/Connectors/AI/Ollama/OllamaAdapter.cs:160 | No validation. Truncated or refused text returned as-is with done_reason. |
| I6 tool mapping out | OWN(16) | src/Connectors/AI/Ollama/OllamaAdapter.cs:254 | AiToolDefinition to function object with name, description, parameters. |
| I6 tool mapping in | OWN(17) | src/Connectors/AI/Ollama/OllamaAdapter.cs:275 | tool_calls to AiToolCall; arguments object or string accepted (:278-284). |
| I6 loop ownership | N/A | src/Connectors/AI/Ollama/OllamaAdapter.cs:90 | Adapter makes one call; caller owns the loop. |
| I7 failure | OWN(12) | src/Connectors/AI/Ollama/OllamaAdapter.cs:149 | Logs body, then HttpRequestException. Chat with tools returns null on HTTP failure (:212). |
| I8 HTTP client | OWN(8) | src/Connectors/AI/Ollama/Initialization/OllamaAiModule.cs:22 | Infinite timeout; per-endpoint clients at OllamaAdapter.cs:542. No retry; discovery probe uses 750 ms timeout. |
| I9 credentials | ABSENT | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | No credential code or env read in the directory. Local endpoint only. |
| I10 models | OWN(9) | src/Connectors/AI/Ollama/OllamaOptions.cs:16 | Default llama3.2; catalog from /api/tags; no per-model capability decisions. |
| I11 concurrency gate | OWN(32) | src/Connectors/AI/Ollama/OllamaAdapter.cs:571 | SemaphoreSlim, default 3 (OllamaOptions.cs:25). Model manager calls bypass it. |
| I11 process launch | N/A | src/Connectors/AI/Ollama/OllamaAdapter.cs:20 | HTTP adapter, no process. |
| I12 AiReceipt fields | OWN(8) | src/Connectors/AI/Ollama/OllamaAdapter.cs:160 | Fills Text, FinishReason, Model, ToolCalls. Not TokensIn, TokensOut or AdapterId on chat and embed responses. |

## G. What is left

G1 store-specific spelling (Ollama wire format):
- `/api/generate`, `/api/chat`, `/api/embeddings` (Constants.cs:26-28; literal at OllamaAdapter.cs:335 and :371).
- `/api/pull` and `/api/delete` with `name`, `stream`, `insecure` (OllamaModelManager.cs:45, :80, :129-155).
- `/api/version`, `/api/tags`, `/api/ps` for inspection (Constants.cs:15-17; OllamaAdapter.cs:405-419).
- Request keys `images`, `think`, `format`, `options` (OllamaAdapter.cs:129, :134, :139-143, :121-124).
- Option names `num_predict`, `top_p`, `stop`, `seed`, `temperature` (OllamaAdapter.cs:696-700).
- Option alias map to Ollama names (OllamaAdapter.cs:720-761).
- Null vendor option removes the key (OllamaAdapter.cs:707-710).
- Response DTOs with `response`, `done_reason`, `message.tool_calls`, `embedding` (OllamaAdapter.cs:790-845).
- Tool definition shape `type: function` with name, description, parameters (OllamaAdapter.cs:257-263).
- Tool-call arguments as object or string (OllamaAdapter.cs:278-284).
- NDJSON streaming, one JSON object per line (OllamaAdapter.cs:763-788).
- Default port 11434 and local host (Constants.cs:14, :19; OllamaServiceDescriptor.cs:13-17).
- Container image `ollama/ollama` and default tag (OllamaServiceDescriptor.cs:6-7).

G2 generic logic:
- Provider activation: existing source, config conflict check, endpoint origin, discovery fallback, descriptor registration (OllamaAdapterContributor.cs:19-126, about 108 lines).
- Concurrency gate and releaser (OllamaAdapter.cs:571-602, about 32 lines).
- Flat transcript prompt builder (OllamaAdapter.cs:604-636, about 33 lines).
- Multimodal content resolver (OllamaAdapter.cs:638-686, about 49 lines).
- Option map and key normalization (OllamaAdapter.cs:688-761, about 74 lines).
- Per-connection-string HttpClient cache (OllamaAdapter.cs:528-560, about 33 lines).
- Inspection probes and aggregation (OllamaAdapter.cs:398-526, about 129 lines).
- Native tool mapping both ways (OllamaAdapter.cs:254-291, about 38 lines).
- Tool-to-flat fallback on HTTP failure (OllamaAdapter.cs:104-116, about 13 lines).
- Discovery context and ShouldDiscover policy (OllamaAdapterContributor.cs:188-219, about 32 lines).
- Model pull and delete plumbing (OllamaModelManager.cs:35-102, about 68 lines).
- NDJSON reader with skip-on-error (OllamaAdapter.cs:763-788, about 26 lines).
- Endpoint selection from ConnectionStrings or Endpoints list (OllamaAdapterContributor.cs:44-72, about 29 lines).
- Dispose of cached clients and gate (OllamaAdapter.cs:562-569, about 8 lines).

G3 surprises:
- Constants.Adapter.EmbeddingsPath (Constants.cs:28) is defined but unused; Embed hardcodes "/api/embeddings" (OllamaAdapter.cs:371).
- Stream hardcodes "/api/generate" (OllamaAdapter.cs:335) though Constants.Adapter.GeneratePath exists.
- Constants.Discovery.HostDocker (Constants.cs:18) has no reader in this directory.
- Constants.Configuration.ConnectionString (Constants.cs:9) is unused; contributor uses literal "Ollama" (OllamaAdapterContributor.cs:44).
- Stream ignores request.Tools, yet Tools is declared (OllamaAdapter.cs:293-352 versus :47).
- Chat with tools silently drops tools on any HTTP failure and falls back to flat prompt (OllamaAdapter.cs:104-116, :205-212).
- BuildPromptWithImages silently drops messages whose role is not system, user or assistant (OllamaAdapter.cs:621-633).
- Adapter uses only the first configured Endpoints entry as its base address (OllamaAdapter.cs:68-71).
- OllamaModelManager.Refresh is identical to EnsureInstalled, which always pulls (OllamaModelManager.cs:64-67, :44).
- OllamaModelManager.ListManagedModels duplicates FetchTags logic (OllamaModelManager.cs:104-127 versus OllamaAdapter.cs:464-478).
- Model manager uses literal "ollama" for AdapterId, not the constant (OllamaModelManager.cs:57, :97, :123).
- Embed dimension is taken from the first vector only (OllamaAdapter.cs:386).
- AiPromptOptions Effort, ThinkingBudgetTokens and ResponseSchemaName are not read by this adapter (shared AiPromptOptions fields).

## Confidence

- Rows checked against source: all rows cite lines read in this pass; no UNSURE rows.
- UNSURE rows: 0.
