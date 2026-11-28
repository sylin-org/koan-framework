using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Metadata;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Enforces read-time invisibility for expired <c>[Ttl]</c> entities on queryable stores:
/// <c>ExpiresAt == null || ExpiresAt &gt; now</c> (non-nullable omits the null branch).
/// </summary>
internal sealed class TtlReadFilterContributor : IReadFilterContributor
{
    public bool IsIsolationScope => false;

    public bool AppliesTo(Type entityType) => TtlPropertyBag.For(entityType).HasTtl;

    public Capability? RequiredCapability => null;

    public Filter? ReadFilter(Type entityType)
    {
        var bag = TtlPropertyBag.For(entityType);
        if (!bag.HasTtl || bag.PropertyName is null) return null;

        var now = EntityContext.Clock.GetUtcNow();
        object boundary = bag.IsDateTimeOffset ? (object)now : now.UtcDateTime;
        var notExpired = Filter.On(FieldPath.Of(bag.PropertyName), FilterOperator.Gt, FilterValue.Of(boundary));
        if (!bag.IsNullable) return notExpired;

        return Filter.Any(
            Filter.On(FieldPath.Of(bag.PropertyName), FilterOperator.Eq, FilterValue.Of(null)),
            notExpired);
    }
}
