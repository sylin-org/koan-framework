namespace Koan.AI.Contracts.Categories;

/// <summary>
/// Per-category configuration, bound to <c>Koan:Ai:{Category}</c>.
/// Each category (Chat, Embed, Ocr) has its own model routing; which source serves a verb is configured by
/// <c>Koan:Providers:Ai.&lt;Verb&gt;</c> only (Ai§7).
/// </summary>
public sealed class AiCategoryOptions
{
    /// <summary>Default model for this category.</summary>
    public string? Model { get; set; }

    /// <summary>
    /// For task categories: the protocol category to delegate through.
    /// Example: "Chat" for OCR via multimodal vision.
    /// </summary>
    public string? Via { get; set; }

    /// <summary>Fallback source if primary is unavailable.</summary>
    public string? Fallback { get; set; }

    /// <summary>
    /// Width of the vectors this category's model produces, for the Embed category. The global layer of Koan's
    /// layered defaults: an Entity's <c>[Embedding(Dimensions = ...)]</c> overrides it, and an adapter supplies
    /// one when neither is set.
    /// </summary>
    public int? Dimensions { get; set; }
}
