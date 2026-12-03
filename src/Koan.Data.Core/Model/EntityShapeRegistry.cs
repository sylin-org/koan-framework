using System.Collections.Concurrent;
using Koan.Data.Abstractions;

namespace Koan.Data.Core.Model;

/// <summary>
/// The generated Entities' operations, recorded by <see cref="EntityDescriptor.Register{TEntity, TKey}"/> so an
/// <see cref="EntityShape{TEntity}"/> is never closed over its key at run time (ARCH-0150).
/// </summary>
internal static class EntityShapeRegistry
{
    private static readonly ConcurrentDictionary<Type, Func<EntityShape>> Factories = new();

    internal static void RegisterOperations<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => Factories[typeof(TEntity)] = static () => new EntityShape<TEntity>(new EntityOperations<TEntity, TKey>());

    internal static bool TryGetFactory(Type entityType, out Func<EntityShape> factory)
        => Factories.TryGetValue(entityType, out factory!);
}
