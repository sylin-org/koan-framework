using System.Collections.Immutable;
using System.ComponentModel;

namespace Koan.Core.Scope;

/// <summary>Framework-facing receipt from a pillar that physically realizes scope isolation.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public interface IScopeRealization
{
    ScopeRealizationDescriptor ScopeRealization { get; }
}

/// <summary>Stable, value-free coverage metadata for one pillar realization.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ScopeRealizationDescriptor
{
    private readonly ImmutableArray<string> _coverageIds;

    public ScopeRealizationDescriptor(
        string pillarId,
        string realizationId,
        IReadOnlyList<string> coverageIds)
    {
        PillarId = StableId(pillarId, nameof(pillarId));
        RealizationId = StableId(realizationId, nameof(realizationId));
        ArgumentNullException.ThrowIfNull(coverageIds);
        _coverageIds = coverageIds
            .Select(id => StableId(id, nameof(coverageIds)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToImmutableArray();
        if (_coverageIds.IsEmpty)
            throw new ArgumentException("A scope realization must declare at least one covered operation family.", nameof(coverageIds));
    }

    public string PillarId { get; }

    public string RealizationId { get; }

    public IReadOnlyList<string> CoverageIds => _coverageIds;

    private static string StableId(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        var normalized = value.Trim();
        if (normalized.Length > 80 || normalized.Any(static c =>
                !(char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '.' or '-')))
            throw new ArgumentException(
                "Scope evidence IDs must be lowercase stable tokens using letters, digits, '.' or '-'.",
                parameter);
        return normalized;
    }
}
