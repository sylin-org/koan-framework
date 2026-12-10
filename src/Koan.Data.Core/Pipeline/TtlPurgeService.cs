using System.Collections.Concurrent;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Registry;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Periodically purges expired rows for entities declaring <c>[Ttl]</c> on stores that do not natively expire them.
/// </summary>
public sealed class TtlPurgeService(
    IServiceProvider services,
    IOptions<TtlPurgeOptions> options,
    ILogger<TtlPurgeService>? logger = null,
    TimeProvider? time = null) : BackgroundService
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Type, Exception> _unpurgeable = new();
    private readonly ConcurrentDictionary<Type, bool> _unscoped = new();
    private readonly Lazy<Type[]> _ttlEntities = new(() =>
        KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
            .Where(static t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Where(static t =>
            {
                return EntityDescriptor.TryFor(t, out var descriptor) && descriptor.Ttl is not null;
            })
            .OrderBy(static t => t.FullName ?? t.Name, StringComparer.Ordinal)
            .ToArray());

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled) return;
        if (_ttlEntities.Value.Length == 0) return;

        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = options.Value.Interval;
            if (interval <= TimeSpan.Zero) interval = TimeSpan.FromMinutes(1);
            try
            {
                await Task.Delay(interval, _time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            if (!options.Value.Enabled) continue;
            await PurgeOnce(stoppingToken).ConfigureAwait(false);
        }
    }

    public async Task<long> PurgeOnce(CancellationToken ct = default)
    {
        var entities = _ttlEntities.Value;
        if (entities.Length == 0) return 0;

        var dataService = services.GetService<IDataService>();
        if (dataService is null) return 0;

        var now = EntityContext.Current?.TransactionCoordinator is not null
            ? EntityContext.Clock.GetUtcNow()
            : _time.GetUtcNow();
        var batchSize = Math.Max(1, options.Value.BatchSize);
        long total = 0;

        using var hostScope = AppHost.PushScope(services);

        // Background work has no caller to name a scope, so it runs once inside each scope the host's axes partition rows by.
        async Task Sweep(CancellationToken scopeToken)
        {
            foreach (var entityType in entities)
            {
                scopeToken.ThrowIfCancellationRequested();
                // The Entity's generated operations resolve its repository under its own key type, so no generic method is
                // closed over the key at run time (ARCH-0150).
                total += await PurgeEntity(entityType, async token =>
                    EntityOperations.For(entityType).GetRepositoryUntyped(dataService) is ITtlPurgeableRepository purgeable
                        ? await purgeable.PurgeExpired(now, batchSize, token).ConfigureAwait(false)
                        : 0, scopeToken).ConfigureAwait(false);
            }
        }

        if (services.GetService<IMaintenanceScopes>() is { } scopes)
            await scopes.ForEach(Sweep, ct).ConfigureAwait(false);
        else
            await Sweep(ct).ConfigureAwait(false);

        return total;
    }

    /// <summary>
    /// Purges one Entity. A transient failure is reported at Warning and retried on the next interval. A failure that can
    /// never heal (the runtime is missing code for the Entity under NativeAOT, or the store does not support the purge) is
    /// reported once at Error with the correction, and the Entity is not retried (ARCH-0150).
    /// </summary>
    internal async Task<long> PurgeEntity(Type entityType, Func<CancellationToken, Task<long>> purge, CancellationToken ct)
    {
        if (_unpurgeable.ContainsKey(entityType)) return 0;
        try
        {
            return await purge(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (ScopeRequiredException ex)
        {
            // The Entity's rows are partitioned by an axis the maintenance scope did not supply, so they cannot be purged
            // here. Retried each pass (a scope may appear), reported once.
            if (_unscoped.TryAdd(entityType, true))
            {
                logger?.LogWarning(ex,
                    "TTL purge cannot reach entity {EntityType}: {Failure} Its expired rows stay in storage until the purge runs " +
                    "inside that scope; register an IMaintenanceScopes that yields it (Koan.Tenancy does for tenants).",
                    entityType.Name, ex.Message);
            }

            return 0;
        }
        catch (Exception ex) when (Axes.DataAxisPreflight.IsMissingRuntimeCode(ex))
        {
            if (_unpurgeable.TryAdd(entityType, ex))
            {
                logger?.LogError(ex,
                    "TTL purge cannot run for entity {EntityType} and is stopped for it: {Failure}. Its expired rows stay " +
                    "readable. Under NativeAOT, compile the assembly that declares the Entity with the Koan registry source " +
                    "generator (Koan.Core.Registry.Generators); otherwise route the Entity to a store that supports TTL purge " +
                    "(ARCH-0150).",
                    entityType.Name, ex.Message);
            }

            return 0;
        }
        catch (Exception ex)
        {
            // A failed purge leaves expired rows readable, so it is never quiet: one Entity's failure does not stop the
            // others, and it is reported where operators look.
            logger?.LogWarning(ex, "TTL purge failed for entity {EntityType}; its expired rows remain until a later purge succeeds.", entityType.Name);
            return 0;
        }
    }

    /// <summary>Whether the purge stopped for <paramref name="entityType"/> after a failure that cannot heal.</summary>
    internal bool IsStopped(Type entityType) => _unpurgeable.ContainsKey(entityType);
}
