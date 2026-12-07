using System.Collections.Frozen;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Form in which indexed metadata values are written and queried on a vector store.</summary>
public enum IndexedValueForm
{
    Native,
    CanonicalString
}

/// <summary>Static capability and limit profile declared by an <see cref="IVectorStoreFactory"/> (vector §2).</summary>
public sealed record VectorProfile
{
    private static readonly FrozenSet<VectorMetric> DefaultMetrics =
        FrozenSet.ToFrozenSet([VectorMetric.Cosine, VectorMetric.Euclidean, VectorMetric.DotProduct]);

    public VectorProfile(
        IReadOnlySet<VectorMetric>? metrics = null,
        int? maxDimensions = null,
        int maxBatchPoints = 1_024,
        int maxSearchCandidates = 10_000,
        StorageIdForm? idForm = null,
        IndexedValueForm indexedValueForm = IndexedValueForm.Native,
        bool batchAtomic = false,
        VectorSearchAccuracy accuracy = VectorSearchAccuracy.Approximate,
        bool reportsWriteOutcomes = false)
    {
        if (metrics is { Count: 0 })
            throw new ArgumentException("A vector store must support at least one metric.", nameof(metrics));
        if (maxDimensions is <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxDimensions));
        if (maxBatchPoints <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxBatchPoints));
        if (maxSearchCandidates <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxSearchCandidates));
        if (!Enum.IsDefined(indexedValueForm))
            throw new ArgumentOutOfRangeException(nameof(indexedValueForm));
        if (!Enum.IsDefined(accuracy))
            throw new ArgumentOutOfRangeException(nameof(accuracy));

        Metrics = metrics ?? DefaultMetrics;
        MaxDimensions = maxDimensions;
        MaxBatchPoints = maxBatchPoints;
        MaxSearchCandidates = maxSearchCandidates;
        IdForm = idForm ?? StorageIdForm.Any;
        IndexedValueForm = indexedValueForm;
        BatchAtomic = batchAtomic;
        Accuracy = accuracy;
        ReportsWriteOutcomes = reportsWriteOutcomes;
    }

    public IReadOnlySet<VectorMetric> Metrics { get; }
    public int? MaxDimensions { get; }
    public int MaxBatchPoints { get; }
    public int MaxSearchCandidates { get; }
    public StorageIdForm IdForm { get; }
    public IndexedValueForm IndexedValueForm { get; }
    public bool BatchAtomic { get; }
    public VectorSearchAccuracy Accuracy { get; }
    public bool ReportsWriteOutcomes { get; }
}
