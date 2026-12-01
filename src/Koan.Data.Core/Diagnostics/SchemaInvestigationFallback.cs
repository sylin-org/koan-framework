using Koan.Data.Abstractions.Diagnostics;

namespace Koan.Data.Core.Diagnostics;

/// <summary>
/// The schema investigation report for an adapter that does not answer <c>data.schema.investigate</c> (DATA-0183):
/// it says only what Koan knows without reading anything, the Entity's storage policy, and does no I/O.
/// </summary>
internal static class SchemaInvestigationFallback
{
    private const string EntitySubject = "Entity";

    /// <summary>Composes the report for <paramref name="entityType"/> on <paramref name="policy"/>'s source.</summary>
    internal static SchemaInvestigationReport Compose(Type entityType, EffectiveStoragePolicy policy, string provider)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentException.ThrowIfNullOrWhiteSpace(provider);

        return new SchemaInvestigationReport
        {
            Entity = entityType.FullName ?? entityType.Name,
            Source = policy.Source,
            Provider = provider,
            Paradigm = SchemaParadigm.Unknown,
            Layout = null,
            LayoutReason = policy.LayoutReason,
            ReadOnly = policy.ReadOnly,
            ReadOnlyReason = policy.ReadOnlyReason,
            ReadsServiceable = false,
            WritesServiceable = false,
            Findings =
            [
                new SchemaInvestigationFinding
                {
                    Code = SchemaInvestigationCodes.InvestigationUnsupported,
                    Severity = SchemaFindingSeverity.Info,
                    Subject = EntitySubject,
                    Detail = $"The {provider} adapter on source '{policy.Source}' does not answer schema investigation; " +
                             "Koan reports nothing it has not read.",
                    Correction = $"Use Data.Source(\"{policy.Source}\").Inspect() for container-level inspection."
                }
            ]
        };
    }
}
