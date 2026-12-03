using System;
using Koan.Core.Scope;
using Koan.Core.Semantics;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Tests.Data.Core.Support;

/// <summary>
/// A service provider whose <see cref="ScopePlan"/> holds the dimensions a spec declares, for a spec that composes a
/// name or binds a scope without booting a host. The dimensions are declared exactly as a module contributes them.
/// </summary>
internal static class ScopePlans
{
    /// <summary>A provider whose plan holds one optional dimension of <paramref name="grade"/>.</summary>
    public static IServiceProvider Optional(
        string id,
        Func<string?> current,
        Func<Type, bool>? appliesTo = null,
        IsolationGrade grade = IsolationGrade.Container)
        => With(target => target.Optional(id, () => Value(current()), appliesTo, grade));

    /// <summary>A provider whose plan holds what <paramref name="declare"/> contributes.</summary>
    public static IServiceProvider With(Action<ScopeContributionTarget> declare)
    {
        var builder = new ScopePlanBuilder();
        declare(builder.ForOwner(new SemanticId("koan.tests.data-core")));
        return new ServiceCollection().AddSingleton(builder.Build()).BuildServiceProvider();
    }

    public static ScopeValue Value(string? current)
        => current is { Length: > 0 } value ? ScopeValue.For(value) : ScopeValue.Missing;
}

/// <summary>
/// Logical scope dimensions a spec declares for the one host whose composition calls it (inside
/// <c>AddKoan(...)</c>, e.g. the runtime fixture's <c>configureServices</c>). The declaration lives in the composing flow,
/// so no other host in the assembly has it.
/// </summary>
internal static class SpecScope
{
    private static readonly System.Threading.AsyncLocal<System.Collections.Immutable.ImmutableArray<Declaration>> Pending = new();

    internal readonly record struct Declaration(string Id, Func<ScopeValue> Read, Func<Type, bool> AppliesTo);

    internal static System.Collections.Immutable.ImmutableArray<Declaration> Declared
        => Pending.Value.IsDefault ? [] : Pending.Value;

    /// <summary>Declare an optional Logical dimension (no value ⇒ the operation is unscoped), realized by Data as the
    /// managed field <c>__koan_&lt;id&gt;</c>.</summary>
    public static void Logical(string id, Func<string?> current, Func<Type, bool> appliesTo)
        => Pending.Value = Declared.Add(new(id, () => ScopePlans.Value(current()), appliesTo));
}

/// <summary>The dimensions this assembly's specs declare: <see cref="SpecScope"/>'s and the operation probe's.</summary>
public sealed class SpecScopeModule : Koan.Core.KoanModule, Koan.Core.Semantics.Contributions.IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        foreach (var declared in SpecScope.Declared)
            target.Optional(declared.Id, declared.Read, declared.AppliesTo, IsolationGrade.Logical);

        if (!Koan.Tests.Data.Core.Specs.Pipeline.OperationScopeProbe.Declared.Value) return;
        target.Require(
            "spec-ledger-tenant",
            Koan.Tests.Data.Core.Specs.Pipeline.OperationScopeProbe.ReadTenant,
            static type => type == typeof(Koan.Tests.Data.Core.Specs.Pipeline.DataOperationContextSpec.Ledger),
            "Use OperationScopeProbe.Use in the spec.");
        target.Optional(
            "spec-ledger-shard",
            Koan.Tests.Data.Core.Specs.Pipeline.OperationScopeProbe.ReadShard,
            static type => type == typeof(Koan.Tests.Data.Core.Specs.Pipeline.DataOperationContextSpec.Ledger),
            IsolationGrade.Container);
    }
}
