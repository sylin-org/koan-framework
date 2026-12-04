using FastBertTokenizer;
using Koan.Core.Failures;
using Microsoft.ML.OnnxRuntime;

namespace Koan.AI.Connector.Onnx;

/// <summary>
/// Loads the configured sessions and tokenizers for the in-process source.
/// </summary>
internal sealed partial class OnnxEmbeddingAdapter
{
    // A relative path is the application's base directory's.
    private static string Resolve(string path)
        => Path.GetFullPath(path, AppContext.BaseDirectory);

    private static bool SameFile(string left, string right)
        => !string.IsNullOrWhiteSpace(right) && string.Equals(Resolve(left), Resolve(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private sealed class AssetFailure(string setting, string message, AdapterReason reason, Exception? cause = null)
        : IOException(message, cause)
    {
        public AdapterReason Reason => reason;
        public string Correction => $"Set {OnnxOptions.Section}:{setting} to a readable, valid file.";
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

        public static Models Load(OnnxOptions options, CancellationToken ct)
        {
            var configuredModelPath = options.ModelPath
                ?? throw new InvalidOperationException($"{OnnxOptions.Section}:ModelPath is required to load the ONNX provider.");
            var modelPath = ModelFile(configuredModelPath, nameof(OnnxOptions.ModelPath));
            var vocabPath = VocabFile(options.VocabPath, modelPath, nameof(OnnxOptions.VocabPath), required: true)!;
            var tokenizer = LoadTokenizer(vocabPath, nameof(OnnxOptions.VocabPath), options.LowercaseInput);
            ct.ThrowIfCancellationRequested();
            var session = LoadSession(modelPath, nameof(OnnxOptions.ModelPath));
            InferenceSession? evaluatorSession = null;
            BertTokenizer? evaluatorTokenizer = null;
            string? evaluatorFullPath = null;
            string? evaluatorVocabFullPath = null;
            InferenceSession? rerankSession = null;
            BertTokenizer? rerankTokenizer = null;

            try
            {
                ct.ThrowIfCancellationRequested();
                if (!string.IsNullOrWhiteSpace(options.EvaluatorModelPath))
                {
                    (evaluatorSession, evaluatorTokenizer, evaluatorFullPath, evaluatorVocabFullPath) = LoadCrossEncoder(
                        options.EvaluatorModelPath,
                        options.EvaluatorVocabPath,
                        nameof(OnnxOptions.EvaluatorModelPath),
                        nameof(OnnxOptions.EvaluatorVocabPath),
                        options.LowercaseInput);
                }

                if (!string.IsNullOrWhiteSpace(options.RerankModelPath))
                {
                    ct.ThrowIfCancellationRequested();
                    var rerankFullPath = Resolve(options.RerankModelPath);
                    var rerankVocabFullPath = options.RerankVocabPath is { Length: > 0 } rv
                        ? Resolve(rv)
                        : null;

                    if (evaluatorSession is not null &&
                        evaluatorFullPath is not null &&
                        SameFile(rerankFullPath, evaluatorFullPath) &&
                        (rerankVocabFullPath is null || evaluatorVocabFullPath is not null && SameFile(rerankVocabFullPath, evaluatorVocabFullPath)))
                    {
                        rerankSession = evaluatorSession;
                        rerankTokenizer = evaluatorTokenizer;
                    }
                    else
                    {
                        (rerankSession, rerankTokenizer, _, _) = LoadCrossEncoder(
                            options.RerankModelPath,
                            options.RerankVocabPath,
                            nameof(OnnxOptions.RerankModelPath),
                            nameof(OnnxOptions.RerankVocabPath),
                            options.LowercaseInput);
                    }
                }

                return new Models(session, tokenizer, evaluatorSession, evaluatorTokenizer, rerankSession, rerankTokenizer, options.Dimension);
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
            var modelPath = ModelFile(configuredModelPath, modelConfigKey);
            var vocabPath = VocabFile(configuredVocabPath, modelPath, vocabConfigKey, required: false);
            var tokenizer = vocabPath is null ? null : LoadTokenizer(vocabPath, vocabConfigKey, lowercaseInput);
            return (LoadSession(modelPath, modelConfigKey), tokenizer, modelPath, vocabPath);
        }

        private static string ModelFile(string configured, string key)
        {
            var path = Resolve(configured);
            return File.Exists(path) ? path :
                throw new AssetFailure(key, $"The ONNX model is missing at '{path}'.", AdapterReason.NotInstalled);
        }

        private static string? VocabFile(string? configured, string modelPath, string key, bool required)
        {
            var explicitVocab = !string.IsNullOrWhiteSpace(configured);
            var path = explicitVocab ? Resolve(configured!) : Path.Combine(Path.GetDirectoryName(modelPath)!, "vocab.txt");
            if (File.Exists(path)) return path;
            if (!required && !explicitVocab) return null;
            throw new AssetFailure(key, $"The ONNX WordPiece vocabulary is missing at '{path}'.", AdapterReason.NotInstalled);
        }

        private static InferenceSession LoadSession(string path, string key)
        {
            try
            {
                return new InferenceSession(path);
            }
            catch (OnnxRuntimeException error)
            {
                throw new AssetFailure(key, $"ONNX Runtime could not load the model at '{path}': {error.Message}",
                    AdapterReason.Misconfigured, error);
            }
        }

        private static BertTokenizer LoadTokenizer(string path, string key, bool lowercaseInput)
        {
            try
            {
                var tokenizer = new BertTokenizer();
                using var reader = File.OpenText(path);
                tokenizer.LoadVocabularyAsync(reader, convertInputToLowercase: lowercaseInput)
                    .GetAwaiter().GetResult();
                return tokenizer;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                throw new AssetFailure(key, $"ONNX could not load the vocabulary at '{path}': {error.Message}",
                    AdapterReason.Misconfigured, error);
            }
        }
    }
}
