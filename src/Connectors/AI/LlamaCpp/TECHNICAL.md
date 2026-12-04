# Sylin.Koan.AI.Connector.LlamaCpp — technical contract

## Responsibility

This package owns llama-server's row on the AI layer's OpenAI wire (`LlamaCppDialect`: its labels, placement,
`/health` probe and limits), its options, and its discovery. `Sylin.Koan.AI` owns the wire itself (request path,
failure codes, stream, media, vendor options, catalog); `Sylin.Koan.Core` owns discovery order and the node.

The provider contributes id `llamacpp`. Its adapter is a DI-owned singleton that calls through its node's client. llama.cpp is declared as an external service, so orchestration and inspection do
not promise a container Koan cannot responsibly provision (weights are user-supplied).

## Configuration and election

- Options bind only from `Koan:Ai:LlamaCpp`.
- `Endpoints` lists the source's servers in the order a call tries them, or `ConnectionStrings:LlamaCpp` names one.
  Several servers are route children of the `ai:llamacpp` node (core's `NodeDeclaration.Routes`): the node serves while
  any child serves, and a call takes the first serving child. Both forms, or `auto` in a list, leaves the host
  starting and the node Misconfigured, with a correction.
- Explicit placement is authoritative even when automatic discovery is disabled.
- With no explicit placement, the shared Core discovery pipeline evaluates composed candidates, conventional
  container topology (`ghcr.io/ggml-org/llama.cpp`, port 8080), Docker host gateway, local loopback, and Aspire binding.
- Health validation calls `GET /v1/models`, attaches `ApiKey` as a Bearer token, and can require `DefaultModel`.

The AI layer composes one `llamacpp` source, node `ai:llamacpp`, whose route is its one server. Chat and Embedding
remain routable even when no default model is configured; the request must then name its model.

## Protocol and readiness

- The wire is the AI layer's (`OpenAiWireAdapter` in `Koan.AI.Adapters.OpenAiWire`); this package adds only its row
  (`LlamaCppDialect`). Requests go through the node's client, which compose binds to the elected server with the key; a
  request naming another server reaches it over the same client.
- Chat posts `/v1/chat/completions`; streaming reads SSE through the AI layer's `AiStreamReader` and
  `AiStreamAssembler` with `stream_options.include_usage`: text deltas, then a final chunk with complete tool calls,
  the finish reason and usage. A malformed event or an `error` payload fails the stream there (`InvalidResponse` or
  the classified failure); chunks already yielded stand.
- Tools travel natively (`tools`, `tool_calls`; the wire implements `IToolCalls`). A requested JSON schema travels as
  strict `json_schema` (`INativeSchema`); an answer the model declined in `refusal` finishes `Refused`. Vendor options
  lay over the request, except `model` and `stream`.
- A failed status becomes an `AdapterFailureException` through the wire's `FailureMap`, which reads `error.code` and
  `error.type` of the body. The message names `Koan:Ai:LlamaCpp:Endpoints` and `Koan:Ai:LlamaCpp:ApiKey`, never the key.
- Embeddings post `/v1/embeddings`; the answer's `usage.prompt_tokens` is the call's `TokensIn`, and an answer with no
  vector is an `InvalidResponse` failure.
- Model listing reads `/v1/models`; each entry carries the row's limits (`Constrains`), and the vector length llama-server reports in `meta.n_embd` (`Dimension`).
- The adapter never waits for its node. Every call reaches it through the AI layer, which awaits the node up to
  `ReadyTimeout` (30 s) and otherwise fails with `NodeNotReadyException`, naming the reason and the correction.
- llama-server only serves embeddings when started with `--embedding`; `/health`
  stays green without the flag, so an embed failure surfaces loudly with the provider's status and body.
- Readiness probes `GET /health` — llama-server answers 503 while the model loads, which correctly reads as
  not-ready — and then decides Ready (default model listed in `/v1/models`) vs Degraded (health up, model absent).
  Missing default model availability is degraded rather than falsely reported ready.
- The adapter is a node in the host's graph (`ai:llamacpp`); its probe asks `GET /health`. The layer's validate step
  reads the catalog and degrades the node when the configured default model is not listed. The node is required for
  host readiness only when `Koan:Providers:Ai` names llamacpp. Its state appears in `/health/ready` and the runtime
  facts.
- Trailing `/v1` in an endpoint is normalized before relative protocol calls.
- Request timeout comes from `RequestTimeoutSeconds`.

## Boundaries

The package does not build llama.cpp, start llama-server, download or select GGUF weights, manufacture an API key,
guarantee OpenAI compatibility beyond the operations the wire implements, or make an unavailable automatic candidate
fatal. Inference is retried only within `Koan:Ai:Retry` (declared `RetryScope.Safe`, as every AI connector), and a
failed call is an `AdapterFailureException` naming its node. Tools are sent natively, but the `Tools` capability
stays unclaimed: llama-server calls them only with a tool-aware chat template (`--jinja`). Vision, Pull, and ModelRemove are equally undeclared — there is
no model manager on llama-server.

## Proof posture

The behavioral suite (`tests/Suites/AI/Connector.LlamaCpp/`) proves the wire contract against a deterministic
Kestrel-hosted service speaking llama-server's REST contract (ARCH-0120 wire-contract-service posture): real
sockets, real SSE bytes, real status codes, recorded requests (auth header, payload shape, stream flag), and
protocol-failure cases (503 loading, unknown-model refusal, a malformed SSE line and an in-stream error that fail
the stream, mid-stream cancellation), and stream parity (tool-call deltas assembled, finish and usage on the final
chunk). The OpenAI wire's shared cells (`tests/Suites/AI/Connectors/OpenAiWire`) and the AI family's conformance
class run on the node's client in a real `AddKoan()` host. HuggingFace
is download-gated in the proof environment, so a real-weights run was not possible; model-inference behavior
(generation quality, tokenizer drift) is out of scope by nature and remains unproven here.
