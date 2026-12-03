namespace Koan.Core.Diagnostics;

/// <summary>
/// A domain whose facts are a view of state it owns, read when the facts are asked for (<c>/.well-known/Koan/facts</c>,
/// <c>koan://facts</c>, the startup report). Nothing is recorded, so the facts can never trail the owner.
/// </summary>
public interface IKoanFactSource
{
    /// <summary>
    /// Counts the owner's changes; it only grows, and moves after the change it counts is written, so facts read after
    /// a new version are never older than it. The envelope's sequence includes it.
    /// </summary>
    long Version { get; }

    /// <summary>The owner's facts as its state stands now; cheap, no I/O.</summary>
    IEnumerable<KoanFactDescriptor> Facts();
}
