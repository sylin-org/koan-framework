using System.Collections.Immutable;

namespace Koan.Core.Scope;

/// <summary>Immutable structural dimension set for one pillar-owned operation shape.</summary>
public sealed class SubjectScope
{
    public static SubjectScope Empty { get; } = new([], allowHost: true);

    private readonly ImmutableArray<ScopeDimension> _dimensions;
    private readonly bool _allowHost;

    internal SubjectScope(ImmutableArray<ScopeDimension> dimensions, bool allowHost)
    {
        _dimensions = dimensions.IsEmpty
            ? dimensions
            : dimensions
                .OrderBy(static dimension => dimension.Order)
                .ThenBy(static dimension => dimension.Id, StringComparer.Ordinal)
                .ToImmutableArray();
        _allowHost = allowHost;
        DimensionIds = _dimensions.IsEmpty
            ? Array.Empty<string>()
            : _dimensions.Select(static dimension => dimension.Id).ToArray();
    }

    public bool IsEmpty => _dimensions.IsEmpty;

    public IReadOnlyList<ScopeDimension> Dimensions => _dimensions;

    public IReadOnlyList<string> DimensionIds { get; }

    /// <summary>Binds current ambient values once for one semantic operation.</summary>
    public ImmutableArray<ScopeBinding> Bind(string operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (_dimensions.IsEmpty) return [];

        var bindings = ImmutableArray.CreateBuilder<ScopeBinding>(_dimensions.Length);
        var physicalCount = 0;
        foreach (var dimension in _dimensions)
        {
            var current = dimension.Read();
            switch (current.Kind)
            {
                case ScopeValueKind.Concrete when current.Value is { Length: > 0 } value:
                    if (dimension.Grade == IsolationGrade.Physical)
                    {
                        physicalCount++;
                        if (physicalCount > 1)
                        {
                            throw new InvalidOperationException(
                                $"Cannot bind more than one Physical scope dimension for '{operation.Trim()}'; " +
                                "at most one ambient Physical scope dimension may route an entity simultaneously.");
                        }
                    }

                    bindings.Add(new ScopeBinding(dimension.Id, value, dimension.Grade));
                    break;
                case ScopeValueKind.Host:
                    if (dimension.IsOptional || _allowHost) break;
                    throw new ScopeRequiredException(
                        dimension.Id,
                        operation.Trim(),
                        dimension.Correction);
                default:
                    if (dimension.IsOptional) break;
                    throw new ScopeRequiredException(
                        dimension.Id,
                        operation.Trim(),
                        dimension.Correction);
            }
        }

        return bindings.ToImmutable();
    }
}
