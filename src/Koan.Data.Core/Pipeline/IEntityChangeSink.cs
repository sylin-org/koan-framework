using Koan.Core.Scope;

namespace Koan.Data.Core.Pipeline;

public enum EntityChangeKind
{
    Upserted,
    Deleted
}

public readonly record struct EntityChange(
    Type EntityType,
    object Key,
    object? Entity,
    EntityChangeKind Kind,
    IReadOnlyList<ScopeBinding> ScopeBindings);

public interface IEntityChangeSink
{
    ValueTask OnChanged(EntityChange change, CancellationToken ct = default);
}
