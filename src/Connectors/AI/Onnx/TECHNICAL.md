# Sylin.Koan.AI.Connector.Onnx — technical contract

## Responsibility

This package owns WordPiece tokenization, ONNX Runtime inference, attention-mask mean pooling, optional L2
normalization, System-1 Joint-Embedding Verification (`Evaluate`), and document reranking (`Rerank`) for an in-process
embedding or cross-encoder model. It contributes provider id `onnx` at `Priority = 60` to the compiled AI provider plan.

## Activation

- Options bind from `Koan:Ai:Onnx`.
- The node stays inactive until `ModelPath` is configured.
- During reach the node opens the embedding model, vocabulary and all configured cross-encoders. A missing or unreadable asset leaves a corrective node status.
- `VocabPath` defaults to `vocab.txt` beside the model and must exist.
- Optional `EvaluatorModelPath` (and `EvaluatorVocabPath`) loads a dedicated cross-encoder / sequence-classifier
  session for `Evaluate` (and `Rerank` fallback). Optional `RerankModelPath` (with `RerankVocabPath` and
  `RerankMaxTokens`, default `512`) loads a dedicated cross-encoder session for `Rerank`. When omitted, `Evaluate`
  and `Rerank` use System-1 JEV / SIMD cosine similarity (`TensorPrimitives.CosineSimilarity`) over the loaded
  bi-encoder embedding session.
- The DI container owns and disposes the adapter and its `InferenceSession` instances.
- The `onnx` source (`Priority = 60`) uses the configured model path as its route and serves `Embedding`,
  `Evaluate`, and `Rerank` in process.

Relative paths resolve from `AppContext.BaseDirectory`. The catalog lists the source's configured `ModelName` and
the loaded embedding width. `Dimension` supplies the width when output metadata is dynamic. Explicit calls can
name `ModelName` or select a different source. `MaxTokens`, `LowercaseInput`, and `NormalizeEmbeddings` control
preprocessing and output. Embedding usage counts the tokens submitted to ONNX, including special tokens.

## Rerank

The rerank scorer is fixed when the adapter is built ([AI-0049](../../../../docs/decisions/AI-0049-in-process-cpu-rerank-in-the-onnx-connector.md)):
`RerankModelPath` first (reusing the evaluator session when it is the same file and vocabulary), else
`EvaluatorModelPath`, else bi-encoder cosine over `ModelPath`.

- Bi-encoder: query and documents are embedded with `Embed` (each text truncated at `MaxTokens`), then scored with
  `TensorPrimitives.CosineSimilarity` clamped to `[0, 1]`.
- Cross-encoder: one session run per document. The query takes at most half of `RerankMaxTokens`, the document the
  rest, encoded as `[CLS] query [SEP] document [SEP]` with `token_type_ids` 0 then 1. One logit is a sigmoid, two
  logits a softmax of index 1, three or more a softmax of the last index (assumed entailment).
- `Threshold` filters before `TopN`; ties keep input order; NaN scores are `0`.
- Inference is CPU-only with default `SessionOptions`, batch size 1, and runs synchronously on the caller's thread.
  Tokenization is serialized by one lock; `InferenceSession.Run` is called concurrently.
- `RerankResponse.Model` carries the fixed source's configured `ModelName`, including cross-encoder results.
- Without `RerankVocabPath` and without `vocab.txt` beside the rerank model, the primary `VocabPath` tokenizer is used.
  Supply the cross-encoder's own vocabulary.

## Boundaries

The connector expects a BERT-compatible sentence-embedding model and WordPiece vocabulary with the input/output
shapes implemented by the adapter. Cross-encoders are held to the same rule: RoBERTa or DeBERTa models with BPE or
SentencePiece vocabularies are not supported, and NLI heads whose entailment label is not the last logit score the
wrong class. It does not download, convert, quantize, update, or validate the semantic quality
of a model. A structurally incompatible model fails during startup or inference rather than being silently adapted.
