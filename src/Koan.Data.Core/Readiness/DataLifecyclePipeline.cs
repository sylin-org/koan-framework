using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;

namespace Koan.Data.Core.Readiness;

/// <summary>
/// Compiles Data §8 <see cref="DataLifecycleSteps"/> into core <see cref="IInitializationStep"/> instances where
/// <c>Validate</c> is strictly read-only, an already-present target skips <c>Provision</c>, and a missing target checks
/// both <see cref="DataSourcePlan.Demand"/> and <see cref="ProvisioningGate.Allows"/> before any family provision delegate runs.
/// </summary>
internal static class DataLifecyclePipeline
{
    internal static IReadOnlyList<IInitializationStep> CompileSteps(
        AdapterGraph graph,
        DataSourcePlan plan,
        DataLifecycleSteps? lifecycle,
        bool consent)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(plan);
        if (lifecycle is null) return [];

        var steps = new List<IInitializationStep>(3);

        if (lifecycle.Validate is not null || lifecycle.Provision is not null)
            steps.Add(new ValidateStep(plan, lifecycle.Validate, hasProvision: lifecycle.Provision is not null));

        if (lifecycle.Provision is not null)
            steps.Add(new ProvisionStep(graph, plan, lifecycle.Provision, consent));

        if (lifecycle.Verify is not null)
            steps.Add(new VerifyStep(lifecycle.Verify));

        return steps.Count == 0 ? [] : [.. steps];
    }

    private sealed class RunState
    {
        public bool NeedsProvision;
    }

    private sealed class ValidateStep(
        DataSourcePlan plan,
        Func<AdapterNode, CancellationToken, ValueTask<DataTargetValidation>>? validate,
        bool hasProvision) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Validate;
        public int Order => 0;
        public string Id => "data.validate";

        public async ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var state = node.Slot(static _ => new RunState());
            state.NeedsProvision = false;

            if (validate is null)
            {
                state.NeedsProvision = hasProvision;
                return StepVerdict.Fine;
            }

            var validation = await validate(node, ct).ConfigureAwait(false);
            switch (validation.Kind)
            {
                case DataTargetValidationKind.Present:
                    return StepVerdict.Fine;

                case DataTargetValidationKind.Degraded:
                    return StepVerdict.Degraded(
                        validation.Reason ?? AdapterReason.MissingDependency,
                        validation.Message,
                        validation.Correction ?? "Inspect the target's limitations.");

                case DataTargetValidationKind.Invalid:
                    if (validation.Error is { } invalidError) throw invalidError();
                    return StepVerdict.CouldNot(
                        validation.Reason ?? AdapterReason.Misconfigured,
                        validation.Message,
                        validation.Correction ?? "Correct the source or target configuration.",
                        untilChanged: validation.UntilChanged);

                case DataTargetValidationKind.Missing:
                    if (!hasProvision || !plan.UsesLegacyProvisioningReadiness)
                    {
                        if (validation.Error is { } missingError) throw missingError();
                        return StepVerdict.CouldNot(
                            AdapterReason.Misconfigured,
                            validation.Message,
                            validation.Correction ?? $"Provision source '{plan.Source}' ({plan.Adapter}) out of band.",
                            untilChanged: false);
                    }

                    state.NeedsProvision = true;
                    return StepVerdict.Fine;

                default:
                    throw new ArgumentOutOfRangeException(nameof(validation.Kind), validation.Kind, null);
            }
        }
    }

    private sealed class ProvisionStep(
        AdapterGraph graph,
        DataSourcePlan plan,
        Func<AdapterNode, CancellationToken, ValueTask<StepVerdict>> provision,
        bool consent) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Provision;
        public int Order => 0;
        public string Id => "data.provision";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct)
        {
            var state = node.Slot(static _ => new RunState());
            if (!state.NeedsProvision) return ValueTask.FromResult(StepVerdict.Fine);

            plan.Demand(DataOperationEffect.SchemaOrAdmin, "source provisioning");
            if (!ProvisioningGate.Allows(graph, consent))
            {
                return ValueTask.FromResult(StepVerdict.CouldNot(
                    AdapterReason.Misconfigured,
                    $"Automatic provisioning for data source '{plan.Source}' ({plan.Adapter}) is not allowed in Production.",
                    ProvisioningGate.Refusal,
                    untilChanged: true));
            }

            return provision(node, ct);
        }
    }

    private sealed class VerifyStep(
        Func<AdapterNode, CancellationToken, ValueTask<StepVerdict>> verify) : IInitializationStep
    {
        public InitializationTier Tier => InitializationTier.Verify;
        public int Order => 0;
        public string Id => "data.verify";

        public ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct) => verify(node, ct);
    }
}
