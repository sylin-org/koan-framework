using System.Diagnostics.CodeAnalysis;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Core.Model;

namespace Koan.Data.Core;

/// <summary>
/// Schema investigation (DATA-0183) for callers that hold an Entity's name or <see cref="Type"/> rather than the type
/// itself: the Studio schema route and the MCP <c>koan_schema_investigate</c> tool. The report is the one
/// <c>TEntity.Schema.Investigate()</c> returns, read from catalog metadata only.
/// </summary>
public static class EntitySchemaInvestigation
{
    /// <summary>Investigates how <paramref name="entityType"/> binds its store's schema on its active route.</summary>
    /// <param name="entityType">A concrete Entity type.</param>
    /// <param name="ct">Cancels the catalog read.</param>
    public static Task<SchemaInvestigationReport> Investigate(Type entityType, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return EntityOperations.For(entityType).InvestigateSchemaUntyped(ct);
    }

    /// <summary>
    /// Resolves a discovered concrete Entity by its exact full type name (ordinal), else by a short name that exactly
    /// one discovered Entity carries (case-insensitive). False for an unknown or ambiguous name.
    /// </summary>
    /// <param name="entity">A full type name or a unique short name.</param>
    /// <param name="entityType">The resolved Entity type when the method returns true.</param>
    public static bool TryResolve(string entity, [NotNullWhen(true)] out Type? entityType)
    {
        entityType = null;
        if (string.IsNullOrWhiteSpace(entity)) return false;

        var candidates = KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
            .Where(static type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
            .Distinct()
            .ToArray();

        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.FullName, entity, StringComparison.Ordinal)) continue;
            entityType = candidate;
            return true;
        }

        Type? single = null;
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.Name, entity, StringComparison.OrdinalIgnoreCase)) continue;
            if (single is not null) return false;
            single = candidate;
        }

        entityType = single;
        return single is not null;
    }
}
