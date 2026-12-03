namespace Koan.AI.Contracts;

/// <summary>
/// Well-known AI capability names. No adapter declares them: the layer derives a provider's names from the interfaces
/// it implements and the limits its profile states (<see cref="Koan.AI.Limits.AiCapabilities"/>), as a projection for
/// facts, explanation and the source map. They also name the capability keys of an <c>AiSourceDefinition</c>.
/// </summary>
public static class AiCapability
{
    // ── Inference ──
    public const string Chat = "Chat";
    public const string Embed = "Embed";
    public const string Ocr = "Ocr";
    public const string Vision = "Vision";
    public const string Transcribe = "Transcribe";
    public const string Quick = "Quick";
    public const string Synthesis = "Synthesis";
    public const string Thinking = "Thinking";
    public const string Tools = "Tools";
    public const string Streaming = "Streaming";
    public const string JsonSchema = "JsonSchema";
    public const string BatchEmbed = "BatchEmbed";
    public const string AudioIn = "AudioIn";
    public const string PdfIn = "PdfIn";

    // ── Model Lifecycle ──
    public const string Pull = "Pull";
    public const string ModelRemove = "ModelRemove";
    public const string ModelList = "ModelList";

    // ── Generation (AI-0033) ──
    public const string Imagine = "Imagine";
    public const string Edit = "Edit";
    public const string Render = "Render";

    // ── Audio (AI-0033) ──
    public const string Speak = "Speak";

    // ── Search (AI-0033) ──
    public const string Rerank = "Rerank";

    // ── Language (AI-0033) ──
    public const string Translate = "Translate";

    // ── Safety (AI-0033) ──
    public const string Moderate = "Moderate";

    // ── Evaluation ──
    public const string Evaluate = "Evaluate";
    public const string MetricCompute = "MetricCompute";
}
