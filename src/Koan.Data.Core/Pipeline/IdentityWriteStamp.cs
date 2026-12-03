using Koan.Data.Abstractions;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp that ensures the entity's identifier (GUID v7 / sortable string id) when it is still at
/// its default. Invariant — never pluggable away. Stamps both the single/many and the batch write paths.
/// </summary>
internal sealed class IdentityWriteStamp : IWriteStamp
{
    private readonly EntityDescriptor? _descriptor;
    private readonly AggregateMetadata.IdSpec? _spec;

    public IdentityWriteStamp(Type entityType)
    {
        if (typeof(IEntity).IsAssignableFrom(entityType))
        {
            _descriptor = EntityDescriptor.For(entityType);
        }
        else
        {
            _spec = AggregateMetadata.GetIdSpec(entityType);
        }
    }

    /// <summary>0 — identity always stamps first, so every later contributor sees a populated id.</summary>
    public int Priority => 0;

    public void Apply(object entity)
    {
        if (_descriptor is not null)
        {
            _descriptor.EnsureIdentity(entity);
        }
        else
        {
            AggregateIdentity.Ensure(entity, _spec);
        }
    }
}
