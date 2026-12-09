ComfyUI adapter | src/Connectors/AI/ComfyUi | 1278 .cs lines (7 files; bin/obj excluded)

| Q | Code | Where | Note |
|---|---|---|---|
| A1 | OWN(834) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:17 | ComfyUiAdapter: no base class; implements IImagineAdapter, IEditAdapter, IAiSourceInspector, IDisposable |
| A1 | OWN(233) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAdapterContributor.cs:85 | ComfyUiAdapterContributor: no base class; implements IAiProviderActivator. Only other type over 100 lines |
| A2 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:17 | Repository type has no base class and overrides no members |
| A2 | OWN(11) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAiModule.cs:28 (manager-corrected) | Factory: singleton lambda builds ComfyUiAdapter with a new HttpClient and resolved options |
| A3 | SHARED(IImagineAdapter) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:18 | Also IEditAdapter (:19) and IAiSourceInspector (:20), all from src/Koan.AI/Contracts/Adapters. No chat or embed interface |
| A4 | OWN(5) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:179 | Capabilities set = {Imagine, Edit}. Same values repeated at ComfyUiServiceDescriptor.cs:9 and ComfyUiAdapterContributor.cs:276 |
| A4 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:179 | No Supports* property, Describe(...) entry or [Flags] value set |
| E1 | ABSENT | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAdapterContributor.cs:87 | No provisioning. Checkpoint files live on the ComfyUI server; activation only resolves the endpoint |
| E2 | N/A | - | HTTP store; no indexes |
| E3 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:198 | Requested checkpoint is not checked against the ListCheckpoints result before /prompt |
| E4 | MIX | src/Connectors/AI/ComfyUi/Discovery/ComfyUiDiscoveryAdapter.cs:25 | SHARED(ServiceDiscoveryAdapterBase.Discover) drives probing; OWN(12) GET /system_stats returns IsSuccessStatusCode |
| E5 | OWN(4) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:155 | _endpointClients: ConcurrentDictionary keyed by endpoint string; unbounded, never evicted; disposed at :824 |
| E5 | OWN(4) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:185 | _http.BaseAddress is mutable via SetDefaultEndpoint, set once at activation |
| E6 | OWN(8) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAiModule.cs:33 (manager-corrected) | Raw HttpClient, not IHttpClientFactory; timeout from options (default 180s); no pooling or retry |
| E6 | OWN(8) | src/Connectors/AI/ComfyUi/Discovery/ComfyUiDiscoveryAdapter.cs:30 | Discovery probe creates and disposes a new HttpClient per call |
| F1 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:193 | No tenant, partition or EntityContext read; only InternalConnectionString picks the endpoint (:197) |
| F2 | N/A | - | Generation and edit only; no entities, managed fields or soft delete |
| F3 | OWN(230) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:643 | System.Text.Json with default options; JsonNode/JsonDocument for workflow and responses; no converters |
| F4 | OWN(45) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:421 | Non-success: EnsureSuccessStatusCode. Timeout: TimeoutException (:528). Workflow error: InvalidOperationException (:503) |
| F4 | OWN(10) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:346 | Inspect catch-all returns Available=false with ex.Message. No message-text matching found |
| F5 | MIX | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAdapterContributor.cs:140 | SHARED(IServiceDiscoveryCoordinator.DiscoverService); OWN(~100) precedence, double-config check (:116), zen-garden scheme (:248) |
| F5 | SHARED(AddKoanOptions) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAiModule.cs:23 (manager-corrected) | Binds ComfyUiOptions at Koan:Ai:ComfyUi. "auto" is AiOptions.AutoDiscoveryEnabled (:283); no auto token parsed |
| F6 | MIX | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:421 | Upstream response body logged at Warning (also :464). SHARED(KoanLog.BootInfo) for boot facts at contributor :151, :168, :190 |
| F6 | OWN(2) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAdapterContributor.cs:109 | Endpoint URL written verbatim into catalog Detail ("Endpoint: ..."), also at :188 |
| F6 | SHARED(ProvenanceModuleWriter.Describe) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAiModule.cs:43 (manager-corrected) | Module provenance via Describe(Version) |
| F7 | SHARED(KoanEnv.Gate.Allows) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAdapterContributor.cs:284 | Gate with KoanMagic; also SHARED(KoanEnv.OrchestrationMode) at :272. No IsDevelopment, IsProduction or env var reads |
| I1 | N/A | - | Chat: not offered by this store |
| I1 | N/A | - | Stream: not offered |
| I1 | N/A | - | Embeddings: not offered |
| I1 | N/A | - | Structured output: not offered |
| I1 | N/A | - | Tool calls: not offered |
| I1 | OWN(25) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:409 | Vision or attachments: reference and edit images uploaded via multipart to /upload/image |
| I1 | OWN(64) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:193 | Image generation (Imagine); image-to-image when Reference is supplied (:209) |
| I1 | OWN(37) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:258 | Image editing (Edit), not in the questionnaire list; same workflow path |
| I1 | OWN(49) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:296 | Model listing: ListModels plus ListCheckpoints (:359-407) |
| I2 | OWN(30) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:643 | Prompt and negative substituted into ComfyUI API graph nodes 6 and 7 of a text template |
| I2 | N/A | - | No system prompt concept; prompt goes to CLIPTextEncode nodes |
| I3 | N/A | - | No finish-reason vocabulary returned |
| I3 | N/A | - | No token usage; response carries Model, Seed, Width, Height (ComfyUiAdapter.cs:247-255) |
| I4 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:486 | Non-streaming. Polls GET /history/{id} every PollIntervalMs (min 10 ms); no websocket progress |
| I5 | N/A | - | Structured output not offered; truncated or refused responses not modelled |
| I6 | N/A | - | No tool calls |
| I7 | OWN(40) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:421 | Non-success upload or prompt: LogWarning with upstream body, then HttpRequestException. Own classification |
| I8 | OWN(8) | src/Connectors/AI/ComfyUi/Initialization/ComfyUiAiModule.cs:33 (manager-corrected) | HttpClient created with options timeout; per-endpoint clients at ComfyUiAdapter.cs:690 |
| I8 | OWN(3) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:483 | Workflow deadline via linked CancellationTokenSource; no retry on any call |
| I9 | N/A | - | No API key or auth header; endpoint is the only connection input (ComfyUiAdapterContributor.cs:113) |
| I10 | OWN(12) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:198 | Default checkpoint from options (Constants.cs:52); request.Model overrides |
| I10 | OWN(49) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:359 | Catalog from /object_info/CheckpointLoaderSimple, family "checkpoint" (:390) |
| I10 | OWN(3) | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:179 | No per-model capability decisions; every checkpoint gets Imagine and Edit |
| I11 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:193 | No concurrency gate or rate limit (no semaphore) |
| I11 | N/A | - | No process launch (HTTP only) |
| I12 | ABSENT | src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:247 | No AiReceipt reference in the adapter; returns Model, Seed, Width, Height on the response |

G1. Store-specific spelling (bullets, path:line)
- ComfyUI API workflow templates, node ids 3 to 9, class types KSampler, CheckpointLoaderSimple, EmptyLatentImage, CLIPTextEncode, VAEDecode, SaveImage: src/Connectors/AI/ComfyUi/ComfyUiAdapter.cs:23-150.
- Placeholder tokens {{PROMPT}}, {{NEGATIVE}}, {{CHECKPOINT}}, {{IMAGE}}, {{WIDTH}}, {{HEIGHT}}, {{STEPS}}, {{CFG}}, {{SEED}}, {{DENOISE}} replaced by string Replace: ComfyUiAdapter.cs:656-666.
- Endpoint paths /system_stats, /prompt, /history, /view, /upload/image, /object_info/CheckpointLoaderSimple: src/Connectors/AI/ComfyUi/Infrastructure/Constants.cs:34-47.
- Response fields prompt_id, status.status_str, status.messages, outputs[*].images[*].filename/subfolder/type: ComfyUiAdapter.cs:471, 561-604.
- Checkpoint list path input.required.ckpt_name[0]: ComfyUiAdapter.cs:371-380.
- Version path system.comfyui_version: ComfyUiAdapter.cs:320-322.
- Output filename prefixes "koan" and "koan_edit": ComfyUiAdapter.cs:78, 145.
- Upload multipart field "image" with file name koan_input.{ext}: ComfyUiAdapter.cs:415-417.
- Default sampler euler and scheduler normal: ComfyUiAdapter.cs:34-35, 109-110.
- Well-known port 8188 and service name comfyui: Constants.cs:33-36; ComfyUiServiceDescriptor.cs:8-17.
- Alias "comfy-ui": src/Connectors/AI/ComfyUi/Discovery/ComfyUiDiscoveryAdapter.cs:15.

G2. Logic that reads as generic (bullets, path:line, approximate lines)
- Activation and endpoint precedence: existing source, explicit endpoint, connection string, discovery, unavailable: ComfyUiAdapterContributor.cs:87-200 (~113 lines).
- Completion polling loop with deadline and timeout mapping: ComfyUiAdapter.cs:486-541 (~55 lines).
- Vendor option coercion to int, long, double, string: ComfyUiAdapter.cs:753-815 (~63 lines).
- Image byte sniffing and extension-to-format mapping: ComfyUiAdapter.cs:709-751 (~43 lines).
- Workflow template resolution (vendor override, then options, then built-in): ComfyUiAdapter.cs:610-641 (~32 lines).
- Per-endpoint HttpClient cache and trailing-slash normalisation: ComfyUiAdapter.cs:675-707 (~33 lines).
- Multipart upload helper: ComfyUiAdapter.cs:409-434 (~26 lines).
- Imagine and Edit share the same prepare, substitute, execute shape with separate defaults: ComfyUiAdapter.cs:193-294 (~100 lines).
- Option default fallbacks for checkpoint, size, steps, guidance: ComfyUiAdapter.cs:198-204, 263-270 (~15 lines).
- Catch-all wrappers returning empty or Available=false: ComfyUiAdapter.cs:306-357 and 359-407 (~100 lines).
- Dispose of endpoint clients and root client: ComfyUiAdapter.cs:817-831 (~15 lines).
- Discovery health probe, which repeats the /system_stats call in Inspect: ComfyUiDiscoveryAdapter.cs:25-36 (~12 lines).
- Denoise clamps and random seed: ComfyUiAdapter.cs:205, 212-214, 267.
- Opt-in discovery gate with KoanMagic: ComfyUiAdapterContributor.cs:283-289 (~7 lines).

G3. Surprises (facts only)
- Capabilities declared three times: ComfyUiServiceDescriptor.cs:9, ComfyUiAdapter.cs:179-183, ComfyUiAdapterContributor.cs:276-281.
- Discovery probe uses a new HttpClient per call, not a factory: ComfyUiDiscoveryAdapter.cs:30.
- Edit ignores request width and height and uses options defaults (ComfyUiAdapter.cs:279-280), while reading steps, cfg, seed and negative from VendorOptions (:268-271).
- Denoise minimum differs: 0.05 for Imagine reference (ComfyUiAdapter.cs:213) and 0.01 for Edit (:267).
- Upstream response bodies are logged at Warning: ComfyUiAdapter.cs:421, 464.
- Endpoint URL is echoed into catalog Detail: ComfyUiAdapterContributor.cs:109, 188.
- ListCheckpoints swallows every exception and returns empty (ComfyUiAdapter.cs:403-406), so catalog failures are silent.
- No TODO, HACK, Semaphore, Retry, Authorization or AiReceipt text found in the directory.

Confidence: rows spot-checked against source during the read: all of A1, A2, E4, E6, F4, F5, I4, I8, I10. Adapters redone: none (worker run). UNSURE rows: 0.
