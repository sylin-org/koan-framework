using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Koan.Core.Composition;
using Koan.Core.Hosting.App;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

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
/// Host-scoped per-closed-type observer catalog. Pure projection: fired after the durable write, never on it.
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

    public void Reset<TModel>()
        where TModel : Entity, IKoanJob<TModel>
        => _observers.TryRemove(typeof(TModel).FullName!, out _);

    public static JobEventCatalog CreateSeededFrom(JobEventCatalog source)
    {
        var catalog = new JobEventCatalog();
        foreach (var entry in source._observers)
        {
            lock (entry.Value)
            {
                if (entry.Value.Count > 0)
                {
                    catalog._observers[entry.Key] = [.. entry.Value];
                }
            }
        }
        return catalog;
    }
}

/// <summary>
/// Host-owned composition router for job lifecycle observers (<c>KoanCompositionScope</c> -> <c>AppHost.Current</c> -> fallback).
/// </summary>
internal static class JobEventRegistry
{
    private static readonly JobEventCatalog FallbackCatalog = new();

    public static void EnsureAttached(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _ = Attach(services);
    }

    public static JobEventCatalog Current()
    {
        if (KoanCompositionScope.TryGetServices(out var services))
            return Attach(services);
        if (TryGetService(AppHost.Current, out var hostCatalog))
            return hostCatalog;
        return FallbackCatalog;
    }

    public static void Add<TModel>(JobEventKind kind, Action<JobEvent<TModel>> handler)
        where TModel : Entity, IKoanJob<TModel>
        => Current().Add(kind, handler);

    public static void Publish(string workType, JobEventKind kind, object? model, JobRecord record, string? error = null)
        => Current().Publish(workType, kind, model, record, error);

    public static void Reset<TModel>()
        where TModel : Entity, IKoanJob<TModel>
        => Current().Reset<TModel>();

    private static JobEventCatalog Attach(IServiceCollection services)
    {
        var catalog = FindAttached(services);
        if (catalog is not null) return catalog;
        catalog = JobEventCatalog.CreateSeededFrom(FallbackCatalog);
        services.AddSingleton(catalog);
        return catalog;
    }

    private static JobEventCatalog? FindAttached(IServiceCollection services)
        => services.Where(static descriptor => descriptor.ServiceType == typeof(JobEventCatalog))
            .Select(static descriptor => descriptor.ImplementationInstance)
            .OfType<JobEventCatalog>()
            .LastOrDefault();

    private static bool TryGetService(IServiceProvider? services, [NotNullWhen(true)] out JobEventCatalog? catalog)
    {
        catalog = null;
        if (services is null) return false;
        try
        {
            catalog = services.GetService(typeof(JobEventCatalog)) as JobEventCatalog;
            return catalog is not null;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }
}
