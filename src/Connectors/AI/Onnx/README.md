# Sylin.Koan.AI.Connector.Onnx

In-process ONNX embeddings, System-1 Joint-Embedding Verification (`Evaluate`), and document
reranking (`Rerank`) for Koan AI. It is side-loadable and air-gap friendly: Koan downloads nothing
at runtime.

The generated [product surface](../../../../docs/reference/product-surface.md) owns support
disposition; this page owns ONNX setup and limits.

## Install

```powershell
dotnet add package Sylin.Koan.AI.Connector.Onnx
```

## Get the model artifacts

The package ships no model - that is what makes it air-gap friendly. Two BERT-compatible files
are required: the ONNX graph and its wordpiece vocabulary. The reference set (all-MiniLM-L6-v2,
quantized, 384 dimensions) is served from the Koan repository and downloads once into your
project:

```powershell
# from your project root
New-Item -ItemType Directory -Force models/all-MiniLM-L6-v2 | Out-Null
Invoke-WebRequest https://raw.githubusercontent.com/sylin-org/koan-framework/main/assets/models/all-MiniLM-L6-v2/model_quantized.onnx -OutFile models/all-MiniLM-L6-v2/model_quantized.onnx
Invoke-WebRequest https://raw.githubusercontent.com/sylin-org/koan-framework/main/assets/models/all-MiniLM-L6-v2/vocab.txt -OutFile models/all-MiniLM-L6-v2/vocab.txt
```

For air-gapped machines, fetch the two files on a connected machine and copy the folder across.
Relative artifact paths resolve against the build output, so let the SDK carry them:

```xml
<Content Include="models\**" CopyToOutputDirectory="PreserveNewest" />
```

## Smallest meaningful use

Reference, artifacts, plus configuration is the complete setup (the package distributes no model
files - see [Get the model artifacts](#get-the-model-artifacts)). Out of the box, `Ai.Rerank(...)`
runs locally on CPU at \$0 cost using the loaded bi-encoder embedding session and SIMD cosine
similarity (`TensorPrimitives.CosineSimilarity`). Optionally supply `RerankModelPath` (and
`RerankVocabPath` / `RerankMaxTokens`, default `512`) for a dedicated MS-MARCO / NLI cross-encoder,
or `EvaluatorModelPath` / `EvaluatorVocabPath` for `Ai.Judge` and `Ai.Rerank`:

```json
{
  "Koan": {
    "Providers": {
      "Ai.Embed": "onnx",
      "Ai.Judge": "onnx",
      "Ai.Rerank": "onnx"
    },
    "Ai": {
      "Onnx": {
        "ModelPath": "models/all-MiniLM-L6-v2/model_quantized.onnx",
        "VocabPath": "models/all-MiniLM-L6-v2/vocab.txt",
        "ModelName": "all-MiniLM-L6-v2",
        "EvaluatorModelPath": null,
        "EvaluatorVocabPath": null,
        "RerankModelPath": null,
        "RerankVocabPath": null,
        "RerankMaxTokens": 512
      }
    }
  }
}
```

```csharp
using Koan.AI;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Options;

float[] vector = await Ai.Embed("A clean, business-readable application.");
JudgeVerdict verdict = await summary.Verify(against: sourceDocument);
RankedDocument[] ranked = await Ai.Rerank(
    "domestic feline pets",
    ["Quarterly tax filing", "Cats and kittens as indoor pets", "Bread fermentation"],
    new RerankOptions { TopN = 2 });
```

When `ModelPath` is absent, the referenced provider remains inactive and startup reports why. Once a
path is configured, it is explicit intent: a missing model or vocabulary fails startup with the
corrective path instead of silently removing embeddings.

The provider publishes one in-process `onnx` source (`Priority = 60`, higher than cloud connectors)
with `Embed`, `Evaluate`, and `Rerank` capabilities, reporting its model dimension directly so
`[Embed]` Entities derive their vector space width without manual wiring. When `Ai.Judge` or
`.Verify(against:)` receives an `Uncertain` System-1 verdict, it automatically escalates to an
active Chat adapter (System-2) unless `escalateUncertain: false`.

`Ai.Rerank` scores with `RerankModelPath` when set, else with `EvaluatorModelPath`, else with the
embedding model; the startup line reports `rerankMode`. Bi-encoder reranking reuses the model that
produced your vectors, so expect order close to vector search; a WordPiece cross-encoder (for
example an MS-MARCO MiniLM export) is what changes relevance. `RerankModelPath` does not affect
`Ai.Judge`, which uses `Evaluate` and therefore `EvaluatorModelPath`. Each document is one CPU model
run, so latency grows with the document count.

The ONNX sessions are DI-owned singletons and disposed with the host. Runtime health is inspected by
the loaded adapter: `inproc://onnx` is an identity for routing and diagnostics, not an HTTP
endpoint, so no network probe is made.

## Boundaries

The model must be BERT-compatible with the tokenizer and tensor shapes implemented by this adapter.
That includes cross-encoders: place the cross-encoder's own `vocab.txt` beside it or set
`RerankVocabPath`, otherwise the embedding vocabulary is used. The repository ships only the
all-MiniLM-L6-v2 bi-encoder; no cross-encoder model is provided.
Koan does not download, convert, quantize, update, or judge the semantic quality of the model.
Missing or incompatible artifacts fail explicitly.

See [TECHNICAL.md](./TECHNICAL.md) for model assumptions and pooling behavior.
