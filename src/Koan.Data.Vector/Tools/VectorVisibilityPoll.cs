using Koan.Data.Vector.Abstractions.Stores;

namespace Koan.Data.Vector.Tools;

/// <summary>Host-clock visibility polling helpers for <see cref="IVisibilityBarrier"/> implementations (vector §5).</summary>
public static class VectorVisibilityPoll
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMilliseconds(50);

    public static async Task WaitUntil(
        Func<CancellationToken, Task<bool>> probe,
        TimeSpan maxWait,
        TimeSpan? pollInterval = null,
        TimeProvider? clock = null,
        string? description = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(probe);
        if (maxWait <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(maxWait), maxWait, "Visibility poll MaxWait must be greater than zero.");

        var interval = pollInterval ?? DefaultInterval;
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval), interval, "Visibility poll interval must be greater than zero.");

        ct.ThrowIfCancellationRequested();
        var provider = clock ?? TimeProvider.System;
        using var deadline = new CancellationTokenSource(maxWait, provider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token);
        Exception? lastError = null;

        while (!linked.IsCancellationRequested)
        {
            try
            {
                if (await probe(linked.Token).ConfigureAwait(false))
                    return;
                lastError = null;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                break;
            }
            catch (Exception error) when (!deadline.IsCancellationRequested)
            {
                lastError = error;
            }

            try
            {
                await Task.Delay(interval, provider, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        ct.ThrowIfCancellationRequested();
        var subject = string.IsNullOrWhiteSpace(description) ? "vector visibility condition" : description;
        throw new TimeoutException(
            $"Timed out after {maxWait.TotalSeconds:0.##}s waiting for {subject}.",
            lastError);
    }

    public static Task WaitByNearest<TKey>(
        IVectorStore<TKey> store,
        VectorSpace space,
        IReadOnlyList<StorageId> written,
        bool present,
        TimeSpan maxWait,
        int candidates = 64,
        TimeSpan? pollInterval = null,
        TimeProvider? clock = null,
        CancellationToken ct = default)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(written);
        if (written.Count == 0)
        {
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }

        var targetIds = new HashSet<string>(written.Count, StringComparer.Ordinal);
        for (var i = 0; i < written.Count; i++) targetIds.Add(written[i].Value);

        var probe = new float[space.Plan.Dimensions];
        probe[0] = 1f;
        var probeEmbedding = new ReadOnlyMemory<float>(probe);
        var window = Math.Max(candidates, written.Count);
        var mode = present ? "present" : "absent";

        return WaitUntil(
            async token =>
            {
                var hits = await store.Nearest(new NearestRequest(probeEmbedding, window), space, token).ConfigureAwait(false);
                var found = new HashSet<string>(hits.Count, StringComparer.Ordinal);
                for (var i = 0; i < hits.Count; i++) found.Add(hits[i].Id.Value);

                if (present)
                {
                    foreach (var id in targetIds)
                        if (!found.Contains(id)) return false;
                    return true;
                }

                foreach (var id in targetIds)
                    if (found.Contains(id)) return false;
                return true;
            },
            maxWait,
            pollInterval,
            clock,
            $"nearest-visibility ({mode}) in space '{space.Plan.Name}'",
            ct);
    }
}
