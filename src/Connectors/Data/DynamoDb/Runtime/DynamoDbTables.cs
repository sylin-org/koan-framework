using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Table readiness, and the only place the adapter asks whether a table exists. Shape is probed with
/// <c>DescribeTable</c> — never inferred from a business call failing. Provisioning (managed + read-write
/// sources only, as the table's provision step under <c>DataSourceNodes</c>) creates an on-demand
/// (<c>PAY_PER_REQUEST</c>) table keyed by <c>id</c> (S) and waits for <c>ACTIVE</c>; validation requires the
/// table to exist, be <c>ACTIVE</c>, and carry exactly that key schema, and otherwise says how to fix it.
/// </summary>
internal static class DynamoDbTables
{
    public static async Task Provision(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        if (await Describe(client, table, ct).ConfigureAwait(false) is null)
        {
            try
            {
                await client.CreateTableAsync(new CreateTableRequest
                {
                    TableName = table,
                    BillingMode = BillingMode.PAY_PER_REQUEST,
                    KeySchema =
                    [
                        new KeySchemaElement { AttributeName = Constants.Storage.Identity, KeyType = KeyType.HASH }
                    ],
                    AttributeDefinitions =
                    [
                        new AttributeDefinition
                        {
                            AttributeName = Constants.Storage.Identity,
                            AttributeType = ScalarAttributeType.S
                        }
                    ]
                }, ct).ConfigureAwait(false);
            }
            catch (ResourceInUseException)
            {
                // A concurrent provisioner (another host or process) created it first; waiting below converges.
            }
        }

        await WaitActive(client, table, tolerateAbsent: true, ct).ConfigureAwait(false);
    }

    public static async Task Validate(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(client);
        var description = await WaitActive(client, table, tolerateAbsent: false, ct).ConfigureAwait(false);
        DemandKeyShape(description, table);
    }

    internal static void DemandKeyShape(TableDescription description, string table)
    {
        var keys = description.KeySchema ?? [];
        var hash = keys.Count == 1 ? keys[0] : null;
        var definition = description.AttributeDefinitions?.FirstOrDefault(static attribute =>
            string.Equals(attribute.AttributeName, Constants.Storage.Identity, StringComparison.Ordinal));
        var shaped = hash is not null &&
            string.Equals(hash.AttributeName, Constants.Storage.Identity, StringComparison.Ordinal) &&
            string.Equals(hash.KeyType?.Value, KeyType.HASH.Value, StringComparison.Ordinal) &&
            string.Equals(definition?.AttributeType?.Value, ScalarAttributeType.S.Value, StringComparison.Ordinal);
        if (!shaped)
            throw new InvalidOperationException(
                $"DynamoDB table '{table}' does not have the key schema this adapter requires: exactly one HASH key " +
                $"'{Constants.Storage.Identity}' of type S, no sort key. Recreate the table with that schema or route " +
                "the Entity to a different table prefix.");
    }

    private static async Task<TableDescription?> Describe(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        try
        {
            var response = await client.DescribeTableAsync(new DescribeTableRequest { TableName = table }, ct)
                .ConfigureAwait(false);
            return response.Table;
        }
        catch (ResourceNotFoundException)
        {
            return null;
        }
    }

    private static async Task<TableDescription> WaitActive(
        IAmazonDynamoDB client, string table, bool tolerateAbsent, CancellationToken ct)
    {
        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(ct);
        bounded.CancelAfter(Constants.Limits.TableActiveTimeout);
        try
        {
            while (true)
            {
                var description = await Describe(client, table, bounded.Token).ConfigureAwait(false);
                if (description is null && !tolerateAbsent)
                    throw new InvalidOperationException(
                        $"DynamoDB table '{table}' does not exist. A Managed read-write source provisions it on first use; " +
                        $"for an External or read-only source, create it out of band with partition key " +
                        $"'{Constants.Storage.Identity}' (S).");
                if (description is not null && IsActive(description)) return description;
                await Task.Delay(Constants.Limits.TableActivePollInterval, bounded.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"DynamoDB table '{table}' did not become ACTIVE within {Constants.Limits.TableActiveTimeout}.");
        }
    }

    private static bool IsActive(TableDescription description) =>
        string.Equals(description.TableStatus?.Value, TableStatus.ACTIVE.Value, StringComparison.Ordinal);
}
