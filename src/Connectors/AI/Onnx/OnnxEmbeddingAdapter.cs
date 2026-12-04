using System.Numerics.Tensors;
using FastBertTokenizer;
using Koan.AI.Contracts;
using Koan.AI.Contracts.Adapters;
using Koan.AI.Contracts.Models;
using Koan.AI.Resilience;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace Koan.AI.Connector.Onnx;

/// <summary>
/// In-process AI adapter over ONNX Runtime. Tokenizes with a WordPiece <see cref="BertTokenizer"/>,
/// runs a local sentence-embedding model (with optional dedicated cross-encoder sessions), and provides
/// embeddings (<see cref="IEmbed"/>), System-1 Joint-Embedding Verification (<see cref="IEvaluate"/>),
/// and document reranking (<see cref="IRerank"/>) — entirely in one process with zero network hops.
/// </summary>
internal sealed partial class OnnxEmbeddingAdapter : IEmbed, IEvaluate, IRerank, IAiModelCatalog, IAdapterProbe, IDisposable
{
    private const int RerankEmbedChunkSize = 32;

    private readonly OnnxOptions _options;
    private readonly Lock _loading = new();
    private Models? _models;
    private bool _disposed;
    private InferenceSession _session => Loaded.Session;
    private BertTokenizer _tokenizer => Loaded.Tokenizer;
    private string[] _inputNames => Loaded.InputNames;
    private InferenceSession? _evaluatorSession => Loaded.EvaluatorSession;
    private BertTokenizer? _evaluatorTokenizer => Loaded.EvaluatorTokenizer;
    private string[] _evaluatorInputNames => Loaded.EvaluatorInputNames;
    private InferenceSession? _rerankSession => Loaded.RerankSession;
    private BertTokenizer? _rerankTokenizer => Loaded.RerankTokenizer;
    private string[] _rerankInputNames => Loaded.RerankInputNames;
    private readonly Lock _tokenizerLock = new();

    /// <summary>
    /// Declares the configured model and paths. The reach probe loads its sessions and tokenizers.
    /// </summary>
    public OnnxEmbeddingAdapter(OnnxOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        var model = options.ModelName?.Trim() ?? "";
        Ai = new()
        {
            Transport = AiTransport.Local,
            Priority = Infrastructure.Constants.Source.Priority,
            Routes = string.IsNullOrWhiteSpace(options.ModelPath) ? [] : [options.ModelPath],
            RouteSetting = $"{OnnxOptions.Section}:{nameof(OnnxOptions.ModelPath)}",
            Misconfigured = model.Length == 0
                ? ("The ONNX source has no model name.", $"Set {OnnxOptions.Section}:{nameof(OnnxOptions.ModelName)}.")
                : null,
            DefaultLimits = new() { Dimension = options.Dimension },
            DefaultModels = new Dictionary<AiVerb, string>
            {
                [AiVerb.Embed] = model,
                [AiVerb.Evaluate] = model,
                [AiVerb.Rerank] = model
            }
        };
    }

    public OnnxEmbeddingAdapter(OnnxOptions options, InferenceSession session, BertTokenizer tokenizer)
        : this(options, session, tokenizer, evaluatorSession: null, evaluatorTokenizer: null, rerankSession: null, rerankTokenizer: null)
    {
    }

    public OnnxEmbeddingAdapter(
        OnnxOptions options,
        InferenceSession session,
        BertTokenizer tokenizer,
        InferenceSession? evaluatorSession,
        BertTokenizer? evaluatorTokenizer,
        InferenceSession? rerankSession,
        BertTokenizer? rerankTokenizer)
        : this(options)
    {
        _models = Models.Of(options, session, tokenizer, evaluatorSession, evaluatorTokenizer, rerankSession, rerankTokenizer);
    }

    private Models Loaded => Load(CancellationToken.None);

    private Models Load(CancellationToken ct)
    {
        lock (_loading)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ct.ThrowIfCancellationRequested();
            if (_models is { } loaded) return loaded;

            var models = Models.Load(_options, ct);
            if (ct.IsCancellationRequested)
            {
                models.Dispose();
                ct.ThrowIfCancellationRequested();
            }
            return _models = models;
        }
    }

    internal bool UsesCrossEncoderForRerank => _rerankSession is not null;

    // Provider-level identity, mirroring the Ollama adapter (Id == Type == "ollama"): the adapter is the
    // in-process ONNX *provider*, and the embedded model is its default — a usage-time concern surfaced via
    // the source's capabilities, not baked into the adapter's identity.
    public string Id => Infrastructure.Constants.Adapter.Type;
    public string Name => $"{Infrastructure.Constants.Adapter.DisplayName} ({ModelName})";
    public string Type => Infrastructure.Constants.Adapter.Type;

    private string ModelName => Ai.DefaultModels[AiVerb.Embed];
    public AiProfile Ai { get; }

    /// <inheritdoc />
    public async ValueTask<ProbeResult> Probe(string route, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Ai.Routes is not [var configured] || !SameFile(configured, route))
                return ProbeResult.Failed(AdapterReason.Misconfigured, "The route is outside the ONNX source's configuration.",
                    $"Set {Ai.RouteSetting} to the local model file.");

            // Opening a native session is synchronous. Yield so core can enforce its readiness deadline.
            await Task.Run(() => Load(ct), ct).ConfigureAwait(false);
            return ProbeResult.Reached("The ONNX models and WordPiece vocabularies loaded.");
        }
        catch (OperationCanceledException)
        {
            return ProbeResult.Failed(AdapterReason.Unreachable, "The ONNX model probe was cancelled.",
                $"Check {Ai.RouteSetting} and retry.");
        }
        catch (AssetFailure error)
        {
            return ProbeResult.Failed(error.Reason, error.Message, error.Correction);
        }
        catch (Exception error)
        {
            return ProbeResult.From(error, $"Check {Ai.RouteSetting}.");
        }
    }

    public Task<IReadOnlyList<AiModelDescriptor>> ListModels(CancellationToken ct = default)
    {
        var models = Guarded(() => Load(ct));
        return Task.FromResult<IReadOnlyList<AiModelDescriptor>>(
        [
            new AiModelDescriptor
            {
                Name = ModelName,
                AdapterId = Id,
                AdapterType = Type,
                Limits = Ai.DefaultLimits with { Dimension = models.Dimension }
            }
        ]);
    }

    public Task<AiEmbeddingsResponse> Embed(AiEmbeddingsRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(Guarded(() =>
        {
            var models = Load(ct);
            var vectors = new List<float[]>(request.Input.Count);
            var tokens = 0;
            foreach (var text in request.Input)
            {
                ct.ThrowIfCancellationRequested();
                vectors.Add(EmbedOne(text ?? string.Empty, out var count));
                tokens += count;
            }
            return new AiEmbeddingsResponse
            {
                Vectors = vectors,
                Model = ModelName,
                Dimension = models.Dimension,
                TokensIn = tokens
            };
        }));
    }

    public Task<EvaluateResponse> Evaluate(EvaluateRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.FromResult(Guarded(() =>
        {
            ct.ThrowIfCancellationRequested();
            var models = Load(ct);

            var reference = request.Reference ?? request.Instruction ?? string.Empty;
            var candidate = request.Candidate ?? string.Empty;

            if (models.EvaluatorSession is not null)
            {
                var crossScore = ScoreCrossEncoder(
                    reference,
                    candidate,
                    models.EvaluatorSession,
                    models.EvaluatorTokenizer ?? models.Tokenizer,
                    models.EvaluatorInputNames,
                    _options.MaxTokens);
                return new EvaluateResponse
                {
                    Score = crossScore,
                    Reason = "ONNX cross-encoder System-1 evaluation.",
                    Model = ModelName,
                };
            }

            // System-1 Joint-Embedding Verification (JEV) over the already-loaded bi-encoder session.
            var vecA = EmbedOne(reference, out _);
            var vecB = EmbedOne(candidate, out _);
            var cos = CosineSimilarity(vecA, vecB);
            var score = Math.Clamp(cos, 0.0, 1.0);

            return new EvaluateResponse
            {
                Score = score,
                Reason = $"ONNX JEV cosine similarity ({cos:F4}).",
                Model = ModelName,
            };
        }));
    }

    public Task<RerankResponse> Rerank(RerankRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return GuardedAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();

            if (request.Documents.Count == 0)
            {
                return new RerankResponse
                {
                    Documents = [],
                    Model = ModelName,
                };
            }

            var models = Load(ct);
            var query = request.Query ?? string.Empty;
            var scored = new List<RankedDocument>(request.Documents.Count);

            if (models.RerankSession is not null)
            {
                var rerankTokenizer = models.RerankTokenizer ?? models.Tokenizer;
                for (var i = 0; i < request.Documents.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var doc = request.Documents[i] ?? string.Empty;
                    var score = ScoreCrossEncoder(
                        query,
                        doc,
                        models.RerankSession,
                        rerankTokenizer,
                        models.RerankInputNames,
                        _options.RerankMaxTokens);
                    if (request.Threshold is null || score >= request.Threshold.Value)
                    {
                        scored.Add(new RankedDocument { Index = i, Document = doc, Score = score });
                    }
                }
            }
            else
            {
                var vectors = await EmbedChunked(query, request.Documents, ct).ConfigureAwait(false);
                var queryVec = vectors[0];
                for (var i = 0; i < request.Documents.Count; i++)
                {
                    var doc = request.Documents[i] ?? string.Empty;
                    var score = Math.Clamp(CosineSimilarity(queryVec, vectors[i + 1]), 0.0, 1.0);
                    if (request.Threshold is null || score >= request.Threshold.Value)
                    {
                        scored.Add(new RankedDocument { Index = i, Document = doc, Score = score });
                    }
                }
            }

            IEnumerable<RankedDocument> ordered = scored
                .OrderByDescending(static d => d.Score)
                .ThenBy(static d => d.Index);
            if (request.TopN is { } topN)
            {
                ordered = ordered.Take(Math.Max(0, topN));
            }

            return new RerankResponse
            {
                Documents = ordered.ToArray(),
                Model = ModelName,
            };
        });
    }

    private T Guarded<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception error)
        {
            throw TranslateFailure(error);
        }
    }

    private async Task<T> GuardedAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            throw TranslateFailure(error);
        }
    }

    private Exception TranslateFailure(Exception error) => error switch
    {
        OperationCanceledException or ArgumentException or ObjectDisposedException or AdapterFailureException => error,
        AssetFailure asset => new AdapterFailureException(
            asset.Reason is AdapterReason.NotInstalled or AdapterReason.Misconfigured
                ? AdapterFailureKind.InvalidRequest
                : AdapterFailureKind.Unknown,
            nativeCode: null,
            retrySafe: false,
            $"{asset.Message} {asset.Correction}",
            innerException: asset,
            nodeId: AiFailure.NodeIdOf(Id)),
        _ => new AdapterFailureException(
            AdapterFailureKind.Unknown,
            nativeCode: null,
            retrySafe: false,
            error.Message,
            innerException: error,
            nodeId: AiFailure.NodeIdOf(Id))
    };

    private async Task<List<float[]>> EmbedChunked(
        string query,
        IReadOnlyList<string> documents,
        CancellationToken ct)
    {
        var allInputs = new List<string>(1 + documents.Count) { query };
        for (var i = 0; i < documents.Count; i++)
        {
            allInputs.Add(documents[i] ?? string.Empty);
        }

        var vectors = new List<float[]>(allInputs.Count);
        for (var offset = 0; offset < allInputs.Count; offset += RerankEmbedChunkSize)
        {
            ct.ThrowIfCancellationRequested();
            var count = Math.Min(RerankEmbedChunkSize, allInputs.Count - offset);
            var chunk = allInputs.GetRange(offset, count);
            var embedded = await Embed(new AiEmbeddingsRequest
            {
                Input = chunk,
            }, ct).ConfigureAwait(false);
            vectors.AddRange(embedded.Vectors);
        }

        return vectors;
    }

    private float[] EmbedOne(string text, out int tokens)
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
        tokens = seqLen;
        var inputs = BuildInputs(_inputNames, ids, mask, types, seqLen);

        using var results = _session.Run(inputs);
        var output = results[0].AsTensor<float>();
        var pooled = MeanPool(output, mask, seqLen);
        if (_options.NormalizeEmbeddings) L2Normalize(pooled);
        return pooled;
    }

    private double ScoreCrossEncoder(
        string textA,
        string textB,
        InferenceSession session,
        BertTokenizer tokenizer,
        string[] inputNames,
        int maxTokens)
    {
        var budget = Math.Max(4, maxTokens);
        long[] ids;
        long[] mask;
        long[] types;
        lock (_tokenizerLock)
        {
            if (string.IsNullOrEmpty(textA))
            {
                var (rawIds, rawMask, rawTypes) = tokenizer.Encode(textB, budget);
                ids = rawIds.ToArray();
                mask = rawMask.ToArray();
                types = rawTypes.ToArray();
            }
            else
            {
                var halfBudget = Math.Max(2, budget / 2);
                var (rawIdsA, _, _) = tokenizer.Encode(textA, halfBudget);
                var idsA = rawIdsA.ToArray();

                var remainingBudget = Math.Max(2, budget - idsA.Length + 1);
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

        var inputs = BuildInputs(inputNames, ids, mask, types, ids.Length);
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
            var z = logits[0];
            return float.IsNaN(z) ? 0.0 : 1.0 / (1.0 + Math.Exp(-z));
        }

        // Numerically stable softmax across classes; return positive/entailment probability.
        var max = logits[0];
        for (var i = 1; i < logits.Length; i++)
        {
            if (float.IsNaN(logits[i])) return 0.0;
            if (logits[i] > max) max = logits[i];
        }
        if (float.IsNaN(max)) return 0.0;

        double sum = 0;
        Span<double> exps = logits.Length <= 16 ? stackalloc double[logits.Length] : new double[logits.Length];
        for (var i = 0; i < logits.Length; i++)
        {
            var e = Math.Exp(logits[i] - max);
            exps[i] = e;
            sum += e;
        }

        if (sum <= 0 || !double.IsFinite(sum)) return 0.0;

        // For 2-logit binary classifiers [neg, pos] -> index 1; for 3-logit NLI [contradiction, neutral, entailment] -> last index.
        var targetIdx = logits.Length == 2 ? 1 : logits.Length - 1;
        return Math.Clamp(exps[targetIdx] / sum, 0.0, 1.0);
    }

    internal static double CosineSimilarity(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var len = Math.Min(a.Length, b.Length);
        if (len == 0) return 0.0;

        var sim = TensorPrimitives.CosineSimilarity(a[..len], b[..len]);
        return float.IsFinite(sim) ? sim : 0.0;
    }

    /// <summary>Mean-pool token embeddings under the attention mask, or return a pre-pooled 2-D output as-is.</summary>
    private static float[] MeanPool(Microsoft.ML.OnnxRuntime.Tensors.Tensor<float> output, ReadOnlySpan<long> mask, int seqLen)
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
        lock (_loading)
        {
            if (_disposed) return;
            _disposed = true;
            _models?.Dispose();
            _models = null;
        }
    }
}
