using System.Collections.Concurrent;
using System.Collections.Frozen;
using Microsoft.Extensions.Configuration;

namespace Koan.Core.Providers;

/// <summary>
/// Reads <c>Koan:Providers</c> once per host and publishes immutable pillar and sub-key elections so provider
/// registries and <see cref="Nodes.AdapterGraph"/> agree on what the host elected (ARCH-0151 core §12 decision 4, R33).
/// </summary>
public sealed class ProviderElections
{
    private readonly IConfiguration? _configuration;
    private readonly FrozenDictionary<string, string> _pillars;
    private readonly FrozenDictionary<string, FrozenDictionary<string, string>> _subKeys;
    private readonly FrozenDictionary<string, IReadOnlyList<(string SubKey, string Provider)>> _subKeyLists;
    private readonly FrozenSet<string> _elected;
    private readonly ConcurrentDictionary<(string Pillar, string SubKey), string?> _resolved = new();

    /// <summary>An election set with no configured providers.</summary>
    public static ProviderElections Empty { get; } = new(null);

    /// <summary>Captures <c>Koan:Providers</c> once from <paramref name="configuration"/>.</summary>
    public ProviderElections(IConfiguration? configuration)
    {
        _configuration = configuration;

        var pillars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var dotted = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var nested = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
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

                    foreach (var nestedChild in child.GetChildren())
                    {
                        if (string.IsNullOrWhiteSpace(nestedChild.Key) || string.IsNullOrWhiteSpace(nestedChild.Value))
                            continue;

                        var subKey = nestedChild.Key.Trim();
                        var provider = nestedChild.Value.Trim();
                        GetOrCreate(nested, pillarName).TryAdd(subKey, provider);
                        elected.Add(provider);
                    }
                }
            }
        }

        // Merge dotted and nested sub-keys in the same precedence order as KoanProviderPreferences (dotted first),
        // and fall back Koan:Providers:<Pillar>:Default to whole-pillar when Koan:Providers:<Pillar> is absent.
        var mergedSubKeys = new Dictionary<string, FrozenDictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var subKeyLists = new Dictionary<string, IReadOnlyList<(string SubKey, string Provider)>>(StringComparer.OrdinalIgnoreCase);

        var allSubKeyPillars = new HashSet<string>(dotted.Keys, StringComparer.OrdinalIgnoreCase);
        allSubKeyPillars.UnionWith(nested.Keys);

        foreach (var pillar in allSubKeyPillars)
        {
            var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (dotted.TryGetValue(pillar, out var dottedPairs))
            {
                foreach (var (subKey, provider) in dottedPairs)
                    merged.TryAdd(subKey, provider);
            }

            if (nested.TryGetValue(pillar, out var nestedPairs))
            {
                foreach (var (subKey, provider) in nestedPairs)
                    merged.TryAdd(subKey, provider);
            }

            if (nestedPairs is not null &&
                nestedPairs.TryGetValue("Default", out var nestedDefault) &&
                !pillars.ContainsKey(pillar))
            {
                pillars.TryAdd(pillar, nestedDefault);
            }

            if (merged.Count == 0) continue;

            mergedSubKeys[pillar] = merged.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            subKeyLists[pillar] = merged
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
    /// Resolves the preferred provider identifier for <paramref name="pillar"/> (and optional <paramref name="subKey"/>),
    /// using the once-read <c>Koan:Providers</c> snapshot first and lazily caching any legacy per-pillar keys.
    /// </summary>
    public string? Get(string pillar, string? subKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillar);
        var normalizedPillar = pillar.Trim();
        var normalizedSubKey = string.IsNullOrWhiteSpace(subKey) ? string.Empty : subKey.Trim();

        if (normalizedSubKey.Length > 0 &&
            _subKeys.TryGetValue(normalizedPillar, out var subMap) &&
            subMap.TryGetValue(normalizedSubKey, out var subProvider))
        {
            return subProvider;
        }

        if (normalizedSubKey.Length == 0 &&
            _pillars.TryGetValue(normalizedPillar, out var pillarProvider))
        {
            return pillarProvider;
        }

        if (_configuration is null) return null;

        return _resolved.GetOrAdd(
            (normalizedPillar.ToUpperInvariant(), normalizedSubKey.ToUpperInvariant()),
            (_, state) => ReadLegacyPreference(state.Configuration, state.Pillar, state.SubKey),
            (Configuration: _configuration, Pillar: normalizedPillar, SubKey: normalizedSubKey));
    }

    private static string? ReadLegacyPreference(IConfiguration configuration, string pillar, string subKey)
    {
        if (subKey.Length > 0)
        {
            return FirstNonEmpty(
                configuration[$"Koan:{pillar}:Providers:{subKey}"],
                configuration[$"Koan:{pillar}:{subKey}:Provider"]);
        }

        return FirstNonEmpty(configuration[$"Koan:{pillar}:Provider"]);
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
