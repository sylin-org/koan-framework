using System;
using System.Collections.Immutable;
using System.Threading;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;

namespace Koan.Data.AdapterSurface.TestKit;

/// <summary>
/// The scope dimensions the conformance kit declares, contributed exactly as a capability module contributes its own:
/// <list type="bullet">
/// <item>the <c>tenant</c> dimension (Logical, required) for <see cref="ConformanceMember"/> and
/// <see cref="ConformanceNamedMember"/>, only in a host composed while <see cref="ConformanceTenancy.Segmented"/> is set;</item>
/// <item>the conformance shard (Physical, optional) that routes a <see cref="ConformanceShardedAttribute"/> Entity to the
/// source the ambient shard names, inert without one, only in a host composed after <see cref="ConformanceShardAmbient.Declare"/>
/// in the same flow (a registered operation refuses under any declared dimension);</item>
/// <item>each dimension a spec declared through <see cref="ConformanceScope"/> while the host composed.</item>
/// </list>
/// The connector suites do not reference <c>Koan.Tenancy</c>, so this is how they run the isolation oracles.
/// </summary>
public sealed class ConformanceScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        if (ConformanceShardAmbient.Declared)
            target.Optional(
                ConformanceShardAmbient.DimensionId,
                static () => Value(ConformanceShardAmbient.Current),
                ConformanceShardMetadata.IsSharded,
                IsolationGrade.Physical);

        // A hard dimension makes every Direct session and registered operation require a tenant, which the other
        // specs in a connector suite do not supply: only a host composed while a spec asks for it has one.
        if (ConformanceTenancy.Segmented)
            target.Require(
                ConformanceTenancy.DimensionId,
                static () => Value(ConformanceTenancy.Current),
                static type => type == typeof(ConformanceMember) || type == typeof(ConformanceNamedMember),
                "Run the ConformanceMember or ConformanceNamedMember operation inside ConformanceTenancy.Use(...).");

        foreach (var declared in ConformanceScope.Declared)
            target.Optional(declared.Id, declared.Read, declared.AppliesTo, declared.Grade);
    }

    internal static ScopeValue Value(string? current)
        => current is { Length: > 0 } value ? ScopeValue.For(value) : ScopeValue.Missing;
}

/// <summary>
/// Logical scope dimensions an oracle declares for the one host whose composition calls it (its <c>Declare</c>, run
/// inside <c>AddKoan(...)</c>). The declaration lives in the composing flow, so another host in the suite never has it.
/// </summary>
public static class ConformanceScope
{
    private static readonly AsyncLocal<ImmutableArray<Declaration>> Pending = new();

    internal readonly record struct Declaration(string Id, Func<ScopeValue> Read, Func<Type, bool> AppliesTo, IsolationGrade Grade);

    internal static ImmutableArray<Declaration> Declared => Pending.Value.IsDefault ? [] : Pending.Value;

    /// <summary>
    /// Declare an optional Logical dimension <paramref name="id"/> over the Entities <paramref name="appliesTo"/> selects,
    /// whose value is <paramref name="current"/> (none ⇒ the operation is unscoped). Data realizes it as the managed field
    /// <c>__koan_&lt;id&gt;</c>, stamped on write and filtered on read.
    /// </summary>
    public static void Logical(string id, Func<string?> current, Func<Type, bool> appliesTo)
        => Declare(id, current, appliesTo, IsolationGrade.Logical);

    /// <summary>
    /// Declare an optional Container dimension <paramref name="id"/>: Data realizes it as a storage-name particle, so each
    /// value of <paramref name="current"/> gets its own table or collection (none ⇒ the bare name).
    /// </summary>
    public static void Container(string id, Func<string?> current, Func<Type, bool> appliesTo)
        => Declare(id, current, appliesTo, IsolationGrade.Container);

    private static void Declare(string id, Func<string?> current, Func<Type, bool> appliesTo, IsolationGrade grade)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(appliesTo);
        Pending.Value = Declared.Add(new(id, () => ConformanceScopeModule.Value(current()), appliesTo, grade));
    }

    /// <summary>The managed field Data stores a Logical dimension's value in.</summary>
    public static string StorageName(string id) => "__koan_" + id;
}
