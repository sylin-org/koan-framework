namespace Koan.Data.Connector.DynamoDb.Runtime;

/// <summary>
/// One stored item, materialized: the Entity, the framework-managed values the document carried (null off-axis),
/// the item's partition key, and its write fence (null for an item another writer created without one).
/// </summary>
internal sealed record DynamoDbRecord<TEntity>(
    TEntity Entity,
    IReadOnlyDictionary<string, object?>? Managed,
    string Identity,
    string? Revision);
