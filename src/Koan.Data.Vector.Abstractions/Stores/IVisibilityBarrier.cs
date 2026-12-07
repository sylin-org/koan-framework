namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>
/// Optional guarantee implemented by vector stores whose acknowledged mutations are not immediately searchable
/// (vector §3.4, §4). The vector pipeline skips this barrier when the space's plan specifies
/// <see cref="VectorVisibility.Eventual"/>.
/// </summary>
public interface IVisibilityBarrier
{
    /// <summary>Maximum time to wait for acknowledged mutations to become visible.</summary>
    TimeSpan MaxWait { get; }

    /// <summary>Waits until <paramref name="written"/> points are present or absent in <paramref name="space"/>.</summary>
    Task MakeVisible(VectorSpace space, IReadOnlyList<StorageId> written, bool present, CancellationToken ct);
}
