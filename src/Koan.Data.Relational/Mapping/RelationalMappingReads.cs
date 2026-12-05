using Koan.Data.Abstractions;
using Koan.Data.Core;
using Koan.Data.Core.Model;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// Resolves relational SQL read expressions for mapped paths, wrapping nested document reads in
/// <c>COALESCE</c> across declared <c>[RenamedFrom]</c> aliases when present (DATA-0181).
/// </summary>
public static class RelationalMappingReads
{
    public static string ReadWithAliases(
        IRelationalDialect dialect,
        Type entityType,
        MappingBindingPlan binding,
        string? rowQualifier = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(binding);

        var topLogical = binding.LogicalPath.Segments.Count > 0 ? binding.LogicalPath.Segments[0] : null;
        return ReadWithAliases(dialect, entityType, binding.PhysicalPath, binding.Shape, binding.PhysicalType, topLogical, rowQualifier);
    }

    public static string ReadWithAliases(
        IRelationalDialect dialect,
        Type entityType,
        PhysicalPath physicalPath,
        MappingValueShape shape,
        Type physicalType,
        string? topLogicalProperty,
        string? rowQualifier = null)
    {
        ArgumentNullException.ThrowIfNull(dialect);
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(physicalPath);
        ArgumentNullException.ThrowIfNull(physicalType);

        var primary = dialect.ReadPath(physicalPath, shape, physicalType, rowQualifier);
        if (!physicalPath.IsNested ||
            physicalPath.Segments.Count == 0 ||
            string.IsNullOrEmpty(topLogicalProperty) ||
            !string.Equals(physicalPath.Segments[0], topLogicalProperty, StringComparison.Ordinal))
            return primary;

        if (!EntityDescriptor.TryFor(entityType, out var entityShape) || !entityShape.HasRenamedMembers)
            return primary;

        var priorNames = entityShape.GetPriorNames(topLogicalProperty);
        if (priorNames.Count == 0)
            return primary;

        var suffix = physicalPath.Segments.Count > 1 ? physicalPath.Segments.Skip(1).ToArray() : [];
        var candidates = new string[priorNames.Count + 1];
        candidates[0] = primary;
        for (var i = 0; i < priorNames.Count; i++)
        {
            var aliasSegments = suffix.Length == 0
                ? [priorNames[i]]
                : (string[])[priorNames[i], .. suffix];
            candidates[i + 1] = dialect.ReadPath(
                new PhysicalPath(physicalPath.Name, aliasSegments),
                shape,
                physicalType,
                rowQualifier);
        }

        return $"COALESCE({string.Join(", ", candidates)})";
    }
}
