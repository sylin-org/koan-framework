using Koan.Cache.Abstractions.Stores;
using Koan.Core.Context;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Routing;
using Koan.Cache.Stores;
using Koan.Cache.Identity;

namespace Koan.Cache.Entity;

/// <summary>Executes one bounded, context-stable Entity cache eviction source.</summary>
internal sealed class EntityCacheEvictionCoordinator(
    ICacheSubjectClient writer,
    EntityCachePlan plans,
    KoanContextCarrierRegistry contextCarriers,
    IDataService? data = null)
{
    public async Task<EntityCacheEviction> Evict<TEntity>(
        IAsyncEnumerable<TEntity> entities,
        CancellationToken ct)
        where TEntity : class, Koan.Data.Abstractions.IEntity
    {
        ArgumentNullException.ThrowIfNull(entities);

        // Resolve applicability and capture every ambient key axis before deferred enumeration begins.
        var shape = EntityOperations.For(typeof(TEntity));
        var plan = plans.Require(typeof(TEntity));
        var capturedDataContext = EntityContext.Current;
        var capturedCarriers = contextCarriers.Capture();
        string? routeNamespace;
        using (EnterContext(capturedDataContext, capturedCarriers))
            routeNamespace = (ResolveRepository(data, shape) as IDataRouteBoundRepository)?.RouteNamespace
                ?? DataRouteOperationContext.CurrentNamespace;
        var enumerated = 0L;
        var removed = 0L;
        var absent = 0L;
        var skipped = 0L;
        var failed = 0L;
        var sourceCompleted = false;
        var enumerating = true;
        var currentConfirmed = false;

        EntityCacheEviction Snapshot()
            => new(typeof(TEntity), enumerated, removed, absent, skipped, failed, sourceCompleted);

        try
        {
            using var operationContext = EnterContext(capturedDataContext, capturedCarriers);
            await foreach (var entity in entities.WithCancellation(ct).ConfigureAwait(false))
            {
                enumerating = false;
                currentConfirmed = false;
                enumerated++;

                var id = EntityDescriptor.For<TEntity>().GetId(entity);
                if (IsDefaultKey(id, shape))
                {
                    skipped++;
                    currentConfirmed = true;
                    enumerating = true;
                    continue;
                }

                if (!plan.TryBuildKey(entity, id, capturedDataContext, routeNamespace, out var key))
                {
                    throw new InvalidOperationException(
                        $"Cache policy for '{typeof(TEntity).Name}' could not resolve key template " +
                        $"'{plan.Policy.KeyTemplate}' from the supplied Entity and captured context.");
                }

                bool existed;
                using (EnterContext(capturedDataContext, capturedCarriers))
                {
                    existed = await writer.Remove(key, typeof(TEntity), ct).ConfigureAwait(false);
                }

                if (existed)
                {
                    removed++;
                }
                else
                {
                    absent++;
                }

                currentConfirmed = true;
                enumerating = true;
            }

            sourceCompleted = true;
            return Snapshot();
        }
        catch (EntityCacheEvictionException)
        {
            throw;
        }
        catch (EntityCacheEvictionCanceledException)
        {
            throw;
        }
        catch (OperationCanceledException error) when (ct.IsCancellationRequested)
        {
            if (!enumerating && !currentConfirmed)
            {
                failed++;
            }

            throw new EntityCacheEvictionCanceledException(
                $"Cache eviction for '{typeof(TEntity).Name}' was canceled; the outcome reports the confirmed prefix.",
                Snapshot(),
                error,
                ct);
        }
        catch (Exception error)
        {
            if (!enumerating && !currentConfirmed)
            {
                failed++;
            }

            var failure = enumerating
                ? EntityCacheEvictionException.FailureKind.SourceFailed
                : EntityCacheEvictionException.FailureKind.EvictionFailed;
            var message = failure == EntityCacheEvictionException.FailureKind.SourceFailed
                ? $"The cache eviction source for '{typeof(TEntity).Name}' failed after {removed + absent} confirmed removal(s)."
                : $"Cache eviction for '{typeof(TEntity).Name}' failed at source ordinal {Math.Max(0, enumerated - 1)}; " +
                  "the outcome reports confirmed removals only.";
            throw new EntityCacheEvictionException(failure, message, Snapshot(), error);
        }
    }

    // ARCH-0150: the routed repository is reached through the Entity's generated operations, so a value-type key
    // (Entity<Guid>, Entity<long>) keeps native code under NativeAOT; no MakeGenericMethod over the key.
    private static object? ResolveRepository(IDataService? data, EntityOperations shape)
        => data is null ? null : shape.GetRepositoryUntyped(data);

    private static bool IsDefaultKey(object? id, EntityOperations shape)
    {
        if (id is null) return true;
        return EntityDescriptor.For(shape.EntityType).KeyType.IsValueType && Equals(id, shape.Accept(DefaultKeyProbe.Instance));
    }

    /// <summary>The Entity's <c>default(TKey)</c>, boxed, without <c>Activator.CreateInstance</c> over the key type.</summary>
    private sealed class DefaultKeyProbe : IEntityKeyVisitor<object?>
    {
        public static readonly DefaultKeyProbe Instance = new();

        public object? Visit<TEntity, TKey>()
            where TEntity : class, Koan.Data.Abstractions.IEntity<TKey>
            where TKey : notnull
            => default(TKey);
    }

    private IDisposable EnterContext(
        EntityContext.ContextState? dataContext,
        IReadOnlyDictionary<string, string>? carriers)
    {
        var carrierScope = contextCarriers.Restore(carriers, ContextIngressTrust.HostTrusted);
        try
        {
            var dataScope = dataContext is null
                ? KoanContext.Suppress<EntityContext.ContextState>()
                : KoanContext.Push(dataContext);
            return new ContextScope(dataScope, carrierScope);
        }
        catch
        {
            carrierScope.Dispose();
            throw;
        }
    }

    private sealed class ContextScope(IDisposable data, IDisposable carriers) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            try
            {
                data.Dispose();
            }
            finally
            {
                carriers.Dispose();
            }
        }
    }
}
