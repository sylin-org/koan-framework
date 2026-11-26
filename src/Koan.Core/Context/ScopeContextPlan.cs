using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using Koan.Core.Scope;

namespace Koan.Core.Context;

/// <summary>
/// Joins scope isolation meaning to opaque context carriage once per CLR subject. Async pillars use this one plan
/// to bind and capture at the terminal, then validate, restore, and re-bind before application work.
/// </summary>
public sealed class ScopeContextPlan
{
    private readonly ScopePlan _scope;
    private readonly KoanContextCarrierRegistry _carriers;
    private readonly ConcurrentDictionary<Type, SubjectObligation> _subjects = new();

    public ScopeContextPlan(
        ScopePlan scope,
        KoanContextCarrierRegistry carriers)
    {
        _scope = scope;
        _carriers = carriers;
        MinimumIngressTrust = Strongest(carriers.Descriptors.Select(static carrier => carrier.MinimumIngressTrust));
    }

    /// <summary>The weakest ingress provenance that can restore every composed carrier.</summary>
    public ContextIngressTrust MinimumIngressTrust { get; }

    /// <summary>Binds the subject's scope dimensions and captures one immutable opaque context bag.</summary>
    public IReadOnlyDictionary<string, string>? Capture(Type subject, string operation)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var obligation = For(subject);
        obligation.EnsureCarriers(operation);
        var bindings = obligation.Scope.Bind(operation);
        var captured = _carriers.Capture();
        if (bindings.Length > 0)
        {
            SortedDictionary<string, string>? completed = null;
            foreach (var binding in bindings)
            {
                var axis = obligation.AxisFor(binding.DimensionId)
                    ?? (_carriers.TryGetScopeCarrier(binding.DimensionId, out var optCarrier) ? optCarrier.AxisKey : null);
                if (axis is not null && (captured?.ContainsKey(axis) ?? false)) continue;

                var materialized = _carriers.CaptureRequired(binding.DimensionId, binding.Value);
                if (axis is null || materialized is null) continue;
                if (completed is null)
                {
                    completed = new SortedDictionary<string, string>(StringComparer.Ordinal);
                    if (captured is not null)
                    {
                        foreach (var pair in captured) completed.Add(pair.Key, pair.Value);
                    }
                }
                completed[axis] = materialized;
            }

            if (completed is not null)
                captured = new ReadOnlyDictionary<string, string>(completed);
        }
        obligation.EnsureCaptured(captured, operation);
        return captured;
    }

    /// <summary>
    /// Requires every applicable carried axis, restores it at the supplied provenance, and re-binds scope
    /// under that restored scope before returning control to the caller.
    /// </summary>
    public IDisposable Restore(
        Type subject,
        IReadOnlyDictionary<string, string>? captured,
        ContextIngressTrust ingressTrust,
        string operation)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);

        var obligation = For(subject);
        obligation.EnsureCarriers(operation);
        obligation.EnsureCaptured(captured, operation);
        var contextScope = _carriers.Restore(captured, ingressTrust);
        try
        {
            obligation.Scope.Bind(operation);
            return contextScope;
        }
        catch
        {
            contextScope.Dispose();
            throw;
        }
    }

    private SubjectObligation For(Type subject) => _subjects.GetOrAdd(
        subject,
        static (type, state) => state.Compile(type),
        this);

    private SubjectObligation Compile(Type subject)
    {
        var scope = _scope.For(subject);
        if (scope.IsEmpty) return new SubjectObligation(scope, []);

        var axes = scope.Dimensions
            .Where(static dimension => !dimension.IsOptional)
            .Select(dimension => _carriers.TryGetScopeCarrier(dimension.Id, out var carrier)
                ? new RequiredAxis(dimension.Id, carrier.AxisKey)
                : new RequiredAxis(dimension.Id, null))
            .ToArray();
        return new SubjectObligation(scope, axes);
    }

    private static ContextIngressTrust Strongest(IEnumerable<ContextIngressTrust> requirements)
    {
        var strongest = ContextIngressTrust.Unverified;
        foreach (var requirement in requirements)
        {
            if (requirement == ContextIngressTrust.HostTrusted) return ContextIngressTrust.HostTrusted;
            if (requirement == ContextIngressTrust.Authenticated) strongest = ContextIngressTrust.Authenticated;
        }

        return strongest;
    }

    private sealed class SubjectObligation(
        SubjectScope scope,
        IReadOnlyList<RequiredAxis> axes)
    {
        public SubjectScope Scope { get; } = scope;

        public void EnsureCarriers(string operation)
        {
            foreach (var axis in axes)
            {
                if (axis.AxisKey is null)
                    throw ScopeContextException.MissingCarrier(axis.DimensionId, operation);
            }
        }

        public void EnsureCaptured(IReadOnlyDictionary<string, string>? captured, string operation)
        {
            foreach (var axis in axes)
            {
                if (axis.AxisKey is not null && !(captured?.ContainsKey(axis.AxisKey) ?? false))
                    throw ScopeContextException.MissingCapturedAxis(axis.DimensionId, operation);
            }
        }

        public string? AxisFor(string dimensionId)
            => axes.FirstOrDefault(axis => string.Equals(
                axis.DimensionId,
                dimensionId,
                StringComparison.OrdinalIgnoreCase))?.AxisKey;
    }

    private sealed record RequiredAxis(string DimensionId, string? AxisKey);
}
