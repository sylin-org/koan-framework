using Koan.Data.Abstractions;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Physical point returned from <see cref="IVectorStore{TKey}.Read"/>.</summary>
public sealed record StoredVector(
    StorageId Id,
    ReadOnlyMemory<float> Embedding,
    DataObject? Metadata);
