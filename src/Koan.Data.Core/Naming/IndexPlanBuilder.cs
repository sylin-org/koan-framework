using Koan.Core.Naming;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Core.Naming;

/// <summary>
/// Builds a container's deterministic <see cref="IndexPlan"/> from the entity's index and search declarations,
/// <see cref="NameGrammar"/>, row-scope managed fields, and ordered <see cref="IIndexScopeContributor"/>s (data §6 &amp; §7).
/// </summary>
internal static class IndexPlanBuilder
{
    public static IndexPlan Build(
        EntityDescriptor descriptor,
        ContainerName container,
        NameGrammar names,
        IServiceProvider? services = null,
        bool partitioned = false)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(container);
        names ??= NameGrammar.Unbounded;

        var contributors = services?.GetServices<IIndexScopeContributor>()
            .OrderBy(static c => c.Order)
            .ThenBy(static c => c.Id, StringComparer.Ordinal)
            .ToArray() ?? [];

        var managedScopeFields = ManagedFieldRegistry.IsEmpty
            ? []
            : ManagedFieldRegistry.ForType(descriptor.EntityType)
                .Where(static f => f.RequiredIsolation == Abstractions.Capabilities.DataIsolationRequirement.RowScoped)
                .Select(static f => f.StorageName)
                .ToArray();

        var plannedIndexes = new List<PlannedIndex>(descriptor.Indexes.Count);
        foreach (var index in descriptor.Indexes)
        {
            var memberNames = index.Properties.Select(static p => p.Name).ToArray();
            var scopeLeading = CollectScopeLeading(descriptor.EntityType, index, managedScopeFields, contributors);
            var issuedName = StorageNameGenerator.IssueIndexName(
                container,
                index.Name,
                memberNames,
                index.Unique,
                names,
                partitioned: partitioned,
                scopeLeading: scopeLeading);
            var members = memberNames.Select(StorageNameGenerator.IssueFieldName).ToArray();
            var leadingFieldNames = scopeLeading.Select(StorageNameGenerator.IssueFieldName).ToArray();

            plannedIndexes.Add(new PlannedIndex(
                issuedName,
                members,
                index.Unique,
                index.IsPrimaryKey,
                index.Ttl,
                index.FallbackPlainIndex,
                index.Required,
                leadingFieldNames));
        }

        var search = descriptor.Search;
        var textFields = search?.Fields
            .Select(static f => new PlannedTextField(
                StorageNameGenerator.IssueFieldName(f.Property.Name),
                f.Weight,
                f.CaseSensitive,
                f.Language))
            .ToArray() ?? [];

        return new IndexPlan(
            container,
            plannedIndexes,
            textFields,
            search?.Language ?? SearchableSpec.DefaultLanguage);
    }

    private static IReadOnlyList<string> CollectScopeLeading(
        Type entityType,
        IndexSpec index,
        IReadOnlyList<string> managedScopeFields,
        IIndexScopeContributor[] contributors)
    {
        if (index.IsPrimaryKey) return [];

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var leading = new List<string>();

        if (index.Unique)
        {
            foreach (var field in managedScopeFields)
            {
                if (!string.IsNullOrWhiteSpace(field) && seen.Add(field))
                    leading.Add(field);
            }
        }

        foreach (var contributor in contributors)
        {
            var extra = contributor.LeadingFields(entityType, index.Unique);
            if (extra is null) continue;
            foreach (var field in extra)
            {
                if (!string.IsNullOrWhiteSpace(field) && seen.Add(field))
                    leading.Add(field);
            }
        }

        return leading;
    }
}
