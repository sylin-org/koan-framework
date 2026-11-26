using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Jobs;

/// <summary>
/// Host-scoped catalog of code-first schedules registered through the type gateway
/// (<c>MyJob.Jobs.Schedule(action, expression)</c>) — the runtime twin of <c>[JobAction(Schedule = "…")]</c>.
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

    public void Reset<T>() where T : Entity, IKoanJob<T>
        => _schedules.TryRemove(typeof(T), out _);

    public static JobScheduleCatalog CreateSeededFrom(JobScheduleCatalog source)
    {
        var catalog = new JobScheduleCatalog();
        foreach (var entry in source._schedules)
        {
            catalog._schedules[entry.Key] = new ConcurrentDictionary<string, string>(entry.Value, StringComparer.Ordinal);
        }
        return catalog;
    }
}

/// <summary>
/// Host-owned composition router for code-first job schedules (<c>KoanCompositionScope</c> -> <c>AppHost.Current</c> -> fallback).
/// </summary>
internal static class JobScheduleRegistry
{
    private static readonly JobScheduleCatalog FallbackCatalog = new();

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static JobScheduleCatalog Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    public static void Register<T>(string action, string expression)
        where T : Entity, IKoanJob<T>
        => Current().Register<T>(action, expression);

    public static IEnumerable<(string Action, string Expression)> For(Type workType)
        => Current().For(workType);

    public static void Reset<T>() where T : Entity, IKoanJob<T>
        => Current().Reset<T>();

    private static JobScheduleCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = JobScheduleCatalog.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static JobScheduleCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(JobScheduleCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<JobScheduleCatalog>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out JobScheduleCatalog? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(JobScheduleCatalog)) as JobScheduleCatalog;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
