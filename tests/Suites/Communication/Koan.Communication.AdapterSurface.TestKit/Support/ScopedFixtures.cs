using System.Collections.Concurrent;
using Koan.Data.Core;

namespace Koan.Communication.AdapterSurface.Support;

/// <summary>Fixtures for the scoped-publication conformance (ARCH-0142).</summary>
public static class ScopedFixtures
{
    public sealed record Approved(string Note);

    public sealed class ScopedOrder : Entity, IAmbientExempt
    {
        public string Name { get; set; } = "";
    }

    public sealed class Seen
    {
        public ConcurrentQueue<string> Events { get; } = new();
        public ConcurrentQueue<string> Snapshots { get; } = new();
        public TaskCompletionSource FirstEvent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource FirstSnapshot { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class Handler(Seen seen) : IHandleEntityEvent<ScopedOrder, Approved>
    {
        public Task Handle(ScopedOrder entity, EventOccurrence<Approved> occurrence, CancellationToken ct)
        {
            seen.Events.Enqueue($"{entity.Name}/{occurrence.Details?.Note}");
            seen.FirstEvent.TrySetResult();
            return Task.CompletedTask;
        }
    }

    public sealed class Receiver(Seen seen) : IReceiveEntity<ScopedOrder>
    {
        public Task Receive(ScopedOrder entity, CancellationToken ct)
        {
            seen.Snapshots.Enqueue(entity.Name);
            seen.FirstSnapshot.TrySetResult();
            return Task.CompletedTask;
        }
    }
}
