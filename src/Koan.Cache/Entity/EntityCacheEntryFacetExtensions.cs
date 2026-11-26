using Koan.Data.Abstractions;
using Koan.Data.Core.Selection;

namespace Koan.Data.Core.Model;

/// <summary>Adds pointwise cache-entry intent when the Cache module is referenced.</summary>
public static class EntityCacheEntryFacetExtensions
{
    extension<TEntity>(TEntity entity)
        where TEntity : class, IEntity
    {
        /// <summary>Begins a cache-entry operation for this Entity.</summary>
        public EntityCacheEntryFacet<TEntity> Cache => new(EntityCardinality.One(entity));
    }

    extension<TEntity>(IEnumerable<TEntity> entities)
        where TEntity : class, IEntity
    {
        /// <summary>Begins pointwise cache-entry operations for this finite Entity source.</summary>
        public EntityCacheEntryFacet<TEntity> Cache => new(EntityCardinality.Many(entities));
    }

    extension<TEntity>(IAsyncEnumerable<TEntity> entities)
        where TEntity : class, IEntity
    {
        /// <summary>Begins pointwise cache-entry operations for this lazy Entity stream.</summary>
        public EntityCacheEntryFacet<TEntity> Cache => new(EntityCardinality.Stream(entities));
    }
}
