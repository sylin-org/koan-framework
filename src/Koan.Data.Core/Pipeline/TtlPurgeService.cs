using System.Collections.Concurrent;
using System.Reflection;
using Koan.Core.Hosting.App;
using Koan.Core.Hosting.Registry;
using Koan.Data.Abstractions;
using Koan.Data.Core.Metadata;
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
    private static readonly ConcurrentDictionary<Type, Func<IDataService, DateTimeOffset, int, CancellationToken, Task<long>>> Purgers = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lazy<Type[]> _ttlEntities = new(() =>
        KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
            .Where(static t => t is { IsClass: true, IsAbstract: false, ContainsGenericParameters: false })
            .Where(static t =>
            {
                try { return TtlPropertyBag.For(t).HasTtl; }
                catch { return false; }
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
            await PurgeOnceAsync(stoppingToken).ConfigureAwait(false);
        }
    }

    public async Task<long> PurgeOnceAsync(CancellationToken ct = default)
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
        foreach (var entityType in entities)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var purger = GetPurger(entityType);
                total += await purger(dataService, now, batchSize, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger?.LogDebug(ex, "TTL purge skipped or failed for entity {EntityType}.", entityType.Name);
            }
        }

        return total;
    }

    private static Func<IDataService, DateTimeOffset, int, CancellationToken, Task<long>> GetPurger(Type entityType) =>
        Purgers.GetOrAdd(entityType, static type =>
        {
            var keyType = KeyTypeOf(type);
            var method = typeof(TtlPurgeService)
                .GetMethod(nameof(PurgeEntityAsync), BindingFlags.NonPublic | BindingFlags.Static)!
                .MakeGenericMethod(type, keyType);
            return (Func<IDataService, DateTimeOffset, int, CancellationToken, Task<long>>)Delegate.CreateDelegate(
                typeof(Func<IDataService, DateTimeOffset, int, CancellationToken, Task<long>>), method);
        });

    private static Task<long> PurgeEntityAsync<TEntity, TKey>(
        IDataService dataService,
        DateTimeOffset now,
        int batchSize,
        CancellationToken ct)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        var repo = dataService.GetRepository<TEntity, TKey>();
        return repo is ITtlPurgeableRepository purgeable
            ? purgeable.PurgeExpiredAsync(now, batchSize, ct)
            : Task.FromResult(0L);
    }

    private static Type KeyTypeOf(Type entityType) =>
        entityType.GetInterfaces()
            .Single(static contract => contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEntity<>))
            .GetGenericArguments()[0];
}
