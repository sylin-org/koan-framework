LMStudio (`lmstudio`) — src/Connectors/AI/LMStudio — 175 .cs lines total (8 files; bin/ and obj/ excluded)

Shared bases read at signature level: src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs (OWB), OpenAiCompatibleDiscoveryAdapterBase.cs (ODB), OpenAiCompatibleProviderContributor.cs (OPC), OpenAiCompatibleOptions.cs (OPT), OpenAiCompatibleAdapterProfile.cs (PROF). Paths below are repo-relative; `LM/` abbreviates src/Connectors/AI/LMStudio/.

| Q | Code | Where | Note |
|---|---|---|---|
| A1 threshold | N/A | - | No type in the directory exceeds 100 lines |
| A1 LMStudioAdapter | OWN(45) | src/Connectors/AI/LMStudio/LMStudioAdapter.cs:13 | Base OpenAiCompatibleAdapterBase; internal sealed; declares no interfaces |
| A1 LMStudioAiModule | OWN(43) | LM/Initialization/LMStudioAiModule.cs:16 | Base KoanModule; implements `IContributeTo<AiProviderContributionTarget>` |
| A1 Constants | OWN(30) | LM/Infrastructure/Constants.cs:3 | Static class with nested Configuration, Discovery, Adapter classes |
| A1 LMStudioDiscoveryAdapter | OWN(17) | LM/Discovery/LMStudioDiscoveryAdapter.cs:8 | Base OpenAiCompatibleDiscoveryAdapterBase; primary constructor |
| A1 LMStudioServiceDescriptor | OWN(1) | LM/Properties/LMStudioServiceDescriptor.cs:21 | No base; carries the `[KoanService]` metadata only |
| A1 LMStudioAdapterContributor | OWN(1) | LM/Initialization/LMStudioAdapterContributor.cs:6 | Base OpenAiCompatibleProviderContributor; body is empty |
| A1 LMStudioOptions | OWN(1) | LM/Options/LMStudioOptions.cs:8 | Base OpenAiCompatibleOptions; no members |
| A2 adapter (repository) | SHARED(OpenAiCompatibleAdapterBase) | LM/LMStudioAdapter.cs:13 | Overrides none; constructor passes Profile, readiness defaults and options to base |
| A2 discovery | MIX | LM/Discovery/LMStudioDiscoveryAdapter.cs:13 | Base ODB:20 over ServiceDiscoveryAdapterBase; overrides ServiceName, Aliases, GetFactoryType (4 lines) |
| A2 factory | SHARED(OpenAiCompatibleProviderContributor) | LM/Initialization/LMStudioAdapterContributor.cs:6 | Overrides none; Activate, Discover, ShouldDiscover inherited (OPC:39) |
| A3 wire base | SHARED(OpenAiCompatibleAdapterBase) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | Implements IChatAdapter, IEmbedAdapter, IAiSourceInspector, IAdapterReadiness, IAdapterReadinessConfiguration, IAsyncAdapterInitializer, IDisposable |
| A3 adapter | ABSENT | LM/LMStudioAdapter.cs:13 | Declares no interface itself; inherits the set above |
| A3 discovery | SHARED(ServiceDiscoveryAdapterBase) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleDiscoveryAdapterBase.cs:24 | Base is ServiceDiscoveryAdapterBase from Koan.Core.Orchestration |
| A3 module | MIX | LM/Initialization/LMStudioAiModule.cs:16 | Own `IContributeTo<AiProviderContributionTarget>`; base KoanModule shared |
| A3 factory | SHARED(IAiProviderActivator) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:26 | Base contributor implements IAiProviderActivator |
| A4 capability set | OWN(10) | LM/LMStudioAdapter.cs:25 | Chat, Embed, Streaming, JsonMode, JsonSchema, ModelList, ServeGGUF |
| A4 Capabilities property | SHARED(OpenAiCompatibleAdapterBase.Capabilities) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:92 | Returns the profile set; no own implementation |
| A4 readiness flags | OWN(3) | LM/LMStudioAdapter.cs:20 | HealthProbePath null; GateChatAndEmbedOnReadiness false; ThrowOnEmptyEmbeddings false |
| A4 descriptor capabilities | OWN(1) | LM/Properties/LMStudioServiceDescriptor.cs:8 | protocol=http, chat=true, embeddings=true, openai_compat=true |
| A4 Describe entries | ABSENT | LM/Initialization/LMStudioAiModule.cs:42 | Report calls only `module.Describe(Version)`; no capability entries |
| E1 provisioning | SHARED(OpenAiCompatibleAdapterBase.Initialize) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:357 | Starts readiness (line 364) and default-model check; directory has no provisioning code |
| E2 index creation | N/A | - | Chat and embedding endpoints have no indexes |
| E3 existing-container check | SHARED(OpenAiCompatibleAdapterBase.EnsureDefaultModelAvailable) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:435 | Verifies configured default model; logs a warning on failure (line 450) |
| E4 readiness and health | SHARED(OpenAiCompatibleAdapterBase.VerifyHealthEndpoint) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:425 | Probe is /v1/models: base falls back there when HealthProbePath is null (line 427) |
| E5 caches held | SHARED(OpenAiCompatibleAdapterBase._endpointClients) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:57 | Adapter holds none; base keeps one HttpClient per endpoint string |
| E5b cache bound and invalidation | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:57 | Bound and eviction of _endpointClients not established; body not read |
| E6 client lifetime | MIX | LM/Initialization/LMStudioAiModule.cs:23 | Own: one singleton HttpClient, timeout from RequestTimeoutSeconds (7 lines). Retry: none found by keyword search |
| F1 scoping | ABSENT | LM/LMStudioAdapter.cs:37 | Reads no EntityContext, tenant or partition; no such reference in base (keyword search) |
| F2 managed fields, soft delete, classification | N/A | - | AI family has no managed fields or soft delete |
| F3 serialization | SHARED(OpenAiCompatibleAdapterBase.WireJsonOptions) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:41 | System.Text.Json, case-insensitive, nulls omitted; no own converters in directory |
| F4 failure mapping | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:116 | Non-success: warning, then EnsureSuccessStatusCode; empty body throws InvalidOperationException; no message-text matching found |
| F5 options and connection | MIX | LM/Initialization/LMStudioAiModule.cs:20 | Own: AddKoanOptions with Constants.Section. Shared: base URL resolution (OWB:509) |
| F5b meaning of `auto` | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:189 | Only AutoDiscoveryEnabled and KoanEnv.Gate seen; no `auto` token in OpenAiWire (keyword search) |
| F6 logs and facts | MIX | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:118 | Upstream failure body logged at Warning (chat 118, embeddings 210). Module Report describes version (LM/LMStudioAiModule.cs:42) |
| F6b credentials in logs | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:805 | AttachAuth logs nothing; other base log lines were not all read |
| F7 environment reads | ABSENT | LM/Initialization/LMStudioAiModule.cs:18 | No environment reads in directory; discovery gated by KoanEnv.Gate in OPC:190 (shared) |
| I1 chat | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | One non-streaming request to /v1/chat/completions |
| I1 stream | SHARED(OpenAiCompatibleAdapterBase.Stream) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:142 | IAsyncEnumerable of chunks |
| I1 embeddings | SHARED(OpenAiCompatibleAdapterBase.Embed) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:183 | Empty-vector handling follows the ThrowOnEmptyEmbeddings flag (LM/LMStudioAdapter.cs:22) |
| I1 structured output | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:610 | json_schema response format; JsonMode and JsonSchema declared (LM/LMStudioAdapter.cs:30-31) |
| I1 tool calls | SHARED(OpenAiCompatibleAdapterBase.MapToolCall) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:787 | Response tool calls mapped; no tool-call capability declared |
| I1 vision and attachments | SHARED(OpenAiCompatibleAdapterBase.MapMessagePart) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:734 | Image parts mapped; no vision capability declared |
| I1 image generation | ABSENT | LM/LMStudioAdapter.cs:25 | Not declared; no image call in base |
| I1 model listing | SHARED(OpenAiCompatibleAdapterBase.ListModels) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:233 | Lists from /v1/models; ModelList declared (LM/LMStudioAdapter.cs:32) |
| I2 request building | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:552 | Builds payload per request; messages via MapMessage (line 653) |
| I2b system prompt | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:653 | System-role mapping inside MapMessage not read |
| I2c attachment resolution | SHARED(OpenAiCompatibleAdapterBase.ResolveImageUrl) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:759 | Uses part data or URL; default MIME image/jpeg (line 761) |
| I3 finish reason | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:133 | Vendor finish_reason string returned unchanged; no normalisation seen |
| I3 token usage, chat | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:134 | TokensIn and TokensOut from prompt_tokens and completion_tokens |
| I3 token usage, stream | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:903 | ChatCompletionChunk wire type has no usage member |
| I4 transport | SHARED(OpenAiCompatibleAdapterBase.ReadServerSentEvents) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814 | SSE; `data:` prefix stripped (line 831) |
| I4b error event inside a successful stream | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814 | Error-event handling not established; body not read in full |
| I5 native schema mode | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:610 | Schema name defaults to koan_output; response_format json_schema |
| I5b truncated or refused response | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:860 | Wire types carry finish_reason only, no refusal field; handling not read |
| I6 tool-call mapping | SHARED(OpenAiCompatibleAdapterBase.MapMessage) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:663 | Tool-call id and name written to outgoing messages; response mapped at line 126 |
| I6 loop owner | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Chat makes one request and returns ToolCalls; the caller owns the loop |
| I7 failure | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:116 | Non-success logs body at Warning, then HttpRequestException; no classification |
| I8 HTTP client | MIX | LM/Initialization/LMStudioAiModule.cs:23 | Own singleton HttpClient, Timeout from RequestTimeoutSeconds (default 120, OPT:16). Per-endpoint clients in base |
| I8 retry | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:114 | No retry or delay in base or directory (keyword search) |
| I9 credentials | SHARED(OpenAiCompatibleAdapterBase.AttachAuth) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:805 | Bearer header from ApiKey when not whitespace; no environment reads in directory |
| I9b resolution order | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleOptions.cs:14 | Binding and precedence for ApiKey not traced |
| I10 default model | SHARED(OpenAiCompatibleAdapterBase.ResolveModel) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:537 | Requested, else DefaultModel, else throws |
| I10 catalog | SHARED(OpenAiCompatibleAdapterBase.ListModels) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:91 | ModelManager returns null; discovery via ListModels |
| I10 per-model capability | SHARED(OpenAiCompatibleProviderContributor.Capabilities) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleProviderContributor.cs:181 | Capability config built per model; adapter sets none |
| I11 readiness gate | SHARED(OpenAiCompatibleAdapterBase.WaitForReadiness) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:310 | Gating on chat and embed disabled by profile (LM/LMStudioAdapter.cs:21) |
| I11 concurrency or rate limit | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:114 | No semaphore or limiter in base or directory (keyword search) |
| I11 process launch | N/A | - | HTTP adapter; no process launch |
| I12 telemetry | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:130 | Adapter fills no AiReceipt field; base returns Model, tokens, FinishReason, AdapterId; AiReceipt writer not read |

## G. What is left

G1 store-specific spelling (the adapter has no statements, driver calls or type mappings of its own):
- Default port 1234: LM/Infrastructure/Constants.cs:14; used by descriptor ports at LM/Properties/LMStudioServiceDescriptor.cs:7, 15, 19.
- Configuration section `Koan:Ai:LMStudio`: LM/Infrastructure/Constants.cs:5.
- Display names "LM Studio AI Provider" and "LM Studio": LM/LMStudioAdapter.cs:18-19.
- Connection string name `LMStudio`: LM/LMStudioAdapter.cs:23; LM/Discovery/LMStudioDiscoveryAdapter.cs:11.
- Service alias `lm-studio`: LM/Discovery/LMStudioDiscoveryAdapter.cs:14.
- Service identity: short code `lmstudio`, host `lmstudio`, local host `localhost`: LM/Properties/LMStudioServiceDescriptor.cs:5, 14, 18.
- Health endpoint literal `/v1/models`: LM/Properties/LMStudioServiceDescriptor.cs:9.
- ServeGGUF capability (local GGUF serving): LM/LMStudioAdapter.cs:33.
- Behaviour flags for this server: no readiness gate on chat or embed, no throw on empty embeddings: LM/LMStudioAdapter.cs:21-22.

G2 logic that reads as generic (approximate lines):
- Singleton factory: HttpClient with timeout, readiness defaults and resolved options: LM/Initialization/LMStudioAiModule.cs:23-32 (about 10 lines).
- Options registration by section: LM/Initialization/LMStudioAiModule.cs:20 (1 line).
- Discovery adapter registration with TryAddEnumerable: LM/Initialization/LMStudioAiModule.cs:21-22 (2 lines).
- Contributor target registration: LM/Initialization/LMStudioAiModule.cs:35-36 (2 lines).
- Module provenance Report: LM/Initialization/LMStudioAiModule.cs:38-42 (5 lines).
- Profile declaration of capability set and readiness flags: LM/LMStudioAdapter.cs:15-35 (about 21 lines, declarative).
- Constructor fallback to default options: LM/LMStudioAdapter.cs:42 (1 line).
- Discovery overrides: LM/Discovery/LMStudioDiscoveryAdapter.cs:13-16 (4 lines).
- Service descriptor metadata including health interval, timeout and retries: LM/Properties/LMStudioServiceDescriptor.cs:5-20 (about 16 lines, declarative).

G3 surprises:
- Nine of the ten `Constants.Discovery` and `Configuration` members have zero references: ConnectionString, ModelsPath, ChatPath, EmbeddingsPath, HealthPath, HostDocker, Localhost, Loopback, WellKnownServiceName. LM/Infrastructure/Constants.cs:9, 15-22.
- The constant `Localhost` is unused; the literal "localhost" is repeated at LM/Properties/LMStudioServiceDescriptor.cs:18.
- `HealthPath` "/health" is unused. The real probe is /v1/models: LM/LMStudioAdapter.cs:20 sets null, base falls back at src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:427.
- `Configuration.ConnectionString` is unused. The profile uses the bare name `LMStudio` instead: LM/LMStudioAdapter.cs:23.
- The descriptor hard-codes "/v1/models" and "lmstudio" rather than referencing Constants: LM/Properties/LMStudioServiceDescriptor.cs:9, 14.
- No TODO, HACK, FIXME or XXX in the directory. No Async-suffixed members. No environment reads.
