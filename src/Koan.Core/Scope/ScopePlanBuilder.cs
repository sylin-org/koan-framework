using System.Collections.Immutable;
using Koan.Core.Semantics;

namespace Koan.Core.Scope;

/// <summary>Stages capability-owned dimensions and freezes one validated host plan.</summary>
internal sealed class ScopePlanBuilder
{
    private readonly List<ScopeDimension> _dimensions = [];
    private ScopePlan? _compiled;

    internal ScopeContributionTarget ForOwner(SemanticId owner)
    {
        EnsureMutable();
        return new ScopeContributionTarget(this, owner.Value);
    }

    internal void Add(
        string owner,
        string id,
        Func<ScopeValue> read,
        Func<Type, bool>? appliesTo,
        string? correction,
        IsolationGrade grade = IsolationGrade.Logical,
        int order = 0,
        bool isOptional = false)
    {
        EnsureMutable();
        ArgumentNullException.ThrowIfNull(read);

        var normalizedCorrection = string.Empty;
        if (!isOptional)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(correction);
            normalizedCorrection = correction.Trim();
            if (normalizedCorrection.Length > 300 || normalizedCorrection.Contains('\n') || normalizedCorrection.Contains('\r'))
            {
                throw new ArgumentException(
                    "A scope correction must be a single bounded semantic sentence (300 characters or fewer).",
                    nameof(correction));
            }
        }
        else if (!string.IsNullOrWhiteSpace(correction))
        {
            normalizedCorrection = correction.Trim();
        }

        _dimensions.Add(new ScopeDimension(
            owner,
            new SemanticId(id),
            read,
            appliesTo,
            normalizedCorrection,
            grade,
            order,
            isOptional));
    }

    internal ScopePlan Build()
    {
        if (_compiled is not null) return _compiled;

        var duplicate = _dimensions
            .GroupBy(static dimension => dimension.Id, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(static group => group.Count() > 1);
        if (duplicate is not null)
        {
            var owners = string.Join(", ", duplicate
                .Select(static dimension => dimension.Owner)
                .Order(StringComparer.Ordinal));
            throw new InvalidOperationException(
                $"Scope dimension '{duplicate.Key}' is declared more than once by: {owners}. " +
                "One capability must own each dimension identity.");
        }

        var dimensions = _dimensions
            .OrderBy(static dimension => dimension.Order)
            .ThenBy(static dimension => dimension.Id, StringComparer.Ordinal)
            .ToImmutableArray();
        _compiled = dimensions.IsEmpty ? ScopePlan.Empty : new ScopePlan(dimensions);
        return _compiled;
    }

    private void EnsureMutable()
    {
        if (_compiled is not null)
        {
            throw new InvalidOperationException(
                "The scope plan is already compiled and cannot accept more dimensions.");
        }
    }
}
