using Koan.Data.Abstractions;

namespace Koan.Data.Vector.Abstractions.Stores;

/// <summary>Single physical point written to an <see cref="IVectorStore{TKey}"/>.</summary>
public sealed record VectorWriteItem(
    StorageId Id,
    ReadOnlyMemory<float> Embedding,
    DataObject? Metadata);

/// <summary>One chunk of physical vector points submitted to <see cref="IVectorStore{TKey}.Write"/>.</summary>
public sealed record VectorWriteBatch(IReadOnlyList<VectorWriteItem> Items);
