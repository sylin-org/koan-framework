using Koan.Data.Abstractions;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Unnormalized native hit returned by an <see cref="IVectorStore{TKey}.Nearest"/> call.</summary>
public sealed record NativeHit(
    StorageId Id,
    double NativeScore,
    DataObject? Metadata);
