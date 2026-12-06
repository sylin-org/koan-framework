using Xunit;

namespace Koan.Data.VectorAdapterSurface.TestKit;

/// <summary>
/// Adapter-specific factory contract consumed by <see cref="VectorConformance{TFactory}"/>.
/// Each concrete vector adapter test project implements this against its target vector backend
/// to manage container/backend lifecycle and resets without capability skip flags.
/// </summary>
public interface IVectorAdapterTestFactory : IAsyncLifetime
{
    /// <summary>True when the backing infrastructure (Docker, local instance, env var) is reachable.</summary>
    bool IsAvailable { get; }

    /// <summary>Human-readable reason when <see cref="IsAvailable"/> is false.</summary>
    string? UnavailableReason { get; }

    /// <summary>
    /// Embedding dimension the adapter is configured to accept. The kit standardizes on a small
    /// dimension (8) for fast deterministic tests.
    /// </summary>
    int EmbeddingDimension => 8;

    /// <summary>
    /// Wipes the backing store between scenarios so each conformance host boots against a known-empty baseline.
    /// </summary>
    Task Reset(CancellationToken ct = default);
}
