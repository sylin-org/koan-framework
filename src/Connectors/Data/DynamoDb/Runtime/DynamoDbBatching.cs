using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// The store's batch limits, owned once: BatchWriteItem takes at most 25 requests and BatchGetItem at most
/// 100 keys, neither accepts a duplicate key in one call, and both may hand work back unprocessed
/// (<c>UnprocessedItems</c> / <c>UnprocessedKeys</c>) under throttling — which is retried with bounded
/// exponential backoff and, if still unprocessed, surfaces as a failure. A partial batch never reads as success.
/// </summary>
internal static class DynamoDbBatching
{
    /// <summary>Chunks <paramref name="items"/>, asserting the bound so arithmetic drift throws instead of exceeding it.</summary>
    public static IEnumerable<T[]> Chunk<T>(IReadOnlyList<T> items, int size, int limit)
    {
        ArgumentNullException.ThrowIfNull(items);
        if (size <= 0 || size > limit)
            throw new ArgumentOutOfRangeException(nameof(size), size, $"A DynamoDB batch chunk must hold 1..{limit} entries.");
        return items.Chunk(size);
    }

    /// <summary>One entry per key, the last occurrence winning, in order of each key's last occurrence.</summary>
    public static IReadOnlyList<T> LastWins<T>(IReadOnlyList<T> items, Func<T, string> key)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(key);
        var last = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < items.Count; index++) last[key(items[index])] = index;
        if (last.Count == items.Count) return items;
        return last.Values.Order().Select(index => items[index]).ToArray();
    }

    public static TimeSpan Backoff(int attempt)
    {
        var factor = Math.Pow(2, Math.Clamp(attempt, 0, 16));
        var delay = TimeSpan.FromTicks((long)(Constants.Limits.BatchRetryBaseDelay.Ticks * factor));
        return delay > Constants.Limits.BatchRetryMaximumDelay ? Constants.Limits.BatchRetryMaximumDelay : delay;
    }

    /// <summary>Writes every request, 25 per call, retrying unprocessed items until none remain or attempts run out.</summary>
    public static async Task Write(IAmazonDynamoDB client, string table, IReadOnlyList<WriteRequest> requests, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        foreach (var chunk in Chunk(requests, Constants.Limits.BatchWriteItems, Constants.Limits.BatchWriteItems))
        {
            var pending = new Dictionary<string, List<WriteRequest>>(StringComparer.Ordinal) { [table] = [.. chunk] };
            for (var attempt = 0; ; attempt++)
            {
                var response = await client.BatchWriteItemAsync(new BatchWriteItemRequest { RequestItems = pending }, ct)
                    .ConfigureAwait(false);
                var remaining = Count(response.UnprocessedItems);
                if (remaining == 0) break;
                if (attempt + 1 >= Constants.Limits.MaximumBatchAttempts)
                    throw new InvalidOperationException(
                        $"DynamoDB left {remaining} write(s) unprocessed in table '{table}' after " +
                        $"{Constants.Limits.MaximumBatchAttempts} attempts. The batch is incomplete; retry the operation.");
                pending = response.UnprocessedItems!;
                await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Reads every key (consistently), 100 per call, retrying unprocessed keys; returns the items found by key.</summary>
    public static async Task<Dictionary<string, Dictionary<string, AttributeValue>>> Get(
        IAmazonDynamoDB client,
        string table,
        IReadOnlyList<string> identities,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        var found = new Dictionary<string, Dictionary<string, AttributeValue>>(StringComparer.Ordinal);
        var distinct = identities.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var chunk in Chunk(distinct, Constants.Limits.BatchGetKeys, Constants.Limits.BatchGetKeys))
        {
            var pending = new KeysAndAttributes
            {
                ConsistentRead = true,
                Keys = chunk.Select(DynamoDbItems.Key).ToList()
            };
            for (var attempt = 0; ; attempt++)
            {
                var response = await client.BatchGetItemAsync(new BatchGetItemRequest
                {
                    RequestItems = new Dictionary<string, KeysAndAttributes>(StringComparer.Ordinal) { [table] = pending }
                }, ct).ConfigureAwait(false);

                if (response.Responses is not null && response.Responses.TryGetValue(table, out var items) && items is not null)
                {
                    foreach (var item in items)
                        found[DynamoDbItems.IdentityOf(item, table)] = item;
                }

                if (response.UnprocessedKeys is null ||
                    !response.UnprocessedKeys.TryGetValue(table, out var unprocessed) ||
                    unprocessed?.Keys is not { Count: > 0 })
                {
                    break;
                }

                if (attempt + 1 >= Constants.Limits.MaximumBatchAttempts)
                    throw new InvalidOperationException(
                        $"DynamoDB left {unprocessed.Keys.Count} key(s) unprocessed in table '{table}' after " +
                        $"{Constants.Limits.MaximumBatchAttempts} attempts. The read is incomplete; retry the operation.");
                unprocessed.ConsistentRead = true;
                pending = unprocessed;
                await Task.Delay(Backoff(attempt), ct).ConfigureAwait(false);
            }
        }

        return found;
    }

    private static int Count(Dictionary<string, List<WriteRequest>>? unprocessed) =>
        unprocessed is null ? 0 : unprocessed.Values.Sum(static requests => requests?.Count ?? 0);
}
