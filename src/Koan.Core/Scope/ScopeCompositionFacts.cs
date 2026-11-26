using Koan.Core.Composition;
using Koan.Core.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Core.Scope;

/// <summary>Projects the compiled scope isolation contract and pillar receipts into shared runtime facts.</summary>
internal static class ScopeCompositionFacts
{
    public static void Project(KoanCompositionBuilder builder, IServiceProvider services)
    {
        var plan = services.GetService<ScopePlan>();
        if (plan is null || plan.IsEmpty) return;

        var dimensions = plan.Dimensions
            .Select(static dimension => dimension.Id)
            .Order(StringComparer.Ordinal)
            .ToArray();
        builder.AddCapability("scope:dimensions", dimensions);
        builder.AddObservation(
            Constants.Diagnostics.Codes.ScopeDimensionsActive,
            "scope:dimensions",
            $"Scope isolation is active for dimension(s): {string.Join(", ", dimensions)}.",
            Constants.Diagnostics.Reasons.ScopeCompiled,
            typeof(ScopeCompositionFacts).FullName);

        var realizedPillars = new HashSet<string>(StringComparer.Ordinal);
        foreach (var realization in services.GetServices<IScopeRealization>())
            realizedPillars.Add(realization.ScopeRealization.PillarId);
        foreach (var participation in services.GetServices<ScopeParticipation>()
                     .Where(participation => !realizedPillars.Contains(participation.PillarId))
                     .OrderBy(static participation => participation.PillarId, StringComparer.Ordinal))
        {
            builder.AddRejection(
                $"scope:{participation.PillarId}",
                Constants.Diagnostics.Reasons.ScopeRealizationMissing,
                participation.Correction,
                typeof(ScopeCompositionFacts).FullName,
                Constants.Diagnostics.Codes.ScopeRealizationRejected);
        }

        var realizations = services.GetServices<IScopeRealization>()
            .Select(static realization => realization.ScopeRealization)
            .OrderBy(static receipt => receipt.PillarId, StringComparer.Ordinal)
            .ToArray();
        foreach (var group in realizations.GroupBy(static receipt => receipt.PillarId, StringComparer.Ordinal))
        {
            var receipts = group.ToArray();
            var subject = $"scope:{group.Key}";
            if (receipts.Length != 1)
            {
                builder.AddRejection(
                    subject,
                    Constants.Diagnostics.Reasons.ScopeRealizationConflict,
                    $"Ensure exactly one scope realization is registered for pillar '{group.Key}'.",
                    typeof(ScopeCompositionFacts).FullName,
                    Constants.Diagnostics.Codes.ScopeRealizationRejected);
                continue;
            }

            var receipt = receipts[0];
            builder.AddCapability(subject, receipt.CoverageIds
                .Append($"realization.{receipt.RealizationId}")
                .Append("guarantee.enforced-or-rejected"));
            builder.AddGuarantee(
                Constants.Diagnostics.Codes.ScopeRealizationActive,
                subject,
                $"Scope isolation is enforced-or-rejected through '{receipt.RealizationId}' for: " +
                $"{string.Join(", ", receipt.CoverageIds)}.",
                Constants.Diagnostics.Reasons.ScopeRealizationInstalled,
                typeof(ScopeCompositionFacts).FullName);
        }
    }
}
