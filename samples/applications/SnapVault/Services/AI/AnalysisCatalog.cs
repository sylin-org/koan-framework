using System.Text.Json;
using Koan.Core.Json;
using Koan.Data.Core;
using Microsoft.Extensions.Logging;
using SnapVault.Models;

namespace SnapVault.Services.AI;

public sealed record FactField(string Key, string[] Examples, bool Mandatory = false);

/// <summary>
/// Embedded catalog of standard fact fields and system analysis styles, plus prompt assembly for vision analysis.
/// </summary>
public sealed class AnalysisCatalog
{
    private const string ResourceName = "SnapVault.Resources.analysis-catalog.json";
    private sealed record CatalogPayload(List<FactField> Fields, List<AnalysisStyle> Styles);

    private static readonly Lazy<CatalogPayload> Catalog = new(LoadCatalog);

    private const string PromptTemplate = """
        Analyze the image clearly and concisely. Describe ONLY what is clearly visible—never guess.
        - Tags: 6-10 lowercase hyphenated searchable keywords.
        - Description: single sentence (20-60 words) with concrete visual facts and aesthetic cues.
        - Facts: ALL keys MUST be lowercase; keep values concrete and lowercase. Include mandatory facts and only clearly visible optional facts.

        {{FOCUS_INSTRUCTIONS}}

        Expected fact keys & examples:
        {{MANDATORY_FACTS}}
        {{OPTIONAL_FACTS}}
        """;

    public async Task SeedDefaultStyles(ILogger logger, CancellationToken ct = default)
    {
        if (await AnalysisStyle.Count.Exact(ct) > 0)
            return;

        var styles = Catalog.Value.Styles;
        await AnalysisStyle.UpsertMany(styles, ct);
        logger.LogInformation("Seeded {Count} default analysis styles", styles.Count);
    }

    public string RenderPrompt(AnalysisStyle? style = null)
    {
        if (style is not null && !string.IsNullOrEmpty(style.FullPromptOverride))
            return style.FullPromptOverride;

        var fields = Catalog.Value.Fields;
        var mandatoryKeys = style?.MandatoryFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var emphasizedKeys = style?.EmphasisFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var deemphasizedKeys = style?.DeemphasizedFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        var mandatoryLines = fields
            .Where(f => f.Mandatory || mandatoryKeys.Contains(f.Key))
            .Select(f => $"  - \"{f.Key}\": [{string.Join(", ", ResolveExamples(f, style))}]");

        var optionalLines = fields
            .Where(f => !f.Mandatory && !mandatoryKeys.Contains(f.Key) && !deemphasizedKeys.Contains(f.Key))
            .Select(f =>
            {
                var examples = emphasizedKeys.Contains(f.Key) ? ResolveExamples(f, style) : f.Examples;
                return $"  - \"{f.Key}\" (optional): [{string.Join(", ", examples)}]";
            });

        var focus = string.IsNullOrWhiteSpace(style?.FocusInstructions) ? "" : style.FocusInstructions.Trim();

        return PromptTemplate
            .Replace("{{FOCUS_INSTRUCTIONS}}", focus)
            .Replace("{{MANDATORY_FACTS}}", string.Join("\n", mandatoryLines))
            .Replace("{{OPTIONAL_FACTS}}", string.Join("\n", optionalLines));
    }

    public string GetClassificationPrompt(IEnumerable<AnalysisStyle> availableStyles)
    {
        var styleList = string.Join("\n", availableStyles
            .OrderBy(s => s.Priority)
            .Select(s => $"- {s.Name.ToLowerInvariant()}: {s.Description}"));

        return $"Analyze this image and determine which photography style best matches it.\nRespond with ONLY the style name (lowercase), no explanation:\n\n{styleList}";
    }

    public string SubstituteVariables(string prompt, PhotoContext context)
    {
        var orientation = context.AspectRatio > 1.3 ? "landscape" : context.AspectRatio < 0.8 ? "portrait" : "square";
        return prompt
            .Replace("{{photoId}}", context.PhotoId)
            .Replace("{{width}}", context.Width.ToString())
            .Replace("{{height}}", context.Height.ToString())
            .Replace("{{aspectRatio}}", context.AspectRatio.ToString("F2"))
            .Replace("{{camera}}", context.CameraModel ?? "Unknown")
            .Replace("{{orientation}}", orientation);
    }

    private static string[] ResolveExamples(FactField field, AnalysisStyle? style)
    {
        if (style is null) return field.Examples;
        if (field.Key == "composition" && style.EmphasisFields.Contains("composition details"))
            return [.. field.Examples, "foreground-interest", "depth-layers", "golden-ratio"];
        if (field.Key == "atmospherics" && style.EmphasisFields.Contains("atmospherics"))
            return ["fog", "haze", "mist", "clouds", "rain", "snow", "god-rays", "dust", "morning-dew"];
        return field.Examples;
    }

    private static CatalogPayload LoadCatalog()
    {
        using var stream = typeof(AnalysisCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' was not found.");
        return JsonSerializer.Deserialize<CatalogPayload>(stream, KoanJson.WireOptions)
            ?? throw new InvalidOperationException($"Failed to deserialize '{ResourceName}'.");
    }
}
