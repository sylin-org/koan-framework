namespace Koan.Core.Nodes;

/// <summary>
/// One step a layer or family contributes to a node's initialization (core layer 6, "Initialization step"). It
/// returns a verdict and does not throw; a throw is read as "could not, for now". The pipeline applies the rule once:
/// a step never sets a state itself.
/// </summary>
public interface IInitializationStep
{
    /// <summary>The tier the step runs in: <see cref="InitializationTier.Validate"/>,
    /// <see cref="InitializationTier.Provision"/> or <see cref="InitializationTier.Verify"/>.</summary>
    InitializationTier Tier { get; }

    /// <summary>The order within the tier; ties are broken by <see cref="Id"/>.</summary>
    int Order { get; }

    /// <summary>A stable name for the step, used for ordering and in a verdict's report.</summary>
    string Id { get; }

    /// <summary>Runs the step against <paramref name="node"/>.</summary>
    /// <param name="node">The node being initialized; its route and credential are resolved.</param>
    /// <param name="ct">Cancelled when the node's timeout passes or the host stops.</param>
    ValueTask<StepVerdict> Run(AdapterNode node, CancellationToken ct);
}
