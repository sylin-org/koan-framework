llamacpp | src/Connectors/AI/LlamaCpp | 177 .cs lines (bin/obj excluded; 7 files + InternalsVisibleTo.cs)

Base read at signature level: OpenAiCompatibleAdapterBase (src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs), OpenAiCompatibleDiscoveryAdapterBase.cs, OpenAiCompatibleProviderContributor.cs, ServiceDiscoveryAdapterBase.cs (Koan.Core, for ServiceName/Aliases/GetFactoryType signatures).

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | N/A | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:16 | No type over 100 lines; largest own file LlamaCppAiModule.cs at 43 lines |
| A2 | SHARED(OpenAiCompatibleAdapterBase) | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | Adapter type; overrides no members; ctor passes Profile to base ctor (LlamaCppAdapter.cs:44) |
| A2 (discovery) | SHARED(OpenAiCompatibleDiscoveryAdapterBase) | src/Connectors/AI/LlamaCpp/Discovery/LlamaCppDiscoveryAdapter.cs:8 | Overrides ServiceName (:13), Aliases (:14), GetFactoryType (:16); inherits ServiceDiscoveryAdapterBase |
| A2 (contributor) | SHARED(OpenAiCompatibleProviderContributor) | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAdapterContributor.cs:6 | Empty body; passes LlamaCppAdapter.Profile to base |
| A3 | SHARED(OpenAiCompatibleAdapterBase) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:28 | Base implements IChatAdapter, IEmbedAdapter, IAiSourceInspector, IAdapterReadiness, IAdapterReadinessConfiguration, IAsyncAdapterInitializer, IDisposable; adapter declares none |
| A3 (discovery) | SHARED(ServiceDiscoveryAdapterBase) | src/Koan.Core/Orchestration/ServiceDiscoveryAdapterBase.cs:14 | Implements IServiceDiscoveryAdapter; adapter declares none |
| A4 | OWN(10) | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:27 | Profile.Capabilities = Chat, Embed, Streaming, JsonMode, JsonSchema, ModelList, ServeGGUF (:29-35); no Tools, no vision |
| A4 (descriptor) | OWN(1) | src/Connectors/AI/LlamaCpp/Properties/LlamaCppServiceDescriptor.cs:8 | Capabilities strings: protocol=http, chat=true, embeddings=true, openai_compat=true, serve_gguf=true |
| A4 (base) | SHARED(OpenAiCompatibleAdapterBase.ModelManager) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:91 | ModelManager returns null; no Pull or ModelRemove |
| E1 | N/A | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | No container; model loading belongs to the llama-server process |
| E2 | N/A | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | No index concept on a chat/embeddings endpoint |
| E3 | SHARED(OpenAiCompatibleAdapterBase.EnsureDefaultModelAvailable) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:435 | Private; reached from Initialize (base:357) |
| E4 | MIX | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:20 | Own: HealthProbePath "/health" (:20), GateChatAndEmbedOnReadiness true (:21); shared: VerifyHealthEndpoint (base:425), WaitForReadiness (base:310) |
| E5 | SHARED(OpenAiCompatibleAdapterBase._endpointClients) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:57 | Per-endpoint HttpClient cache, string key, ordinal-ignore-case; also _initializationTask (base:56) |
| E5 (bounded) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:57 | Looked for: eviction or size bound on _endpointClients; not established from signatures |
| E6 | MIX | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:23 | Own: singleton new HttpClient with Timeout from RequestTimeoutSeconds (:23-29); shared: GetHttpClientForRequest (base:455), Dispose (base:480) |
| E6 (retry) | UNSURE | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:23 | Looked for: retry policy in adapter dir and base member signatures; none visible at signature level |
| F1 | ABSENT | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | Adapter reads no ambient context or scoping; keyword search found no EntityContext, tenant or partition |
| F2 | N/A | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | No managed fields, soft delete or classification on chat or embedding wire |
| F3 | SHARED(OpenAiCompatibleAdapterBase.WireJsonOptions) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:41 | Case-insensitive read, WhenWritingNull; adapter has no converters or options |
| F4 | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Looked for: native error to Koan exception mapping in Chat/Stream/Embed; not in signatures; no message matching in adapter dir |
| F5 | MIX | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:20 | Own: AddKoanOptions with section Koan:Ai:LlamaCpp (Constants.cs:5); shared: ReadExplicitConfiguration (discovery:28) reads "LlamaCpp", ReadAspireServiceDiscovery (discovery:31) |
| F5 (auto) | UNSURE | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:20 | Looked for: the meaning of auto in adapter dir; no occurrence found; base meaning not read |
| F6 | UNSURE | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:41 | Own provenance: module.Describe(Version) (LlamaCppAiModule.cs:42); ILogger passed to base, base log content not established |
| F7 | ABSENT | src/Connectors/AI/LlamaCpp/Properties/LlamaCppServiceDescriptor.cs:10 | No IsDevelopment, IsProduction or environment reads; AppEnv string is a declaration only |
| I1 | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Chat; no adapter code |
| I1 (stream) | SHARED(OpenAiCompatibleAdapterBase.Stream) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:142 | Streaming capability at LlamaCppAdapter.cs:31 |
| I1 (embeddings) | SHARED(OpenAiCompatibleAdapterBase.Embed) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:183 | Embed capability (LlamaCppAdapter.cs:30); ThrowOnEmptyEmbeddings true (:22) |
| I1 (structured) | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:552 | JsonMode and JsonSchema declared (LlamaCppAdapter.cs:32-33) |
| I1 (tool calls) | SHARED(OpenAiCompatibleAdapterBase.MapToolCall) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:787 | Wire mapping exists in base; Tools not declared (LlamaCppAdapter.cs:25-26) |
| I1 (vision) | SHARED(OpenAiCompatibleAdapterBase.MapMessagePart) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:734 | Attachments resolved by ResolveImageUrl (base:759); no vision capability declared |
| I1 (image gen) | ABSENT | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:29 | No image-generation member in base signatures; no capability declared |
| I1 (model list) | SHARED(OpenAiCompatibleAdapterBase.ListModels) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:233 | ModelList declared (LlamaCppAdapter.cs:34) |
| I1 (inspect) | SHARED(OpenAiCompatibleAdapterBase.Inspect) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:236 | IAiSourceInspector, inherited |
| I2 | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:552 | Messages mapped by MapMessage (base:653) and MapMessagePart (base:734) |
| I2 (system prompt) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:653 | Looked for: system-role placement in MapMessage; not established from signatures |
| I3 | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:133 | FinishReason passed through as the wire string (ChatChoice.finish_reason, base:874) |
| I3 (chat usage) | SHARED(OpenAiCompatibleAdapterBase.UsageWire) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:897 | prompt_tokens and completion_tokens mapped to TokensIn and TokensOut (base:134-135) |
| I3 (stream usage) | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:903 | ChatCompletionChunk and ChatChoiceDelta declare no usage member |
| I4 | SHARED(OpenAiCompatibleAdapterBase.ReadServerSentEvents) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814 | SSE transport parsed in base; adapter has no stream code |
| I4 (error event) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:814 | Looked for: error event handling inside a 200 stream; body not read |
| I5 | SHARED(OpenAiCompatibleAdapterBase.BuildChatPayload) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:647 | ParseSchemaElement (base:647); response_format branch in BuildChatPayload; no refusal field in ChatMessage (base:877-882) |
| I5 (truncated) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:552 | Looked for: result on length finish or parse failure; body not read |
| I6 | SHARED(OpenAiCompatibleAdapterBase.MapToolCall) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:787 | ToolCallWire (base:884) mapped to AiToolCall; outbound tool shape in MapMessage |
| I6 (loop owner) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Looked for: a tool-execution loop in adapter or base signatures; none in signatures |
| I7 | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Looked for: exception type on non-success and body logging in Chat/Stream; bodies not read |
| I8 | MIX | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:23 | Own: singleton HttpClient with timeout (:23-29); shared: per-endpoint client (base:455), default RequestTimeoutSeconds 120 (OpenAiCompatibleOptions.cs:38) |
| I8 (retry) | UNSURE | src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:23 | Looked for: retry in adapter dir and base signatures; none visible; which calls retried not established |
| I9 | SHARED(OpenAiCompatibleAdapterBase.AttachAuth) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:805 | Bearer from OpenAiCompatibleOptions.ApiKey (OpenAiCompatibleOptions.cs:36); connection string name "LlamaCpp" (LlamaCppAdapter.cs:23) |
| I9 (empty value) | SHARED(OpenAiCompatibleAdapterBase.AttachAuth) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:808 | Empty or whitespace ApiKey is not attached |
| I9 (env vars) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:805 | Looked for: environment variable names for the key in adapter dir and base signatures; none in adapter dir; resolution order not established |
| I10 | SHARED(OpenAiCompatibleOptions.DefaultModel) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleOptions.cs:37 | Default from option; ResolveModel (base:537) |
| I10 (catalog) | SHARED(OpenAiCompatibleAdapterBase.ListModels) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:233 | Discovery via /v1/models |
| I10 (per-model) | ABSENT | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:27 | Capabilities are adapter-wide; no per-model capability table in adapter dir |
| I11 | ABSENT | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:47 | No semaphore or rate-limit field among base members (base:47-59); readiness gate is SHARED(WaitForReadiness base:310) |
| I11 (process) | N/A | src/Connectors/AI/LlamaCpp/LlamaCppAdapter.cs:13 | HTTP adapter; no process launch |
| I12 | SHARED(OpenAiCompatibleAdapterBase.Chat) | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:133 | Fills FinishReason, TokensIn, TokensOut (base:133-135) |
| I12 (latency, provider) | UNSURE | src/Koan.AI/Adapters/OpenAiWire/OpenAiCompatibleAdapterBase.cs:96 | Looked for: latency or provider/model fields on the receipt step; not located in signatures |

Section G

G1 store-specific spelling (up to 15):
- KoanService attribute: shortCode "llamacpp", name "llama.cpp", ContainerImage "ghcr.io/ggml-org/llama.cpp", DefaultTag "server" (src/Connectors/AI/LlamaCpp/Properties/LlamaCppServiceDescriptor.cs:5-9)
- AppEnv "Koan__Ai__LlamaCpp__Endpoints__0=http://{serviceId}:{port}" (LlamaCppServiceDescriptor.cs:10)
- Host "llamacpp", HealthEndpoint "/health", URI and local patterns (LlamaCppServiceDescriptor.cs:11-22)
- Capability strings protocol=http, openai_compat=true, serve_gguf=true (LlamaCppServiceDescriptor.cs:8)
- DisplayName "llama.cpp (llama-server) AI Provider", ProductLabel "llama.cpp" (LlamaCppAdapter.cs:18-19)
- Adapter type id "llamacpp" (src/Connectors/AI/LlamaCpp/Infrastructure/Constants.cs:27)
- Aliases "llama-cpp", "llama-server" (src/Connectors/AI/LlamaCpp/Discovery/LlamaCppDiscoveryAdapter.cs:14)
- Connection string name "LlamaCpp" (LlamaCppAdapter.cs:23; literal again at LlamaCppDiscoveryAdapter.cs:11)
- Default port 8080 and health path "/health" (Constants.cs:14-15)
- Aspire key uses ServiceName "llamacpp" (base discovery, OpenAiCompatibleDiscoveryAdapterBase.cs:31-32)

G2 generic logic (approximate lines):
- HttpClient factory with timeout from RequestTimeoutSeconds, about 10 lines (src/Connectors/AI/LlamaCpp/Initialization/LlamaCppAiModule.cs:23-32)
- Module Register: options bind and TryAddEnumerable discovery, about 6 lines (LlamaCppAiModule.cs:18-22)
- Contribute and Report boilerplate, about 8 lines (LlamaCppAiModule.cs:35-42)
- Discovery adapter ctor and overrides, about 9 lines (LlamaCppDiscoveryAdapter.cs:8-16)
- Profile construction, about 23 lines of declarative data (LlamaCppAdapter.cs:15-37)
- Descriptor attribute, about 19 lines of service metadata (LlamaCppServiceDescriptor.cs:5-22)
- Contributor shell, 1 line (LlamaCppAdapterContributor.cs:6-7)

G3 surprises:
- Unreferenced constants: Constants.Configuration.ConnectionString (Constants.cs:9), Discovery.ChatPath, ModelsPath, EmbeddingsPath (Constants.cs:16-18; base has its own private copies at OpenAiCompatibleAdapterBase.cs:37-39), HostDocker, Localhost, Loopback, WellKnownServiceName (Constants.cs:19-22). None referenced in the adapter dir.
- Duplicated literals: "LlamaCpp" (LlamaCppDiscoveryAdapter.cs:11 vs LlamaCppAdapter.cs:23); "localhost" (LlamaCppServiceDescriptor.cs:20); "/health" (LlamaCppServiceDescriptor.cs:11 vs Constants.cs:15).
- Profile comment says tools stay undeclared and there is no model manager (LlamaCppAdapter.cs:25-26); consistent with ModelManager null (base:91).
- InternalsVisibleTo names a test assembly "Koan.AI.Connector.LlamaCpp.Tests" (InternalsVisibleTo.cs:3); no test project lives in this directory.

Confidence
- Rows spot-checked against source: A2, A4, E3, F5, I3 (by re-reading the adapter files and base signatures).
- Adapters redone: none.
- Method caveat: keyword greps over the OpenAiWire folder (for receipt, usage, retry, auth, empty-value checks) surfaced a few base body lines, cited as base:133-135, 427, 437, 610-616, 807-808. Those lines back I3, I9 and I12 SHARED answers. Other body reads were not performed, so body-level behaviour stays UNSURE.
- UNSURE rows: 13 (E5 bounded, E6 retry, F4, F5 auto, F6, I2 system prompt, I4 error event, I5 truncated, I6 loop owner, I7, I8 retry, I9 env vars, I12 latency).
