using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Core.Stores;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// DynamoDB batch execution helpers: deduplicates duplicate keys (<c>LastWins</c>) and retries
/// <c>UnprocessedItems</c> / <c>UnprocessedKeys</c> with bounded exponential backoff over <see cref="TimeProvider"/>.
/// Chunking is delegated to <see cref="DataBatching"/>.
/// </summary>
internal static class DynamoDbBatching
{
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

    public static async Task Write(
        IAmazonDynamoDB client,
        string table,
        IReadOnlyList<WriteRequest> requests,
        TimeProvider time,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(time);
        foreach (var chunk in DataBatching.Chunk(requests, Constants.Limits.BatchWriteItems))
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
                await Task.Delay(Backoff(attempt), time, ct).ConfigureAwait(false);
            }
        }
    }

    public static async Task<Dictionary<string, Dictionary<string, AttributeValue>>> Get(
        IAmazonDynamoDB client,
        string table,
        IReadOnlyList<string> identities,
        bool keysOnly,
        TimeProvider time,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(time);
        var found = new Dictionary<string, Dictionary<string, AttributeValue>>(StringComparer.Ordinal);
        var distinct = identities.Distinct(StringComparer.Ordinal).ToArray();
        foreach (var chunk in DataBatching.Chunk(distinct, Constants.Limits.BatchGetKeys))
        {
            var pending = CreateKeysAndAttributes(chunk, keysOnly);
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
                if (keysOnly)
                {
                    unprocessed.ProjectionExpression = Constants.Storage.IdentityName;
                    unprocessed.ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [Constants.Storage.IdentityName] = Constants.Storage.Identity
                    };
                }
                pending = unprocessed;
                await Task.Delay(Backoff(attempt), time, ct).ConfigureAwait(false);
            }
        }

        return found;
    }

    private static KeysAndAttributes CreateKeysAndAttributes(string[] chunk, bool keysOnly)
    {
        var keys = new KeysAndAttributes
        {
            ConsistentRead = true,
            Keys = Array.ConvertAll(chunk, DynamoDbItems.Key).ToList()
        };
        if (keysOnly)
        {
            keys.ProjectionExpression = Constants.Storage.IdentityName;
            keys.ExpressionAttributeNames = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Constants.Storage.IdentityName] = Constants.Storage.Identity
            };
        }
        return keys;
    }

    private static int Count(Dictionary<string, List<WriteRequest>>? unprocessed) =>
        unprocessed is null ? 0 : unprocessed.Values.Sum(static requests => requests?.Count ?? 0);
}
