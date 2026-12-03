using System;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Entity;
using Koan.Cache.Stores;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Decorators;

/// <summary>
/// Repository decorator that applies <c>[Cacheable]</c> / <c>[CachePolicy]</c> intent to any
/// <c>IDataRepository&lt;T,K&gt;</c>. <c>[ProviderPriority(100)]</c> places this in the
/// "read short-circuit" band — cache hits return before downstream decorators (CQRS, audit)
/// observe the read. ARCH-0076 (M10) documents the canonical priority bands.
/// </summary>
[ProviderPriority(100)]
internal sealed class CacheRepositoryDecorator : IDataRouteAwareRepositoryDecorator
{
    private readonly EntityCachePlan _plans;
    private readonly ILogger<CacheRepositoryDecorator> _logger;

    public CacheRepositoryDecorator(EntityCachePlan plans, ILogger<CacheRepositoryDecorator> logger)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public object? TryDecorate(Type entityType, Type keyType, object repository, IServiceProvider services)
        => TryDecorate(
            entityType,
            keyType,
            repository,
            DataRepositoryDecorationContext.Unbound,
            services);

    public object? TryDecorate(
        Type entityType,
        Type keyType,
        object repository,
        DataRepositoryDecorationContext context,
        IServiceProvider services)
    {
        if (repository is null)
        {
            return null;
        }

        var plan = _plans.TryResolve(entityType);
        if (plan is null)
        {
            return null;
        }

        if (plan.ExclusionReason is not null)
        {
            _logger.LogInformation(
                "[Cacheable] {Entity} excluded from cache: {Reason}.",
                plan.EntityName,
                plan.ExclusionReason);
            return null;
        }

        if (services.GetService(typeof(CacheClient)) is not CacheClient cacheClient)
        {
            _logger.LogWarning("Cache policy detected for entity {EntityType} but no ICacheClient is registered. Skipping cache decoration.", entityType);
            return null;
        }

        // ARCH-0150: CachedRepository<TEntity, TKey> closes through the Entity's generated operations, so a value-type
        // key (Entity<Guid>, Entity<long>) keeps native code under NativeAOT; no MakeGenericType over the key.
        var decorated = EntityOperations.For(entityType)
            .Accept(new CachedRepositoryFactory(repository, cacheClient, plan, context, services));
        _logger.LogDebug(
            "Cache decorator applied to repository for {EntityType} using strategy {Strategy}.",
            entityType.Name,
            plan.Policy.Strategy);
        return decorated;
    }

    private sealed class CachedRepositoryFactory(
        object repository,
        CacheClient cacheClient,
        EntityCachePlan.Resolution plan,
        DataRepositoryDecorationContext context,
        IServiceProvider services) : IEntityKeyVisitor<object>
    {
        public object Visit<TEntity, TKey>()
            where TEntity : class, IEntity<TKey>
            where TKey : notnull
        {
            if (repository is not IDataRepository<TEntity, TKey> inner)
            {
                throw new InvalidOperationException(
                    $"Cache decoration for '{typeof(TEntity).Name}' expected an IDataRepository<{typeof(TEntity).Name}, " +
                    $"{typeof(TKey).Name}> but received '{repository.GetType().Name}'.");
            }

            return new CachedRepository<TEntity, TKey>(
                inner,
                cacheClient,
                plan,
                context,
                services.GetRequiredService<ILogger<CachedRepository<TEntity, TKey>>>());
        }
    }
}
