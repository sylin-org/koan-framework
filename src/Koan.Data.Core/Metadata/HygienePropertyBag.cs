using System.Linq.Expressions;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Metadata;

/// <summary>
/// Scans an Entity type once for hygiene-annotated string properties and compiles fast in-place
/// normalizers: <c>[Trim]</c>, <c>[Lowercase]</c>, <c>[Uppercase]</c> (invariant culture).
/// Non-writable, indexer, or non-string properties carrying hygiene attributes are skipped at scan time —
/// hygiene never throws, it just refuses to touch what it cannot normalize.
/// </summary>
internal sealed class HygienePropertyBag
{
    private readonly record struct Normalizer(
        Func<object, string?> Getter,
        Action<object, string?> Setter,
        bool Trim,
        bool Lower,
        bool Upper);

    private readonly Normalizer[] _normalizers;

    public HygienePropertyBag(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        var normalizers = new List<Normalizer>();
        foreach (var property in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0) continue;
            var hasTrim = property.IsDefined(typeof(TrimAttribute), inherit: true);
            var hasLower = property.IsDefined(typeof(LowercaseAttribute), inherit: true);
            var hasUpper = property.IsDefined(typeof(UppercaseAttribute), inherit: true);
            if (!hasTrim && !hasLower && !hasUpper) continue;
            if (property.PropertyType != typeof(string) || !property.CanRead || !property.CanWrite) continue;
            if (property.GetGetMethod(nonPublic: true) is not { } getMethod) continue;
            if (property.GetSetMethod(nonPublic: true) is not { } setMethod) continue;

            normalizers.Add(new Normalizer(
                CompileGetter(entityType, property, getMethod),
                CompileSetter(entityType, property, setMethod),
                hasTrim,
                hasLower,
                hasUpper));
        }

        _normalizers = normalizers.ToArray();
    }

    public bool HasHygiene => _normalizers.Length > 0;

    public void Apply(object entity)
    {
        for (var i = 0; i < _normalizers.Length; i++)
        {
            ref readonly var n = ref _normalizers[i];
            var current = n.Getter(entity);
            if (string.IsNullOrEmpty(current)) continue;
            var normalized = HygieneTransform.Apply(current, n.Trim, n.Lower, n.Upper);
            if (!string.Equals(normalized, current, StringComparison.Ordinal))
            {
                n.Setter(entity, normalized);
            }
        }
    }

    private static Func<object, string?> CompileGetter(Type entityType, PropertyInfo property, MethodInfo getter)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var declaring = property.DeclaringType ?? entityType;
        var castInstance = declaring.IsValueType
            ? (Expression)Expression.Unbox(instance, declaring)
            : Expression.Convert(instance, declaring);
        var body = Expression.Call(castInstance, getter);
        return Expression.Lambda<Func<object, string?>>(body, instance).Compile();
    }

    private static Action<object, string?> CompileSetter(Type entityType, PropertyInfo property, MethodInfo setter)
    {
        var instance = Expression.Parameter(typeof(object), "instance");
        var value = Expression.Parameter(typeof(string), "value");
        var declaring = property.DeclaringType ?? entityType;
        var castInstance = declaring.IsValueType
            ? (Expression)Expression.Unbox(instance, declaring)
            : Expression.Convert(instance, declaring);
        var body = Expression.Call(castInstance, setter, value);
        return Expression.Lambda<Action<object, string?>>(body, instance, value).Compile();
    }
}
