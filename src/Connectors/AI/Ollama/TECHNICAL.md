# Sylin.Koan.AI.Connector.Ollama — technical contract

## Responsibility

This package owns Ollama's native wire and nothing else (Ai§2): `api/chat`, `api/embed`, `api/tags`, `api/pull` and
`api/delete`, the `options` names and their aliases, `think`, `format`, the NDJSON line map, its failure codes and its
finish map. `Sylin.Koan.Core` owns discovery, the node, its client (`AdapterHttp`, retry, timeout, capture) and its
probe run; `Sylin.Koan.AI` owns election, model resolution, media reading (`AiMedia`), the vendor options overlay,
stream framing and assembly, the embedding split, the gate, receipts and the provision step.

Referencing the package contributes one provider id, `ollama`, node `ai:ollama`. The adapter holds no `HttpClient`:
it speaks through the node's client (`AdapterNode.Http`), bound by core to the resolved server, and keeps only its
probe's own client (no retry, no key), shared with discovery.

## Configuration and election

- Options bind only from `Koan:Ai:Ollama`.
- `Endpoints` lists the source's servers in the order a call tries them, or `ConnectionStrings:Ollama` names one.
  Several servers are route children of the `ai:ollama` node (core's `NodeDeclaration.Routes`): the node serves while
  any child serves, and a call takes the first serving child. Both forms, or `auto` in a list, leaves the host
  starting and the node Misconfigured, with a correction.
- Explicit endpoints win over automatic discovery and do not require discovery to be enabled.
- With no explicit placement, Core discovery evaluates the composed host plan, conventional container topology,
  Docker host gateway, local loopback, and Aspire bindings through one shared election pipeline.
- Discovery and the node's reach run one probe: `GET api/tags`.
- `RequestTimeoutSeconds` (default 300) bounds one call, retry waits included; retries follow `Koan:Ai:Retry`.

The AI layer composes one source named `ollama` whose default model for Chat and Embed is `DefaultModel`.

## Protocol behavior

- Chat and streaming use `api/chat` with the conversation's roles, images as base64 on their message, tool
  definitions, earlier tool calls and tool results (`tool_name`). There is no flat-prompt path and no retry in another
  shape: a failed call fails.
- A stream is NDJSON read by the layer's `AiStreamReader`; tool calls (complete on Ollama's wire), the finish and the
  counts ride the final chunk (`AiStreamAssembler`). An `{"error": ...}` line fails the stream there; a cancelled
  stream throws.
- `done_reason` maps `stop` and `length`; an answer that carries tool calls finishes `ToolCalls`. Ollama has no
  refusal finish.
- Failures: the error body is a bare string, so the statuses are the codes: 400 `InvalidRequest`, 404 `NotFound`
  (a model that is not pulled), 503 `Overloaded` (a full queue); other statuses take core's meaning.
- `AiPromptOptions.Think` is the top-level `think`; a response schema is `format`; JSON mode is `format: "json"`.
- Temperature, top-p, output tokens, stop and seed map into `options`; vendor options lay over `options` under Ollama's
  names (aliases such as `max_tokens` become `num_predict`); null removes a setting; `model` and `stream` are refused.
- Usage is cumulative and reported once: `prompt_eval_count` and `eval_count` on chat and the stream's last chunk,
  `prompt_eval_count` as an embedding call's `TokensIn`.
- Embeddings use `api/embed`. The limits state `MaxBatch = 1`, so the layer sends one input per call and joins the
  answers. A count of vectors that does not match the inputs is `InvalidResponse`.
- A model is always named: the layer resolves a missing one to `DefaultModel`; a direct call without one is refused.

## Models

- The catalog lists `api/tags` at the node's validate step; every entry states its limits (images, tools, schema,
  `MaxBatch = 1`). An empty listing is an empty, authoritative catalog; a listing that fails leaves the node degraded.
- The adapter is its own `IAiModelManager`: pull (`api/pull`, not streamed) and delete (`api/delete`) on the serving
  server. The AI layer's provision step pulls a default model the catalog does not list when core's
  `ProvisioningGate` allows it, then lists again; a refusal or a failed pull leaves the node degraded and serving.
  The pull runs inside the step, so it is bounded by the node's timeout; a pull that outlasts it fails the step for
  now and the node retries.

## Boundaries

Koan does not install Ollama, authenticate to it or terminate TLS for it, and does not promise that every model takes
every declared operation.
