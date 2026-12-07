namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Physical nearest-neighbor search parameters computed by the vector layer.</summary>
public sealed record NearestRequest(
    ReadOnlyMemory<float> Embedding,
    int Candidates);
