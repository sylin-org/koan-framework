GLM adapter (provider `glm`) | directory `src/Connectors/AI/OpenAI` | GLM scope .cs lines: 308 (GlmAdapter 93, GlmAdapterContributor 141, GlmOptions 37, GlmProvenanceItems 37); directory total 3473
Sections: A, E, F, G, I. Shared base read: `OpenAiAdapter` (wire, `OpenAiAdapter.cs`) and `OpenAiWireDialect.Glm` (`Infrastructure/OpenAiWireDialect.cs:96-131`, `ResolveApiKey` at `:147-165`) at body level for the lines cited; `AiHttpClientFactory` only by call site (`OpenAiModule.cs:47-52`).

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(141) | `Initialization/GlmAdapterContributor.cs:19` | `GlmAdapterContributor` : `IAiProviderActivator`. Only type over 100 lines in GLM scope. `GlmAdapter` is 93 lines. |
| A2 repository | N/A | `GlmAdapter.cs:17` | AI adapter; no repository type. |
| A2 adapter | MIX | `GlmAdapter.cs:17-23` | Own: no base class (`object`), no overrides. Every operation delegates to `SHARED(OpenAiAdapter)` held in `_wire` (`:23`). |
| A3 | OWN(5) | `GlmAdapter.cs:17-21` | `GlmAdapter` implements `IChatAdapter`, `IEmbedAdapter`, `IAiSourceInspector`, `IDisposable`. No image, transcribe or speak interface. |
| A4 | MIX | `Initialization/GlmAdapterContributor.cs:99-108` | Own: `Chat`, `Vision`, `Streaming`, `Tools`, `JsonMode` set per source; `Embedding` added when `EmbeddingsPath` set (`:110-118`). Adapter-level set is `SHARED(OpenAiWireDialect.Glm)` (`Infrastructure/OpenAiWireDialect.cs:99-112`): Chat, Streaming, Tools, JsonMode, Vision; Embed and BatchEmbed only off `api.z.ai`. |
| E1 | N/A | `Initialization/GlmAdapterContributor.cs:21` | No container; provisioning is activation only. |
| E2 | N/A | `GlmAdapter.cs:17` | No index concept for a chat provider. |
| E3 | N/A | `GlmAdapter.cs:17` | No container to validate. |
| E4 | ABSENT | `Initialization/GlmAdapterContributor.cs:79-97` | No health probe or health base class in GLM scope. Activation publishes a state (`Functional` or `Unavailable`) to the catalog; no network call (`:21-77`). |
| E5 | MIX | `OpenAiAdapter.cs:46` | Own: none. Shared `_endpointClients` (`ConcurrentDictionary`, keyed by endpoint string, unbounded, disposed at `:537-545`) memoizes per-endpoint clients. |
| E6 | MIX | `GlmAdapter.cs:25-26`, `OpenAiModule.cs:47-52` | Own: `HttpClient` injected, wire disposed in `Dispose` (`GlmAdapter.cs:75`). Shared: `AiHttpClientFactory.Create` builds the client and `ResolveRetryOptions` supplies retry policy. |
| F1 | ABSENT | `Initialization/GlmAdapterContributor.cs:21-77` | No tenant, partition or `EntityContext` read. Receives finished values. |
| F2 | ABSENT | `GlmAdapter.cs:56` | No managed fields, transforms or classification. `CanServe` returns `true`. |
| F3 | SHARED(OpenAiAdapter.WireJsonOptions) | `OpenAiAdapter.cs:34` | Own: no serializer and no converters. Options come from the shared wire. |
| F4 | SHARED(OpenAiAdapter.Fail) | `OpenAiAdapter.cs:1215-1218` | Own: none. Errors delegate to `AiProviderFailure.Create` with the GLM `SetupHint`. No message-text matching in GLM scope. |
| F5 | MIX | `Options/GlmOptions.cs:9-36`, `GlmAdapterContributor.cs:27,32-35,53` | Own: options POCO bound from `Koan:Ai:Glm`; endpoint resolution (existing source, else `BaseUrl`). Shared: key resolution `OpenAiWireDialect.ResolveApiKey` (`OpenAiWireDialect.cs:147-165`). `auto` does not apply; GLM transport is `cloud` (`Constants.cs:62`). |
| F6 | OWN(37) | `Infrastructure/GlmProvenanceItems.cs:6-36` | Five provenance items (BaseUrl, DefaultModel, VisionModel, EmbeddingModel, CredentialSource), registered in `Initialization/OpenAiModule.cs:81-96`. Key value never published. Boot logs endpoint and model (`GlmAdapterContributor.cs:68-70`). |
| F7 | SHARED(OpenAiWireDialect.ResolveApiKey) | `Infrastructure/OpenAiWireDialect.cs:147-165` | Own: none. `GLM_API_KEY` and `ZHIPU_API_KEY` read via `Environment.GetEnvironmentVariable` in shared dialect. No `IsDevelopment` or `IsProduction`. |
| I1 chat | SHARED(OpenAiAdapter.Chat) | `GlmAdapter.cs:60-61` | Delegated to `_wire`. |
| I1 stream | SHARED(OpenAiAdapter.Stream) | `GlmAdapter.cs:63-64` | Delegated to `_wire`. |
| I1 embeddings | SHARED(OpenAiAdapter.Embed) | `GlmAdapter.cs:66-67` | Method exists; advertised only when `EmbeddingsPath` is set (`GlmAdapterContributor.cs:57`). |
| I1 tools | SHARED(OpenAiAdapter.BuildChatPayload) | `OpenAiAdapter.cs:613` | Capability advertised (`GlmAdapterContributor.cs:106`). Loop owned by caller. |
| I1 vision | SHARED(OpenAiAdapter.ResolveChatModel) | `OpenAiAdapter.cs:1158-1169` | Image requests naming the text default switch to `VisionModel`. Capability advertised (`GlmAdapterContributor.cs:104`). |
| I1 structured output | SHARED(OpenAiAdapter.WithSchemaInstruction) | `OpenAiAdapter.cs:1180-1200` | Schema carried as a system instruction (see I5). |
| I1 model listing | SHARED(OpenAiAdapter.ListModels) | `GlmAdapter.cs:69-70`, `OpenAiAdapter.cs:546-553` | No models route; returns configured models without a probe. |
| I1 inspect | SHARED(OpenAiAdapter.Inspect) | `GlmAdapter.cs:72-73` | Delegated to `_wire`. |
| I1 image, edit, transcribe, speak | ABSENT | `GlmAdapter.cs:17-21` | Not implemented by `GlmAdapter`, though the shared wire has them (`OpenAiAdapter.cs:245-480`). |
| I2 | SHARED(OpenAiAdapter.BuildChatPayload) | `OpenAiAdapter.cs:597-728` | Own: none. Messages mapped by `MapMessage` (`:763`); attachments by `MapAttachment` (`:908`). |
| I3 | SHARED(OpenAiAdapter.Chat) | `OpenAiAdapter.cs:136-148` | `finish_reason` passed through raw. Chat usage: `TokensIn`, `TokensOut` from wire. |
| I3 stream usage | ABSENT | `OpenAiAdapter.cs:179-196` | Stream yields only `DeltaText`, `Index`, `Model`, `AdapterId`; no usage or finish reason. |
| I4 | SHARED(OpenAiAdapter.ReadServerSentEvents) | `OpenAiAdapter.cs:1311-1378` | SSE parsed by shared wire; in-stream `error` events handled there (`:1356`). Own: none. |
| I5 | SHARED(OpenAiAdapter.WithSchemaInstruction) | `Infrastructure/OpenAiWireDialect.cs:126`, `OpenAiAdapter.cs:1180-1200` | Mode `JsonObjectWithSchemaInstruction`: `response_format` json_object plus schema as instruction. Truncated or refused response returns raw `FinishReason` (`OpenAiAdapter.cs:143`); no exception. |
| I6 | SHARED(OpenAiAdapter.MapToolCall) | `OpenAiAdapter.cs:1044-1060`, `:978` | Own: none. Tool loop not in adapter. |
| I7 | SHARED(OpenAiAdapter.Fail) | `OpenAiAdapter.cs:1215-1230` | Non-success becomes `AiProviderException` via shared helper. `Logged` writes status, kind and error code only, never body. |
| I8 client | MIX | `Initialization/OpenAiModule.cs:47-52`, `GlmAdapter.cs:88-90` | Own: timeout passed from `GlmOptions.RequestTimeoutSeconds`, default 120 (`GlmOptions.cs:36`). Shared: `AiHttpClientFactory.Create` and `ResolveRetryOptions`. |
| I8 retry scope | UNSURE | `Initialization/OpenAiModule.cs:47-52` | Which calls are retried is decided in `AiHttpClientFactory` (`Koan.AI.Resilience`), not read. |
| I9 | MIX | `GlmAdapter.cs:77-92`, `GlmAdapterContributor.cs:45` | Own: presence check via `ResolveApiKey` (`GlmAdapter.cs:78-79`). Shared: order is configured key, then `GLM_API_KEY`, then `ZHIPU_API_KEY`; empty or whitespace skipped (`OpenAiWireDialect.cs:149-160`). Key re-resolved per request. |
| I10 | MIX | `Options/GlmOptions.cs:24,27,30`, `Infrastructure/Constants.cs:74-79` | Own: defaults `glm-5.1`, `glm-5.3-flash`, `embedding-3`. Per-model embedding dimensions: `GlmAdapterContributor.cs:126-131`. No catalog. |
| I11 | UNSURE | `OpenAiAdapter.cs` (grep) | No `Semaphore`, rate limit or gate in GLM scope or `OpenAiAdapter.cs`. `Koan.AI.Resilience` not searched. |
| I12 | SHARED(OpenAiAdapter.Chat) | `OpenAiAdapter.cs:136-148` | Wire fills `FinishReason`, `TokensIn`, `TokensOut`, `Model`, `AdapterId`. Own: none. Stream fills `Model` and `AdapterId` only. |

## G. What is left

G1 (store-specific spelling no sibling could share; GLM-specific):
- `GlmAdapter.cs:40` builds the GLM dialect in the constructor and again in `ResolveApiKey` (`:79`).
- `GlmAdapter.cs:81-92` maps `GlmOptions` onto `OpenAiOptions` with `Transport = "cloud"`.
- `GlmAdapterContributor.cs:99-108` GLM capability table, including `Vision` keyed to `VisionModel`.
- `GlmAdapterContributor.cs:123-131` `"Embedding"` key and the dimension switch over `EmbeddingModel` and `EmbeddingModelV2` constants.
- `GlmAdapterContributor.cs:48,68` boot action names `glm.activation`, endpoint and model facts.
- `GlmProvenanceItems.cs:8-36` five `AiGlm*` provenance names and defaults.
- `GlmOptions.cs:21,24,27,30,33,36` GLM defaults.

G2 (generic logic in GLM scope):
- `GlmAdapterContributor.cs:21-77` activation flow: reuse existing source, else key check, else build source (~57 lines).
- `GlmAdapterContributor.cs:79-97` catalog descriptor registration (~19 lines).
- `GlmAdapterContributor.cs:99-121` capability dictionary construction (~23 lines).
- `GlmAdapterContributor.cs:133-140` first-endpoint selection by member order (~8 lines).
- `GlmAdapter.cs:25-42` constructor wiring: options defaulting, dialect, wire (~18 lines).
- `GlmAdapter.cs:81-92` option-to-wire mapping with timeout fallback (~12 lines).

G3 (surprises):
- `GlmAdapter.cs:83-84` comment: key re-resolved per request; `ToWireOptions` copies the raw `ApiKey`.
- `GlmAdapter.cs:56` `CanServe` always returns `true`.
- `GlmAdapter.cs:53` `ModelManager` returns `null`.
- `GlmAdapterContributor.cs:86-96` `Transport` in descriptor from `Constants.Glm.Transport`, which is `cloud`; the wire option is set to the same value (`GlmAdapter.cs:91`).
- `OpenAiAdapter.cs:1181` (shared, outside scope) `WithSchemaInstruction` reads `Constants.Glm.SchemaInstructionPrefix`: a GLM literal inside the shared wire.
- `OpenAiAdapter.cs:550` (shared, outside scope) comment names GLM inside the shared wire.
