using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Koan.Core.Failures;
using Koan.Core.Nodes;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Connector.DynamoDb.Infrastructure;
using Koan.Data.Core.Readiness;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// Table readiness through D9 <see cref="DataLifecycleSteps"/>: <c>DescribeTable</c> validates shape and readiness,
/// and <c>CreateTable</c> + active wait runs only as the gated provision step. Timeouts come from the node's own
/// profile budget rather than a separate wall-clock cap.
/// </summary>
internal static class DynamoDbTables
{
    public static DataLifecycleSteps Lifecycle(Func<IAmazonDynamoDB> client, string table, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(table);
        ArgumentNullException.ThrowIfNull(time);

        return new DataLifecycleSteps(
            Validate: (_, ct) => ValidateTarget(client(), table, time, ct),
            Provision: (_, ct) => ProvisionTarget(client(), table, time, ct),
            Verify: (_, ct) => VerifyTarget(client(), table, ct));
    }

    private static async ValueTask<DataTargetValidation> ValidateTarget(
        IAmazonDynamoDB client, string table, TimeProvider time, CancellationToken ct)
    {
        var description = await Describe(client, table, ct).ConfigureAwait(false);
        if (description is null)
        {
            return DataTargetValidation.Missing(
                $"DynamoDB table '{table}' does not exist.",
                $"Create table '{table}' with partition key '{Constants.Storage.Identity}' (S) or allow automatic provisioning.",
                whenUncreatable: () => new InvalidOperationException(
                    $"DynamoDB table '{table}' does not exist. A Managed read-write source provisions it on first use; " +
                    $"for an External or read-only source, create it out of band with partition key " +
                    $"'{Constants.Storage.Identity}' (S)."));
        }

        if (!IsActive(description))
        {
            var awaited = await WaitActive(client, table, tolerateAbsent: false, time, ct).ConfigureAwait(false);
            if (awaited.Description is null)
            {
                return DataTargetValidation.Invalid(
                    AdapterReason.Unreachable,
                    awaited.CouldNotMessage!,
                    "The table is still transitioning; the node will recheck on its schedule.",
                    untilChanged: false);
            }

            description = awaited.Description;
        }

        if (!IsKeyShapeValid(description))
        {
            var message = KeyShapeMessage(table);
            return DataTargetValidation.Invalid(
                AdapterReason.Misconfigured,
                message,
                "Recreate the table with partition key 'id' (S) or route the Entity to a different table prefix.",
                untilChanged: true,
                error: () => new InvalidOperationException(message));
        }

        return DataTargetValidation.Present;
    }

    private static async ValueTask<StepVerdict> ProvisionTarget(
        IAmazonDynamoDB client, string table, TimeProvider time, CancellationToken ct)
    {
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
                // Another provisioner created it first; waiting below converges.
            }
        }

        var awaited = await WaitActive(client, table, tolerateAbsent: true, time, ct).ConfigureAwait(false);
        return awaited.Description is not null
            ? StepVerdict.Fine
            : StepVerdict.CouldNot(
                AdapterReason.Unreachable,
                awaited.CouldNotMessage!,
                "The table is still creating; the node will recheck on its schedule.",
                untilChanged: false);
    }

    private static async ValueTask<StepVerdict> VerifyTarget(IAmazonDynamoDB client, string table, CancellationToken ct)
    {
        var description = await Describe(client, table, ct).ConfigureAwait(false);
        if (description is null || !IsActive(description))
        {
            return StepVerdict.CouldNot(
                AdapterReason.Unreachable,
                $"DynamoDB table '{table}' is not ACTIVE after provisioning.",
                "Wait for the table to become ACTIVE; the node will recheck on its schedule.",
                untilChanged: false);
        }

        if (!IsKeyShapeValid(description))
        {
            return StepVerdict.CouldNot(
                AdapterReason.Misconfigured,
                KeyShapeMessage(table),
                "Recreate the table with partition key 'id' (S) or route the Entity to a different table prefix.",
                untilChanged: true);
        }

        return StepVerdict.Fine;
    }

    internal static void DemandKeyShape(TableDescription description, string table)
    {
        if (!IsKeyShapeValid(description))
            throw new InvalidOperationException(KeyShapeMessage(table));
    }

    private static bool IsKeyShapeValid(TableDescription description)
    {
        var keys = description.KeySchema ?? [];
        var hash = keys.Count == 1 ? keys[0] : null;
        var definition = description.AttributeDefinitions?.FirstOrDefault(static attribute =>
            string.Equals(attribute.AttributeName, Constants.Storage.Identity, StringComparison.Ordinal));
        return hash is not null &&
               string.Equals(hash.AttributeName, Constants.Storage.Identity, StringComparison.Ordinal) &&
               string.Equals(hash.KeyType?.Value, KeyType.HASH.Value, StringComparison.Ordinal) &&
               string.Equals(definition?.AttributeType?.Value, ScalarAttributeType.S.Value, StringComparison.Ordinal);
    }

    private static string KeyShapeMessage(string table) =>
        $"DynamoDB table '{table}' does not have the key schema this adapter requires: exactly one HASH key " +
        $"'{Constants.Storage.Identity}' of type S, no sort key. Recreate the table with that schema or route " +
        "the Entity to a different table prefix.";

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

    private static async Task<(TableDescription? Description, string? CouldNotMessage)> WaitActive(
        IAmazonDynamoDB client, string table, bool tolerateAbsent, TimeProvider time, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var description = await Describe(client, table, ct).ConfigureAwait(false);
                if (description is null && !tolerateAbsent)
                    throw new InvalidOperationException(
                        $"DynamoDB table '{table}' does not exist. A Managed read-write source provisions it on first use; " +
                        $"for an External or read-only source, create it out of band with partition key " +
                        $"'{Constants.Storage.Identity}' (S).");
                if (description is not null && IsActive(description))
                    return (description, null);

                await Task.Delay(Constants.Limits.TableActivePollInterval, time, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, $"DynamoDB table '{table}' did not become ACTIVE before the node timeout.");
        }
    }

    private static bool IsActive(TableDescription description) =>
        string.Equals(description.TableStatus?.Value, TableStatus.ACTIVE.Value, StringComparison.Ordinal);
}
