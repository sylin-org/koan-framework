namespace Koan.Jobs;

internal sealed record EntityScheduleEntry(
    string Id,
    Type EntityType,
    string Schedule,
    Func<IServiceProvider, CancellationToken, Task> Execute);

/// <summary>
/// Per-host catalog of entity-first recurring schedules declared through <c>TEntity.Schedule.Every(...)</c> while the
/// host composes, and read by the scheduler it is injected into.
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
}
