using Koan.Data.Core.Pipeline;

namespace Koan.Web.Sse;

/// <summary>
/// Routes committed <see cref="EntityChange"/> notifications into per-entity-type <see cref="SseHub{T}"/> instances.
/// </summary>
internal sealed class SseEntityChangeSink(SseEntityChangeHub hub) : IEntityChangeSink
{
    private readonly SseEntityChangeHub _hub = hub ?? throw new ArgumentNullException(nameof(hub));

    public ValueTask OnChanged(EntityChange change, CancellationToken ct = default)
    {
        _hub.Publish(change);
        return ValueTask.CompletedTask;
    }
}
