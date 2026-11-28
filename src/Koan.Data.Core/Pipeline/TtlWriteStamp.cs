using Koan.Data.Core.Metadata;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp (priority 110) that stamps unset <c>[Ttl]</c> properties from <c>[ExpiresAfter]</c>
/// using <see cref="EntityContext.Clock"/> and normalizes explicit <see cref="DateTime"/> values to UTC.
/// </summary>
internal sealed class TtlWriteStamp : IWriteStamp
{
    private readonly TtlPropertyBag _bag;

    public TtlWriteStamp(TtlPropertyBag bag) => _bag = bag;

    public int Priority => 110;

    public void Apply(object entity) => _bag.Stamp(entity);
}
