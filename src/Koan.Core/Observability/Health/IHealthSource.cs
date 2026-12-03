namespace Koan.Core.Observability.Health;

/// <summary>
/// A component whose health is a view of state it owns, read when a snapshot is taken. Nothing is pushed, so a
/// snapshot can never trail the owner, and no order exists between the owner's change and its sample.
/// </summary>
public interface IHealthSource
{
    /// <summary>The owner's samples as its state stands now; cheap, no I/O.</summary>
    IEnumerable<HealthSample> Samples();
}
