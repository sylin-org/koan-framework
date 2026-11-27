using Microsoft.Extensions.Configuration;

namespace Koan.Core;

/// <summary>
/// Reads unified provider preferences from the <c>Koan:Providers</c> switchboard
/// and per-pillar <c>Koan:&lt;Pillar&gt;:Provider</c> configuration keys.
/// </summary>
public static class KoanProviderPreferences
{
    public const string ProvidersSection = "Koan:Providers";

    /// <summary>
    /// Resolves the preferred provider identifier for a pillar (and optional sub-key),
    /// supporting both dotted (<c>Koan:Providers:Ai.Imagine</c>) and nested
    /// (<c>Koan:Providers:Ai:Imagine</c>) configuration paths.
    /// </summary>
    public static string? Get(IConfiguration? cfg, string pillar, string? subKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        if (cfg is null) return null;

        var normalizedPillar = pillar.Trim();
        if (!string.IsNullOrWhiteSpace(subKey))
        {
            var normalizedSubKey = subKey.Trim();
            return FirstNonEmpty(
                cfg[$"{ProvidersSection}:{normalizedPillar}.{normalizedSubKey}"],
                cfg[$"{ProvidersSection}:{normalizedPillar}:{normalizedSubKey}"],
                cfg[$"Koan:{normalizedPillar}:Providers:{normalizedSubKey}"],
                cfg[$"Koan:{normalizedPillar}:{normalizedSubKey}:Provider"]);
        }

        return FirstNonEmpty(
            cfg[$"{ProvidersSection}:{normalizedPillar}"],
            cfg[$"{ProvidersSection}:{normalizedPillar}:Default"],
            cfg[$"Koan:{normalizedPillar}:Provider"]);
    }

    /// <summary>
    /// Enumerates all <c>(SubKey, Provider)</c> pairs declared for <paramref name="pillar"/> under
    /// <c>Koan:Providers</c>, supporting both dotted (<c>"Ai.Imagine"</c>) and nested
    /// (<c>"Ai": { "Imagine": ... }</c>) layouts case-insensitively.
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

        var nested = section.GetSection(normalizedPillar);
        if (nested.Exists())
        {
            foreach (var child in nested.GetChildren())
            {
                if (!string.IsNullOrWhiteSpace(child.Key) && !string.IsNullOrWhiteSpace(child.Value))
                {
                    results.TryAdd(child.Key.Trim(), child.Value.Trim());
                }
            }
        }

        if (results.Count == 0) return [];

        return results
            .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(static pair => (pair.Key, pair.Value))
            .ToArray();
    }

    private static string? FirstNonEmpty(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate.Trim();
            }
        }

        return null;
    }
}
