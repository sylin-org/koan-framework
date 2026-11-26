using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Core.Scope;

/// <summary>
/// Framework-facing declaration that a pillar takes part in scope isolation and which realization covers it
/// (ARCH-0137). A pillar declares it from <c>Register</c> before any branch that could skip its realization; when the
/// scope plan compiles with an active dimension, composition refuses a host in which a declared participant has
/// no registered realization.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class ScopeParticipation
{
    public ScopeParticipation(string pillarId, Type realizationType, string correction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillarId);
        ArgumentNullException.ThrowIfNull(realizationType);
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);
        if (!typeof(IScopeRealization).IsAssignableFrom(realizationType))
            throw new ArgumentException(
                $"'{realizationType.FullName}' must implement {nameof(IScopeRealization)}.",
                nameof(realizationType));

        PillarId = pillarId.Trim();
        RealizationType = realizationType;
        Correction = correction;
    }

    public ScopeParticipation(string pillarId, string correction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pillarId);
        ArgumentException.ThrowIfNullOrWhiteSpace(correction);

        PillarId = pillarId.Trim();
        Correction = correction;
    }

    public string PillarId { get; }

    public Type? RealizationType { get; }

    public string Correction { get; }

    /// <summary>Declares <paramref name="participation"/> once per pillar for this collection.</summary>
    public static void Declare(IServiceCollection services, ScopeParticipation participation)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(participation);
        if (services.Any(descriptor => descriptor.ImplementationInstance is ScopeParticipation existing
                                       && string.Equals(existing.PillarId, participation.PillarId, StringComparison.Ordinal)))
            return;

        services.AddSingleton(participation);
    }

    /// <summary>Declares scope participation for <paramref name="pillarId"/> once per pillar for this collection.</summary>
    public static void Register(IServiceCollection services, string pillarId, string correction)
        => Declare(services, new ScopeParticipation(pillarId, correction));

    /// <summary>The declared participants of <paramref name="services"/> whose realization is not registered.</summary>
    internal static IReadOnlyList<ScopeParticipation> Unrealized(IServiceCollection services)
    {
        var realizedTypes = services
            .Where(static descriptor => descriptor.ServiceType == typeof(IScopeRealization))
            .Select(static descriptor => descriptor.ImplementationType ?? descriptor.ImplementationInstance?.GetType())
            .Where(static type => type is not null)
            .ToHashSet();
        var realizedPillars = services
            .Where(static descriptor => descriptor.ServiceType == typeof(IScopeRealization))
            .Select(static descriptor => (descriptor.ImplementationInstance as IScopeRealization)?.ScopeRealization.PillarId)
            .Where(static pillar => pillar is not null)
            .ToHashSet(StringComparer.Ordinal)!;

        return services
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<ScopeParticipation>()
            .Where(participation => participation.RealizationType is not null
                ? !realizedTypes.Contains(participation.RealizationType)
                : !realizedPillars.Contains(participation.PillarId))
            .OrderBy(static participation => participation.PillarId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Refuses a composition in which an active dimension has a declared participant without a realization.</summary>
    public static void Verify(IServiceCollection services, ScopePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsEmpty) return;
        var missing = Unrealized(services);
        if (missing.Count == 0) return;

        ThrowMissing(plan, missing);
    }

    /// <summary>Refuses a composition in which an active dimension has a declared participant without a realization.</summary>
    public static void Verify(IServiceProvider services, ScopePlan plan)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(plan);
        if (plan.IsEmpty) return;

        var realizations = services.GetServices<IScopeRealization>().ToArray();
        var realizedTypes = realizations.Select(static r => r.GetType()).ToHashSet();
        var realizedPillars = realizations.Select(static r => r.ScopeRealization.PillarId).ToHashSet(StringComparer.Ordinal);
        var missing = services.GetServices<ScopeParticipation>()
            .Where(participation => participation.RealizationType is not null
                ? !realizedTypes.Contains(participation.RealizationType)
                : !realizedPillars.Contains(participation.PillarId))
            .OrderBy(static participation => participation.PillarId, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length == 0) return;

        ThrowMissing(plan, missing);
    }

    private static void ThrowMissing(ScopePlan plan, IReadOnlyList<ScopeParticipation> missing)
    {
        var dimensions = string.Join(", ", plan.Dimensions.Select(static dimension => dimension.Id));
        throw new InvalidOperationException(
            $"Scope isolation is active for dimension(s) {dimensions}, but " +
            string.Join("; ", missing.Select(static participation =>
                participation.RealizationType is not null
                    ? $"pillar '{participation.PillarId}' has no registered realization ('{participation.RealizationType.Name}'). {participation.Correction}"
                    : $"pillar '{participation.PillarId}' has no registered realization. {participation.Correction}")) +
            " Koan refuses the host rather than run a pillar without isolation (ARCH-0137).");
    }
}
