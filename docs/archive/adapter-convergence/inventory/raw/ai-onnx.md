Adapter: onnx | Dir: src/Connectors/AI/Onnx | Total .cs lines: 904 (5 files, bin/obj excluded)
| Q | Code | Where | Note |
|---|---|---|---|
| A1 OnnxEmbeddingAdapter (503 lines) | OWN(503) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | internal sealed; base object; implements IEmbedAdapter, IEvaluatorAdapter, IRerankAdapter, IAiSourceInspector, IDisposable |
| A1 OnnxAdapterContributor (275 lines) | OWN(275) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:23 | internal sealed; base object; implements IAiProviderActivator |
| A2 repository type base | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | no repository; adapter base is object |
| A2 adapter type overrides | OWN(8) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:494 | only Dispose() overridden/implemented; no inherited base members overridden |
| A2 factory type | OWN(90) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:92 | static CreateAdapter builds session and tokenizer; base object |
| A3 IEmbedAdapter | SHARED(IEmbedAdapter) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | defined src/Koan.AI/Contracts/Adapters/IEmbedAdapter.cs:8 |
| A3 IEvaluatorAdapter | SHARED(IEvaluatorAdapter) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | defined src/Koan.AI/Contracts/Adapters/IEvaluatorAdapter.cs:18 |
| A3 IRerankAdapter | SHARED(IRerankAdapter) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | defined src/Koan.AI/Contracts/Adapters/IRerankAdapter.cs:9 |
| A3 IAiSourceInspector | SHARED(IAiSourceInspector) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | defined src/Koan.AI/Contracts/Adapters/IAiSourceInspector.cs:8 |
| A3 IAiProviderActivator | SHARED(IAiProviderActivator) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:23 | defined src/Koan.AI/Providers/IAiProviderActivator.cs:12 |
| A4 Capabilities set (Embed, Evaluate, Rerank) | SHARED(AiCapability) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:92 | set by AiCapability constants; no Describe call |
| A4 Unavailable descriptor capabilities | SHARED(AiCapability) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:37 | same three constants when ModelPath unset |
| A4 source capability keys ("Embedding", Evaluate, Rerank) | OWN(7) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:236 | AiCapabilityConfig with AutoDownload=false on all three |
| A4 Priority 60, Policy Fallback, Origin in-process | OWN(6) | src/Connectors/AI/Onnx/Infrastructure/Constants.cs:17 | constants in Source class |
| A4 Transport "in-process" | OWN(1) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:83 | string literal in descriptor |
| E1 container provisioning | N/A | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:49 | no container; model loaded at activation |
| E1 activation load trigger | OWN(20) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:25 | runs at startup via Activate; loads model and vocab, no alter or create |
| E2 index creation | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | no index concept |
| E3 existing-file validation | OWN(20) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:98 | File.Exists on model and vocab; throws FileNotFoundException; cross-encoder at 188, 198 |
| E4 readiness and health | ABSENT | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:260 | no probe; HealthState hard-coded Healthy in member definition |
| E5 caches or memos | ABSENT | src/Connectors/AI/Onnx/Initialization/OnnxAiModule.cs:22 | no cache; single adapter singleton via TryAddSingleton only |
| E6 connection or client lifetime | OWN(10) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:494 | InferenceSession created once, disposed in Dispose; no pooling or retry |
| F1 scoping (tenant, partition, source) | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:141 | no EntityContext or tenant reads; no scoping applied |
| F2 managed fields, transforms, classification | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:141 | none handled by adapter |
| F3 serialization | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:395 | numeric tensors only; no serializer |
| F4 failure mapping | OWN(20) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:98 | throws FileNotFoundException, InvalidOperationException; native ORT errors pass unmapped |
| F5 options binding and discovery | MIX | src/Connectors/AI/Onnx/Initialization/OnnxAiModule.cs:21 | SHARED(OptionsExtensions.AddKoanOptions); own: null ModelPath disables activation; no auto value |
| F6 logs and provenance | MIX | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:59 | SHARED(KoanLog.BootInfo); logs model name, dimension, resolved path; no credentials |
| F7 direct environment reads | ABSENT | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:272 | no IsDevelopment, IsProduction or env var reads; AppContext.BaseDirectory only for path resolution |
| I1 chat | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | not offered |
| I1 stream | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:141 | not offered; all calls return single Task |
| I1 embeddings | OWN(15) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:141 | Embed loops per input, EmbedOne runs session |
| I1 structured output | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | not offered |
| I1 tool calls | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | not offered |
| I1 vision or attachments | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | not offered |
| I1 image generation | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | not offered |
| I1 model listing | OWN(12) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:100 | returns one descriptor for configured model |
| I1 evaluate (JEV or cross-encoder) | OWN(38) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:158 | cross-encoder if evaluator session, else cosine on bi-encoder |
| I1 rerank | OWN(66) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:197 | cross-encoder per document, else chunked embed plus cosine |
| I2 request building | OWN(25) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:388 | maps input names to ids, mask, token-type tensors; no messages or system prompt |
| I3 finish reasons | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:150 | no generation |
| I3 token usage | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:150 | response carries Vectors, Model, Dimension only |
| I4 streaming | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:141 | not offered |
| I5 structured output | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:301 | no generation; tokenizer truncates input silently to MaxTokens |
| I6 tool calls | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | no LLM loop |
| I7 failure classification | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:310 | session.Run exceptions propagate unclassified; no response body exists |
| I8 HTTP client or process | OWN(10) | src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:113 | InferenceSession created in CreateAdapter and cross-encoder loader; no timeout, no retry |
| I9 credentials | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | no credentials |
| I10 models: default | OWN(1) | src/Connectors/AI/Onnx/OnnxOptions.cs:20 | default all-MiniLM-L6-v2 |
| I10 models: catalog and capability | OWN(12) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:92 | single model; static capability set; family hard-coded "sentence-transformers" at line 106 |
| I10 dimension source | OWN(3) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:74 | from output metadata when static; else options.Dimension (384) |
| I11 concurrency gate | OWN(5) | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:299 | lock covers tokenizer only; session.Run unlocked; rerank chunk size 32 |
| I11 process launch | N/A | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:18 | in-process, no process |
| I12 AiReceipt fields | ABSENT | src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:150 | no AiReceipt reference in adapter |

G1 (store-specific spelling, one bullet each):
- Tensor input names "attention_mask" and "token_type_ids" matched by name, default to input_ids: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:402-407
- Output tensor indexing for pooled vs token-level output, 2-D and 3-D: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:459-483
- Cross-encoder pair packing with token_type_ids set to 1 for the second segment: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:340-364
- Logit handling: 1-logit sigmoid, 2-logit index 1, 3-logit NLI last index: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:414-447
- WordPiece vocabulary file name "vocab.txt" beside the model: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:105
- BertTokenizer load via LoadVocabularyAsync with lowercase flag: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:218-225
- InferenceSession construction and Run with NamedOnnxValue tensors: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:113
- DenseTensor shape [1, seqLen] for each input: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:395-397
- TensorPrimitives.CosineSimilarity from System.Numerics.Tensors: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:454

G2 (generic logic, one bullet each):
- Chunked embedding of query plus documents, 32 per call, about 28 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:265-292
- Rerank scoring, threshold filter, order by score then index, TopN take, about 60 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:197-263
- Cross-encoder token budget split between two texts, about 50 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:317-386
- Numerically stable softmax with NaN guards, about 30 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:414-447
- Mean pooling under attention mask, about 20 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:459-483
- L2 normalisation, about 8 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:485-492
- Cosine similarity with length clamp and finite guard, about 8 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:449-456
- Rerank session selection with fallback to evaluator session and tokenizer, about 20 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:114-157
- Same-path dedupe of evaluator and rerank sessions, about 8 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:140-147
- Activation gate on ModelPath with unavailable descriptor, about 25 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:31-47
- Model and vocab existence checks with config-key messages, about 25 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:98-109
- Relative path resolution against AppContext.BaseDirectory, about 2 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:271-272
- Inspect availability by provider and endpoint equality, about 25 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:113-139
- Dispose ordering that avoids double-dispose of shared rerank session, about 9 lines: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:494-502
- Catch-and-dispose of partially created sessions, about 12 lines: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:159-168

G3 (surprises):
- Embed and Rerank echo request.Model but always run the configured session: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:153
- Evaluate ignores request.Model for session selection: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:179
- Rerank falls back to the evaluator session when no rerank model is set: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:66
- Adapter Id and Type constants mirror Ollama shape; comment says provider-level: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:82-85
- Unused IHostEnvironment parameter in Report: src/Connectors/AI/Onnx/Initialization/OnnxAiModule.cs:28
- Capability "Embedding" key is a string literal, not AiCapability constant: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:239
- Hard-coded HealthState Healthy regardless of session state: src/Connectors/AI/Onnx/Initialization/OnnxAdapterContributor.cs:260
- Zero-count mean pooling forced to 1: src/Connectors/AI/Onnx/OnnxEmbeddingAdapter.cs:480
- No TODO, HACK, dead flags or env reads found in the directory (grep).

UNSURE rows: 0
