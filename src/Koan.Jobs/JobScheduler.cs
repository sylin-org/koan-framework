using System.Collections.Concurrent;
using Cronos;
using Koan.Core.Hosting.App;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Koan.Jobs;

/// <summary>
/// The recurring initiator (JOBS-0005 §6). Scheduling is separated from jobs: a scheduled action does not park —
/// the scheduler <b>submits a fresh job on its cadence</b>, going through the normal claim/run/settle path.
/// Recurrence comes from re-submitting; overlap is collapsed by coalescing (a stable <c>[JobIdempotent]</c> key).
/// One engine subsumes the legacy reaper (<c>@continuous</c> reclaim), boot recovery (<c>@boot</c>), and recurring
/// reconciles. Every submit is a type-level <see cref="IJobCoordinator.TriggerAsync"/> against the per-type singleton.
/// The worker ticks it on its own timer (JOBS-0010), so a submission it makes never wakes it.
/// </summary>
internal sealed class JobScheduler
{
    private readonly IJobCoordinator _coordinator;
    private readonly IJobLedger _ledger;
    private readonly JobTypeRegistry _registry;
    private readonly JobOrchestrator _orchestrator;
    private readonly JobsOptions _options;
    private readonly TimeProvider _clock;
    private readonly ILogger<JobScheduler> _logger;
    private readonly JobScheduleCatalog _schedules;
    private readonly EntityScheduleCatalog _entitySchedules;
    private readonly IServiceScopeFactory? _scopes;
    private readonly Dictionary<(string Type, string Action), DateTimeOffset> _lastRun = new();
    private readonly Dictionary<(string Type, string Action), string> _continuousRun = new();
    private readonly Dictionary<string, DateTimeOffset> _entityLastRun = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, CronExpression?> _cronCache = new(StringComparer.Ordinal);

    public JobScheduler(IJobCoordinator coordinator, IJobLedger ledger, JobTypeRegistry registry, JobOrchestrator orchestrator,
        IOptions<JobsOptions> options, TimeProvider clock, ILogger<JobScheduler> logger,
        JobScheduleCatalog? schedules = null, EntityScheduleCatalog? entitySchedules = null, IServiceScopeFactory? scopes = null)
    {
        _coordinator = coordinator;
        _ledger = ledger;
        _registry = registry;
        _orchestrator = orchestrator;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _schedules = schedules ?? JobScheduleRegistry.Current();
        _entitySchedules = entitySchedules ?? EntityScheduleRegistry.Current();
        _scopes = scopes;
    }

    /// <summary>Reclaim Running jobs whose lease lapsed (the reaper).</summary>
    public Task ReapAsync(CancellationToken ct = default) => _orchestrator.ReapAsync(ct);

    /// <summary>Boot recovery: reclaim anything left mid-flight by a crash. The ledger is the truth, so reaping the
    /// lapsed-lease set is the whole job.</summary>
    public Task RecoverAsync(CancellationToken ct = default) => ReapAsync(ct);

    /// <summary>Submit each <c>@boot</c> action once (called at startup). Union of attribute-declared and
    /// gateway-registered schedules (<c>MyJob.Jobs.Schedule</c>, JOBS gateway pilot).</summary>
    public async Task SubmitBootActionsAsync(CancellationToken ct = default)
    {
        foreach (var binding in _registry.All)
            foreach (var (_, action, schedule) in ScheduledFor(binding))
                if (ParseSchedule(schedule).Kind == ScheduleKind.Boot)
                    await _coordinator.TriggerAsync(binding.WorkType, action, ct);

        foreach (var entry in _entitySchedules.All())
            if (ParseSchedule(entry.Schedule).Kind == ScheduleKind.Boot)
                await ExecuteEntityScheduleAsync(entry, ct);
    }

    /// <summary>Submit a fresh job for every scheduled action whose cadence is due. The worker calls this each tick;
    /// tests call it explicitly. First fire is immediate; thereafter gated by the interval. <c>@continuous</c> re-arms
    /// only after its previous run settled, and no sooner than one <c>PollInterval</c> after its previous fire — one
    /// ledger row per settled run, never one per tick (JOBS-0010).</summary>
    public async Task TriggerDueAsync(CancellationToken ct = default)
    {
        var now = _clock.GetUtcNow();
        foreach (var binding in _registry.All)
            foreach (var (_, action, schedule) in ScheduledFor(binding))
                await FireIfDueAsync(binding, action, schedule, now, ct);

        foreach (var entry in _entitySchedules.All())
            await FireEntityScheduleIfDueAsync(entry, now, ct);
    }

    /// <summary>Attribute-declared schedules plus code-first gateway registrations for one job type.</summary>
    private IEnumerable<(string WorkType, string Action, string Schedule)> ScheduledFor(JobTypeBinding binding)
    {
        foreach (var action in binding.ScheduledActions(_options))
            yield return (binding.WorkType, action.Action, action.Schedule!);
        foreach (var (action, expression) in _schedules.For(binding.ClrType))
            yield return (binding.WorkType, action, expression);
    }

    private async Task FireIfDueAsync(JobTypeBinding binding, string action, string schedule, DateTimeOffset now, CancellationToken ct)
    {
        var (kind, interval) = ParseSchedule(schedule);
        if (kind is ScheduleKind.Boot or ScheduleKind.None) return;

        var key = (binding.WorkType, action);

        if (kind is ScheduleKind.Cron)
        {
            var cron = GetCron(schedule);
            if (cron is null)
            {
                _logger.LogWarning("Invalid cron schedule '{Schedule}' on {Type}.{Action}; skipping.",
                    schedule, binding.WorkType, action);
                return;
            }
            // Baseline on first sight (cron fires at its scheduled time, not at startup), then fire once the
            // next occurrence after the last fire has passed (missed occurrences are not replayed).
            if (!_lastRun.TryGetValue(key, out var lastCron)) { _lastRun[key] = now; return; }
            var next = cron.GetNextOccurrence(lastCron.UtcDateTime);
            if (next is not { } occurrence || now.UtcDateTime < occurrence) return;
            _lastRun[key] = now;
            await _coordinator.TriggerAsync(binding.WorkType, action, ct);
            return;
        }

        if (kind is ScheduleKind.Continuous)
        {
            if (_lastRun.TryGetValue(key, out var fired) && now - fired < _options.PollInterval) return;
            if (_continuousRun.TryGetValue(key, out var previous) && await _ledger.Get(previous, ct) is { IsTerminal: false })
                return;   // the previous run has not settled: a pump never queues behind itself
            _lastRun[key] = now;
            _continuousRun[key] = (await _coordinator.TriggerAsync(binding.WorkType, action, ct)).JobId;
            return;
        }

        if (_lastRun.TryGetValue(key, out var last) && now - last < interval) return;
        _lastRun[key] = now;
        await _coordinator.TriggerAsync(binding.WorkType, action, ct);
    }

    private async Task FireEntityScheduleIfDueAsync(EntityScheduleEntry entry, DateTimeOffset now, CancellationToken ct)
    {
        var (kind, interval) = ParseSchedule(entry.Schedule);
        if (kind is ScheduleKind.Boot or ScheduleKind.None) return;

        if (kind is ScheduleKind.Cron)
        {
            var cron = GetCron(entry.Schedule);
            if (cron is null)
            {
                _logger.LogWarning("Invalid cron schedule '{Schedule}' on {Type}.Schedule; skipping.",
                    entry.Schedule, entry.EntityType.Name);
                return;
            }

            if (!_entityLastRun.TryGetValue(entry.Id, out var lastCron))
            {
                _entityLastRun[entry.Id] = now;
                return;
            }

            var next = cron.GetNextOccurrence(lastCron.UtcDateTime);
            if (next is not { } occurrence || now.UtcDateTime < occurrence) return;
            _entityLastRun[entry.Id] = now;
            await ExecuteEntityScheduleAsync(entry, ct);
            return;
        }

        if (_entityLastRun.TryGetValue(entry.Id, out var last) && now - last < interval) return;
        _entityLastRun[entry.Id] = now;
        await ExecuteEntityScheduleAsync(entry, ct);
    }

    private async Task ExecuteEntityScheduleAsync(EntityScheduleEntry entry, CancellationToken ct)
    {
        var scopeFactory = _scopes ?? AppHost.Current?.GetService<IServiceScopeFactory>();
        if (scopeFactory is not null)
        {
            using var scope = scopeFactory.CreateScope();
            using var hostScope = AppHost.PushScope(scope.ServiceProvider);
            await entry.ExecuteAsync(scope.ServiceProvider, ct).ConfigureAwait(false);
            return;
        }

        var fallbackServices = AppHost.Current
            ?? throw new InvalidOperationException("Entity.Schedule requires an active Koan host service provider.");
        await entry.ExecuteAsync(fallbackServices, ct).ConfigureAwait(false);
    }

    private CronExpression? GetCron(string schedule)
        => _cronCache.GetOrAdd(schedule, static key =>
        {
            try { return CronExpression.Parse(StripCronWrapper(key)); }
            catch (CronFormatException) { return null; }
        });

    /// <summary>Accept both a bare cron expression (<c>"0 2 * * *"</c>) and a <c>cron(...)</c> wrapper.</summary>
    private static string StripCronWrapper(string s)
    {
        s = s.Trim();
        return s.StartsWith("cron(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(")")
            ? s[5..^1].Trim()
            : s;
    }

    internal enum ScheduleKind { None, Interval, Continuous, Boot, Cron }

    internal static (ScheduleKind Kind, TimeSpan Interval) ParseSchedule(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return (ScheduleKind.None, default);
        if (string.Equals(s, "@boot", StringComparison.OrdinalIgnoreCase)) return (ScheduleKind.Boot, default);
        if (string.Equals(s, "@continuous", StringComparison.OrdinalIgnoreCase)) return (ScheduleKind.Continuous, TimeSpan.Zero);
        if (TimeSpan.TryParse(s, out var ts)) return (ScheduleKind.Interval, ts);
        return (ScheduleKind.Cron, default);
    }
}
