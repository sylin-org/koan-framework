using System.Collections.Concurrent;
using Koan.Core;
using Koan.Core.Hosting.Registry;
using Koan.Core.Observability.Health;
using Koan.Core.Scope;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Microsoft.Extensions.Options;

namespace Koan.Data.Core.Lexical;

/// <summary>
/// Reports, per entity that declares a lexical index, whether the routed store's index is current: it covers every
/// row, or rows that existed before the declaration still wait for a rebuild. Readiness is where a store's actual
/// state is read (DATA-0158 reports the journal mode each database holds the same way); the startup facts carry the
/// declaration and the elected provider. Inert when no entity declares one.
///
/// <para>A probe never runs an unbounded read. Currency is measured by <c>Status</c>, which counts the container, so
/// the contributor measures each entity at most once per <see cref="DataRuntimeOptions.LexicalReadinessInterval"/>
/// and answers the last measurement in between; the interval and the time of the measurement are in the report.
/// <c>Entity.SearchIndex.Status()</c> called by an application is always exact.</para>
///
/// <para>An entity whose reads require a segment (a tenant-scoped entity) has no index a host-wide probe may read: the
/// probe holds no tenant, and each tenant's rows are that tenant's to count. Its currency is reported as unmeasured, and
/// the report is Unknown rather than Degraded while every index the probe can read is current; the application measures
/// it on demand with <c>Entity.SearchIndex.Status()</c> inside the segment (DATA-0162).</para>
/// </summary>
internal sealed class LexicalIndexHealthContributor(
    IServiceProvider services,
    IOptions<DataRuntimeOptions> options,
    TimeProvider? time = null) : IHealthContributor
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly ConcurrentDictionary<Type, Observation> _observations = new();
    private readonly Lazy<Type[]> _entities = new(() => KoanRegistry.GetDiscoveredImplementors(typeof(IEntity))
        .Where(static type => type.IsClass && !type.IsAbstract && !type.ContainsGenericParameters)
        .Where(static type => Model.EntityDescriptor.TryFor(type, out var descriptor) && descriptor.Lexical is not null)
        .OrderBy(static type => type.FullName ?? type.Name, StringComparer.Ordinal)
        .ToArray());
    private int _measurements;

    public string Name => "data:lexical";

    public bool IsCritical => false;

    /// <summary>How many times a probe measured an entity's index (ran its counts); the spec seam for the bound.</summary>
    internal int Measurements => Volatile.Read(ref _measurements);

    public async Task<HealthReport> Check(CancellationToken ct = default)
    {
        var entities = _entities.Value;
        if (entities.Length == 0)
            return new HealthReport(Name, HealthState.Unknown, "No entity declares a lexical index", null, null);

        var interval = options.Value.LexicalReadinessInterval;
        var now = _time.GetUtcNow();
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);
        var stale = new List<string>();
        var segmented = new List<string>();
        var checkedEntities = new List<string>();
        foreach (var type in entities)
        {
            var name = type.Name;
            var observation = await Observe(type, now, interval, ct).ConfigureAwait(false);
            if (!observation.KeepsNativeIndex && observation.Error is null && !observation.Segmented)
            {
                // Stores without DataCaps.Query.Lexical (Mongo, InMemory, Json, SqlServer) use portable filter search
                // and do not keep a native FTS index; never report them as degraded/unkept.
                continue;
            }
            checkedEntities.Add(name);
            if (observation.Segmented)
            {
                data[name] = "unmeasured:segmented";
                segmented.Add(name);
                continue;
            }
            if (observation.Error is { } error)
            {
                data[name] = $"error:{error}";
                stale.Add(name);
                continue;
            }
            if (observation.Status is not { } index)
            {
                continue;
            }
            data[name] = !index.Exists
                ? $"{index.Provider}:absent"
                : $"{index.Provider}:{(index.Current ? "current" : "stale")}:{index.Indexed}/{index.Rows}";
            if (!index.Current) stale.Add(name);
        }
        if (checkedEntities.Count == 0)
            return new HealthReport(Name, HealthState.Unknown, "No searchable entity is routed to a store with a native full-text index", null, null);
        data["entities"] = string.Join(",", checkedEntities);
        data["interval"] = interval.ToString();
        data["observedAt"] = _observations.Values.Select(static observation => observation.At).DefaultIfEmpty(now).Min().ToString("O");
        var state = stale.Count != 0
            ? HealthState.Degraded
            : segmented.Count != 0 ? HealthState.Unknown : HealthState.Healthy;
        var description = state switch
        {
            HealthState.Healthy => "Every native full-text index is current",
            HealthState.Unknown =>
                $"The full-text index of {string.Join(", ", segmented)} is measured on demand inside a segment; " +
                "every other native full-text index is current",
            _ => $"The full-text index of {string.Join(", ", stale)} is not current; run Rebuild"
        };
        return new HealthReport(Name, state, description, null, data);
    }

    /// <summary>The entity's last measurement, taken again only once the interval has passed.</summary>
    private async Task<Observation> Observe(Type type, DateTimeOffset now, TimeSpan interval, CancellationToken ct)
    {
        if (_observations.TryGetValue(type, out var held) && now - held.At < interval) return held;
        Observation fresh;
        try
        {
            var probe = await LexicalRoutes.Probe(type, services, ct).ConfigureAwait(false);
            fresh = new Observation(now, probe.KeepsNativeIndex, probe.Status, null);
        }
        catch (ScopeRequiredException)
        {
            fresh = new Observation(now, KeepsNativeIndex: true, null, null, Segmented: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            fresh = new Observation(now, KeepsNativeIndex: true, null, error.GetType().Name);
        }
        Interlocked.Increment(ref _measurements);
        _observations[type] = fresh;
        return fresh;
    }

    private sealed record Observation(DateTimeOffset At, bool KeepsNativeIndex, LexicalIndexStatus? Status, string? Error, bool Segmented = false);
}
