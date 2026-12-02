namespace Koan.AI.Connector.Onnx;

/// <summary>
/// Options for the in-process ONNX embedding adapter. The model is side-loadable: point
/// <see cref="ModelPath"/> at a local sentence-embedding ONNX file (e.g. all-MiniLM-L6-v2) and
/// <see cref="VocabPath"/> at its WordPiece <c>vocab.txt</c> (defaults to <c>vocab.txt</c> next to the model).
/// Nothing is downloaded at runtime — air-gap friendly by construction.
/// </summary>
public sealed class OnnxOptions
{
    public const string Section = Infrastructure.Constants.Section;

    /// <summary>Path to the ONNX model file. When unset, the adapter does not register (no model = nothing to embed).</summary>
    public string? ModelPath { get; set; }

    /// <summary>Path to the WordPiece vocabulary. Defaults to <c>vocab.txt</c> beside the model.</summary>
    public string? VocabPath { get; set; }

    /// <summary>Reporting name surfaced to VectorModelGuard and the boot report.</summary>
    public string ModelName { get; set; } = "all-MiniLM-L6-v2";

    /// <summary>Maximum tokens per input (truncation length).</summary>
    public int MaxTokens { get; set; } = 256;

    /// <summary>Lowercase input before tokenizing (true for uncased models like all-MiniLM).</summary>
    public bool LowercaseInput { get; set; } = true;

    /// <summary>L2-normalize the pooled embedding (sentence-transformers convention; cosine-ready).</summary>
    public bool NormalizeEmbeddings { get; set; } = true;

    /// <summary>Fallback dimension when it can't be read from the model's output metadata.</summary>
    public int Dimension { get; set; } = 384;

    /// <summary>Optional path to a cross-encoder / sequence-classifier ONNX model for <c>Evaluate</c> and <c>Rerank</c>. When unset, System-1 JEV uses the bi-encoder embedding session.</summary>
    public string? EvaluatorModelPath { get; set; }

    /// <summary>Optional path to the WordPiece vocabulary for <see cref="EvaluatorModelPath"/>. Defaults to <c>vocab.txt</c> beside the evaluator model, or falls back to the primary tokenizer.</summary>
    public string? EvaluatorVocabPath { get; set; }

    /// <summary>
    /// Optional path to a dedicated cross-encoder ONNX model for <c>Rerank</c> (e.g. MS-MARCO or NLI).
    /// When unset, <c>Rerank</c> falls back to <see cref="EvaluatorModelPath"/> if configured, or uses
    /// zero-config bi-encoder cosine similarity on <see cref="ModelPath"/>.
    /// </summary>
    public string? RerankModelPath { get; set; }

    /// <summary>Optional path to the WordPiece vocabulary for <see cref="RerankModelPath"/>. Defaults to <c>vocab.txt</c> beside the rerank model, or falls back to the primary tokenizer.</summary>
    public string? RerankVocabPath { get; set; }

    /// <summary>Maximum tokens per <c>(query, document)</c> pair when scoring with a cross-encoder rerank model.</summary>
    public int RerankMaxTokens { get; set; } = 512;
}
