using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Tools;

/// <summary>
/// Chunks vector writes by point count and request bytes and fills missing write outcomes by pre-reading (vector §5).
/// </summary>
public static class VectorBatching
{
    public static IEnumerable<IReadOnlyList<VectorWriteItem>> ChunkWrites(
        IReadOnlyList<VectorWriteItem> items,
        int maxBatchPoints,
        int? maxRequestBytes)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (maxBatchPoints <= 0) throw new ArgumentOutOfRangeException(nameof(maxBatchPoints));
        if (items.Count == 0) yield break;

        var chunk = new List<VectorWriteItem>(Math.Min(items.Count, maxBatchPoints));
        long chunkBytes = 0;

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var itemBytes = maxRequestBytes is > 0 ? VectorCanonicalValues.EstimateWriteItemBytes(item) : 0;

            if (chunk.Count > 0 &&
                (chunk.Count >= maxBatchPoints ||
                 (maxRequestBytes is > 0 && chunkBytes + itemBytes > maxRequestBytes.Value)))
            {
                yield return chunk;
                chunk = new List<VectorWriteItem>(Math.Min(items.Count - i, maxBatchPoints));
                chunkBytes = 0;
            }

            chunk.Add(item);
            chunkBytes += itemBytes;
        }

        if (chunk.Count > 0) yield return chunk;
    }

    public static IEnumerable<IReadOnlyList<StorageId>> ChunkIds(IReadOnlyList<StorageId> ids, int maxBatchPoints)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (maxBatchPoints <= 0) throw new ArgumentOutOfRangeException(nameof(maxBatchPoints));
        if (ids.Count <= maxBatchPoints)
        {
            if (ids.Count > 0) yield return ids;
            yield break;
        }

        for (var offset = 0; offset < ids.Count; offset += maxBatchPoints)
        {
            var count = Math.Min(maxBatchPoints, ids.Count - offset);
            var slice = new StorageId[count];
            for (var i = 0; i < count; i++) slice[i] = ids[offset + i];
            yield return slice;
        }
    }

    public static async Task<IReadOnlyList<WriteOutcome>> WriteWithOutcomes<TKey>(
        IVectorStore<TKey> store,
        IReadOnlyList<VectorWriteItem> items,
        VectorSpace space,
        VectorProfile vectorProfile,
        StoreProfile storeProfile,
        Func<Task<IReadOnlyList<WriteOutcome>>, CancellationToken, Task<IReadOnlyList<WriteOutcome>>>? invokeWrite,
        Func<IReadOnlyList<StorageId>, CancellationToken, Task<IReadOnlyList<StoredVector?>>>? invokePreRead,
        CancellationToken ct)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(vectorProfile);
        ArgumentNullException.ThrowIfNull(storeProfile);

        var outcomes = new List<WriteOutcome>(items.Count);
        foreach (var chunk in ChunkWrites(items, vectorProfile.MaxBatchPoints, storeProfile.MaxRequestBytes))
        {
            ct.ThrowIfCancellationRequested();

            IReadOnlyList<StoredVector?>? preRead = null;
            if (!vectorProfile.ReportsWriteOutcomes)
            {
                var ids = new StorageId[chunk.Count];
                for (var i = 0; i < chunk.Count; i++) ids[i] = chunk[i].Id;
                preRead = invokePreRead is not null
                    ? await invokePreRead(ids, ct).ConfigureAwait(false)
                    : await store.Read(ids, space, withEmbedding: false, ct).ConfigureAwait(false);
            }

            IReadOnlyList<WriteOutcome>? native;
            if (invokeWrite is not null)
            {
                native = await invokeWrite(
                    ReadOutcomesOrNull(store.Write(new VectorWriteBatch(chunk), space, ct)),
                    ct).ConfigureAwait(false);
            }
            else
            {
                native = await store.Write(new VectorWriteBatch(chunk), space, ct).ConfigureAwait(false);
            }

            if (native is { Count: > 0 } && native.Count == chunk.Count)
            {
                outcomes.AddRange(native);
            }
            else if (preRead is not null && preRead.Count == chunk.Count)
            {
                for (var i = 0; i < chunk.Count; i++)
                    outcomes.Add(preRead[i] is not null ? WriteOutcome.Updated : WriteOutcome.Inserted);
            }
            else
            {
                for (var i = 0; i < chunk.Count; i++)
                    outcomes.Add(WriteOutcome.Inserted);
            }
        }

        return outcomes;

        static async Task<IReadOnlyList<WriteOutcome>> ReadOutcomesOrNull(Task<IReadOnlyList<WriteOutcome>?> task) =>
            await task.ConfigureAwait(false) ?? Array.Empty<WriteOutcome>();
    }
}
