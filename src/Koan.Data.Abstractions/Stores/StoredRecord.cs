namespace Koan.Data.Abstractions.Stores;

/// <summary>
/// One stored record: the Entity, the managed values stored beside it (a tenant, a soft-delete mark) and, when the Entity
/// expires, the instant the framework computed from its expiry member. A store keeps all three and returns them as stored.
/// </summary>
public sealed record StoredRecord<TEntity>(
    TEntity Entity,
    IReadOnlyDictionary<string, object?>? Managed = null,
    DateTimeOffset? ExpiresAt = null)
    where TEntity : class;
