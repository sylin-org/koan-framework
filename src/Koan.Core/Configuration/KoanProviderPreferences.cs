using Microsoft.Extensions.Configuration;

namespace Koan.Core;

/// <summary>
/// Reads canonical provider elections from <c>Koan:Providers</c> (<c>Koan:Providers:&lt;Pillar&gt;</c> and
/// dotted <c>Koan:Providers:&lt;Pillar&gt;.&lt;SubKey&gt;</c>).
/// </summary>
public static class KoanProviderPreferences
{
    public const string ProvidersSection = "Koan:Providers";

    /// <summary>
    /// Resolves the preferred provider identifier for a pillar (and optional sub-key) from
    /// <c>Koan:Providers:&lt;Pillar&gt;</c> or <c>Koan:Providers:&lt;Pillar&gt;.&lt;SubKey&gt;</c>.
    /// </summary>
    public static string? Get(IConfiguration? cfg, string pillar, string? subKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        if (cfg is null) return null;

        var normalizedPillar = pillar.Trim();
        var raw = string.IsNullOrWhiteSpace(subKey)
            ? cfg[$"{ProvidersSection}:{normalizedPillar}"]
            : cfg[$"{ProvidersSection}:{normalizedPillar}.{subKey.Trim()}"];

        return string.IsNullOrWhiteSpace(raw) ? null : raw.Trim();
    }

    /// <summary>
    /// Enumerates all dotted <c>(SubKey, Provider)</c> pairs declared for <paramref name="pillar"/> under
    /// <c>Koan:Providers:&lt;Pillar&gt;.&lt;SubKey&gt;</c> case-insensitively.
    /// </summary>
    public static IReadOnlyList<(string SubKey, string Provider)> GetSubKeys(IConfiguration? cfg, string pillar)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        if (cfg is null) return [];

        var normalizedPillar = pillar.Trim();
        var section = cfg.GetSection(ProvidersSection);
        if (!section.Exists()) return [];

        var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dottedPrefix = $"{normalizedPillar}.";

        foreach (var child in section.GetChildren())
        {
            if (child.Key.StartsWith(dottedPrefix, StringComparison.OrdinalIgnoreCase)
                && child.Key.Length > dottedPrefix.Length
                && !string.IsNullOrWhiteSpace(child.Value))
            {
                var subKey = child.Key[dottedPrefix.Length..].Trim();
                if (subKey.Length > 0)
                {
                    results.TryAdd(subKey, child.Value.Trim());
                }
            }
        }

        if (results.Count == 0) return [];

        return results
            .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static pair => (pair.Key, pair.Value))
            .ToArray();
    }
}
