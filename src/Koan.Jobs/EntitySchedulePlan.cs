using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Jobs;

internal sealed record EntityScheduleEntry(
    string Id,
    Type EntityType,
    string Schedule,
    Func<IServiceProvider, CancellationToken, Task> ExecuteAsync);

/// <summary>
/// Host-scoped catalog of entity-first recurring schedules registered through <c>TEntity.Schedule.Every(...)</c>.
/// </summary>
internal sealed class EntityScheduleCatalog
{
    private readonly object _gate = new();
    private readonly Dictionary<Type, List<EntityScheduleEntry>> _entries = new();

    public void Register(EntityScheduleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        lock (_gate)
        {
            if (!_entries.TryGetValue(entry.EntityType, out var list))
            {
                list = [];
                _entries[entry.EntityType] = list;
            }
            list.Add(entry);
        }
    }

    public IReadOnlyList<EntityScheduleEntry> All()
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return [];
            var result = new List<EntityScheduleEntry>();
            foreach (var list in _entries.Values)
            {
                result.AddRange(list);
            }
            return result;
        }
    }

    public void Reset<TEntity>()
    {
        lock (_gate)
        {
            _entries.Remove(typeof(TEntity));
        }
    }

    public static EntityScheduleCatalog CreateSeededFrom(EntityScheduleCatalog source)
    {
        var catalog = new EntityScheduleCatalog();
        lock (source._gate)
        {
            foreach (var (entityType, list) in source._entries)
            {
                catalog._entries[entityType] = [.. list];
            }
        }
        return catalog;
    }
}

/// <summary>
/// Host-owned composition router for <c>TEntity.Schedule.Every(...)</c> declarations
/// (<c>KoanCompositionScope</c> -> <c>AppHost.Current</c> -> fallback).
/// </summary>
internal static class EntityScheduleRegistry
{
    private static readonly EntityScheduleCatalog FallbackCatalog = new();

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static EntityScheduleCatalog Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    public static void Register(EntityScheduleEntry entry)
        => Current().Register(entry);

    public static void Reset<TEntity>()
        => Current().Reset<TEntity>();

    private static EntityScheduleCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = EntityScheduleCatalog.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static EntityScheduleCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(EntityScheduleCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<EntityScheduleCatalog>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out EntityScheduleCatalog? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(EntityScheduleCatalog)) as EntityScheduleCatalog;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
