using System.Collections.Concurrent;
using Koan.Data.Core.Model;

namespace Koan.Jobs;

/// <summary>
/// Per-host catalog of code-first schedules registered through the type gateway
/// (<c>MyJob.Jobs.Schedule(action, expression)</c>) — the runtime twin of <c>[JobAction(Schedule = "…")]</c>. Declared while the host composes and read by the
/// scheduler it is injected into.
/// </summary>
internal sealed class JobScheduleCatalog
{
    private readonly ConcurrentDictionary<Type, ConcurrentDictionary<string, string>> _schedules = new();

    public void Register<T>(string action, string expression)
        where T : Entity, IKoanJob<T>
    {
        ArgumentNullException.ThrowIfNull(action);   // "" is the default single-action token, same as Submit("")
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);

        var perType = _schedules.GetOrAdd(typeof(T), static _ => new(StringComparer.Ordinal));
        if (perType.TryGetValue(action, out var existing))
        {
            if (string.Equals(existing, expression, StringComparison.OrdinalIgnoreCase))
                return;   // idempotent re-entry — fluent configuration may run more than once per host
            throw new InvalidOperationException(
                $"A schedule for '{typeof(T).Name}.{action}' is already registered as '{existing}'; " +
                $"refusing to replace it with '{expression}'. One cadence per action — change the registration, not the rule.");
        }
        if (!perType.TryAdd(action, expression))
        {
            throw new InvalidOperationException(
                $"A schedule for '{typeof(T).Name}.{action}' was registered concurrently; " +
                "keep schedule composition on one host-configuration path.");
        }
    }

    public IEnumerable<(string Action, string Expression)> For(Type workType)
        => _schedules.TryGetValue(workType, out var perType)
            ? perType.Select(static kv => (kv.Key, kv.Value)).ToArray()
            : [];
}
