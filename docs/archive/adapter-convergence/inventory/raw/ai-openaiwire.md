OpenAI-compatible wire base | dir src/Koan.AI/Adapters/OpenAiWire | total .cs lines 1303 (base 950, contributor 205, discovery 108, profile 22, options 18) | sections A E F G I | UNSURE rows: 0

| Q | Code | Where | Note |
|---|---|---|---|
| A1 base | OWN(950) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | Abstract, over 100 lines. Base none. Interfaces IChatAdapter, IEmbedAdapter, IAiSourceInspector, IAdapterReadiness, IAdapterReadinessConfiguration, IAsyncAdapterInitializer, IDisposable. |
| A1 contributor | OWN(205) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:44 | Abstract, over 100 lines. Base none. Implements IAiProviderActivator. Options and profile types are under 100 lines. |
| A1 discovery | OWN(108) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:42 | Abstract, over 100 lines. Base ServiceDiscoveryAdapterBase (SHARED). |
| A2 base | OWN(950) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | No base class; no override members. No abstract or virtual members. Derived supplies profile, HttpClient, logger, options via ctor (:61-66). |
| A2 discovery | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:50 | Inherits SHARED ServiceDiscoveryAdapterBase. Overrides ReadExplicitConfiguration :50, ReadAspireServiceDiscovery :53, ValidateServiceHealth :56. Leaves abstract ServiceName and GetFactoryType to derived. |
| A2 contributor | OWN(205) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:51 | No base class, no overrides. Protected ctor takes only the profile. Abstract class with no abstract members. |
| A3 base | SHARED(IChatAdapter) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:29 | Implements IChatAdapter (Chat, Stream, CanServe), IEmbedAdapter, IAiSourceInspector, IAdapterReadiness, IAdapterReadinessConfiguration, IAsyncAdapterInitializer, IDisposable. |
| A3 contributor | SHARED(IAiProviderActivator) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:44 | Implements IAiProviderActivator; Activate at :57. |
| A3 discovery | SHARED(IServiceDiscoveryAdapter) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:42 | Inherited through ServiceDiscoveryAdapterBase, src/Koan.Core/Orchestration/ServiceDiscoveryAdapterBase.cs:14. |
| A4 | OWN(6) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:199 | No Supports* properties, Describe entries or capability flags. Base returns profile.Capabilities (base :92). Contributor declares Chat and Embedding keys with DefaultModel. |
| E1 | N/A | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | No container or provisioning concept on an inference server. |
| E2 | N/A | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | No index concept. |
| E3 | OWN(19) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:435 | Checks DefaultModel appears in /v1/models. Missing model or failed listing sets state Degraded (:408). |
| E4 | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:425 | Probe is GET HealthProbePath or /v1/models (:427). State held in SHARED ReadinessStateManager (src/Koan.Core/Adapters/ReadinessStateManager.cs:3). |
| E5 | OWN(30) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:57 | _endpointClients keyed by normalised endpoint, unbounded, cleared only in Dispose (:483-484). _initializationTask memo under lock (:372-391). |
| E6 | OWN(25) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:455 | Injected HttpClient disposed in Dispose (:485). Per-endpoint clients timeout from RequestTimeoutSeconds, default 120 (:459-474). No retry policy. |
| F1 | N/A | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:103 | No ambient context read. request.InternalConnectionString is a received endpoint value used only for client selection (:455-478). |
| F2 | N/A | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | Managed fields, soft delete and classification do not apply to inference. |
| F3 | OWN(10) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:41 | System.Text.Json. Static WireJsonOptions: case-insensitive names, omit null. No custom converters. Payloads built as dictionaries (:552-645). |
| F4 | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:119 | Non-success: EnsureSuccessStatusCode (HttpRequestException). Empty body: InvalidOperationException (:123). Readiness wraps in SHARED AdapterNotReadyException (:321). No message-text matching. |
| F5 | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:81 | Own: connection-string vs Endpoints conflict (:85), zen-garden intent (:152). SHARED: IOptionsMonitor (:64), IServiceDiscoveryCoordinator.DiscoverService (:178). Literal "auto" not here; shared check at ServiceDiscoveryAdapterBase.cs:260. |
| F6 | OWN(15) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:118 | Failed chat and embeddings log the upstream response body (:118, :210). Discovery facts via KoanLog.BootInfo (contributor :115-141). Connection string not logged. |
| F7 | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:207 | Own KoanMagic passed to SHARED KoanEnv.Gate.Allows (:207-213). Reads KoanEnv.OrchestrationMode (:187). No IsDevelopment, IsProduction or environment-variable reads in dir. |
| I1 chat | OWN(45) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | POST /v1/chat/completions, non-streaming. Gates on readiness when profile flag set (:98-101). |
| I1 stream | OWN(40) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:142 | SSE on /v1/chat/completions. Yields text deltas only (:171-179). |
| I1 embeddings | OWN(49) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:183 | POST /v1/embeddings. Throws on empty vectors only when profile flag set (:218-221). |
| I1 structured output | OWN(25) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:603 | Response format mapping inside BuildChatPayload. See I5. |
| I1 tool calls | OWN(60) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:561 | Request tools and response tool_calls mapped (:126-128). Stream does not carry tool calls. |
| I1 vision | OWN(50) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:734 | Image parts become image_url with data URL or passthrough URL (:736-750). |
| I1 image generation | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | No image interface implemented. |
| I1 model listing | OWN(62) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:233 | GET /v1/models. Name from id, Family from owned_by (:287-293). |
| I2 | OWN(225) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:552 | BuildChatPayload :552-645, MapMessage :653-732, MapMessagePart and ResolveImageUrl :734-785. System prompt not special-cased: role passed through (:727-731). |
| I3 | OWN(10) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:133 | finish_reason passed through as the wire string, no mapping. Chat tokens from usage (:134-135). Stream reports no usage (ChatDelta :919-923). |
| I4 | OWN(45) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814 | Own SSE line reader; "[DONE]" ends stream (:832-835). Undecodable chunk logged at debug and skipped (:847-850). Error event without choices is skipped silently (:165-168). |
| I5 | OWN(25) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:603 | json_schema with strict true (:608-612), else json_object or text (:616-626). Truncated or refused output returned as text; no classification. |
| I6 | OWN(60) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:561 | Tools to function specs (:563-572). Assistant tool_calls and tool-role messages (:653-716). Response via MapToolCall (:787-803). Tool loop owned by caller outside dir. |
| I7 | OWN(15) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:116 | Chat and embeddings: LogWarning with status and body (:118, :210), then EnsureSuccessStatusCode. Stream and model list: no log. No exception classification. |
| I8 | OWN(15) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:61 | HttpClient injected via ctor (:61-68). Per-endpoint clients created at :470 with RequestTimeoutSeconds (default 120, OpenAiCompatibleOptions.cs:16). No retry. Injected client timeout is set outside this dir. |
| I9 | OWN(8) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:805 | Bearer from ApiKey, skipped when empty or whitespace (:807-811). Discovery probe applies the same rule to apiKey parameter (discovery :67-72). No environment variable reads. |
| I10 | OWN(15) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:537 | ResolveModel: request model, then DefaultModel (:80), else throws (:549). Catalog via ListModels (:233). No per-model capability decisions; ModelManager null (:91). |
| I11 | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | No concurrency gate, semaphore or rate limiter in dir. HTTP only, no process launch. |
| I12 | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:130 | No AiReceipt reference in dir. Receipts built by src/Koan.AI/Tracing/AiTraceScope.cs:156. Adapter fills response Model, TokensIn, TokensOut, FinishReason. |

G1 (store-specific spelling):
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:37-39: wire paths /v1/chat/completions, /v1/embeddings, /v1/models.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:48: /v1/models repeated for health probe.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:526-535: NormalizeBase strips trailing /v1.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:832: "[DONE]" SSE sentinel.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:603-627: response_format json_schema, json_object, text; strict true at :611.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:653-785: role, content, tool_calls, image_url and base64 data URL shapes.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:787-803: tool call arguments as raw JSON text.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:860-949: wire DTO classes.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:152: zen-garden URI scheme intent.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:126-129: model id tag split on ':'.

G2 (generic logic):
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:372-423, about 50 lines: readiness init memo, state transitions, timeout handling.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:455-478, about 25 lines: endpoint client pooling.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814-858, about 45 lines: SSE line reader.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:653-757, about 105 lines: message and part mapping.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:629-641, about 13 lines: vendorOptions merged into payload.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:435-453, about 19 lines: default model verification.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:57-144, about 88 lines: activation order (explicit, zen-garden, discovery).
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:56-86, about 31 lines: health probe with bearer and required model.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:207-213: gate decision for discovery.

G3 (surprises):
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:118 and :210: upstream response body logged on failure.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:629-641: vendorOptions can overwrite model or stream keys; no guard.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:611: strict true hard-coded for any response schema.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:298 and :354: ReadinessTimeout and Timeout are duplicate expressions.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:849: full stream payload logged at debug.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:503-505 and :516-523: shared _http.BaseAddress mutated on each init and SetDefaultEndpoint call.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:98-123: catch-all returns false on any parse error.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:860-949: DTO fields id, object, created, index, role, type are deserialized but never read.
- src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:68-72: an already-registered source short-circuits activation before config checks.
- Grep found no TODO or HACK comments in this dir.
