using System.Collections.Concurrent;
using System.ComponentModel;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Model;

public sealed record RenamedPropertyAlias(string PropertyName, IReadOnlyList<string> PriorNames);

/// <summary>
/// Source-generated compile-time metadata and delegate bundle for a concrete <see cref="IEntity"/> type.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public readonly record struct GeneratedEntityShapeSpec<TEntity>(
    Type KeyType,
    Type RootType,
    Type? VariantType,
    string IdPropertyName,
    Func<object, object?> GetIdBoxed,
    Action<object, object?>? SetIdBoxed,
    string? DeclaredDataSource,
    string? DeclaredAdapter,
    EntityStorageBinding? StorageBinding,
    EntityTraitKind Traits,
    Func<string, Func<object, object?>?>? PropertyGetterLookup)
    where TEntity : class, IEntity
{
    public IReadOnlyList<RenamedPropertyAlias>? RenamedAliases { get; init; }
}

internal readonly record struct GeneratedEntityShapeFields(
    Type KeyType,
    Type RootType,
    Type? VariantType,
    string IdPropertyName,
    Func<object, object?> GetIdBoxed,
    Action<object, object?>? SetIdBoxed,
    string? DeclaredDataSource,
    string? DeclaredAdapter,
    EntityStorageBinding? StorageBinding,
    EntityTraitKind Traits,
    Func<string, Func<object, object?>?>? PropertyGetterLookup,
    IReadOnlyList<RenamedPropertyAlias>? RenamedAliases);

/// <summary>
/// Registry of compile-time generated <see cref="EntityShape"/> factories populated by module initializers.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class EntityShapeRegistry
{
    private static readonly ConcurrentDictionary<Type, Func<EntityShape>> Factories = new();

    public static void Register<TEntity, TKey>(Func<GeneratedEntityShapeSpec<TEntity>> specFactory)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(specFactory);
        Factories[typeof(TEntity)] = () =>
        {
            var spec = specFactory();
            return new EntityShape<TEntity>(in spec, static shape => new EntityOperations<TEntity, TKey>(shape));
        };
    }

    public static void Register(Type entityType, Func<EntityShape> factory)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(factory);
        Factories[entityType] = factory;
    }

    internal static bool TryGetFactory(Type entityType, out Func<EntityShape> factory)
        => Factories.TryGetValue(entityType, out factory!);

    internal static void ResetForTesting()
        => Factories.Clear();
}
