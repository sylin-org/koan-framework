using Koan.Core.Diagnostics;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Vector.Abstractions;
using Koan.Data.Vector.Abstractions.Stores;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Data.Vector.Pipeline;

/// <summary>Per-variant verification state stored on the vector variant node (vector §8, V5).</summary>
internal sealed class VectorVariantState
{
    public VectorSpace? Space { get; set; }
    public NativeShape? Shape { get; set; }
    public string? VisibilityPath { get; set; }
}

/// <summary>
/// Vector §7/§8 Validate, Provision, Verify steps attached to a vector binding's storage-variant nodes (V5).
/// </summary>
internal sealed class VectorVariantLifecycle(
    IVectorSpaceShape? shape,
    IVisibilityBarrier? visibilityBarrier,
    VectorSpacePlan plan,
    DataSourcePlan sourcePlan,
    bool consent,
    IServiceProvider? services = null) : IDataTargetLifecycle
{
    private readonly IVectorSpaceShape? _shape = shape;
    private readonly IVisibilityBarrier? _visibilityBarrier = visibilityBarrier;
    private readonly VectorSpacePlan _plan = plan ?? throw new ArgumentNullException(nameof(plan));
    private readonly DataSourcePlan _sourcePlan = sourcePlan ?? throw new ArgumentNullException(nameof(sourcePlan));
    private readonly IServiceProvider? _services = services;

    public bool ProvisionConsent { get; } = consent;

    public DataLifecycleSteps VariantLifecycle(ContainerName container) => new(
        Validate: (node, ct) => ValidateAsync(node, container, ct),
        Provision: (node, ct) => ProvisionAsync(node, container, ct),
        Verify: (node, ct) => VerifyAsync(node, ct));

    private async ValueTask<DataTargetValidation> ValidateAsync(
        AdapterNode node,
        ContainerName container,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = node.Slot(static _ => new VectorVariantState());
        var space = new VectorSpace(container, _plan, string.Empty);

        if (_shape is null)
        {
            state.Space = space;
            return DataTargetValidation.Present;
        }

        var found = await _shape.Describe(space, ct).ConfigureAwait(false);
        if (found is null)
        {
            state.Shape = null;
            return DataTargetValidation.Missing(
                $"Vector space '{_plan.Name}' in container '{container.Value}' does not exist.",
                $"Provision space '{_plan.Name}' in container '{container.Value}' out of band or allow automatic provisioning.");
        }

        var mismatches = _shape.Compare(space, found);
        if (mismatches.Count > 0)
        {
            state.Shape = null;
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                $"Vector space '{_plan.Name}' in container '{container.Value}' has a shape mismatch: {FormatMismatches(mismatches)}.",
                $"Update the declared VectorSpacePlan or recreate container '{container.Value}' to match the expected shape.",
                untilChanged: false);
        }

        state.Space = space;
        state.Shape = found;
        return DataTargetValidation.Present;
    }

    private async ValueTask<StepVerdict> ProvisionAsync(
        AdapterNode node,
        ContainerName container,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = node.Slot(static _ => new VectorVariantState());
        var space = new VectorSpace(container, _plan, string.Empty);

        await _shape!.Create(space, ct).ConfigureAwait(false);
        var created = await _shape.Describe(space, ct).ConfigureAwait(false);
        if (created is null)
        {
            state.Shape = null;
            return StepVerdict.CouldNot(
                AdapterReason.Misconfigured,
                $"Vector space '{_plan.Name}' in container '{container.Value}' was not observed after creation.",
                $"Verify vector provider '{_sourcePlan.Adapter}' created '{container.Value}'.",
                untilChanged: false);
        }

        var mismatches = _shape.Compare(space, created);
        if (mismatches.Count > 0)
        {
            state.Shape = null;
            return StepVerdict.CouldNot(
                AdapterReason.Misconfigured,
                $"Vector space '{_plan.Name}' in container '{container.Value}' has a shape mismatch after creation: {FormatMismatches(mismatches)}.",
                $"Fix space creation or declared VectorSpacePlan on '{_sourcePlan.Adapter}'.",
                untilChanged: false);
        }

        state.Space = space;
        state.Shape = created;
        return StepVerdict.Fine;
    }

    private ValueTask<StepVerdict> VerifyAsync(AdapterNode node, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var state = node.Slot(static _ => new VectorVariantState());
        string path;
        string fact;

        if (_plan.Visibility == VectorVisibility.Eventual)
        {
            path = "eventual";
            fact = "visibility=eventual (barrier skipped)";
        }
        else if (_visibilityBarrier is not null)
        {
            path = "barrier";
            fact = $"visibility=barrier ({_visibilityBarrier.GetType().Name}, maxWait={_visibilityBarrier.MaxWait.TotalSeconds:0.##}s)";
        }
        else
        {
            path = "native";
            fact = "visibility=native (session)";
        }

        state.VisibilityPath = path;
        _services?.GetService<IKoanRuntimeFactRecorder>()?.Record(new KoanFactDescriptor(
            Code: "koan.vector.visibility",
            Kind: KoanFactKind.Guarantee,
            State: KoanFactState.Healthy,
            Subject: node.Id,
            Summary: fact,
            ReasonCode: path,
            Correction: null,
            Source: "vector",
            CorrelationId: _plan.Name,
            ObservedAtUtc: DateTimeOffset.UtcNow));
        return ValueTask.FromResult(StepVerdict.FineWith(fact));
    }

    private static string FormatMismatches(IReadOnlyList<ShapeMismatch> mismatches) =>
        string.Join("; ", mismatches.Select(static m => $"{m.Property}: expected '{m.Expected}', found '{m.Actual}'"));
}
