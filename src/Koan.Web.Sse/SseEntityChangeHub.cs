using System.Collections.Concurrent;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Pipeline;
using Koan.Web.Sse.Options;
using Microsoft.Extensions.Options;

namespace Koan.Web.Sse;

/// <summary>
/// Maintains one bounded <see cref="SseHub{T}"/> per <see cref="StreamChangesAttribute"/>-marked entity type.
/// </summary>
internal sealed class SseEntityChangeHub(IOptions<KoanSseOptions> options)
{
    private readonly IOptions<KoanSseOptions> _options = options ?? throw new ArgumentNullException(nameof(options));
    private readonly ConcurrentDictionary<Type, SseHub<EntityChange>> _hubs = new();

    public SseHub<EntityChange> For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return _hubs.GetOrAdd(entityType, _ => new SseHub<EntityChange>(_options));
    }

    public void Publish(EntityChange change)
    {
        HashSet<Type>? visited = null;
        for (var type = change.EntityType; type is not null && typeof(IEntity).IsAssignableFrom(type); type = type.BaseType)
        {
            if (!type.IsDefined(typeof(StreamChangesAttribute), inherit: true))
            {
                break;
            }

            visited ??= new HashSet<Type>();
            if (visited.Add(type) && _hubs.TryGetValue(type, out var hub))
            {
                hub.Publish(change);
            }
        }
    }
}
