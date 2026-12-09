Gemini HTTP adapter (AI) - src/Connectors/AI/Gemini (scope files only; CLI adapter excluded) - 1960 .cs lines (GeminiAdapter 1571, Constants 95, Contributor 153, Module 55, Options 86)

Paths below are relative to src/Connectors/AI/Gemini/.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(1571) | GeminiAdapter.cs:19 | `GeminiAdapter`, internal sealed; no base; IChatAdapter, IEmbedAdapter, IImagineAdapter, IEditAdapter, IAiSourceInspector, IDisposable |
| A1 | OWN(153) | Initialization/GeminiAdapterContributor.cs:14 | `GeminiAdapterContributor`, internal sealed; implements IAiProviderActivator; no base |
| A1 | OWN(95) | Infrastructure/Constants.cs:3 | `Constants`, static, nested constant classes; includes CLI constants (Cli, LogActions.CliActivation) used by the other adapter |
| A1 | N/A | - | `GeminiAiModule` (55) and `GeminiOptions` (86) are under 100 lines |
| A2 | OWN(1571) | GeminiAdapter.cs:19 | No base class; all members own. Sole shared inheritance is interfaces. `Id/Name/Type` from Constants (:81-83) |
| A2 | MIX | Initialization/GeminiAiModule.cs:19 | Base `KoanModule` overrides Register, Report (`module.Describe(Version)`); implements `IContributeTo<AiProviderContributionTarget>.Contribute` |
| A3 | SHARED(IChatAdapter, IEmbedAdapter, IImagineAdapter, IEditAdapter, IAiSourceInspector) | GeminiAdapter.cs:20-24 | All implemented by GeminiAdapter; IAiProviderActivator by GeminiAdapterContributor:14. src/Koan.AI/Contracts/Adapters, Providers/IAiProviderActivator.cs:12 |
| A4 | OWN(16) | GeminiAdapter.cs:85 | Capabilities set: Chat, Embed, BatchEmbed, Vision, AudioIn, PdfIn, JsonMode, JsonSchema, Tools, Streaming, Imagine, Edit, ModelList |
| A4 | OWN(16) | Initialization/GeminiAdapterContributor.cs:118 | Source capability map: Chat, Embedding(dim), Vision, AudioIn, PdfIn, JsonSchema, Tools, Streaming, Imagine, Edit; JsonMode/BatchEmbed/ModelList not in source map |
| A4 | OWN(7) | Initialization/GeminiAdapterContributor.cs:137 | Embedding dims by model name: gemini-embedding-001=3072; text-embedding-004, embedding-001, other gemini-embedding*=768; else 0 |
| A4 | OWN(1) | GeminiAdapter.cs:102 | `CanServe` returns true unconditionally |
| A4 | OWN(10) | Initialization/GeminiAdapterContributor.cs:105 | Endpoint descriptor: Transport "cloud", BaselinePriority=options.Priority(50), SetupHint, State Functional/Unavailable |
| E1 | N/A | - | Remote API model; no container provisioning |
| E2 | N/A | - | No indexes |
| E3 | N/A | - | No container validation |
| E4 | MIX | Initialization/GeminiAdapterContributor.cs:16 | Activator checks key presence only, registers AiEndpointDescriptor Functional/Unavailable; no network probe. `Inspect` (GeminiAdapter.cs:476) calls GET v1beta/models |
| E5 | OWN(8) | GeminiAdapter.cs:45 | `_endpointClients` ConcurrentDictionary<endpoint,HttpClient>, unbounded, no invalidation; disposed in Dispose (:1563). Other statics are fixed sets (:27,:33) |
| E6 | MIX | Initialization/GeminiAiModule.cs:24 | Singleton adapter; `AiHttpClientFactory.Create(sp, timeout)` (SocketsHttpHandler, AiTransientRetryHandler); per-endpoint clients same factory (GeminiAdapter.cs:1356) |
| F1 | N/A | - | No EntityContext, tenant, partition or source read; only `request.InternalConnectionString` as endpoint override (GeminiAdapter.cs:116) |
| F2 | N/A | - | No managed fields, soft delete or classification |
| F3 | OWN(5) | GeminiAdapter.cs:27 | Own static System.Text.Json `WireJsonOptions` (case-insensitive, ignore null); dictionaries/anon objects serialized; no custom converters |
| F4 | MIX | GeminiAdapter.cs:1262 | `Fail` -> SHARED(AiProviderFailure.Create(resp,Id,hint,body)); own prompt-block mapping (:1283); no message-text matching in scope |
| F5 | MIX | Initialization/GeminiAiModule.cs:23 | SHARED(AddKoanOptions<GeminiOptions>("Koan:Ai:Gemini")); own: Transport "cli" disables cloud (Contributor:27); existing source overrides (:38) |
| F5 | OWN(10) | Options/GeminiOptions.cs:75 | `ResolveApiKey`: ApiKey, else env GEMINI_API_KEY, else GOOGLE_API_KEY |
| F5 | N/A | - | No meaning of `auto` in cloud path; Transport "auto" default only compared to "cli" (Contributor:27); "cloud" is not read |
| F6 | MIX | Initialization/GeminiAdapterContributor.cs:60 | SHARED(KoanLog.BootInfo) with reason/model names/priority; no key logged. Failure log: status, kind, code, attempts only (GeminiAdapter.cs:1269); body not logged |
| F6 | OWN(2) | GeminiAdapter.cs:178 | Malformed SSE payload logged Debug with exception |
| F7 | OWN(3) | Options/GeminiOptions.cs:82 | `Environment.GetEnvironmentVariable` for the two API-key variables; no IsDevelopment/IsProduction in scope files (grep) |
| I1 | OWN(30) | GeminiAdapter.cs:112 | Chat: POST v1beta/models/{m}:generateContent |
| I1 | OWN(105) | GeminiAdapter.cs:134 | Stream: POST ...:streamGenerateContent?alt=sse |
| I1 | OWN(70) | GeminiAdapter.cs:240 | Embeddings: batchEmbedContents, one request entry per input; empty input returns empty with no call |
| I1 | OWN(10) | GeminiAdapter.cs:621 | Tool calls as functionDeclarations (request); functionCall parts parsed (:1107) |
| I1 | OWN(30) | GeminiAdapter.cs:1012 | Vision/audio/PDF as inlineData base64; text attachments inlined as text (:951) |
| I1 | OWN(80) | GeminiAdapter.cs:310 | Imagine (generateContent, responseModalities TEXT+IMAGE) and Edit (:392, image+optional mask+instruction) |
| I1 | OWN(80) | GeminiAdapter.cs:473 | ListModels GET v1beta/models; Inspect (:476) returns AiSourceInspection |
| I2 | OWN(90) | GeminiAdapter.cs:558 | system messages -> systemInstruction.parts; assistant/model->"model", else "user"; adjacent same-role merged; tool role -> functionResponse parts |
| I2 | OWN(160) | GeminiAdapter.cs:800 | Parts: text, tool-call, tool-result, text attachment, inlineData (AiAttachment, byte[], data: URI, base64 string); mime default by part type |
| I2 | OWN(15) | GeminiAdapter.cs:1495 | Attachments resolved from in-memory bytes/string only; no URL fetch or file upload API |
| I3 | OWN(0) | GeminiAdapter.cs:1093 | FinishReason returned raw from candidates[0].finishReason (e.g. vendor string); not mapped |
| I3 | OWN(14) | GeminiAdapter.cs:1136 | Chat: TokensIn=promptTokenCount, TokensOut=candidatesTokenCount; thought tokens not read |
| I3 | OWN(45) | GeminiAdapter.cs:160 | Stream: TokensOutInc deltas from running candidatesTokenCount; trailing empty-text chunk if unreported; TokensIn not reported; no FinishReason on chunks |
| I4 | MIX | GeminiAdapter.cs:1495 | Transport SSE; own line parser `ReadServerSentEventData` (:1495, ~60 lines); skips ":" comments, "[DONE]" |
| I4 | MIX | GeminiAdapter.cs:165 | Error event in stream: SHARED(AiProviderFailure.TryCreateFromStreamEvent) then throws; malformed event JSON skipped (:176) |
| I4 | OWN(8) | GeminiAdapter.cs:186 | Stream non-success status: SHARED(AiProviderFailure.Create async) before first chunk; thought parts skipped (:1189) |
| I5 | OWN(20) | GeminiAdapter.cs:691 | ResponseSchema -> responseMimeType application/json + responseJsonSchema (native); "json"/"json_object" -> mime json; "text" -> text/plain |
| I5 | OWN(30) | GeminiAdapter.cs:1283 | Blocked prompt (200, no candidates, promptFeedback.blockReason) throws AiProviderException InvalidRequest; reason sanitized (:1314). Truncation: finishReason returned raw, no throw |
| I5 | ABSENT | GeminiAdapter.cs:1082 | No refusal/safety finishReason handling for candidates that exist; empty text returned |
| I6 | OWN(55) | GeminiAdapter.cs:843 | Out: tool-call part -> functionCall{name,args}; tool-result and role "tool" -> functionResponse (:903); name from message.Name or ToolCallId |
| I6 | OWN(25) | GeminiAdapter.cs:1107 | In: functionCall -> AiToolCall{Id=fc.id ?? name, Name, ArgumentsJson}; stream path does not extract functionCalls (ExtractCandidateText text only :1163) |
| I6 | UNSURE | GeminiAdapter.cs:112 | Loop owner: adapter returns ToolCalls once and does not loop; who runs the loop is outside scope (not searched in Koan.AI) |
| I7 | MIX | GeminiAdapter.cs:1264 | Non-success -> SHARED(AiProviderFailure.Create) -> AiProviderException (:Resilience/AiProviderException.cs:17); classification inside shared Classify; body not logged |
| I7 | OWN(5) | GeminiAdapter.cs:374 | Imagine/Edit with no image part: throws InvalidOperationException including response text (up to full text) |
| I7 | OWN(4) | GeminiAdapter.cs:1333 | Missing API key at request time: InvalidOperationException (not AiProviderException) |
| I8 | MIX | Initialization/GeminiAiModule.cs:31 | SHARED(AiHttpClientFactory.Create(sp, timeout)) one client at singleton creation; timeout RequestTimeoutSeconds (default 120) |
| I8 | SHARED(AiTransientRetryHandler) | src/Koan.AI/Resilience/AiRetryOptions.cs:8 | Retries 429, 503, 529 per Koan:Ai:Retry (default 3 attempts); verb scope not read in handler, UNSURE for POST |
| I8 | OWN(25) | GeminiAdapter.cs:1341 | Per-endpoint override client cache, same factory; fallback timeout literal 120 (:1355) duplicates Constants.Defaults |
| I9 | OWN(10) | Options/GeminiOptions.cs:75 | ApiKey option, then GEMINI_API_KEY, then GOOGLE_API_KEY; whitespace treated as absent; trimmed |
| I9 | OWN(12) | GeminiAdapter.cs:1328 | Key resolved per request, sent as `x-goog-api-key` header (not query string); existing header removed first |
| I9 | OWN(25) | Initialization/GeminiAdapterContributor.cs:51 | Activator: no key and no existing source -> inactive (null activation), descriptor Unavailable |
| I10 | OWN(6) | Infrastructure/Constants.cs:70 | Defaults: chat gemini-2.5-flash, embed gemini-embedding-001, image gemini-2.5-flash-image |
| I10 | OWN(12) | GeminiAdapter.cs:1374 | NormalizeModelId: request model else option default; strips "models/" prefix; throws if empty |
| I10 | OWN(45) | GeminiAdapter.cs:510 | Discovery via GET v1beta/models; Family=baseModelId ?? "gemini"; no per-model capability data, no pagination (nextPageToken) read |
| I10 | OWN(60) | GeminiAdapter.cs:734 | Per-model decision: model name prefix "gemini-3" -> thinkingLevel, else thinkingBudget; effort->budget table 512/1024/8192/16384/24576 |
| I11 | ABSENT | GeminiAdapter.cs:45 | No concurrency gate or rate limit in the adapter; 429 retry only via shared handler |
| I12 | UNSURE | GeminiAdapter.cs:1151 | AiChatResponse fields filled: Text, FinishReason, TokensIn, TokensOut, Model, AdapterId, ToolCalls. No AiReceipt reference in scope; who builds AiReceipt not searched |

## G. What is left

G1 Store-specific spelling:
- Endpoint paths `v1beta/models/{m}:generateContent`, `:streamGenerateContent?alt=sse`, `:batchEmbedContents`, `v1beta/models` - GeminiAdapter.cs:120,144,269,512
- Header `x-goog-api-key` - Constants.cs:64, GeminiAdapter.cs:1337
- Roles user/model, systemInstruction.parts, contents[].parts - GeminiAdapter.cs:579,613
- functionDeclarations / functionCall / functionResponse shapes - GeminiAdapter.cs:621,849,903
- generationConfig field names (stopSequences, maxOutputTokens, responseJsonSchema, responseMimeType) - GeminiAdapter.cs:656-701
- thinkingConfig levels/budgets, gemini-3 prefix switch - GeminiAdapter.cs:734-794, Constants.cs:88
- TopLevelVendorKeys safetySettings, cachedContent, toolConfig - GeminiAdapter.cs:33
- Embedding dimensions table by model - GeminiAdapterContributor.cs:137
- promptFeedback.blockReason handling - GeminiAdapter.cs:1283
- usageMetadata promptTokenCount/candidatesTokenCount; thought flag skip - GeminiAdapter.cs:1138,1189
- Image generation: responseModalities TEXT+IMAGE, inlineData, seed in generationConfig - GeminiAdapter.cs:337,1203
- Env vars GEMINI_API_KEY, GOOGLE_API_KEY; default base URL - Constants.cs:58,69

G2 Logic that reads as generic:
- SSE line parser (data:, comments, [DONE], multi-line join) - GeminiAdapter.cs:1495 (~60)
- Per-endpoint HttpClient cache and base-address normalisation (EnsureTrailingSlash) - GeminiAdapter.cs:1341,1387 (~35)
- Source/descriptor registration, key-absent inactive path, existing-source override - GeminiAdapterContributor.cs:16-116 (~100)
- Message to vendor mapping: system extraction, role mapping, adjacent-role merge - GeminiAdapter.cs:558-604 (~50)
- Attachment resolution: text-mime decoding, data: URI split, base64, mime defaults - GeminiAdapter.cs:951-1080 (~130)
- Tool-result to JSON object wrapper (ParseFunctionResponseObject, ParseJsonObjectOrEmpty) - GeminiAdapter.cs:1389-1416 (~30)
- Vendor-options merge with null-removes semantics - GeminiAdapter.cs:709,1418 (~35)
- Streaming token-delta accounting (running total to increment) - GeminiAdapter.cs:155-237 (~85)
- Image mime sniffing and mime->format map - GeminiAdapter.cs:1439-1486 (~50)
- Failure builder and log line - GeminiAdapter.cs:1262-1276 (~15)
- Model id normalisation / default fallback - GeminiAdapter.cs:1374 (~12)
- Inspect: list models, build AiSourceInspection, swallow errors to Available=false - GeminiAdapter.cs:476 (~32)
- Effort enum to thinking budget/level mapping - GeminiAdapter.cs:777-794 (~20)
- Api-key resolution order - GeminiOptions.cs:75 (~10)
- Chat/Embed/Imagine/Edit request-send-parse skeleton repeated four times - GeminiAdapter.cs:120-131,269-278,361-370,446-455 (~12 each)

G3 Surprises:
- `Transport` "cloud" is never read; only "cli" is compared - GeminiAdapterContributor.cs:27
- `CliPriority`, `AllowCliInProduction`, `CliExecutable`, `CliModel`, `CliTimeoutSeconds` live in GeminiOptions but belong to the CLI adapter - GeminiOptions.cs:43-73
- Timeout fallback literal 120 duplicates Constants.Defaults.RequestTimeoutSeconds - GeminiAdapter.cs:1355
- Stream path drops functionCall parts (text only) and FinishReason - GeminiAdapter.cs:1163
- ApplyVendorOptionsDictionary takes IDictionary<string,object> while chat uses JsonElement values; two merge variants - GeminiAdapter.cs:709,1418
- `GetHttpClientForRequest(null)` mutates `_http.BaseAddress` at first call if unset - GeminiAdapter.cs:1363
- Options read via `CurrentValue` once at singleton creation; adapter keeps the instance (`_options`), so later option changes are not seen by BaseUrl/timeouts - GeminiAiModule.cs:26
- `AiCapability.JsonMode`, `BatchEmbed`, `ModelList` declared on adapter but absent from the source capability map - GeminiAdapter.cs:85 vs Contributor:118
- `Constants.Operations.Chat` used for the blocked-prompt log during Stream too - GeminiAdapter.cs:1310
