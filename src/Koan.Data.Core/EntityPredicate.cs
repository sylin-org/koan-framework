using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Koan.Data.Core;

/// <summary>
/// Builds equality nodes for entity predicates so a trimmed or NativeAOT host still resolves the operator.
/// <see cref="Expression.Equal(Expression, Expression)"/> finds a struct's <c>op_Equality</c> by reflection, which a
/// trimmer removes when nothing else calls it; this owner names the operator and roots it for the common key and value types.
/// </summary>
public static class EntityPredicate
{
    /// <summary>An equality node over <paramref name="left"/> and <paramref name="right"/>, which share one type.</summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(Guid))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(DateTime))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(DateTimeOffset))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(TimeSpan))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(decimal))]
    public static BinaryExpression Equal(Expression left, Expression right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);

        var type = left.Type;
        if (type.IsValueType && !type.IsPrimitive && !type.IsEnum && Nullable.GetUnderlyingType(type) is null
            && type == right.Type
            && type.GetMethod("op_Equality", BindingFlags.Public | BindingFlags.Static, null, [type, type], null) is { } op)
            return Expression.Equal(left, right, liftToNull: false, op);

        return Expression.Equal(left, right);
    }
}
