---
id: AI-0049
slug: in-process-cpu-rerank-in-the-onnx-connector
type: ARCHITECTURE
domain: ai
audience: [developers, architects, ai-agents]
status: current
date: 2026-12-02
last_updated: 2026-12-02
framework_version: v2.0.0
validation:
  date_last_tested: 2026-12-02
  status: reviewed
  scope: OnnxEmbeddingAdapter.Rerank bi-encoder and cross-encoder paths, OnnxOptions RerankModelPath / RerankVocabPath / RerankMaxTokens, OnnxAdapterContributor session loading and sharing, Ai.Rerank election and AiReceipt telemetry, and OnnxRerankSpec evidence
title: Serve Ai.Rerank in-process on CPU from the ONNX connector, with a zero-config bi-encoder default and an optional dedicated cross-encoder
related:
  - AI-0041
  - AI-0043
  - AI-0048
---

# AI-0049: Serve Ai.Rerank in-process on CPU from the ONNX connector, with a zero-config bi-encoder default and an optional dedicated cross-encoder

## Context

Accepted 2026-12-02 for Koan v2.3 (commit `7fba8b599`, AI portion).

`Ai.Rerank(query, documents, ...)` resolves an `IRerankAdapter` through `ProtocolAdapterResolver`
(AI-0041). Before v2.3 the only shipped provider implementing `IRerankAdapter` was the in-process ONNX
connector (`Sylin.Koan.AI.Connector.Onnx`); `InMemoryAiAdapter` implements it for tests only. No hosted
connector (OpenAI, Anthropic, Gemini, GLM) and no local server connector (Ollama, LM Studio, llama.cpp)
implements reranking. Three gaps showed up in dogfooding ("Frontier dogfood #33" and the retrieval
work around it):

1. **One cross-encoder slot served two verbs.** `EvaluatorModelPath` loaded a single cross-encoder
   session that both `Evaluate` (System-1 `Ai.Judge`) and `Rerank` used. An application could not run an
   NLI entailment model for `Ai.Judge` and an MS-MARCO relevance model for `Ai.Rerank` side by side, and
   the pair budget was the embedding `MaxTokens` (256), short for passage ranking.
2. **The bi-encoder fallback was the slow shape.** Without an evaluator model, `Rerank` embedded the
   query and then each document in a serial loop with a hand-written scalar cosine.
3. **Ordering was not stable** for equal scores, and a NaN logit could leak a NaN score.

**The business sentence:** reference the ONNX connector, point it at the model you already use for
embeddings, and `Ai.Rerank` ranks documents on the local CPU with no service, key, or download; add one
cross-encoder path when you want sharper relevance.

```csharp
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

RankedDocument[] ranked = await Ai.Rerank(
    "domestic feline pets",
    ["Quarterly tax filing", "Cats and kittens as indoor pets", "Bread fermentation"],
    new RerankOptions { TopN = 2 },
    ct);
// ranked[0].Index == 1; each RankedDocument carries Index, Document, and Score in [0, 1]
```

## Decision

1. **Add three options to `OnnxOptions`** (section `Koan:Ai:Onnx`):

   | Key | Type / default | Meaning |
   |---|---|---|
   | `Koan:Ai:Onnx:RerankModelPath` | `string?` / `null` | Dedicated cross-encoder ONNX model for `Rerank` only |
   | `Koan:Ai:Onnx:RerankVocabPath` | `string?` / `null` | WordPiece vocabulary for that model; defaults to `vocab.txt` beside it |
   | `Koan:Ai:Onnx:RerankMaxTokens` | `int` / `512` | Token budget for one `(query, document)` pair on the cross-encoder path |

   Existing keys keep their meaning: `ModelPath`, `VocabPath`, `ModelName` (`all-MiniLM-L6-v2`),
   `MaxTokens` (`256`), `LowercaseInput` (`true`), `NormalizeEmbeddings` (`true`), `Dimension` (`384`),
   `EvaluatorModelPath`, `EvaluatorVocabPath`.

2. **Choose the rerank scorer once, at adapter construction**, in this precedence:
   1. `RerankModelPath` set: a cross-encoder session for `Rerank`. When it resolves to the same full path
      as `EvaluatorModelPath` (and `RerankVocabPath` is unset or equal to the evaluator vocabulary), the
      evaluator session and tokenizer are reused rather than loaded twice.
   2. Else `EvaluatorModelPath` set: `Rerank` scores with the evaluator cross-encoder.
   3. Else: bi-encoder cosine similarity over the `ModelPath` embedding session.

   `KoanLog.BootInfo` (`onnx.activation`, `ready`) reports `rerankMode` as `cross-encoder` or
   `bi-encoder`, and the module report adds a `RerankModel` setting when the key is set.

3. **Bi-encoder path.** The query and documents are embedded through the adapter's own `Embed` in
   chunks of 32 inputs (`RerankEmbedChunkSize`), each text truncated at `MaxTokens`, mean-pooled under
   the attention mask, and L2-normalized when `NormalizeEmbeddings` is true. Score is
   `TensorPrimitives.CosineSimilarity` (`System.Numerics.Tensors`, SIMD) clamped to `[0, 1]`; a
   non-finite similarity scores `0`.

4. **Cross-encoder path.** Each document is scored against the query in one session run:
   - The query is WordPiece-encoded with at most `RerankMaxTokens / 2` tokens (minimum 2, `[CLS]` and
     `[SEP]` included); the document gets the remaining `RerankMaxTokens - queryTokens + 1` and its
     leading `[CLS]` is dropped, giving `[CLS] query [SEP] document [SEP]` within the budget.
     `token_type_ids` are `0` for the query segment and `1` for the document; the attention mask is all
     ones (no padding).
   - Inputs bind by the model's declared input names: `attention_mask`, `token_type_ids`, and every other
     input receives the token ids, so models without `token_type_ids` load unchanged.
   - Logits are calibrated by `CalibrateLogits`: one logit is a sigmoid (MS-MARCO style); two logits are a
     softmax taking index 1 (`[negative, positive]`); three or more take the softmax of the last index
     (assumed `[contradiction, neutral, entailment]`). NaN or non-finite input scores `0`.

5. **Common response shaping.** `Threshold` filters before `TopN`; documents sort by score descending,
   then by original index ascending (stable ties). Null documents score as empty strings. An empty
   document list returns an empty response. `RerankResponse.Model` is `request.Model ?? ModelName`.

6. **Execution and lifetime.** Sessions are created with the default `SessionOptions` of
   `Microsoft.ML.OnnxRuntime` (CPU package, `1.27.1`): CPU execution provider only, nothing GPU-specific
   is referenced. The adapter is a DI singleton (`TryAddSingleton` in `OnnxAiModule.Register`); it owns up
   to three `InferenceSession` instances (embedding, evaluator, rerank) and disposes the rerank session
   only when it is not the shared evaluator session. A load failure disposes every session already
   opened before rethrowing.

7. **Capability and election.** The adapter advertises `Embed`, `Evaluate`, and `Rerank` whenever
   `ModelPath` activates it, whichever rerank mode is in force. It publishes one source `onnx`
   (member `onnx::inproc`, `inproc://onnx`, `Priority = 60`, healthy, `Policy = Fallback`). `Ai.Rerank`
   and `Ai.RerankResult` resolve through `ProtocolAdapterResolver`: an explicit `RerankOptions.Source`
   or an `Ai.Scope(rerank: ...)` override, then a per-capability selection (`Koan:Providers:Ai.Rerank`
   or `Ai.Sources.Select(source, "Rerank")`), then the default `Koan:Providers:Ai` source when its adapter implements `IRerankAdapter`,
   else election by the highest enabled source priority among providers implementing `IRerankAdapter`
   (a tie throws a corrective error). Because no other shipped connector implements `IRerankAdapter`,
   ONNX is in practice the only production rerank source.

## Semantics

- **Which model.** No model is bundled in the package. The reference artifacts are the repository's
  `assets/models/all-MiniLM-L6-v2/model_quantized.onnx` (22,972,370 bytes, quantized, 384 dimensions) and
  `vocab.txt` (231,508 bytes). That bi-encoder is the only model the repository ships; no cross-encoder
  artifact is shipped. A cross-encoder must be a BERT-family model with a WordPiece vocabulary, because
  tokenization is FastBertTokenizer `BertTokenizer` only (for example an MS-MARCO MiniLM cross-encoder).
  RoBERTa/DeBERTa NLI models with BPE or SentencePiece vocabularies are out of scope.
- **Acquisition, caching, offline.** Koan downloads nothing at runtime. Paths resolve against
  `AppContext.BaseDirectory` when relative. The connector README tells the developer to fetch the two
  reference files once from the repository; afterwards the application is air-gap safe.
- **Absent model.** No `ModelPath`: the provider stays inactive, registers an `Unavailable` endpoint
  descriptor ("Koan:Ai:Onnx:ModelPath is not configured."), and `Ai.Rerank` fails correctively: with no
  source selected and no other rerank provider, "No adapter registered for IRerankAdapter. Add a provider
  that supports the 'Rerank' capability."; with a source selected, the resolver's source-not-found or
  capability error listing usable sources. A configured
  `ModelPath`, `RerankModelPath`, `RerankVocabPath`, `EvaluatorModelPath`, or `EvaluatorVocabPath` that
  does not exist throws `FileNotFoundException` naming the key at adapter construction, which happens
  during provider activation at startup. A bad rerank path therefore also stops embeddings.
- **Truncation.** Bi-encoder: each text at `MaxTokens` (256). Cross-encoder: pair at `RerankMaxTokens`
  (512), query capped at half. Evaluate keeps using `MaxTokens` even on a shared session.
- **Batching.** None at the ONNX level: every text (bi-encoder) and every pair (cross-encoder) is a
  separate `session.Run` with batch dimension 1. The 32-input chunk only bounds how often cancellation is
  observed between `Embed` calls; `Embed` itself also checks per text.
- **Thread-safety.** `InferenceSession.Run` is safe for concurrent callers. All tokenization (embedding,
  evaluator, rerank tokenizers) is serialized by one `Lock`. `Rerank` is `async` but runs synchronously
  on the caller's thread; no work is offloaded.
- **Facade guards.** `Ai.Rerank` and `Ai.RerankResult` reject a blank query and an empty document list
  before reaching the adapter.
- **`AiReceipt` telemetry.** Each `Ai.Rerank` / `Ai.RerankResult` call records one step
  (`Name = "Rerank"`, `Kind = "Rerank"`, `Provider = "onnx"`, `Model = response.Model ?? options.Model`,
  measured latency). `TokensIn` and `TokensOut` are `null`; the adapter reports no token counts.
- **Judge interplay.** `Ai.Judge` tries `IEvaluatorAdapter` first and uses `IRerankAdapter` only when no
  evaluator resolves. ONNX advertises `Evaluate`, so `Ai.Judge` / `.Verify(against:)` never reaches ONNX
  `Rerank`, and `RerankModelPath` does not change Judge behaviour; `EvaluatorModelPath` does.
- **Pipeline middleware.** `IAiMiddleware` (AI-0048) intercepts `Prompt`, `Stream`, and `Embed` on
  `IAiPipeline`. `Ai.Rerank` calls the adapter directly, and the bi-encoder path calls the adapter's own
  `Embed`, so neither is seen by middleware or `AiCache`.

## Consequences

- **Positive:** `Ai.Rerank` works with zero extra configuration wherever ONNX embeddings already work,
  on CPU, without a network hop, key, or per-call cost.
- **Positive:** relevance reranking and System-1 judging can use different cross-encoders, and a shared
  path loads one session.
- **Positive:** stable tie ordering and NaN-safe scoring make results reproducible.
- **Negative:** bi-encoder rerank is cosine retrieval re-scored with the same model that produced the
  vectors; it is not a cross-encoder and adds little over vector search order. Applications that need
  rerank quality must supply `RerankModelPath`.
- **Negative:** throughput is one model run per document with no batching; latency grows linearly with
  the document count.
- **Neutral:** the package grows one dependency, `System.Numerics.Tensors` (`10.0.10`).

### Is one adapter class the right owner?

At the provider boundary, yes. `IAiAdapterRegistry.Get(source.Provider)` maps one provider id to one
adapter, and the bi-encoder rerank and JEV paths need the same embedding session and tokenizer. Splitting
rerank into its own class would need a second provider id and source (for example `onnx-rerank`) and a
second election, which spreads complexity across routing instead of keeping it in one owner. Internally,
the shape is wrong: a class named `OnnxEmbeddingAdapter` now carries three sessions, three tokenizers,
and three scoring modes. The follow-up is an internal split into a bi-encoder and a cross-encoder scorer
behind the same provider adapter, not a second adapter.

### NativeAOT

The commit adds no reflection; `TensorPrimitives` is trim- and AOT-safe, and inputs are built with
`DenseTensor<long>` and `NamedOnnxValue`. ONNX Runtime remains a P/Invoke wrapper over a native
`onnxruntime` library that must be published beside the executable, together with the model and
vocabulary sidecars (see the NativeAOT guide). Nothing in this commit proves the rerank path under a
NativeAOT publish.

### Licensing and size

The reference model is the quantized `sentence-transformers/all-MiniLM-L6-v2` export (about 22 MB). Its
upstream model card publishes it under Apache-2.0. `assets/models/all-MiniLM-L6-v2/NOTICE.md` (added
2026-12-02, with a third-party section in the root `NOTICE`) records the model, its licence, the base model and
the file checksum. It also records a gap: which ONNX export the committed bytes were downloaded from was never
written down. The NuGet package ships no model.

## Known limits and follow-ups

1. **`RerankResponse.Model` misreports the scorer** (`OnnxEmbeddingAdapter.cs:202`, medium). It is
   `request.Model ?? ModelName`: in cross-encoder mode it names the embedding model, and a caller-supplied
   `RerankOptions.Model` is echoed back although the adapter cannot switch models. `AiReceipt` inherits the
   wrong model. Report the cross-encoder's name (a `RerankModelName` option) and reject or ignore-and-report
   an unknown requested model.
2. **NLI label order is assumed** (`OnnxEmbeddingAdapter.cs:445`, medium). For three or more logits the
   last index is treated as "entailment". That holds for `[contradiction, neutral, entailment]` heads and
   is wrong for heads ordered differently (for example `[contradiction, entailment, neutral]`), where the
   score becomes "neutral". Add an explicit positive-label index option or read the label map.
3. **Silent tokenizer fallback** (`OnnxAdapterContributor.cs:205-213`, `OnnxEmbeddingAdapter.cs:68-70`,
   medium-low). With no `RerankVocabPath` and no `vocab.txt` beside the rerank model, the embedding
   vocabulary is used. A cross-encoder with a different vocabulary then scores garbage without an error.
   Fail at startup instead, or log the fallback.
4. **No real batching** (`OnnxEmbeddingAdapter.cs:141-149`, `:215-233`, `:265-292`, low). The chunk size
   suggests batched inference that does not happen, and the query is re-tokenized for every document on the
   cross-encoder path. Batch `[n, seq]` tensors with padding, tokenize the query once.
5. **Blocking `async`** (low). `Rerank` performs all inference synchronously inside an `async` method; a
   large document list blocks the calling thread.
6. **Session options are not configurable** (`OnnxAdapterContributor.cs:113`, `:215`, low). Default
   `SessionOptions` means each of up to three sessions owns an intra-op thread pool sized to the machine,
   with no knob for thread counts, graph optimization, or another execution provider.
7. **`HasDedicatedRerankSession` is misnamed** (`OnnxEmbeddingAdapter.cs:80`, low). It is also true when
   rerank borrows the evaluator session. The boot log value (`cross-encoder`) is still correct.
8. **No startup election fact for Rerank** (`AiProvenancePublisher.cs:193-199`, low). AI-0048 records
   `ai.elected.chat`, `ai.elected.embed`, and `ai.elected.judge` only; the rerank winner is visible only
   through the ONNX boot line.
9. **Dogfood #33 is not resolved by this commit.** It asked for a small MNLI cross-encoder behind
   `Ai.Judge` for entailment. `Ai.Judge` uses `Evaluate`, which could already load a cross-encoder through
   `EvaluatorModelPath` before v2.3; this commit changes `Rerank`, not `Judge`, and ships no cross-encoder
   asset. Close #33 only with a shipped or documented WordPiece MNLI model and an `Ai.Judge` proof.
10. **Evidence gaps** (below). No test drives a real cross-encoder session, `RerankVocabPath`, the shared
    evaluator session, `Threshold`, cancellation, more than 32 documents, or `Ai.Rerank` through an
    `AddKoan()` host and election.

## Evidence

- `tests/Suites/AI/Unit/Koan.Tests.AI.Unit/Specs/OnnxRerankSpec.cs` builds the adapter directly through
  `OnnxAdapterContributor.CreateAdapter` on a bare `ServiceCollection` (no `AddKoan()` host, no routing).
  - `Rerank_BiEncoder_Ranks_Relevant_Document_First` runs the **real** quantized all-MiniLM-L6-v2 model
    from `assets/models` (the test skips only if that tracked asset is missing). It proves the adapter
    advertises `Rerank`, reports `bi-encoder` mode, ranks the on-topic document first among three, keeps
    scores non-increasing, and reports `Model == "all-MiniLM-L6-v2"`.
  - `Rerank_Respects_TopN_And_Empty_Documents` proves `TopN = 2` keeps the two cat documents and an empty
    document list returns an empty response, again on the real bi-encoder.
  - `Rerank_Calibrates_CrossEncoder_Logits_And_Rejects_Missing_RerankModelPath` proves only the static
    `CalibrateLogits` arithmetic on hand-written logits, the `RerankMaxTokens` default of 512, and that a
    missing `RerankModelPath` throws `FileNotFoundException` naming `Koan:Ai:Onnx:RerankModelPath`. **No
    cross-encoder model is executed anywhere in the suite.**
- Source: `src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs`, `OnnxOptions.cs`,
  `Initialization/OnnxAdapterContributor.cs`, `Initialization/OnnxAiModule.cs`; routing in
  `src/Koan.AI/Ai.cs` (`Rerank`, `RerankResult`, `Judge`) and
  `src/Koan.AI/Resolution/ProtocolAdapterResolver.cs`.

## Coalescence

- **Owners:** `Sylin.Koan.AI.Connector.Onnx` (`OnnxEmbeddingAdapter`, `OnnxOptions`,
  `OnnxAdapterContributor`, `OnnxAiModule`). `Sylin.Koan.AI` owns `Ai.Rerank`, `IRerankAdapter`, and
  protocol-verb election unchanged.
- **Docs:** `src/Connectors/AI/Onnx/README.md` and `TECHNICAL.md`, and the reranking section of
  [the AI reference](../reference/ai/index.md).
