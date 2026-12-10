using System.ComponentModel;
using Koan.Core.Context;
using Koan.Core.Scope;
using Koan.Jobs.Infrastructure;

namespace Koan.Jobs.Semantics;

/// <summary>Jobs-owned realization of hard context across durable submission and execution.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class JobsContextPlan(ScopeContextPlan context, KoanContextCarrierRegistry carriers)
    : IScopeRealization
{
    private static readonly ScopeRealizationDescriptor Realization = new(
        "jobs",
        "durable-context-carriage",
        [
            "chain",
            "coalesce.identity",
            "handler.execute",
            "retry",
            "submit.capture",
            "work.load",
            "work.settle"
        ]);

    public ScopeRealizationDescriptor ScopeRealization => Realization;

    /// <summary>The caller's own captured context as a read scope, or null when the caller holds none (a host operator
    /// reads across scopes). Captured the way a submission captures it, so a job's scope and its reader's agree.</summary>
    internal string? ReadScope() => JobKeys.Scope(carriers.Capture());

    public IReadOnlyDictionary<string, string>? Capture(Type workType)
        => context.Capture(workType, Constants.Operations.Submit);

    public IDisposable RestoreForSubmit(
        Type workType,
        IReadOnlyDictionary<string, string>? captured)
        => context.Restore(
            workType,
            captured,
            ContextIngressTrust.HostTrusted,
            Constants.Operations.Submit);

    public IDisposable RestoreForExecution(
        Type workType,
        IReadOnlyDictionary<string, string>? captured)
        => context.Restore(
            workType,
            captured,
            ContextIngressTrust.HostTrusted,
            Constants.Operations.Execute);
}
