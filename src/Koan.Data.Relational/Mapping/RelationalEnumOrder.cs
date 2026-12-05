using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Core;

namespace Koan.Data.Relational.Mapping;

/// <summary>Preserves CLR enum order while keeping the stored value a string.</summary>
public static class RelationalEnumOrder
{
    public static string Read(IRelationalDialect dialect, MappingBindingPlan binding, string? rowQualifier = null)
    {
        var expression = dialect.ReadPath(binding.PhysicalPath, binding.Shape, binding.PhysicalType, rowQualifier);
        var type = Nullable.GetUnderlyingType(binding.LogicalType) ?? binding.LogicalType;
        return type.IsEnum && binding.Descriptor.Codec is null ? Rank(expression, type) : expression;
    }

    public static string Read(IRelationalDialect dialect, Type entityType, MappingBindingPlan binding, string? rowQualifier = null)
    {
        var expression = RelationalMappingReads.ReadWithAliases(dialect, entityType, binding, rowQualifier);
        var type = Nullable.GetUnderlyingType(binding.LogicalType) ?? binding.LogicalType;
        return type.IsEnum && binding.Descriptor.Codec is null ? Rank(expression, type) : expression;
    }

    public static string Rank(string expression, Type enumType)
    {
        var cases = EnumStorageEncoding.OrderedValues(enumType).Select(pair =>
            $"WHEN '{pair.Key.Replace("'", "''", StringComparison.Ordinal)}' THEN {pair.Value.ToString(CultureInfo.InvariantCulture)}");
        return $"(CASE {expression} {string.Join(" ", cases)} ELSE NULL END)";
    }
}
