using System.Globalization;
using Koan.Core.Diagnostics;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Orchestration;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Relational.Infrastructure;

/// <summary>
/// The Columns binding facts (DATA-0183, 04 section 10): one <c>koan.data.schema.columns</c> fact per successful bind,
/// and one per refused bind (a refusal is never cached, so a later bind replaces it). Nothing is recorded for a
/// Document or explicit-map route, so the greenfield fact set is unchanged.
/// </summary>
internal static class RelationalFacts
{
    private const string FactSource = "Koan.Data.Relational";
    private const string SubjectPrefix = "schema:";
    private const int SummaryLimit = 240;

    /// <summary>Records the Columns binding <paramref name="resolution"/> compiled for <paramref name="entityType"/>.</summary>
    internal static void RecordColumnsBound(
        IServiceProvider services,
        Type entityType,
        string source,
        RelationalLayoutDecision layout,
        RelationalColumnsResolution resolution)
    {
        if (services.GetService<IKoanRuntimeFactRecorder>() is not { } facts || resolution.Binding is not { } binding) return;
        var degraded = binding.RequiredUnmapped.Count != 0 ||
                       resolution.Findings.Any(static finding => finding.Severity == SchemaFindingSeverity.Warning) ||
                       binding.Traits.Values.Any(static traits => !traits.Equatable || !traits.Rangeable);
        var bound = resolution.Properties.Where(static property => property.Column is not null && property.Rule is not null &&
                                                                     property.State is SchemaBindingState.Bound or
                                                                         SchemaBindingState.BoundByAlias or
                                                                         SchemaBindingState.ReadOnly)
            .ToArray();
        var rules = string.Join(", ", bound.GroupBy(static property => property.Rule!, StringComparer.Ordinal)
            .Select(static group => $"{group.Count().ToString(CultureInfo.InvariantCulture)} {group.Key}"));
        var unmapped = string.Join("; ", resolution.Columns.Where(static column => column.BoundTo is null).Select(column =>
            binding.RequiredUnmapped.Contains(column.Name, StringComparer.Ordinal)
                ? $"{column.Name} NOT NULL, no default - inserts refused"
                : $"{column.Name} {(column.Nullable == false ? "NOT NULL" : "nullable")} - preserved"));
        var caveats = string.Join(", ", resolution.Properties.Where(static property => property.Caveat is not null)
            .Select(static property => $"{property.Caveat} ({property.Property})"));
        var summary = $"{binding.Container}: {bound.Length.ToString(CultureInfo.InvariantCulture)} bound ({rules}); " +
                      $"{binding.UnmappedColumns.Count.ToString(CultureInfo.InvariantCulture)} unmapped" +
                      (unmapped.Length == 0 ? string.Empty : $" ({unmapped})") +
                      (caveats.Length == 0 ? string.Empty : $"; caveats: {caveats}") +
                      $". Layout: {layout.ReasonCode}.";
        Record(facts, entityType, source,
            KoanFactKind.Capability,
            degraded ? KoanFactState.Degraded : KoanFactState.Observed,
            summary,
            degraded ? SchemaInvestigationCodes.Reasons.ColumnsBindingDegraded : SchemaInvestigationCodes.Reasons.ColumnsBindingCompiled,
            correction: null);
    }

    /// <summary>Records that the Columns binding of <paramref name="entityType"/> was refused.</summary>
    internal static void RecordColumnsRefused(
        IServiceProvider services,
        Type entityType,
        string source,
        RelationalLayoutDecision layout,
        SchemaMismatchException error)
    {
        if (services.GetService<IKoanRuntimeFactRecorder>() is not { } facts) return;
        var first = error.Findings.Count == 0 ? error.Message : error.Findings[0].Detail;
        var summary = first.Length <= SummaryLimit ? first : first[..SummaryLimit];
        Record(facts, entityType, source,
            KoanFactKind.Rejection,
            KoanFactState.Rejected,
            summary,
            SchemaInvestigationCodes.Reasons.ColumnsBindingRefused,
            correction: $"Run {entityType.Name}.Schema.Investigate() for every finding ({layout.ReasonCode}).");
    }

    private static void Record(
        IKoanRuntimeFactRecorder facts,
        Type entityType,
        string source,
        KoanFactKind kind,
        KoanFactState state,
        string summary,
        string reason,
        string? correction)
    {
        var entity = entityType.FullName ?? entityType.Name;
        facts.Record(new KoanFactDescriptor(
            SchemaInvestigationCodes.Columns,
            kind,
            state,
            $"{SubjectPrefix}{entity}@{source}",
            summary,
            reason,
            correction,
            FactSource,
            entity));
    }
}
