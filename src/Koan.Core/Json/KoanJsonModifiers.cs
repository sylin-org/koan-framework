using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Serialization.Metadata;

namespace Koan.Core.Json;

/// <summary>Shared <see cref="DefaultJsonTypeInfoResolver"/> modifiers for Koan JSON serialization.</summary>
public static class KoanJsonModifiers
{
    /// <summary>
    /// Applies Koan's base object contract modifiers:
    /// <list type="bullet">
    /// <item>Composes <c>public bool ShouldSerialize&lt;PropName&gt;()</c> methods onto <see cref="JsonPropertyInfo.ShouldSerialize"/>.</item>
    /// </list>
    /// </summary>
    public static void ApplyBase(JsonTypeInfo typeInfo)
    {
        ArgumentNullException.ThrowIfNull(typeInfo);
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        foreach (var prop in typeInfo.Properties)
        {
            if (prop.IsExtensionData) continue;
            if (prop.AttributeProvider is not MemberInfo member) continue;

            var methodName = "ShouldSerialize" + member.Name;
            var method = typeInfo.Type.GetMethod(
                methodName,
                BindingFlags.Instance | BindingFlags.Public,
                Type.EmptyTypes);
            if (method is null || method.ReturnType != typeof(bool)) continue;

            var predicate = CompileShouldSerialize(typeInfo.Type, method);
            var existing = prop.ShouldSerialize;
            prop.ShouldSerialize = existing is null
                ? (obj, _) => predicate(obj)
                : (obj, val) => existing(obj, val) && predicate(obj);
        }
    }

    private static Func<object, bool> CompileShouldSerialize(Type targetType, MethodInfo method)
    {
        var param = Expression.Parameter(typeof(object), "target");
        var declaring = method.DeclaringType ?? targetType;
        var instance = declaring.IsValueType
            ? (Expression)Expression.Unbox(param, declaring)
            : Expression.Convert(param, declaring);
        return Expression.Lambda<Func<object, bool>>(Expression.Call(instance, method), param).Compile();
    }
}
