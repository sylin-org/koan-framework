using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Data.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Communication;

/// <summary>
/// The type-scoped event gateway for one Entity kind. Lambda-based handlers registered here feed
/// into the same binding pipeline as discovered <c>IHandleEntityEvent&lt;TEntity,TEvent&gt;</c>
/// classes — this is sugar for the common one-handler-one-lambda case, not a parallel mechanism.
/// Present whenever <c>Sylin.Koan.Communication</c> is referenced.
/// </summary>
public readonly struct EventGateway<TModel>
    where TModel : class, IEntity
{
    /// <summary>
    /// Register a handler for one event type on this Entity kind. The handler receives the Entity
    /// snapshot, the occurrence metadata, and the strongly-typed event details. A null return from
    /// the filter function filters the occurrence (same semantics as <c>IHandleEntityEvent.Where</c>).
    /// Must be called before the host starts (composition time), so the binding pipeline sees it.
    /// </summary>
    public EventGateway<TModel> On<TEvent>(
        Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task> handler,
        Func<TModel, EventOccurrence<TEvent>, bool>? where = null)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventSubscriptionRegistry.Add<TModel, TEvent>(handler, where);
        return this;
    }

    /// <summary>Remove every gateway-registered handler for this Entity kind. Intended for test isolation.</summary>
    public EventGateway<TModel> Reset()
    {
        EventSubscriptionRegistry.Reset<TModel>();
        return this;
    }
}

/// <summary>
/// Host-scoped catalog of gateway-registered event handlers. Consumed by
/// <c>CommunicationHandlerCatalog</c> at host build/resolution time to produce lambda bindings
/// that enter the same binding pipeline as discovered handler classes.
/// </summary>
internal sealed class EventSubscriptionCatalog
{
    private readonly ConcurrentDictionary<(Type Model, Type Event), List<object>> _handlers = new();

    public void Add<TModel, TEvent>(
        Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task> handler,
        Func<TModel, EventOccurrence<TEvent>, bool>? where)
        where TModel : class, IEntity
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        var key = (typeof(TModel), typeof(TEvent));
        var list = _handlers.GetOrAdd(key, static _ => new List<object>());
        lock (list)
        {
            list.Add((handler, where));
        }
    }

    public IReadOnlyList<(Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task>, Func<TModel, EventOccurrence<TEvent>, bool>?)>
        Get<TModel, TEvent>()
        where TModel : class, IEntity
        where TEvent : class
    {
        if (!_handlers.TryGetValue((typeof(TModel), typeof(TEvent)), out var list)) return [];
        lock (list)
        {
            return list.Select(static h => ((Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task>, Func<TModel, EventOccurrence<TEvent>, bool>?))h).ToArray();
        }
    }

    public IEnumerable<(Type Model, Type Event)> Registrations =>
        _handlers.Keys.Select(static k => (k.Model, k.Event)).ToArray();

    public void Reset<TModel>()
    {
        foreach (var key in _handlers.Keys.Where(static k => k.Model == typeof(TModel)).ToList())
            _handlers.TryRemove(key, out _);
    }

    public static EventSubscriptionCatalog CreateSeededFrom(EventSubscriptionCatalog source)
    {
        var catalog = new EventSubscriptionCatalog();
        foreach (var entry in source._handlers)
        {
            lock (entry.Value)
            {
                if (entry.Value.Count > 0)
                {
                    catalog._handlers[entry.Key] = [.. entry.Value];
                }
            }
        }
        return catalog;
    }
}

internal static class EventSubscriptionRegistry
{
    private static readonly EventSubscriptionCatalog FallbackCatalog = new();

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static EventSubscriptionCatalog Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    public static void Add<TModel, TEvent>(
        Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task> handler,
        Func<TModel, EventOccurrence<TEvent>, bool>? where)
        where TModel : class, IEntity
        where TEvent : class
        => Current().Add(handler, where);

    public static IReadOnlyList<(Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task>, Func<TModel, EventOccurrence<TEvent>, bool>?)>
        Get<TModel, TEvent>()
        where TModel : class, IEntity
        where TEvent : class
        => Current().Get<TModel, TEvent>();

    public static IEnumerable<(Type Model, Type Event)> Registrations => Current().Registrations;

    public static void Reset<TModel>() => Current().Reset<TModel>();

    private static EventSubscriptionCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = EventSubscriptionCatalog.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static EventSubscriptionCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(EventSubscriptionCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<EventSubscriptionCatalog>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out EventSubscriptionCatalog? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(EventSubscriptionCatalog)) as EventSubscriptionCatalog;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}

