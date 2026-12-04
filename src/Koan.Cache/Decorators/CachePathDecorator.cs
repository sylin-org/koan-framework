using System;
using Koan.Cache.Entity;
using Koan.Cache.Stores;
using Koan.Core;
using Koan.Data.Abstractions;
using Koan.Data.Core.Decorators;
using Koan.Data.Core.Stores;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Koan.Cache.Decorators;

/// <summary>
/// Store-path decorator that applies <c>[Cacheable]</c> / <c>[CachePolicy]</c> intent to an Entity's store path.
/// <c>[ProviderPriority(100)]</c> places this in the "read short-circuit" band: a cache hit returns before anything
/// below it observes the read. ARCH-0076 (M10) documents the canonical priority bands.
/// </summary>
[ProviderPriority(100)]
internal sealed class CachePathDecorator : IStorePathDecorator
{
    private readonly EntityCachePlan _plans;
    private readonly ILogger<CachePathDecorator> _logger;

    public CachePathDecorator(EntityCachePlan plans, ILogger<CachePathDecorator> logger)
    {
        _plans = plans ?? throw new ArgumentNullException(nameof(plans));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public IStorePath<TEntity, TKey>? TryDecorate<TEntity, TKey>(
        IStorePath<TEntity, TKey> path,
        DataRepositoryDecorationContext context,
        IServiceProvider services)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var plan = _plans.TryResolve(typeof(TEntity));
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
            _logger.LogWarning("Cache policy detected for entity {EntityType} but no ICacheClient is registered. Skipping cache decoration.", typeof(TEntity));
            return null;
        }

        _logger.LogDebug(
            "Cache decorator applied to the store path for {EntityType} using strategy {Strategy}.",
            typeof(TEntity).Name,
            plan.Policy.Strategy);
        return new CachedPath<TEntity, TKey>(
            path,
            cacheClient,
            plan,
            context,
            services.GetRequiredService<ILogger<CachedPath<TEntity, TKey>>>());
    }
}
