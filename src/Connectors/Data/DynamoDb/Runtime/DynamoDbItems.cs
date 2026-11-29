using Amazon.DynamoDBv2.Model;
using Koan.Data.Connector.DynamoDb.Infrastructure;

namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>The adapter-owned item attributes, read and built without reference to an Entity type.</summary>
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
    /// The condition that makes a write land only on the item state that was read: absent, carrying the read
    /// fence, or (an item another writer created) present without one.
    /// </summary>
    public static (string Expression, Dictionary<string, string> Names, Dictionary<string, AttributeValue>? Values) Fence(
        Dictionary<string, AttributeValue>? stored)
    {
        if (stored is null)
            return ($"attribute_not_exists({Constants.Storage.IdentityName})",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.IdentityName] = Constants.Storage.Identity
                },
                null);

        if (RevisionOf(stored) is { } revision)
            return ($"{Constants.Storage.RevisionName} = {Constants.Storage.RevisionValue}",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [Constants.Storage.RevisionName] = Constants.Storage.Revision
                },
                new Dictionary<string, AttributeValue>(StringComparer.Ordinal)
                {
                    [Constants.Storage.RevisionValue] = new AttributeValue { S = revision }
                });

        return ($"attribute_exists({Constants.Storage.IdentityName}) AND attribute_not_exists({Constants.Storage.RevisionName})",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [Constants.Storage.IdentityName] = Constants.Storage.Identity,
                [Constants.Storage.RevisionName] = Constants.Storage.Revision
            },
            null);
    }
}
