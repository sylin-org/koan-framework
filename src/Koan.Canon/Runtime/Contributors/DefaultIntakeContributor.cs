using System;
using System.Threading;
using System.Threading.Tasks;
using Koan.Canon;

namespace Koan.Canon.Internal;

/// <summary>
/// Runs the model's <see cref="CanonEntity.OnIntake"/> override first in the Validation
/// phase: arrival normalization happens before user validators and before aggregation keys are
/// matched, so identity tokens always see prepared values.
/// </summary>
internal sealed class DefaultIntakeContributor<TModel> : ICanonPipelineContributor<TModel>
    where TModel : CanonEntity, new()
{
    public CanonPipelinePhase Phase => CanonPipelinePhase.Validation;

    public ValueTask<CanonizationEvent?> Execute(CanonPipelineContext<TModel> context, CancellationToken cancellationToken)
    {
        if (context is null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        // The model's own override speaks first, then composition-registered rules on the type gateway.
        context.Entity.OnIntake();

        // Declarative [Trim]/[Lowercase]/[Uppercase] annotations run before composition rules: the model
        // override still sees raw arrival text, but rules, validators, and aggregation-key matching all see
        // prepared values — intake parity with what Data.Hygiene applies at persistence time.
        IntakeHygiene<TModel>.Apply(context.Entity);

        _ = CanonGatewayRegistry.Resolve(context.Services).Get<TModel>().ApplyIntakeRules(context.Entity);

        return ValueTask.FromResult<CanonizationEvent?>(null);
    }
}
