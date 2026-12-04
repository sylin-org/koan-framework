# Sylin.Koan.AI.Connector.LMStudio — technical contract

## Responsibility

This package owns LM Studio's row on the AI layer's OpenAI wire (`LMStudioDialect`: its labels, placement and
limits), its options, and its discovery. `Sylin.Koan.AI` owns the wire itself (request path, failure codes, stream,
media, vendor options, catalog); `Sylin.Koan.Core` owns discovery order and the node.

The provider contributes id `lmstudio`. Its adapter is a DI-owned singleton that calls through its node's client. LM Studio is declared as an external service, so orchestration and inspection do
not promise a container Koan cannot responsibly provision.

## Configuration and election

- Options bind only from `Koan:Ai:LMStudio`.
- `Endpoints` lists the source's servers in the order a call tries them, or `ConnectionStrings:LMStudio` names one.
  Several servers are route children of the `ai:lmstudio` node (core's `NodeDeclaration.Routes`): the node serves while
  any child serves, and a call takes the first serving child. Both forms, or `auto` in a list, leaves the host
  starting and the node Misconfigured, with a correction.
- Explicit placement is authoritative even when automatic discovery is disabled.
- With no explicit placement, the shared Core discovery pipeline evaluates composed candidates, conventional
  container topology, Docker host gateway, local loopback, and Aspire binding.
- Health validation calls `GET /v1/models`, attaches `ApiKey` as a Bearer token, and can require `DefaultModel`.

The AI layer composes one `lmstudio` source, node `ai:lmstudio`, whose route is its one server. Chat and Embedding
remain routable even when no default model is configured; the request must then name its model.

## Protocol and readiness

- The wire is the AI layer's (`OpenAiWireAdapter` in `Koan.AI.Adapters.OpenAiWire`); this package adds only its row
  (`LMStudioDialect`). Requests go through the node's client, which compose binds to the elected server with the key; a
  request naming another server reaches it over the same client.
- Chat posts `/v1/chat/completions`; streaming reads SSE through the AI layer's `AiStreamReader` and
  `AiStreamAssembler` with `stream_options.include_usage`: text deltas, then a final chunk with complete tool calls,
  the finish reason and usage. A malformed event or an `error` payload fails the stream there (`InvalidResponse` or
  the classified failure); chunks already yielded stand.
- Tools travel natively (`tools`, `tool_calls`; the wire implements `IToolCalls`). A requested JSON schema travels as
  strict `json_schema` (`INativeSchema`); an answer the model declined in `refusal` finishes `Refused`. Vendor options
  lay over the request, except `model` and `stream`.
- A failed status becomes an `AdapterFailureException` through the wire's `FailureMap`, which reads `error.code` and
  `error.type` of the body. The message names `Koan:Ai:LMStudio:Endpoints` and `Koan:Ai:LMStudio:ApiKey`, never the key.
- Embeddings post `/v1/embeddings`; the answer's `usage.prompt_tokens` is the call's `TokensIn`, and an answer with no
  vector is an `InvalidResponse` failure.
- Model listing reads `/v1/models`; each entry carries the row's limits (`Constrains`).
- The adapter never waits for its node. Every call reaches it through the AI layer, which awaits the node up to
  `ReadyTimeout` (30 s) and otherwise fails with `NodeNotReadyException`, naming the reason and the correction.
- Trailing `/v1` in an endpoint is normalized before relative protocol calls.
- Request timeout comes from `RequestTimeoutSeconds`.
- The adapter is a node in the host's graph (`ai:lmstudio`); its probe asks `GET /v1/models`. The layer's validate
  step reads the catalog and degrades the node when the configured default model is not listed. The node is required
  for host readiness only when `Koan:Providers:Ai` names lmstudio. Its state appears in `/health/ready` and the
  runtime facts.

## Boundaries

The package does not start LM Studio, load a model, manufacture an API key, guarantee OpenAI compatibility beyond
the operations the wire implements, or make an unavailable automatic candidate fatal. Inference is retried only within
`Koan:Ai:Retry` (declared `RetryScope.Safe`, as every AI connector), and a failed call is an `AdapterFailureException` naming its node.
