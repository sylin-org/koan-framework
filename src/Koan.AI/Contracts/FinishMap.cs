using System.Collections.Frozen;
using Koan.AI.Contracts.Models;

namespace Koan.AI.Contracts;

/// <summary>
/// An adapter's declared map from its native finish strings to <see cref="AiFinishReason"/> (Ai§2): data, not code.
/// Lookup ignores case and surrounding space; a string mapped twice is refused when the map is built. A native string
/// the map does not know maps to nothing, and the response still carries it.
/// </summary>
public sealed class FinishMap
{
    private readonly FrozenDictionary<string, AiFinishReason> _reasons;

    /// <summary>Declares the map.</summary>
    /// <param name="reasons">Each native finish string and the reason it means.</param>
    /// <exception cref="ArgumentException">A string is blank or mapped twice.</exception>
    public FinishMap(params ReadOnlySpan<(string Native, AiFinishReason Reason)> reasons)
    {
        var map = new Dictionary<string, AiFinishReason>(reasons.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (native, reason) in reasons)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(native, nameof(reasons));
            if (!map.TryAdd(native.Trim(), reason))
            {
                throw new ArgumentException($"The finish string '{native.Trim()}' is mapped twice.", nameof(reasons));
            }
        }

        _reasons = map.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The reason <paramref name="native"/> means, or null when it is absent or unknown.</summary>
    public AiFinishReason? Map(string? native)
        => !string.IsNullOrWhiteSpace(native) && _reasons.TryGetValue(native.Trim(), out var reason) ? reason : null;
}
