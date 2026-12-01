using System.Text.Json;
using Koan.Data.Core.Outbox;

namespace Koan.Tests.MultiNodeContention.Support;

/// <summary>The outbox payload every spec writes: a JSON string naming the work, so a delivery says which work it was.</summary>
internal static class OutboxProbe
{
    public const string Kind = "multinode-contention.probe";

    public static string Payload(string marker) => JsonSerializer.Serialize(marker);

    public static string Marker(KoanOutboxEntry entry) => JsonSerializer.Deserialize<string>(entry.PayloadJson) ?? "";
}

/// <summary>
/// Every delivery from every replica, in one place: which work, and which replica's handler ran it. A waiter completes
/// once each of its markers has been delivered at least once; counting how often is the assertion's job.
/// </summary>
internal sealed class DeliveryRecorder
{
    private readonly object _gate = new();
    private readonly Dictionary<string, List<string>> _deliveries = new(StringComparer.Ordinal);
    private readonly List<Waiter> _waiters = [];

    public void Record(string marker, string replica)
    {
        lock (_gate)
        {
            if (!_deliveries.TryGetValue(marker, out var by)) _deliveries[marker] = by = [];
            by.Add(replica);
            _waiters.RemoveAll(waiter => waiter.TryComplete(_deliveries));
        }
    }

    public Task WhenDelivered(IReadOnlyCollection<string> markers)
    {
        var waiter = new Waiter(markers);
        lock (_gate)
        {
            if (!waiter.TryComplete(_deliveries)) _waiters.Add(waiter);
        }

        return waiter.Task;
    }

    public IReadOnlyList<string> Missing(IEnumerable<string> markers)
    {
        lock (_gate) return markers.Where(marker => !_deliveries.ContainsKey(marker)).ToArray();
    }

    /// <summary>Each delivered marker with the replicas that delivered it, one entry per delivery.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Snapshot()
    {
        lock (_gate)
        {
            return _deliveries.ToDictionary(
                static pair => pair.Key,
                static pair => (IReadOnlyList<string>)pair.Value.ToArray(),
                StringComparer.Ordinal);
        }
    }

    private sealed class Waiter(IReadOnlyCollection<string> markers)
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Task => _done.Task;

        public bool TryComplete(Dictionary<string, List<string>> deliveries)
        {
            if (!markers.All(deliveries.ContainsKey)) return false;
            _done.TrySetResult();
            return true;
        }
    }
}

/// <summary>A live replica's handler: records the delivery and returns, so the processor settles (deletes) the entry.</summary>
internal sealed class RecordingOutboxHandler(string replica, DeliveryRecorder recorder) : IKoanOutboxHandler
{
    public string Kind => OutboxProbe.Kind;

    public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        recorder.Record(OutboxProbe.Marker(entry), replica);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The handler of a replica that dies mid-dispatch: it reports that it was handed the claimed entry and then never
/// returns, so its replica neither completes nor settles the delivery - exactly what a killed process leaves behind.
/// </summary>
internal sealed class CrashingOutboxHandler : IKoanOutboxHandler
{
    private readonly TaskCompletionSource<KoanOutboxEntry> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _never = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _dispatches;

    public string Kind => OutboxProbe.Kind;

    /// <summary>The entry as the dying replica claimed it.</summary>
    public Task<KoanOutboxEntry> Entered => _entered.Task;

    public int Dispatches => Volatile.Read(ref _dispatches);

    public Task DispatchAsync(KoanOutboxEntry entry, CancellationToken ct)
    {
        Interlocked.Increment(ref _dispatches);
        _entered.TrySetResult(entry);
        return _never.Task;
    }
}
