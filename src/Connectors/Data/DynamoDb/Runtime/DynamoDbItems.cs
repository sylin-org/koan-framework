using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>Adapter-owned item attributes and optimistic revision condition expressions.</summary>
internal static class DynamoDbItems
{
    public static Dictionary<string, AttributeValue> Key(string identity) => new(StringComparer.Ordinal)
    {
        [Constants.Storage.Identity] = new AttributeValue { S = identity }
    };

    public static string IdentityOf(Dictionary<string, AttributeValue> item, string table)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.TryGetValue(Constants.Storage.Identity, out var key) && key.S is { Length: > 0 } identity
            ? identity
            : throw new InvalidDataException(
                $"DynamoDB table '{table}' returned an item without a string partition key '{Constants.Storage.Identity}'.");
    }

    public static string? RevisionOf(Dictionary<string, AttributeValue> item) =>
        item.TryGetValue(Constants.Storage.Revision, out var revision) && revision.S is { Length: > 0 } value
            ? value
            : null;

    /// <summary>
    /// Builds the DynamoDB condition expression matching a stored item's <c>rev</c> fence token (or matching an
    /// external item carrying no <c>rev</c> when <paramref name="expectedRevision"/> is empty).
    /// </summary>
    public static (string Expression, Dictionary<string, string> Names, Dictionary<string, AttributeValue>? Values)
        RevisionCondition(string expectedRevision)
    {
        if (!string.IsNullOrEmpty(expectedRevision))
        {
            return ($"{Constants.Storage.RevisionName} = {Constants.Storage.RevisionValue}",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.RevisionName] = Constants.Storage.Revision
                },
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
                {
                    [Constants.Storage.RevisionValue] = new AttributeValue { S = expectedRevision }
                });
        }

        return ($"attribute_exists({Constants.Storage.IdentityName}) AND attribute_not_exists({Constants.Storage.RevisionName})",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Constants.Storage.IdentityName] = Constants.Storage.Identity,
                [Constants.Storage.RevisionName] = Constants.Storage.Revision
            },
            null);
    }
}
