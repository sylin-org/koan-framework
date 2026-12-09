# AI-runtime-adapter playbook

Authority: [adapter standards](../../../../docs/engineering/adapter-standards.md) and the code in `Koan.AI`. Package mechanics, truth gates, AOT and staging are in [data.md](data.md) and `docs/engineering/adding-a-connector.md`; this file covers the AI seam. Exemplars by shape:

| Shape | Exemplar | What the connector is |
|---|---|---|
| OpenAI-compatible local server | **LlamaCpp**, **LMStudio** (`src/Connectors/AI/`) | a dialect row and a module; no adapter class (`LlamaCppDialect` + `OpenAiWireAdapter`) |
| OpenAI-compatible cloud | **OpenAI** (also GLM) | a dialect over `OpenAiWireAdapterBase` with a cloud profile |
| Native HTTP | **Ollama**, **Anthropic**, **Gemini**, **ComfyUi** | an adapter class with its own wire, on `AdapterHttp` and `AiFailure` |
| Subscription CLI | **claude**, **codex**, **agy**/**gemini** | a `CliAdapterBase` subclass and a `CliProfile` |
| In-process | **Onnx** | an adapter over a local model, reach by model resolution |

## What an adapter is

An AI provider implements `IAiProvider` (`Id`, `Name`, `Type`, optional `IAiModelManager`, and `AiProfile Ai`) and one interface per verb it can serve: `IChat`, `IChatStream`, `IEmbed`, `IImagine`, `IEdit`, `IRender`, `ITranscribe`, `ITranscribeStream`, `ISpeak`, `ISpeakStream`, `IOcr`, `IRerank`, `IEvaluate`, plus the member-less guarantees `IToolCalls` and `INativeSchema`, and `IAiModelCatalog` for listing models. The layer derives the capability names from the interfaces (`AiCapabilities.Of`); an adapter declares no capability strings and states its limits once as data on `AiProfile.DefaultLimits` (`Sees`, `CallsTools`, `Constrains`, `MaxBatch`, ...). A local-runtime set is `IChatStream`, `IEmbed`, `INativeSchema` with `Constrains`; leave out `IToolCalls` and `Sees` unless the provider truly serves them.

`AiProfile`: `Transport` (`Local`, `Subscription` or `Cloud`), `Priority`, `Gate` (a `KoanMagic`; a production host refuses silently adopting a local runtime unless the gate allows it), `Routes` and `RouteSetting` (where its endpoint comes from), `Misconfigured` (the message and correction when no route is set), `MaxConcurrent`, `Usage` (the `UsageShape` of the wire's token counts), `Node` (an `AdapterProfile`: credential, `HttpProfile`, names, timeout), `DefaultLimits`, `DefaultModels`.

## Registration

One call in the module: `services.AddAiProvider(sp => new <Adapter>(...))`, as `LlamaCppAiModule` does, plus `AddKoanOptions<TOptions>(section)`. The layer's compose step reads the profile at startup, gates it, elects it and declares its node; the module writes no activation code. Configure placement as `Koan:Ai:<Provider>:Endpoints` or `ConnectionStrings:<Provider>`; configuring both is a corrective error. An explicit endpoint is never overridden; discovery (`ServiceDiscoveryAdapterBase`, health-validating a candidate) runs only for `auto`, and a candidate never receives the configured credential. A subscription CLI is elected by the `Koan:Providers:Ai` switchboard (`claude`, `codex`, `agy`/`gemini`) and signs in through the user's own CLI login, so keep it electable and pin `Koan:Providers` or stub in hermetic specs.

## The wire

- **OpenAI-compatible:** do not copy the wire. Declare an `OpenAiWireDialect` (labels, section, probe path such as `health`, default limits) and use `OpenAiWireAdapter` (local) or derive `OpenAiWireAdapterBase` (cloud). Endpoints normalise by stripping a trailing `/v1`.
- **Native HTTP:** requests and responses are your own DTOs; Newtonsoft is the canonical serializer on this seam. Build the client through `AdapterHttp` with an `HttpProfile` (`Failures`, `ReadCodes`, `SecretHeaders`); classify through `AiFailure`; read streams with `AiStreamReader` and assemble them with `AiStreamAssembler` (it handles multi-line `data:` and comments); map finish reasons through a declared `FinishMap`. A typed answer that ends truncated is a failure kind (`Truncated`), not a result. `AiChatResponse` carries `AdapterId`.
- **CLI:** derive `CliAdapterBase`; `CliProfile` names the search directories and auth files; `Chat` and `Stream` share one concurrency gate; attachments resolve through `AiMedia`.
- A 200 with an unusable body is `AdapterFailureKind.InvalidResponse`, never a silent empty answer. A credential comes from `CredentialResolver` and a `Secret`; a log or fact never holds it or an upstream body.

## Readiness

The adapter is the node's `IAdapterProbe` and the graph owns its state (the adapter adds no health contributor): llama-server's `GET /health` answers 503 while a model loads, which is better than probing the model list; a validate step checks that the configured default model is listed (`Ready` or `Degraded`). `Chat`, `Stream` and `Embed` wait for the node and throw a `NodeNotReadyException` carrying the reason and correction; a business operation is never a missing-shape probe. An embedding provider whose flag the adapter cannot detect (llama-server needs `--embedding`) maps the provider's error loudly.

## Oracle

Derive `AiConformance` (`tests/Suites/AI/Connectors/Shared/AiConformance.cs`, an `AdapterConformance`): for the wire family `OpenAiWireConformance` (a class names its `Section`, `Provider` and optional `ProbePath`, as `LlamaCppConformance` does), for a CLI `AiCliConformance`. It runs the core specs (probe, secret redaction, clock) and the family's case specs against a deterministic wire-contract server, a real socket (Kestrel in the test host), never an injected `HttpMessageHandler`. Such a server proves the wire path (status mapping, SSE, auth headers, JSON); it cannot prove model quality, and the report says so. Prefer a real provider where one is practical. Cover protocol failures: 503 while loading, unknown model, a malformed SSE line, mid-stream cancellation.
