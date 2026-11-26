using System.Reflection;
using System.Runtime.CompilerServices;
using Koan.Data.Abstractions;

namespace Koan.Data.Core.Polymorphism;

/// <summary>
/// Immutable, cached description of the physical Entity root owned by a CLR model type.
/// Infrastructure API for Entity-family storage bridges and compiled shape metadata (DATA-0109).
/// </summary>
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class EntityRootDescriptor
{
    private static readonly ConditionalWeakTable<Type, EntityRootDescriptor> Cache = new();

    private EntityRootDescriptor(
        Type declaredType,
        Type rootType,
        Type keyType,
        Type? variantType)
    {
        DeclaredType = declaredType;
        RootType = rootType;
        KeyType = keyType;
        VariantType = variantType;
    }

    public Type DeclaredType { get; }
    public Type RootType { get; }
    public Type KeyType { get; }
    public Type? VariantType { get; }
    public bool IsVariant => VariantType is not null;
    public bool IsRoot => !DeclaredType.IsAbstract && !IsVariant && DeclaredType == RootType;

    public static EntityRootDescriptor For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Cache.GetValue(entityType, Create);
    }

    public static bool TryFor(Type entityType, out EntityRootDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (!typeof(IEntity).IsAssignableFrom(entityType))
        {
            descriptor = null!;
            return false;
        }

        descriptor = For(entityType);
        return true;
    }

    private static EntityRootDescriptor Create(Type entityType)
    {
        if (!typeof(IEntity).IsAssignableFrom(entityType))
        {
            throw new InvalidOperationException(
                $"Type '{entityType.FullName}' is not a Koan Entity.");
        }

        var keyType = FindEntityKey(entityType)
            ?? throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' does not expose one IEntity<TKey> contract.");

        var rootType = FindEntityRoot(entityType);
        Type? variantType = !entityType.IsAbstract && entityType != rootType
            ? entityType
            : null;

        ValidateProperties(entityType);
        return new EntityRootDescriptor(entityType, rootType, keyType, variantType);
    }

    private static Type FindEntityRoot(Type entityType)
    {
        Type? highestConcrete = null;
        for (var current = entityType;
             current is not null && typeof(IEntity).IsAssignableFrom(current);
             current = current.BaseType)
        {
            if (!current.IsAbstract)
            {
                highestConcrete = current;
            }
        }

        return highestConcrete ?? entityType;
    }

    private static Type? FindEntityKey(Type entityType)
    {
        var keys = entityType.GetInterfaces()
            .Where(static type => type.IsGenericType &&
                                  type.GetGenericTypeDefinition() == typeof(IEntity<>))
            .Select(static type => type.GetGenericArguments()[0])
            .Distinct()
            .ToArray();
        return keys.Length == 1 ? keys[0] : null;
    }

    private static void ValidateProperties(Type entityType)
    {
        var names = entityType
            .GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Select(static property => property.Name)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var collision = names
            .GroupBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Select(static group => group.OrderBy(static name => name, StringComparer.Ordinal).ToArray())
            .FirstOrDefault(static group => group.Length > 1);

        if (collision is not null)
        {
            throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' declares public properties whose names differ only by case: " +
                $"{string.Join(", ", collision.Select(static name => $"'{name}'"))}. " +
                "Rename one property so every persisted property has a unique case-insensitive name.");
        }

        if (names.Any(static name =>
                string.Equals(name, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' declares reserved persistence property " +
                $"'{EntityFamilyStorage.TypeField}'. Rename it; Koan owns that field for Entity-family identity.");
        }
    }
}
