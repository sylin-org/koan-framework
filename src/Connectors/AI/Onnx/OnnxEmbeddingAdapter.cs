using FastBertTokenizer;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Contracts.Sources;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Koan.AI.Connector.Onnx;

/// <summary>
/// In-process AI adapter over ONNX Runtime. Tokenizes with a WordPiece <see cref="BertTokenizer"/>,
/// runs a local sentence-embedding model (with optional dedicated cross-encoder session), and provides
/// embeddings (<see cref="IEmbedAdapter"/>), System-1 Joint-Embedding Verification (<see cref="IEvaluatorAdapter"/>),
/// and document reranking (<see cref="IRerankAdapter"/>) — entirely in one process with zero network hops.
/// </summary>
internal sealed class OnnxEmbeddingAdapter : IEmbedAdapter, IEvaluatorAdapter, IRerankAdapter, IAiSourceInspector, IDisposable
{
    private readonly OnnxOptions _options;
    private readonly InferenceSession _session;
    private readonly BertTokenizer _tokenizer;
    private readonly string[] _inputNames;
    private readonly InferenceSession? _evaluatorSession;
    private readonly BertTokenizer? _evaluatorTokenizer;
    private readonly string[] _evaluatorInputNames;
    private readonly Lock _tokenizerLock = new();

    public OnnxEmbeddingAdapter(OnnxOptions options, InferenceSession session, BertTokenizer tokenizer)
        : this(options, session, tokenizer, evaluatorSession: null, evaluatorTokenizer: null)
    {
    }

    public OnnxEmbeddingAdapter(
        OnnxOptions options,
        InferenceSession session,
        BertTokenizer tokenizer,
        InferenceSession? evaluatorSession,
        BertTokenizer? evaluatorTokenizer)
    {
        _options = options;
        _session = session;
        _tokenizer = tokenizer;
        _inputNames = session.InputMetadata.Keys.ToArray();
        _evaluatorSession = evaluatorSession;
        _evaluatorTokenizer = evaluatorTokenizer ?? (evaluatorSession is not null ? tokenizer : null);
        _evaluatorInputNames = evaluatorSession?.InputMetadata.Keys.ToArray() ?? [];

        // Hidden size from the model's output metadata when static; otherwise the configured fallback.
        var outDims = session.OutputMetadata.Values.First().Dimensions;
        var hidden = outDims.Length > 0 ? outDims[^1] : -1;
        Dimension = hidden > 0 ? hidden : options.Dimension;
    }

    public int Dimension { get; }

    // Provider-level identity, mirroring the Ollama adapter (Id == Type == "ollama"): the adapter is the
    // in-process ONNX *provider*, and the embedded model is its default — a usage-time concern surfaced via
    // the source's capabilities, not baked into the adapter's identity.
    public string Id => Infrastructure.Constants.Adapter.Type;
    public string Name => $"{Infrastructure.Constants.Adapter.DisplayName} ({_options.ModelName})";
    public string Type => Infrastructure.Constants.Adapter.Type;

    /// <summary>The default (and, for the in-process tier, only) model this provider serves.</summary>
    public string DefaultModel => _options.ModelName;

    public IReadOnlySet<string> Capabilities { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            AiCapability.Embed,
            AiCapability.Evaluate,
            AiCapability.Rerank,
        };

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<AiModelDescriptor>>(new[]
        {
            new AiModelDescriptor
            {
                Name = _options.ModelName,
                Family = "sentence-transformers",
                EmbeddingDim = Dimension,
                AdapterId = Id,
                AdapterType = Type,
            }
        });

    public Task<AiSourceInspection> InspectAsync(AiSourceCandidate candidate, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ct.ThrowIfCancellationRequested();
        var targetsThisProvider = string.Equals(candidate.Provider, Type, StringComparison.OrdinalIgnoreCase);
        var targetsThisRuntime = string.Equals(
            candidate.Endpoint.TrimEnd('/'),
            Infrastructure.Constants.Source.ConnectionString,
            StringComparison.OrdinalIgnoreCase);
        var available = targetsThisProvider && targetsThisRuntime;

        return Task.FromResult(new AiSourceInspection
        {
            Provider = Type,
            Endpoint = candidate.Endpoint,
            Available = available,
            Models = available ? [_options.ModelName] : [],
            ModelsAvailable = available,
            ResidentModels = available ? [_options.ModelName] : [],
            ResidentModelsAvailable = available,
            Capabilities = new HashSet<string>(Capabilities, StringComparer.OrdinalIgnoreCase),
            Detail = available
                ? "The in-process ONNX session is loaded and requires no network endpoint."
                : $"The ONNX provider owns only '{Infrastructure.Constants.Source.ConnectionString}'; " +
                  $"'{candidate.Provider}' at '{candidate.Endpoint}' is not this runtime."
        });
    }

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var vectors = new List<float[]>(request.Input.Count);
        foreach (var text in request.Input)
        {
            ct.ThrowIfCancellationRequested();
            vectors.Add(EmbedOne(text ?? string.Empty));
        }
        return Task.FromResult(new AiEmbeddingsResponse
        {
            Vectors = vectors,
            Model = request.Model ?? _options.ModelName,
            Dimension = Dimension,
        });
    }

    public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var reference = request.Reference ?? request.Instruction ?? string.Empty;
        var candidate = request.Candidate ?? string.Empty;

        if (_evaluatorSession is not null)
        {
            var crossScore = ScoreCrossEncoder(reference, candidate);
            return Task.FromResult(new EvaluateResponse
            {
                Score = crossScore,
                Reason = "ONNX cross-encoder System-1 evaluation.",
                Model = request.Model ?? _options.ModelName,
            });
        }

        // System-1 Joint-Embedding Verification (JEV) over the already-loaded bi-encoder session.
        var vecA = EmbedOne(reference);
        var vecB = EmbedOne(candidate);
        var cos = CosineSimilarity(vecA, vecB);
        var score = Math.Clamp(cos, 0.0, 1.0);

        return Task.FromResult(new EvaluateResponse
        {
            Score = score,
            Reason = $"ONNX JEV cosine similarity ({cos:F4}).",
            Model = request.Model ?? _options.ModelName,
        });
    }

    public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();

        var model = request.Model ?? _options.ModelName;
        if (request.Documents.Count == 0)
        {
            return Task.FromResult(new RerankResponse
            {
                Documents = [],
                Model = model,
            });
        }

        var query = request.Query ?? string.Empty;
        var scored = new List<RankedDocument>(request.Documents.Count);

        if (_evaluatorSession is not null)
        {
            for (var i = 0; i < request.Documents.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var doc = request.Documents[i] ?? string.Empty;
                var score = ScoreCrossEncoder(query, doc);
                if (request.Threshold is null || score >= request.Threshold.Value)
                {
                    scored.Add(new RankedDocument { Index = i, Document = doc, Score = score });
                }
            }
        }
        else
        {
            var queryVec = EmbedOne(query);
            for (var i = 0; i < request.Documents.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var doc = request.Documents[i] ?? string.Empty;
                var docVec = EmbedOne(doc);
                var score = Math.Clamp(CosineSimilarity(queryVec, docVec), 0.0, 1.0);
                if (request.Threshold is null || score >= request.Threshold.Value)
                {
                    scored.Add(new RankedDocument { Index = i, Document = doc, Score = score });
                }
            }
        }

        IEnumerable<RankedDocument> ordered = scored.OrderByDescending(static d => d.Score);
        if (request.TopN is { } topN)
        {
            ordered = ordered.Take(Math.Max(0, topN));
        }

        return Task.FromResult(new RerankResponse
        {
            Documents = ordered.ToArray(),
            Model = model,
        });
    }

    private float[] EmbedOne(string text)
    {
        long[] ids;
        long[] mask;
        long[] types;
        lock (_tokenizerLock)
        {
            var (inputIds, attentionMask, tokenTypeIds) = _tokenizer.Encode(text, _options.MaxTokens);
            ids = inputIds.ToArray();
            mask = attentionMask.ToArray();
            types = tokenTypeIds.ToArray();
        }

        var seqLen = ids.Length;
        var inputs = BuildInputs(_inputNames, ids, mask, types, seqLen);

        using var results = _session.Run(inputs);
        var output = results[0].AsTensor<float>();
        var pooled = MeanPool(output, mask, seqLen);
        if (_options.NormalizeEmbeddings) L2Normalize(pooled);
        return pooled;
    }

    private double ScoreCrossEncoder(string textA, string textB)
    {
        var session = _evaluatorSession ?? throw new InvalidOperationException("Cross-encoder session is not loaded.");
        var tokenizer = _evaluatorTokenizer ?? _tokenizer;

        long[] ids;
        long[] mask;
        long[] types;
        lock (_tokenizerLock)
        {
            if (string.IsNullOrEmpty(textA))
            {
                var (rawIds, rawMask, rawTypes) = tokenizer.Encode(textB, _options.MaxTokens);
                ids = rawIds.ToArray();
                mask = rawMask.ToArray();
                types = rawTypes.ToArray();
            }
            else
            {
                var halfBudget = Math.Max(4, _options.MaxTokens / 2);
                var (rawIdsA, _, _) = tokenizer.Encode(textA, halfBudget);
                var idsA = rawIdsA.ToArray();

                var remainingBudget = Math.Max(4, _options.MaxTokens - idsA.Length + 1);
                var (rawIdsB, _, _) = tokenizer.Encode(textB, remainingBudget);
                var idsB = rawIdsB.ToArray();

                var bTailCount = idsB.Length > 1 ? idsB.Length - 1 : 0;
                var totalLen = idsA.Length + bTailCount;
                ids = new long[totalLen];
                mask = new long[totalLen];
                types = new long[totalLen];

                Array.Copy(idsA, 0, ids, 0, idsA.Length);
                if (bTailCount > 0)
                {
                    Array.Copy(idsB, 1, ids, idsA.Length, bTailCount);
                }

                Array.Fill(mask, 1L);
                for (var i = idsA.Length; i < totalLen; i++)
                {
                    types[i] = 1L;
                }
            }
        }

        var inputs = BuildInputs(_evaluatorInputNames, ids, mask, types, ids.Length);
        using var results = session.Run(inputs);
        var output = results[0].AsTensor<float>();

        var numClasses = output.Dimensions.Length >= 2 ? output.Dimensions[^1] : (int)output.Length;
        if (numClasses <= 0) return 0.0;

        var logits = new float[numClasses];
        if (output.Dimensions.Length == 1)
        {
            for (var i = 0; i < numClasses; i++) logits[i] = output[i];
        }
        else
        {
            for (var i = 0; i < numClasses; i++) logits[i] = output[0, i];
        }

        return CalibrateLogits(logits);
    }

    private static List<NamedOnnxValue> BuildInputs(
        string[] inputNames,
        long[] ids,
        long[] mask,
        long[] types,
        int seqLen)
    {
        var idsTensor = new DenseTensor<long>(ids, new[] { 1, seqLen });
        var maskTensor = new DenseTensor<long>(mask, new[] { 1, seqLen });
        var typeTensor = new DenseTensor<long>(types, new[] { 1, seqLen });

        var inputs = new List<NamedOnnxValue>(inputNames.Length);
        foreach (var name in inputNames)
        {
            var tensor = name.ToLowerInvariant() switch
            {
                "attention_mask" => maskTensor,
                "token_type_ids" => typeTensor,
                _ => idsTensor,
            };
            inputs.Add(NamedOnnxValue.CreateFromTensor(name, tensor));
        }

        return inputs;
    }

    internal static double CalibrateLogits(ReadOnlySpan<float> logits)
    {
        if (logits.Length == 0) return 0.0;
        if (logits.Length == 1)
        {
            // Sigmoid calibration for 1-logit cross-encoder outputs (e.g., ms-marco-MiniLM).
            return 1.0 / (1.0 + Math.Exp(-logits[0]));
        }

        // Numerically stable softmax across classes; return positive/entailment probability.
        var max = logits[0];
        for (var i = 1; i < logits.Length; i++)
        {
            if (logits[i] > max) max = logits[i];
        }

        double sum = 0;
        Span<double> exps = logits.Length <= 16 ? stackalloc double[logits.Length] : new double[logits.Length];
        for (var i = 0; i < logits.Length; i++)
        {
            var e = Math.Exp(logits[i] - max);
            exps[i] = e;
            sum += e;
        }

        if (sum <= 0) return 0.0;

        // For 2-logit binary classifiers [neg, pos] -> index 1; for 3-logit NLI [contradiction, neutral, entailment] -> last index.
        var targetIdx = logits.Length == 2 ? 1 : logits.Length - 1;
        return Math.Clamp(exps[targetIdx] / sum, 0.0, 1.0);
    }

    internal static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var len = Math.Min(a.Length, b.Length);
        if (len == 0) return 0.0;

        double dot = 0;
        double normA = 0;
        double normB = 0;
        for (var i = 0; i < len; i++)
        {
            double va = a[i];
            double vb = b[i];
            dot += va * vb;
            normA += va * va;
            normB += vb * vb;
        }

        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom <= 0 ? 0.0 : dot / denom;
    }

    /// <summary>Mean-pool token embeddings under the attention mask, or return a pre-pooled 2-D output as-is.</summary>
    private static float[] MeanPool(Tensor<float> output, ReadOnlySpan<long> mask, int seqLen)
    {
        // Pre-pooled output: [batch, hidden].
        if (output.Dimensions.Length == 2)
        {
            var hidden2 = output.Dimensions[1];
            var vec = new float[hidden2];
            for (var h = 0; h < hidden2; h++) vec[h] = output[0, h];
            return vec;
        }

        // Token embeddings: [batch, seq, hidden] — average the non-masked positions.
        var hidden = output.Dimensions[^1];
        var sum = new float[hidden];
        long count = 0;
        for (var t = 0; t < seqLen; t++)
        {
            if (t < mask.Length && mask[t] == 0) continue;
            count++;
            for (var h = 0; h < hidden; h++) sum[h] += output[0, t, h];
        }
        if (count == 0) count = 1;
        for (var h = 0; h < hidden; h++) sum[h] /= count;
        return sum;
    }

    private static void L2Normalize(float[] vector)
    {
        double norm = 0;
        foreach (var v in vector) norm += (double)v * v;
        norm = Math.Sqrt(norm);
        if (norm <= 0) return;
        for (var i = 0; i < vector.Length; i++) vector[i] = (float)(vector[i] / norm);
    }

    public void Dispose()
    {
        _session.Dispose();
        _evaluatorSession?.Dispose();
    }
}
