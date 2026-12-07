namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Observed native collection/index shape reported by <see cref="IVectorSpaceShape.Describe"/>.</summary>
public sealed record NativeShape(
    int Dimensions,
    VectorMetric? Metric,
    string? RawMetric = null,
    IReadOnlyDictionary<string, string>? Details = null);

/// <summary>Difference between a declared <see cref="VectorSpacePlan"/> and an existing <see cref="NativeShape"/>.</summary>
public sealed record ShapeMismatch(string Property, string Expected, string Actual);

/// <summary>The provision step's three questions implemented by a vector store (vector §2).</summary>
public interface IVectorSpaceShape
{
    Task<NativeShape?> Describe(VectorSpace space, CancellationToken ct);

    Task Create(VectorSpace space, CancellationToken ct);

    IReadOnlyList<ShapeMismatch> Compare(VectorSpace space, NativeShape found);
}
