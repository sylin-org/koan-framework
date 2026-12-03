using System;
using System.Collections.Immutable;
using System.Threading;
using Koan.Core;
using Koan.Core.Scope;
using Koan.Core.Semantics.Contributions;

namespace Koan.Tenancy.Tests.Support;

/// <summary>
/// Logical scope dimensions a spec declares for the one host whose composition calls it (the runtime fixture's
/// <c>configureDeclarations</c>, which runs inside <c>AddKoan(...)</c>). The declaration lives in the composing flow, so no
/// other host in the assembly has it.
/// </summary>
internal static class TenancySpecScope
{
    private static readonly AsyncLocal<ImmutableArray<Declaration>> Pending = new();

    internal readonly record struct Declaration(string Id, Func<string?> Current, Func<Type, bool> AppliesTo);

    internal static ImmutableArray<Declaration> Declared => Pending.Value.IsDefault ? [] : Pending.Value;

    /// <summary>Declare an optional Logical dimension (no value ⇒ the operation is unscoped), realized by Data as the
    /// managed field <c>__koan_&lt;id&gt;</c>.</summary>
    public static void Logical(string id, Func<string?> current, Func<Type, bool> appliesTo)
        => Pending.Value = Declared.Add(new(id, current, appliesTo));
}

/// <summary>The dimensions this assembly's specs declare through <see cref="TenancySpecScope"/>.</summary>
public sealed class TenancySpecScopeModule : KoanModule, IContributeTo<ScopeContributionTarget>
{
    public void Contribute(ScopeContributionTarget target)
    {
        foreach (var declared in TenancySpecScope.Declared)
        {
            var current = declared.Current;
            target.Optional(
                declared.Id,
                () => current() is { Length: > 0 } value ? ScopeValue.For(value) : ScopeValue.Missing,
                declared.AppliesTo,
                IsolationGrade.Logical);
        }
    }
}
