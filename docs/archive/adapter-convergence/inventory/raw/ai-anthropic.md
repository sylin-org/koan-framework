Anthropic HTTP adapter (AI) | src/Connectors/AI/Anthropic (scope: AnthropicAdapter.cs, Infrastructure/Constants.cs, Initialization/AnthropicAdapterContributor.cs, Initialization/AnthropicAiModule.cs, Options/AnthropicOptions.cs; CLI files excluded) | 1,749 .cs lines in scope (1338+150+143+60+58)

Paths below are relative to src/Connectors/AI/Anthropic/. AA = AnthropicAdapter.cs, CT = Initialization/AnthropicAdapterContributor.cs, MOD = Initialization/AnthropicAiModule.cs, OPT = Options/AnthropicOptions.cs, K = Infrastructure/Constants.cs.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 AnthropicAdapter | OWN(1338) | AA:20 | sealed; implements IChatAdapter, IAiSourceInspector, IDisposable; no base class; holds 8 nested wire DTOs (AA:1284-1337) |
| A1 Constants | OWN(150) | K:3 | internal static; also holds Cli* constants and message strings for the excluded CLI adapter (K:106-116) |
| A1 AnthropicAdapterContributor | OWN(143) | CT:14 | internal sealed; implements IAiProviderActivator |
| A1 AnthropicOptions | OWN(58) | OPT:9 | public sealed POCO, no base; mixes HTTP and CLI options (CliPriority, CliExecutable, CliModel, CliTimeoutSeconds) |
| A1 AnthropicAiModule | OWN(60) | MOD:13 | public sealed; KoanModule, IContributeTo<AiProviderContributionTarget> |
| A2 adapter type base/overrides | N/A | AA:20 | no base class; no overrides; implements Id, Name, Type, ModelManager, Capabilities, CanServe, Chat, Stream, ListModels, Inspect, Dispose |
| A2 module/activator overrides | MIX | MOD:22,49,55 | overrides KoanModule.Register and Report; adds Contribute; activator implements IAiProviderActivator.Activate |
| A3 capability interfaces | SHARED(IChatAdapter) | AA:20 | IChatAdapter, IAiSourceInspector on AnthropicAdapter; no embeddings, image, or model-manager interface (ModelManager returns null, AA:84) |
| A4 SupportedCapabilities | OWN(11) | AA:28-38 | HashSet: Chat, Vision, PdfIn, JsonSchema, Tools, Streaming, ModelList |
| A4 source capability map | OWN(10) | CT:124-133 | dictionary keys Chat, Vision, PdfIn, JsonSchema, Tools, Streaming, each {Model=default model, AutoDownload=false}; no ModelList key; string literals |
| A4 other declared values | OWN(3) | AA:87; AA:84; CT:106 | CanServe returns true unconditionally; ModelManager null; descriptor Transport "cloud" |
| E1 container provisioning | N/A | AA:84 | models are remote; ModelManager null; nothing created |
| E2 index creation | N/A | | no containers or indexes |
| E3 validation of existing container | N/A | | none |
| E4 readiness/health | MIX | AA:318-350 | Inspect() lists models, returns Available true/false with ex.Message in Detail; activation checks only that a key is non-blank (CT:52); no health base class used |
| E4 endpoint state | SHARED(IAiEndpointCatalog.Register) | CT:99-117 | descriptor Functional or Unavailable with SetupHint; adapter does not probe at activation |
| E5 caches | OWN(10) | AA:45 | _endpointClients ConcurrentDictionary<endpoint, HttpClient>, unbounded, no invalidation; disposed in Dispose (AA:352-359) |
| E5 other memo | ABSENT | | no model-list cache; ListModels hits the API each call (AA:361-388) |
| E6 client lifetime | MIX | MOD:25-39; AA:1209 | singleton adapter; HttpClient from SHARED(AiHttpClientFactory.Create) with retry handler; per-endpoint clients created via AiHttpClientFactory.Create(retry,time,timeout,uri) |
| E6 retry policy | SHARED(AiTransientRetryHandler) | AA:1209-1213 | retry options from AiHttpClientFactory.ResolveRetryOptions; adapter holds no own retry loop |
| F1 scoping | ABSENT | | no EntityContext, tenant or partition read; only request.InternalConnectionString picks an endpoint (AA:103,1191) |
| F2 managed fields, soft delete, classification | N/A | | none |
| F3 serializer | OWN(5) | AA:22-26 | System.Text.Json; static WireJsonOptions (case-insensitive read, ignore nulls on write); payload is Dictionary<string,object?>; no converters |
| F3 snake_case DTOs | OWN(55) | AA:1284-1337 | wire classes use lowercase snake_case property names directly |
| F4 failure mapping (HTTP) | SHARED(AiProviderFailure.Create) | AA:118,182,369 | non-success becomes AiProviderException; adapter passes Id, SetupHint, body |
| F4 failure mapping (stream error event) | SHARED(AiProviderFailure.TryCreateFromStreamEvent) | AA:235 | "event: error" after 200 throws shared failure |
| F4 message-text matching | ABSENT | | no message-text matching in scope |
| F4 own InvalidOperationException | OWN(40) | AA:1143-1166 | structured-output refusal/max_tokens/context-window and open-object schema throw InvalidOperationException with constant text (K:64-80) |
| F5 options binding | SHARED(AddKoanOptions) | MOD:21 | AddKoanOptions<AnthropicOptions>("Koan:Ai:Anthropic"); options read once via IOptionsMonitor.CurrentValue at singleton creation (MOD:26) |
| F5 connection resolution | OWN(5) | CT:66-69 | order: ConnectionStrings:Anthropic, then Options.BaseUrl, then constant default; trimmed |
| F5 source reuse | SHARED(IAiSourceRegistry.TryGetSource) | CT:39 | if source "anthropic" exists, adapter default endpoint from first member by Order; no key check |
| F5 meaning of auto | UNSURE | OPT:41-42 (manager-corrected) | Transport "auto" default; this adapter only tests == "cli" (CT:28); the "auto" vs "cloud" meaning lives in the excluded CLI contributor |
| F5 discovery | ABSENT | | no auto-discovery; origin "explicit-config", isAutoDiscovered false (CT:76-77) |
| F5 base URL normalise | OWN(9) | AA:1240-1249 | trims, removes trailing "/" and a trailing "/v1" |
| F6 logs | OWN(12) | AA:1223-1230 | warning with operation, kind, status, vendor code, attempts; no body, header or credential; stream parse errors logged at debug with exception (AA:248) |
| F6 boot logs | SHARED(KoanLog.BootInfo) | CT:61,88 | logs inactive reason or endpoint and model; endpoint string logged (CT:89) |
| F6 provenance | SHARED(ProvenanceModuleWriter.Describe) | MOD:55 | module.Describe(Version) only; no settings reported |
| F6 setup hint | OWN(1) | K:40 | names config key and env var; no value |
| F7 direct env reads | OWN(4) | AA:1255; CT:121 | Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY") in both files; no IsDevelopment/IsProduction in scope |
| I1 chat | OWN(58) | AA:99-156 | POST v1/messages; non-streaming; returns text, finish reason, tokens, model, tool calls |
| I1 stream | OWN(155) | AA:158-313 | POST with stream true, SSE read line by line; yields text deltas and token-increment chunks |
| I1 embeddings | ABSENT | | no IEmbeddingAdapter; Anthropic has no embeddings endpoint (not verified here) |
| I1 structured output | OWN(60) | AA:514-532,1036-1134 | native output_config.format json_schema; schema copied and closed with additionalProperties false |
| I1 tool calls | OWN(60) | AA:465-477,136-144 | request tools and response tool_use blocks mapped |
| I1 vision/attachments | OWN(200) | AA:713-990 | image and PDF (document) base64 or URL; text attachments inlined with file-name header |
| I1 image generation | ABSENT | | not offered; no capability declared |
| I1 model listing | OWN(28) | AA:361-388 | GET v1/models; name=id, Family=display_name; no paging parameter sent |
| I2 request building | OWN(200) | AA:390-585 | messages to blocks; payload as dictionary; consecutive same-role turns coalesced (AA:427-435); empty-block messages dropped |
| I2 system prompt | OWN(30) | AA:397-417 | each system message becomes a text block in top-level "system"; Parts text joined; blank ones skipped |
| I2 prompt caching | OWN(4) | AA:408-411 | cache_control ephemeral when option on and text length >= 1024 (chars); applied per system block |
| I2 attachments resolution | OWN(90) | AA:808-963 | byte[]/ReadOnlyMemory/string/AiAttachment; data URI parsed; http(s) string becomes url image source; no fetch of remote content |
| I2 max tokens | OWN(6) | AA:438-442 | MaxOutputTokens else DefaultMaxTokens (4096); non-positive falls back to constant |
| I2 sampling, stop, thinking | OWN(45) | AA:482-509,563-576 | temperature, top_p, stop_sequences, thinking budget (default 1024) mapped; temperature/top_p removed for thinking or 4-6 model prefixes unless in VendorOptions |
| I2 effort | OWN(9) | AA:526-529,587-594 | AiReasoningEffort mapped to low/medium/high/max inside output_config.effort; Minimal maps to low |
| I2 vendor options | OWN(28) | AA:534-561 | VendorOptions copied over payload; null removes key; output_config object merged member by member |
| I3 finish reason | OWN(1) | AA:149 | stop_reason string returned as-is (end_turn, max_tokens, tool_use, refusal...); no mapping to a Koan vocabulary |
| I3 token usage chat | OWN(2) | AA:150-151 | usage.input_tokens and output_tokens; cache read/creation tokens not read |
| I3 token usage stream | OWN(15) | AA:269-285 | message_delta cumulative output_tokens turned into increments on a text-free chunk; input tokens not reported on stream |
| I3 model in response | OWN(1) | AA:152,259 | response model, else requested; stream uses message_start model |
| I3 stream finish reason | ABSENT | AA:263-267 | stop_reason captured into a local only for structured-output check; no chunk carries a finish reason |
| I4 transport | OWN(155) | AA:158-313 | SSE over HTTP, Accept text/event-stream, ResponseHeadersRead; adapter parses event:/data: lines itself (K:94-95) |
| I4 error event in stream | SHARED(AiProviderFailure.TryCreateFromStreamEvent) | AA:235 | throws provider failure after logging |
| I4 malformed event | OWN(8) | AA:241-254 | JsonException logged at debug, event skipped |
| I4 thinking/tool deltas | ABSENT | AA:287-299 | only text_delta yielded; input_json_delta and thinking_delta ignored, so streamed tool calls are never returned |
| I4 loop condition | OWN(1) | AA:196 | while(!ct.IsCancellationRequested): on cancel the loop exits and the iterator ends without throwing |
| I5 structured output mode | OWN(60) | AA:514-532 | native schema mode, no prompt injection, no forced tool_choice |
| I5 truncated/refused | OWN(25) | AA:1143-1166 | refusal, max_tokens, model_context_window_exceeded throw InvalidOperationException (text without model output); stream yields earlier deltas first |
| I5 schema with open objects | OWN(40) | AA:1043-1096 | any additionalProperties other than false throws before send, naming JSON Pointer |
| I6 tools request | OWN(12) | AA:465-477 | name, description, input_schema from ParametersSchema; tool_choice never set |
| I6 tool_use response | OWN(18) | AA:136-144,1173-1189 | tool_use blocks to AiToolCall; arguments JSON raw text; id kept |
| I6 tool results and prior calls | OWN(50) | AA:660-683,768-790 | role "tool" becomes user tool_result block; part tool-call becomes tool_use block |
| I6 loop owner | UNSURE | | adapter returns tool calls and does no looping; which framework type runs the loop was not read (out of scope) |
| I7 exception type | SHARED(AiProviderFailure.Create) | AA:118 | AiProviderException with Kind, StatusCode, ProviderErrorCode, Attempts (fields read at AA:1225-1230); classification done by shared type |
| I7 body logged | ABSENT | AA:1219-1222 | doc comment and code log only status and redacted vendor code; body passed to Create on chat only |
| I7 own throws | OWN(5) | AA:124,1281 | empty response body and missing model throw InvalidOperationException |
| I8 HTTP client | SHARED(AiHttpClientFactory.Create) | MOD:26; AA:1209 | created in module (timeout from options, default 120 s, MOD:21-23) and per endpoint (AA:1205-1213) |
| I8 timeout | OWN(4) | MOD:21-23; AA:1205-1207 | RequestTimeoutSeconds, fallback 120 when <= 0; same logic written in two places |
| I8 retry | SHARED(AiTransientRetryHandler) | AA:1209 | handler wraps every client; which methods/statuses retried not read here |
| I8 stream retry | UNSURE | AA:176-178 | stream goes through the same retry client with ResponseHeadersRead; whether retry covers header-phase only was not read |
| I9 api key order | OWN(8) | AA:1253-1255; CT:119-122 | Options.ApiKey, else ANTHROPIC_API_KEY; trimmed; whitespace treated as empty; resolved on every request in adapter, once in activator |
| I9 key at request | OWN(6) | AA:1257-1260 | header x-api-key added only when non-blank; request sent without a key otherwise |
| I9 version header | OWN(5) | AA:1262-1266 | anthropic-version from options, fallback 2023-06-01 |
| I10 default model | OWN(10) | AA:1269-1282; K:21 | request model, else Options.DefaultModel (claude-sonnet-4-6), else throw |
| I10 catalog/discovery | MIX | AA:381-387 | model list from API (name, display name); no capability data per model; list not used for default choice |
| I10 per-model decisions | OWN(8) | K:143-148; AA:623-634 | sampling-restricted prefixes claude-opus-4-6, claude-sonnet-4-6, claude-haiku-4-6 hard-coded |
| I11 concurrency gate | ABSENT | | no semaphore or rate limit in scope |
| I11 process/stderr | N/A | | HTTP adapter |
| I12 AiReceipt fields | ABSENT | AA:146-155 | adapter fills AiChatResponse (Text, FinishReason, TokensIn, TokensOut, Model, AdapterId, ToolCalls) only; no receipt code in scope; who maps these to AiReceipt UNSURE |

### G. What is left

G1 Store-specific spelling
- Messages and models paths and base: K:38-39, K:19.
- Header names x-api-key, anthropic-version and version 2023-06-01: K:118-122, K:20.
- Message wire shape (role/content blocks, system array, max_tokens required, stop_sequences): AA:444-495.
- Block types text, image, document, tool_use, tool_result and source types base64/url: AA:713-886.
- cache_control ephemeral on system blocks: AA:408-411.
- thinking {type enabled, budget_tokens} and output_config.effort values low/medium/high/max: AA:504-508, AA:587-594.
- output_config.format json_schema and the additionalProperties false rule: K:49-65, AA:1036-1134.
- Stop reasons refusal, max_tokens, model_context_window_exceeded: K:84-89.
- SSE event vocabulary message_start, message_delta, content_block_delta/text_delta, message_stop: AA:256-311.
- Cumulative output_tokens in message_delta: AA:269-285.
- Models list response fields data[].id, display_name: AA:1328-1337.
- Sampling-restricted model prefixes: K:143-148.
- Wire DTOs: AA:1284-1337.
- Base URL "/v1" stripping: AA:1240-1249.

G2 Logic that reads as generic
- Attachment resolution (byte[]/memory/string/data URI/URL) and attachment-as-text fallback: AA:808-990, ~180 lines.
- Role mapping, same-role coalescing, tool-role to tool-result mapping: AA:395-436, AA:656-711, ~90 lines.
- SSE line reader (event:/data:, blank-line reset, malformed skip): AA:196-254, ~60 lines.
- Token-increment-from-cumulative calculation: AA:269-285, ~15 lines.
- Sampling omission when thinking is active or model restricted: AA:563-576, ~15 lines.
- Vendor-options overlay with null-removes and output_config merge: AA:534-561, ~28 lines.
- JSON schema closing walk, JSON Pointer building: AA:1036-1134, ~100 lines.
- Structured-output stop-reason check (refusal, truncated) with corrective messages: AA:1143-1166, K:73-80, ~25 lines.
- Per-endpoint HttpClient cache and base-URL comparison: AA:1191-1217, ~27 lines.
- API-key resolution (options then env, trim) duplicated in adapter and activator: AA:1253-1255, CT:119-122, ~8 lines.
- Timeout fallback written twice: MOD:21-23, AA:1205-1207, ~6 lines.
- Default model resolution: AA:1269-1282, ~14 lines.
- Capability map built from string keys and the default model: CT:124-133, ~10 lines; SupportedCapabilities repeats the set as constants (AA:28-38).
- Activation sequence (cli check, existing source reuse, key check, connection resolution, descriptor register, boot log): CT:16-96, ~80 lines.
- Inspect() wrapping ListModels into Available/Unavailable: AA:318-350, ~33 lines.
- Failure logging line: AA:1223-1230, ~8 lines.

G3 Surprises
- Stream drops tool_use and thinking events: only text_delta is yielded (AA:287-299); request tools can be sent on Stream (AA:579-582) but a streamed tool call is never returned.
- Cancellation in Stream ends the loop silently instead of throwing (AA:196).
- Chat passes the already-read body to AiProviderFailure.Create (AA:118), Stream and ListModels pass the response (AA:182,369): two Create overloads.
- Cache read/creation token counts are not read from usage (AA:1302-1306).
- Constants.cs and AnthropicOptions carry CLI members shared with the excluded CLI adapter (K:26,28-29,31,106-116; OPT:39-57 (manager-corrected)).
- AnthropicAiModule registers and contributes both adapters (MOD:32-39, MOD:44-47).
- Endpoint descriptor Transport "cloud", origin "explicit-config", and capability keys are string literals (CT:106,76,124-133) although Constants exists.
- Prompt-cache threshold counts characters while the option text says characters (OPT:30-33 (manager-corrected)), not tokens; no comment on this.
- An existing "anthropic" source skips the API-key check (CT:39-50); the adapter then sends requests without x-api-key if none is set (AA:1257).
- Structured output and a thinking request are not mutually checked; sampling params removal depends on payload["thinking"] which VendorOptions may set (AA:565, AA:534-561).
- ListModels sends no limit parameter (AA:363); result length is whatever the API default returns.
