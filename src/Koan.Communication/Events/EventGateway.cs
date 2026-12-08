using System.Collections.Concurrent;
using Koan.Core.Composition;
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
    /// The registration belongs to the host being composed: call it inside <c>AddKoan(() =&gt; ...)</c>,
    /// an <c>IConfiguredEntity.Configure</c> method or a Koan module registration method. Anywhere else it throws.
    /// </summary>
    public EventGateway<TModel> On<TEvent>(
        Func<TModel, EventOccurrence<TEvent>, CancellationToken, Task> handler,
        Func<TModel, EventOccurrence<TEvent>, bool>? where = null)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        EventSubscriptionRegistry.Declare($"{typeof(TModel).Name}.EventGateway.On").Add(handler, where);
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
}

/// <summary>
/// The owner of a host's <see cref="EventSubscriptionCatalog"/>. A declaration writes into the catalog of the host being
/// composed, and the module attaches one so the built host always resolves it. There is no process catalog.
/// </summary>
internal static class EventSubscriptionRegistry
{
    public static void EnsureAttached(IServiceCollection services)
        => _ = KoanCompositionScope.Attach(services, static () => new EventSubscriptionCatalog());

    public static EventSubscriptionCatalog Declare(string operation)
        => KoanCompositionScope.Declare(operation, static () => new EventSubscriptionCatalog());
}
