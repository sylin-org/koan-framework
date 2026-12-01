namespace Koan.Data.Cutover;

public sealed record DefaultRouteTransitionReceipt(
    string OperationId,
    DateTimeOffset StartedAt,
    DateTimeOffset CompletedAt,
    DefaultRouteDescriptor Previous,
    DefaultRouteDescriptor Active,
    IReadOnlyList<DefaultRouteEntityReceipt> Entities)
{
    /// <summary>Source containers the verified run left behind by acknowledgement (DATA-0183).</summary>
    public IReadOnlyList<string> AcknowledgedContainers { get; init; } = [];

    /// <summary>Unmapped source columns, as <c>table.column</c>, the verified run left behind by acknowledgement (DATA-0183).</summary>
    public IReadOnlyList<string> AcknowledgedColumns { get; init; } = [];
}
