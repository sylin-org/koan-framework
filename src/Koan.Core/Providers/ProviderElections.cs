using System.Collections.Frozen;
using Microsoft.Extensions.Configuration;

namespace Koan.Core.Providers;

/// <summary>
/// Reads <c>Koan:Providers</c> (<c>Koan:Providers:&lt;Pillar&gt;</c> and dotted
/// <c>Koan:Providers:&lt;Pillar&gt;.&lt;SubKey&gt;</c>) once per host and publishes immutable elections so provider
/// registries and <see cref="Nodes.AdapterGraph"/> agree on what the host elected (ARCH-0151 core §12 decision 4, R33).
/// </summary>
public sealed class ProviderElections
{
    private readonly FrozenDictionary<string, string> _pillars;
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _subKeys;
    private readonly FrozenDictionary<string, IReadOnlyList<(string SubKey, string Provider)>> _subKeyLists;
    private readonly FrozenSet<string> _elected;

    /// <summary>An election set with no configured providers.</summary>
    public static ProviderElections Empty { get; } = new(null);

    /// <summary>Captures <c>Koan:Providers</c> once from <paramref name="configuration"/>.</summary>
    public ProviderElections(IConfiguration? configuration)
    {
        var pillars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dotted = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var elected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (configuration is not null)
        {
            var section = configuration.GetSection(KoanProviderPreferences.ProvidersSection);
            if (section.Exists())
            {
                foreach (var child in section.GetChildren())
                {
                    if (string.IsNullOrWhiteSpace(child.Key)) continue;
                    var dot = child.Key.IndexOf('.');
                    if (dot > 0 && dot < child.Key.Length - 1)
                    {
                        var pillar = child.Key[..dot].Trim();
                        var subKey = child.Key[(dot + 1)..].Trim();
                        if (pillar.Length == 0 || subKey.Length == 0 || string.IsNullOrWhiteSpace(child.Value))
                            continue;

                        var provider = child.Value.Trim();
                        GetOrCreate(dotted, pillar).TryAdd(subKey, provider);
                        elected.Add(provider);
                        continue;
                    }

                    var pillarName = child.Key.Trim();
                    if (!string.IsNullOrWhiteSpace(child.Value))
                    {
                        var provider = child.Value.Trim();
                        pillars.TryAdd(pillarName, provider);
                        elected.Add(provider);
                    }
                }
            }
        }

        var mergedSubKeys = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var subKeyLists = new Dictionary<string, IReadOnlyList<(string SubKey, string Provider)>>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pillar, dottedPairs) in dotted)
        {
            if (dottedPairs.Count == 0) continue;

            mergedSubKeys[pillar] = dottedPairs.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            subKeyLists[pillar] = dottedPairs
                .OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(static pair => (pair.Key, pair.Value))
                .ToArray();
        }

        _pillars = pillars.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _subKeys = mergedSubKeys.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _subKeyLists = subKeyLists.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        _elected = elected.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every provider identifier named anywhere under <c>Koan:Providers</c> in this host.</summary>
    public IReadOnlySet<string> ElectedProviders => _elected;

    /// <summary>
    /// Resolves the preferred provider identifier for <paramref name="pillar"/> (and optional <paramref name="subKey"/>)
    /// from the once-read <c>Koan:Providers</c> snapshot.
    /// </summary>
    public string? Get(string pillar, string? subKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        var normalizedPillar = pillar.Trim();

        if (!string.IsNullOrWhiteSpace(subKey))
        {
            var normalizedSubKey = subKey.Trim();
            return _subKeys.TryGetValue(normalizedPillar, out var subMap) &&
                   subMap.TryGetValue(normalizedSubKey, out var subProvider)
                ? subProvider
                : null;
        }

        return _pillars.TryGetValue(normalizedPillar, out var pillarProvider)
            ? pillarProvider
            : null;
    }

    /// <summary>All <c>(SubKey, Provider)</c> pairs declared for <paramref name="pillar"/> under <c>Koan:Providers</c>.</summary>
    public IReadOnlyList<(string SubKey, string Provider)> GetSubKeys(string pillar)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        return _subKeyLists.TryGetValue(pillar.Trim(), out var pairs) ? pairs : [];
    }

    /// <summary>Whether any pillar (whole-pillar or sub-key) in this host elected <paramref name="provider"/> or any alias.</summary>
    public bool IsElected(string provider, IEnumerable<string>? aliases = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        if (_elected.Contains(provider.Trim())) return true;
        if (aliases is null) return false;
        foreach (var alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias) && _elected.Contains(alias.Trim()))
                return true;
        }

        return false;
    }

    /// <summary>Whether <paramref name="pillar"/> (whole-pillar or any sub-key) elected <paramref name="provider"/> or any alias.</summary>
    public bool IsElectedFor(string pillar, string provider, IEnumerable<string>? aliases = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        var normalizedPillar = pillar.Trim();
        if (_pillars.TryGetValue(normalizedPillar, out var elected) && Matches(elected, provider, aliases))
            return true;

        if (_subKeys.TryGetValue(normalizedPillar, out var subMap))
        {
            foreach (var subProvider in subMap.Values)
            {
                if (Matches(subProvider, provider, aliases))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether <paramref name="pillar"/> at optional <paramref name="subKey"/> elected <paramref name="provider"/> or
    /// any alias. When <paramref name="subKey"/> is null or <c>Default</c>, checks both whole-pillar and <c>Default</c>.
    /// </summary>
    public bool IsElectedFor(string pillar, string? subKey, string provider, IEnumerable<string>? aliases = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);
        var normalizedPillar = pillar.Trim();
        var normalizedSubKey = string.IsNullOrWhiteSpace(subKey) ? null : subKey.Trim();

        if (normalizedSubKey is null || string.Equals(normalizedSubKey, "Default", StringComparison.OrdinalIgnoreCase))
        {
            if (_pillars.TryGetValue(normalizedPillar, out var pillarProvider) && Matches(pillarProvider, provider, aliases))
                return true;

            return _subKeys.TryGetValue(normalizedPillar, out var defaultMap) &&
                   defaultMap.TryGetValue("Default", out var defaultProvider) &&
                   Matches(defaultProvider, provider, aliases);
        }

        return _subKeys.TryGetValue(normalizedPillar, out var subMap) &&
               subMap.TryGetValue(normalizedSubKey, out var elected) &&
               Matches(elected, provider, aliases);
    }

    private static bool Matches(string elected, string provider, IEnumerable<string>? aliases)
    {
        if (string.Equals(elected, provider.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        if (aliases is null) return false;
        foreach (var alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias) &&
                string.Equals(elected, alias.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Dictionary<string, string> GetOrCreate(
        Dictionary<string, Dictionary<string, string>> map,
        string pillar)
    {
        if (!map.TryGetValue(pillar, out var existing))
        {
            existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            map[pillar] = existing;
        }

        return existing;
    }
}
