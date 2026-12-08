using System.Collections.Concurrent;
using Koan.Data.Core.Model;

namespace Koan.Jobs;

/// <summary>The lifecycle moments a job passes through. Past participles — they observe, never intervene.</summary>
public enum JobEventKind
{
    Claimed,
    Completed,
    Failed,
    DeadLettered,
    Rescheduled,
    Cancelled,
    Stalled,
    Abandoned,
    Enqueued,
}

/// <summary>
/// One lifecycle moment for one job. <see cref="Model"/> is the typed work item when the pipeline
/// has it loaded; handlers observe — they never participate in settlement, and a throwing handler
/// is swallowed by design.
/// </summary>
public sealed class JobEvent<TModel>
    where TModel : Entity, IKoanJob<TModel>
{
    public required JobEventKind Kind { get; init; }
    public required JobRecord Record { get; init; }
    public TModel? Model { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Per-host per-closed-type observer catalog, declared while the host composes (<c>MyJob.Jobs.OnCompleted(...)</c>)
/// and read by the orchestrator it is injected into. Pure projection: fired after the durable write, never on it.
/// </summary>
internal sealed class JobEventCatalog
{
    private readonly record struct Observer(JobEventKind Kind, Action<object?, JobRecord, string?> Invoke);

    private readonly ConcurrentDictionary<string, List<Observer>> _observers = new(StringComparer.Ordinal);

    public void Add<TModel>(JobEventKind kind, Action<JobEvent<TModel>> handler)
        where TModel : Entity, IKoanJob<TModel>
    {
        ArgumentNullException.ThrowIfNull(handler);
        var list = _observers.GetOrAdd(typeof(TModel).FullName!, static _ => new List<Observer>());
        lock (list)
        {
            list.Add(new Observer(kind, (model, record, error) =>
                handler(new JobEvent<TModel> { Kind = kind, Record = record, Model = model as TModel, Error = error })));
        }
    }

    public void Publish(string workType, JobEventKind kind, object? model, JobRecord record, string? error = null)
    {
        if (!_observers.TryGetValue(workType, out var list)) return;
        Observer[] snapshot;
        lock (list)
        {
            snapshot = [.. list];
        }

        foreach (var observer in snapshot)
        {
            if (observer.Kind != kind) continue;
            try
            {
                observer.Invoke(model, record.Clone(), error);
            }
            catch
            {
                // Observers are projections: a throwing handler can never affect settlement.
            }
        }
    }
}
