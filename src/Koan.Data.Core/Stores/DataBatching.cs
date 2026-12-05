namespace Koan.Data.Core.Stores;

/// <summary>
/// Shared batching and slicing helpers for Data pipelines and stores (data §6, Batching):
/// chunks writes/deletes by adapter <c>MaxItems</c>/<c>MaxKeys</c>, slices large identity sets by
/// <c>MaximumSetMembers</c>, and bounds parallel fan-out while preserving strict input order.
/// </summary>
public static class DataBatching
{
    /// <summary>Default chunk size when a store advertises no upper bound.</summary>
    public static int DefaultBatchSize => Infrastructure.Constants.Defaults.UnboundedLoopPageSize;

    /// <summary>Resolves the effective chunk size for a store limit.</summary>
    public static int EffectiveChunkSize(int? maxItems, int? fallbackSize = null)
    {
        if (maxItems is > 0) return maxItems.Value;
        return fallbackSize is > 0 ? fallbackSize.Value : DefaultBatchSize;
    }

    /// <summary>Chunks <paramref name="items"/> into batches respecting <paramref name="maxItems"/>.</summary>
    public static IEnumerable<T[]> Chunk<T>(IEnumerable<T> items, int? maxItems, int? fallbackSize = null)
    {
        ArgumentNullException.ThrowIfNull(items);
        return items.Chunk(EffectiveChunkSize(maxItems, fallbackSize));
    }

    /// <summary>
    /// Slices an identity set into segments that fit within <paramref name="maxMembers"/> (DATA-0162);
    /// returns one segment containing all ids when <paramref name="maxMembers"/> is null or covers them.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<T>> SliceIdentitySet<T>(IReadOnlyList<T> ids, int? maxMembers)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0) return [];
        if (maxMembers is not > 0 || ids.Count <= maxMembers.Value) return [ids];

        var limit = maxMembers.Value;
        var slices = new List<IReadOnlyList<T>>((ids.Count + limit - 1) / limit);
        for (var offset = 0; offset < ids.Count; offset += limit)
        {
            var count = Math.Min(limit, ids.Count - offset);
            var segment = new T[count];
            for (var i = 0; i < count; i++) segment[i] = ids[offset + i];
            slices.Add(segment);
        }
        return slices;
    }

    /// <summary>
    /// Executes per-item async work with bounded concurrency while returning results in exact input index order.
    /// </summary>
    public static async Task<IReadOnlyList<TResult>> FanOut<TInput, TResult>(
        IReadOnlyList<TInput> items,
        int maxConcurrency,
        Func<TInput, CancellationToken, Task<TResult>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);

        if (items.Count == 0) return [];

        var results = new TResult[items.Count];
        if (maxConcurrency == 1 || items.Count == 1)
        {
            for (var i = 0; i < items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                results[i] = await work(items[i], ct).ConfigureAwait(false);
            }
            return results;
        }

        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = new Task[items.Count];
        for (var i = 0; i < items.Count; i++)
        {
            var index = i;
            var item = items[index];
            tasks[index] = RunOne(index, item, gate, work, results, ct);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return results;
    }

    private static async Task RunOne<TInput, TResult>(
        int index,
        TInput item,
        SemaphoreSlim gate,
        Func<TInput, CancellationToken, Task<TResult>> work,
        TResult[] results,
        CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            results[index] = await work(item, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}
