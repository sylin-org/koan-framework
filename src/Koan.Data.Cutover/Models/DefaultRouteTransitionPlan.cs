namespace Koan.Data.Cutover;

public sealed record DefaultRouteTransitionPlan(
    string OperationId,
    DateTimeOffset PlannedAt,
    DefaultRouteDescriptor Source,
    DefaultRouteDescriptor Target,
    IReadOnlyList<DefaultRouteEntityPlan> Entities,
    IReadOnlyList<DefaultRouteTransitionBlocker> Blockers)
{
    public bool CanRun => Blockers.Count == 0;

    /// <summary>Source containers left behind because Koan:Data:Cutover:AcknowledgedSourceContainers lists them (DATA-0183).</summary>
    public IReadOnlyList<string> AcknowledgedContainers { get; init; } = [];

    /// <summary>Unmapped source columns, as <c>table.column</c>, left behind because
    /// Koan:Data:Cutover:AcknowledgedUnmappedColumns lists them (DATA-0183).</summary>
    public IReadOnlyList<string> AcknowledgedColumns { get; init; } = [];
}
