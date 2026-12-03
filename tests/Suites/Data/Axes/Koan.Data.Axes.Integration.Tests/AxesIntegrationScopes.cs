using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;

namespace Koan.Data.Axes.Integration.Tests;

/// <summary>
/// The scope dimensions of this suite, contributed as a capability module contributes its own:
/// <list type="bullet">
/// <item><b>region</b> (Logical, the tenant analogue) for the D5 multi-axis composition proof: a <c>[Regional]</c>
/// entity carries the invisible managed field <c>__koan_region</c>, stamped from the ambient region and AND-folded into
/// reads as an equality. Paired with the predicate <see cref="ArchivedAxis"/> on one entity, it proves a scope
/// dimension and an expander-produced axis fold into one read together.</item>
/// <item><b>shard-route</b> (Physical, ARCH-0102 §3) for the auto-routing proof: a <c>[Sharded]</c> entity routes each
/// operation to the data source named by the ambient shard. No managed column, no read-filter: a separate data source
/// IS the isolation. Inert when no shard is in scope.</item>
/// </list>
/// </summary>
public sealed class AxesIntegrationScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        target.Optional("region", static () => Value(RegionAmbient.Current), RegionMetadata.IsRegional, IsolationGrade.Logical);
        target.Optional("shard-route", static () => Value(ShardAmbient.Current), ShardMetadata.IsSharded, IsolationGrade.Physical);
    }

    private static ScopeValue Value(string? current)
        => current is { Length: > 0 } value ? ScopeValue.For(value) : ScopeValue.Missing;
}

[AttributeUsage(AttributeTargets.Class, Inherited = true, AllowMultiple = false)]
public sealed class RegionalAttribute : Attribute;

internal static class RegionMetadata
{
    private static readonly ConcurrentDictionary<Type, bool> Cache = new();
    public static bool IsRegional(Type t)
        => Cache.GetOrAdd(t, static x => x.GetCustomAttribute<RegionalAttribute>(inherit: true) is not null);
}

/// <summary>The ambient region scope (the tenant-scope analogue).</summary>
public static class RegionAmbient
{
    private static readonly AsyncLocal<string?> _region = new();
    public static string? Current => _region.Value;
    public static IDisposable Use(string region)
    {
        var prev = _region.Value;
        _region.Value = region;
        return new Scope(prev);
    }
    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _done;
        public void Dispose() { if (_done) return; _done = true; _region.Value = previous; }
    }
}
