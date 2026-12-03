using FastBertTokenizer;
using Koan.Core.Failures;
using Koan.Core.Routes;
using Microsoft.ML.OnnxRuntime;

namespace Koan.AI.Connector.Onnx;

/// <summary>
/// The adapter's model files: what <see cref="Check"/> asks of them without loading anything, and the sessions and
/// tokenizers <see cref="Models.Load"/> builds from them on first use.
/// </summary>
internal sealed partial class OnnxEmbeddingAdapter
{
    // A relative path is the application's base directory's.
    private static string Resolve(string path)
        => Path.IsPathRooted(path) ? path : Path.Combine(AppContext.BaseDirectory, path);

    // The vocabulary beside a model, when the setting names none.
    private static string SiblingVocab(string modelPath)
        => Path.Combine(Path.GetDirectoryName(modelPath) ?? ".", "vocab.txt");

    /// <summary>
    /// The probe: the model at <paramref name="route"/>, its vocabulary, and the cross-encoder models configured exist.
    /// Nothing is opened as a model.
    /// </summary>
    internal static ProbeResult Check(string route, OnnxOptions options)
    {
        if (string.IsNullOrWhiteSpace(route))
        {
            return ProbeResult.Failed(AdapterReason.Misconfigured, "No ONNX model is configured.",
                $"Set {OnnxOptions.Section}:ModelPath to a sentence-embedding ONNX model.");
        }

        var modelPath = Resolve(route);
        if (!File.Exists(modelPath))
        {
            return ProbeResult.Failed(AdapterReason.NotInstalled, $"The ONNX embedding model is not at '{modelPath}'.",
                $"Set {OnnxOptions.Section}:ModelPath to a valid ONNX sentence-embedding model.");
        }

        var vocabPath = options.VocabPath is { Length: > 0 } vocab ? Resolve(vocab) : SiblingVocab(modelPath);
        if (!File.Exists(vocabPath))
        {
            return ProbeResult.Failed(AdapterReason.NotInstalled, $"The ONNX WordPiece vocabulary is not at '{vocabPath}'.",
                $"Set {OnnxOptions.Section}:VocabPath, or place vocab.txt beside the model.");
        }

        foreach (var (model, vocabSetting, key) in new[]
                 {
                     (options.EvaluatorModelPath, options.EvaluatorVocabPath, "Evaluator"),
                     (options.RerankModelPath, options.RerankVocabPath, "Rerank")
                 })
        {
            if (string.IsNullOrWhiteSpace(model)) continue;
            var crossPath = Resolve(model);
            if (!File.Exists(crossPath))
            {
                return ProbeResult.Failed(AdapterReason.NotInstalled, $"The ONNX {key} cross-encoder model is not at '{crossPath}'.",
                    $"Set {OnnxOptions.Section}:{key}ModelPath to a valid ONNX cross-encoder model.");
            }

            if (vocabSetting is { Length: > 0 } crossVocab && !File.Exists(Resolve(crossVocab)))
            {
                return ProbeResult.Failed(AdapterReason.NotInstalled,
                    $"The ONNX {key} cross-encoder vocabulary is not at '{Resolve(crossVocab)}'.",
                    $"Set {OnnxOptions.Section}:{key}VocabPath to a valid vocab.txt.");
            }
        }

        return ProbeResult.Reached("The ONNX model files are present.");
    }

    /// <summary>The loaded sessions and tokenizers of one adapter, and the model's hidden size.</summary>
    private sealed class Models : IDisposable
    {
        private Models(
            InferenceSession session,
            BertTokenizer tokenizer,
            InferenceSession? evaluatorSession,
            BertTokenizer? evaluatorTokenizer,
            InferenceSession? rerankSession,
            BertTokenizer? rerankTokenizer,
            int fallbackDimension)
        {
            Session = session;
            Tokenizer = tokenizer;
            InputNames = session.InputMetadata.Keys.ToArray();
            EvaluatorSession = evaluatorSession;
            EvaluatorTokenizer = evaluatorTokenizer ?? (evaluatorSession is not null ? tokenizer : null);
            EvaluatorInputNames = evaluatorSession?.InputMetadata.Keys.ToArray() ?? [];

            var effectiveRerankSession = rerankSession ?? evaluatorSession;
            RerankSession = effectiveRerankSession;
            RerankTokenizer = rerankSession is not null ? (rerankTokenizer ?? tokenizer) : EvaluatorTokenizer;
            RerankInputNames = effectiveRerankSession?.InputMetadata.Keys.ToArray() ?? [];

            // Hidden size from the model's output metadata when static; otherwise the configured fallback.
            var outDims = session.OutputMetadata.Values.First().Dimensions;
            var hidden = outDims.Length > 0 ? outDims[^1] : -1;
            Dimension = hidden > 0 ? hidden : fallbackDimension;
        }

        public InferenceSession Session { get; }
        public BertTokenizer Tokenizer { get; }
        public string[] InputNames { get; }
        public InferenceSession? EvaluatorSession { get; }
        public BertTokenizer? EvaluatorTokenizer { get; }
        public string[] EvaluatorInputNames { get; }
        public InferenceSession? RerankSession { get; }
        public BertTokenizer? RerankTokenizer { get; }
        public string[] RerankInputNames { get; }
        public int Dimension { get; }

        public static Models Of(
            OnnxOptions options,
            InferenceSession session,
            BertTokenizer tokenizer,
            InferenceSession? evaluatorSession,
            BertTokenizer? evaluatorTokenizer,
            InferenceSession? rerankSession,
            BertTokenizer? rerankTokenizer)
            => new(session, tokenizer, evaluatorSession, evaluatorTokenizer, rerankSession, rerankTokenizer, options.Dimension);

        /// <summary>Opens the model files <paramref name="options"/> names; a file that is missing is a
        /// <see cref="FileNotFoundException"/> that names the setting to correct.</summary>
        public static Models Load(OnnxOptions options)
        {
            var configuredModelPath = options.ModelPath
                ?? throw new InvalidOperationException($"{OnnxOptions.Section}:ModelPath is required to load the ONNX provider.");
            var modelPath = Resolve(configuredModelPath);
            if (!File.Exists(modelPath))
                throw new FileNotFoundException(
                    $"ONNX embedding model not found at '{modelPath}'. Set {OnnxOptions.Section}:ModelPath to a valid ONNX sentence-embedding model.",
                    modelPath);

            var vocabPath = options.VocabPath is { Length: > 0 } v ? Resolve(v) : SiblingVocab(modelPath);
            if (!File.Exists(vocabPath))
                throw new FileNotFoundException(
                    $"ONNX WordPiece vocabulary not found at '{vocabPath}'. Set {OnnxOptions.Section}:VocabPath, or place vocab.txt beside the model.",
                    vocabPath);

            var tokenizer = LoadTokenizer(vocabPath, options.LowercaseInput);

            var session = new InferenceSession(modelPath);
            InferenceSession? evaluatorSession = null;
            BertTokenizer? evaluatorTokenizer = null;
            string? evaluatorFullPath = null;
            string? evaluatorVocabFullPath = null;
            InferenceSession? rerankSession = null;
            BertTokenizer? rerankTokenizer = null;

            try
            {
                if (!string.IsNullOrWhiteSpace(options.EvaluatorModelPath))
                {
                    (evaluatorSession, evaluatorTokenizer, evaluatorFullPath, evaluatorVocabFullPath) = LoadCrossEncoder(
                        options.EvaluatorModelPath,
                        options.EvaluatorVocabPath,
                        $"{OnnxOptions.Section}:EvaluatorModelPath",
                        $"{OnnxOptions.Section}:EvaluatorVocabPath",
                        options.LowercaseInput);
                }

                if (!string.IsNullOrWhiteSpace(options.RerankModelPath))
                {
                    var rerankFullPath = Path.GetFullPath(Resolve(options.RerankModelPath));
                    var rerankVocabFullPath = options.RerankVocabPath is { Length: > 0 } rv
                        ? Path.GetFullPath(Resolve(rv))
                        : null;

                    if (evaluatorSession is not null &&
                        evaluatorFullPath is not null &&
                        string.Equals(rerankFullPath, evaluatorFullPath, StringComparison.OrdinalIgnoreCase) &&
                        (rerankVocabFullPath is null || string.Equals(rerankVocabFullPath, evaluatorVocabFullPath, StringComparison.OrdinalIgnoreCase)))
                    {
                        rerankSession = evaluatorSession;
                        rerankTokenizer = evaluatorTokenizer;
                    }
                    else
                    {
                        (rerankSession, rerankTokenizer, _, _) = LoadCrossEncoder(
                            options.RerankModelPath,
                            options.RerankVocabPath,
                            $"{OnnxOptions.Section}:RerankModelPath",
                            $"{OnnxOptions.Section}:RerankVocabPath",
                            options.LowercaseInput);
                    }
                }
            }
            catch
            {
                if (rerankSession is not null && !ReferenceEquals(rerankSession, evaluatorSession))
                {
                    rerankSession.Dispose();
                }
                evaluatorSession?.Dispose();
                session.Dispose();
                throw;
            }

            return new Models(session, tokenizer, evaluatorSession, evaluatorTokenizer, rerankSession, rerankTokenizer, options.Dimension);
        }

        public void Dispose()
        {
            Session.Dispose();
            EvaluatorSession?.Dispose();
            if (RerankSession is not null && !ReferenceEquals(RerankSession, EvaluatorSession))
            {
                RerankSession.Dispose();
            }
        }

        private static (InferenceSession Session, BertTokenizer? Tokenizer, string FullModelPath, string? FullVocabPath) LoadCrossEncoder(
            string configuredModelPath,
            string? configuredVocabPath,
            string modelConfigKey,
            string vocabConfigKey,
            bool lowercaseInput)
        {
            var modelPath = Path.GetFullPath(Resolve(configuredModelPath));
            if (!File.Exists(modelPath))
                throw new FileNotFoundException(
                    $"ONNX cross-encoder model not found at '{modelPath}'. Set {modelConfigKey} to a valid ONNX cross-encoder model.",
                    modelPath);

            BertTokenizer? tokenizer = null;
            string? fullVocabPath = null;
            if (configuredVocabPath is { Length: > 0 } explicitVocab)
            {
                fullVocabPath = Path.GetFullPath(Resolve(explicitVocab));
                if (!File.Exists(fullVocabPath))
                    throw new FileNotFoundException(
                        $"ONNX cross-encoder vocabulary not found at '{fullVocabPath}'. Set {vocabConfigKey} to a valid vocab.txt.",
                        fullVocabPath);

                tokenizer = LoadTokenizer(fullVocabPath, lowercaseInput);
            }
            else
            {
                var siblingVocab = SiblingVocab(modelPath);
                if (File.Exists(siblingVocab))
                {
                    fullVocabPath = Path.GetFullPath(siblingVocab);
                    tokenizer = LoadTokenizer(fullVocabPath, lowercaseInput);
                }
            }

            return (new InferenceSession(modelPath), tokenizer, modelPath, fullVocabPath);
        }

        private static BertTokenizer LoadTokenizer(string vocabPath, bool lowercaseInput)
        {
            var tokenizer = new BertTokenizer();
            using var reader = File.OpenText(vocabPath);
            tokenizer.LoadVocabularyAsync(reader, convertInputToLowercase: lowercaseInput)
                .GetAwaiter().GetResult();
            return tokenizer;
        }
    }
}
