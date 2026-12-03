using System;
using Koan.Cache.Abstractions;
using Koan.Cache.Abstractions.Policies;
using Koan.Cache.Abstractions.Serialization;
using Koan.Cache.Abstractions.Stores;
using Koan.Cache.Adapters.Memory;
using Koan.Cache.Coherence;
using Koan.Cache.Decorators;
using Koan.Cache.Diagnostics;
using Koan.Cache.Entity;
using Koan.Cache.Identity;
using Koan.Cache.Options;
using Koan.Cache.Policies;
using Koan.Cache.Records;
using Koan.Cache.Scope;
using Koan.Cache.Serialization;
using Koan.Cache.Stores;
using Koan.Cache.Topology;
using Koan.Communication;
using Koan.Communication.Signals;
using Koan.Core;
using Koan.Core.Hosting.App;
using Koan.Core.Modules;
using Koan.Core.Concurrency;
using Koan.Data.Core.Decorators;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Cache.Initialization;

internal static class CacheServices
{
    /// <summary>
    /// Wire the cache pillar: storage (Memory L1 default), topology resolver, layered cache,
    /// client, serializers, scope, singleflight, policy registry, and the data-repository
    /// decorator that auto-applies <c>[Cacheable]</c> policies.
    /// </summary>
    public static void Register(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddKoanCommunication();

        // Options
        services.AddKoanOptions<CacheOptions>(CacheConstants.Configuration.Section);

        // Cross-cutting primitives
        services.AddKoanKeyedLeaseGate();
        services.TryAddSingleton<ICacheScopeAccessor, CacheScopeAccessor>();
        services.TryAddSingleton<CacheInstrumentation>();
        Koan.Core.Scope.ScopeParticipation.Declare(
            services,
            new Koan.Core.Scope.ScopeParticipation(
                "cache",
                typeof(CacheIdentityPlan),
                "Do not remove Koan.Cache's CacheIdentityPlan registration when scope isolation is active."));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<
            Koan.Core.Scope.IScopeRealization,
            CacheIdentityPlan>());
        services.TryAddSingleton(sp => sp
            .GetServices<Koan.Core.Scope.IScopeRealization>()
            .OfType<CacheIdentityPlan>()
            .Single());

        // Serializers (registered as enumerable; resolved by content kind + type at runtime)
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheSerializer, JsonCacheSerializer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheSerializer, StringCacheSerializer>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheSerializer, BinaryCacheSerializer>());

        // Default built-in L1 store: Memory. Adapters append stores through standard .NET DI.
        services.AddMemoryCache();
        services.AddKoanOptions<MemoryCacheAdapterOptions>(CacheConstants.Configuration.Memory.Section);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ICacheStore, MemoryCacheStore>());

        // Topology
        services.TryAddSingleton<CacheTopology>();
        services.TryAddSingleton(static sp => new CacheNames(sp.GetRequiredService<ApplicationIdentitySnapshot>()));
        services.TryAddSingleton<LayeredCache>();
        services.AddHostedService(static sp => new ExpirySweeps(sp.GetRequiredService<LayeredCache>()));

        // Cache owns invalidation meaning; Communication owns local/remote carriage and provider election. The
        // coordinator declares the pillar's node (health, readiness and facts read it and the store nodes under it),
        // standing on the communication node that carries peer invalidations.
        services.TryAddSingleton<NodeIdProvider>();
        services.TryAddSingleton<CoherenceCoordinator>();
        services.AddFrameworkBroadcast<CacheInvalidationSignal, CoherenceCoordinator>();
        services.AddFrameworkBroadcast<CacheGenerationSignal, CoherenceCoordinator>();
        services.AddHostedService(sp => sp.GetRequiredService<CoherenceCoordinator>());

        // Client (consumes LayeredCache; ICacheClient = ICacheReader + ICacheWriter)
        services.TryAddSingleton<CacheClient>();
        services.TryAddSingleton<ICacheSubjectClient>(sp => sp.GetRequiredService<CacheClient>());
        services.TryAddSingleton<ICacheClient>(sp => sp.GetRequiredService<CacheClient>());
        services.TryAddSingleton<ICacheReader>(sp => sp.GetRequiredService<CacheClient>());
        services.TryAddSingleton<ICacheWriter>(sp => sp.GetRequiredService<CacheClient>());

        // Policies + repository decorator
        services.TryAddSingleton<CachePolicyRegistry>();
        services.TryAddSingleton<ICachePolicyRegistry>(sp => sp.GetRequiredService<CachePolicyRegistry>());
        services.TryAddSingleton<EntityCachePlan>();
        services.TryAddSingleton<EntityCacheEvictionCoordinator>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDataRepositoryDecorator, CacheRepositoryDecorator>());

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IConfigureOptions<CacheOptions>, CacheOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IPostConfigureOptions<CacheOptions>, CacheProviderPreferencesPostConfigure>());

        services.TryAddSingleton<CachePolicyBootstrapper>();
        services.AddHostedService(sp => sp.GetRequiredService<CachePolicyBootstrapper>());
    }

    private sealed class CacheOptionsValidator : IConfigureOptions<CacheOptions>
    {
        private readonly ILogger<CacheOptionsValidator> _logger;

        public CacheOptionsValidator(ILogger<CacheOptionsValidator> logger) => _logger = logger;

        public void Configure(CacheOptions options)
        {
            if (!Enum.IsDefined(options.DefaultTier))
                throw new InvalidOperationException(
                    $"Koan Cache configuration '{CacheConstants.Configuration.DefaultTier}' has unsupported value '{options.DefaultTier}'. " +
                    "Choose Layered, LocalOnly, or RemoteOnly.");
            if (options.DefaultTtlSeconds < 0)
                throw new InvalidOperationException(
                    $"Koan Cache configuration '{CacheConstants.Configuration.DefaultTtlSeconds}' cannot be negative; use 0 for no expiration.");
            if (options.DefaultL1TtlSeconds is < 0)
                throw new InvalidOperationException(
                    $"Koan Cache configuration '{CacheConstants.Configuration.DefaultL1TtlSeconds}' cannot be negative; omit it to derive the Local TTL.");
            if (options.DefaultTtlSeconds > 0 && options.DefaultL1TtlSeconds > options.DefaultTtlSeconds)
                throw new InvalidOperationException(
                    $"Koan Cache configuration '{CacheConstants.Configuration.DefaultL1TtlSeconds}' cannot exceed '{CacheConstants.Configuration.DefaultTtlSeconds}'.");
            if (options.DefaultSingleflightTimeout <= TimeSpan.Zero)
            {
                var fallback = new CacheOptions().DefaultSingleflightTimeout;
                _logger.LogWarning(
                    "Koan Cache configuration '{Setting}' was {Timeout}; it must be positive. Using the default, {Default}.",
                    CacheConstants.Configuration.DefaultSingleflightTimeout, options.DefaultSingleflightTimeout, fallback);
                options.DefaultSingleflightTimeout = fallback;
            }
        }
    }

    private sealed class CacheProviderPreferencesPostConfigure(IServiceProvider services)
        : IPostConfigureOptions<CacheOptions>
    {
        public void PostConfigure(string? name, CacheOptions options)
        {
            var cfg = services.GetService<IConfiguration>();
            if (cfg is null) return;

            if (string.IsNullOrWhiteSpace(options.LocalProvider))
            {
                var localPref = KoanProviderPreferences.Get(cfg, "Cache", "Local");
                if (!string.IsNullOrWhiteSpace(localPref))
                    options.LocalProvider = localPref;
            }

            if (string.IsNullOrWhiteSpace(options.RemoteProvider))
            {
                var remotePref = KoanProviderPreferences.Get(cfg, "Cache", "Remote");
                if (!string.IsNullOrWhiteSpace(remotePref))
                    options.RemoteProvider = remotePref;
            }

            if (string.IsNullOrWhiteSpace(options.Provider))
            {
                var preferred = KoanProviderPreferences.Get(cfg, "Cache") ?? cfg[CacheConstants.Configuration.Provider];
                if (!string.IsNullOrWhiteSpace(preferred))
                    options.Provider = preferred;
            }
        }
    }
}
