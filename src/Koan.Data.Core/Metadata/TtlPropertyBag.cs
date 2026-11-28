using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Metadata;

/// <summary>
/// Memoized per-entity metadata and compiled accessors for universal <c>[Ttl]</c> and <c>[ExpiresAfter]</c>.
/// </summary>
public sealed class TtlPropertyBag
{
    private static readonly ConditionalWeakTable<Type, TtlPropertyBag> Cache = new();

    public static TtlPropertyBag For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Cache.GetValue(entityType, static type => new TtlPropertyBag(type));
    }

    public bool HasTtl { get; }
    public string? PropertyName { get; }
    public Type? PropertyType { get; }
    public TimeSpan? DefaultDuration { get; }
    public bool IsNullable { get; }
    public bool IsDateTimeOffset { get; }

    private readonly Func<object, object?>? _getter;
    private readonly Action<object, object?>? _setter;

    public TtlPropertyBag(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        PropertyInfo? ttlProperty = null;
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0) continue;
            if (!prop.IsDefined(typeof(TtlAttribute), inherit: true)) continue;

            if (ttlProperty is not null)
                throw new InvalidOperationException(
                    $"Entity '{entityType.FullName}' declares multiple [Ttl] properties ('{ttlProperty.Name}' and '{prop.Name}'). Only one [Ttl] property is supported.");

            if (prop.IsDefined(typeof(ClassifiedAttribute), inherit: true))
                throw new InvalidOperationException(
                    $"[Ttl] cannot be placed on classified property '{entityType.Name}.{prop.Name}'.");
            if (prop.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
                prop.IsDefined(typeof(NotMappedAttribute), inherit: true))
                throw new InvalidOperationException(
                    $"[Ttl] cannot be placed on unpersisted property '{entityType.Name}.{prop.Name}' marked [IgnoreStorage] or [NotMapped].");
            if (!prop.CanRead || !prop.CanWrite)
                throw new InvalidOperationException(
                    $"[Ttl] property '{entityType.Name}.{prop.Name}' must declare both a getter and a setter.");

            var underlying = Nullable.GetUnderlyingType(prop.PropertyType);
            var effective = underlying ?? prop.PropertyType;
            if (effective != typeof(DateTimeOffset) && effective != typeof(DateTime))
                throw new InvalidOperationException(
                    $"[Ttl] property '{entityType.Name}.{prop.Name}' has unsupported type '{prop.PropertyType.Name}'. Supported types are DateTimeOffset, DateTimeOffset?, DateTime, and DateTime?.");

            ttlProperty = prop;
            IsNullable = underlying is not null;
            IsDateTimeOffset = effective == typeof(DateTimeOffset);
        }

        if (ttlProperty is null)
        {
            HasTtl = false;
            return;
        }

        HasTtl = true;
        PropertyName = ttlProperty.Name;
        PropertyType = ttlProperty.PropertyType;
        var expiresAttr = ttlProperty.GetCustomAttribute<ExpiresAfterAttribute>(inherit: true)
            ?? entityType.GetCustomAttribute<ExpiresAfterAttribute>(inherit: true);
        DefaultDuration = expiresAttr?.Duration;

        _getter = CompileGetter(entityType, ttlProperty);
        _setter = CompileSetter(entityType, ttlProperty);
    }

    public void Stamp(object entity)
    {
        if (!HasTtl || _getter is null || _setter is null) return;

        var current = _getter(entity);
        if (IsDateTimeOffset)
        {
            if (current is null || (current is DateTimeOffset dto && dto == default))
            {
                if (DefaultDuration is { } duration)
                {
                    var expires = EntityContext.Clock.GetUtcNow() + duration;
                    _setter(entity, expires);
                }
            }
            return;
        }

        if (current is null || (current is DateTime dt && dt == default))
        {
            if (DefaultDuration is { } duration)
            {
                var expires = (EntityContext.Clock.GetUtcNow() + duration).UtcDateTime;
                _setter(entity, expires);
            }
            return;
        }

        if (current is DateTime existingDt && existingDt.Kind != DateTimeKind.Utc)
        {
            var normalized = existingDt.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(existingDt, DateTimeKind.Utc)
                : existingDt.ToUniversalTime();
            _setter(entity, normalized);
        }
    }

    private static Func<object, object?> CompileGetter(Type entityType, PropertyInfo property)
    {
        var entityParam = Expression.Parameter(typeof(object), "entity");
        var castEntity = Expression.Convert(entityParam, entityType);
        var access = Expression.Property(castEntity, property);
        var boxed = Expression.Convert(access, typeof(object));
        return Expression.Lambda<Func<object, object?>>(boxed, entityParam).Compile();
    }

    private static Action<object, object?> CompileSetter(Type entityType, PropertyInfo property)
    {
        var entityParam = Expression.Parameter(typeof(object), "entity");
        var valueParam = Expression.Parameter(typeof(object), "value");
        var castEntity = Expression.Convert(entityParam, entityType);
        var castValue = Expression.Convert(valueParam, property.PropertyType);
        var assign = Expression.Assign(Expression.Property(castEntity, property), castValue);
        return Expression.Lambda<Action<object, object?>>(assign, entityParam, valueParam).Compile();
    }
}
