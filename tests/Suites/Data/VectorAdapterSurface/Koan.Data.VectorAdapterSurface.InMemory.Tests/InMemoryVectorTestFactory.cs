using Koan.Data.VectorAdapterSurface.TestKit;

namespace Koan.Data.VectorAdapterSurface.InMemory.Tests;

/// <summary>
/// Test factory for the InMemory cell of the vector conformance suite.
/// </summary>
public sealed class InMemoryVectorTestFactory : IVectorAdapterTestFactory
{
    public bool IsAvailable => true;
    public string? UnavailableReason => null;
    public int EmbeddingDimension => 8;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    public Task Reset(CancellationToken ct = default) => Task.CompletedTask;
}
