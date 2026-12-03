using Koan.Core.Capabilities;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Enforces read-time invisibility for expired <c>[Ttl]</c> entities on queryable stores:
/// <c>ExpiresAt == null || ExpiresAt &gt; now</c> (non-nullable omits the null branch).
/// </summary>
internal sealed class TtlReadFilterContributor : IReadFilterContributor
{
    public bool IsIsolationScope => false;

    public bool AppliesTo(Type entityType) => EntityDescriptor.TryFor(entityType, out var d) && d.Ttl is not null;

    public Capability? RequiredCapability => null;

    public Filter? ReadFilter(Type entityType)
    {
        if (!EntityDescriptor.TryFor(entityType, out var descriptor) || descriptor.Ttl is not { } ttl) return null;

        var boundary = TtlWriteStamp.Instant(ttl, EntityContext.Clock.GetUtcNow());
        var notExpired = Filter.On(FieldPath.Of(ttl.Name), FilterOperator.Gt, FilterValue.Of(boundary));
        if (Nullable.GetUnderlyingType(ttl.ClrType) is null) return notExpired;

        return Filter.Any(
            Filter.On(FieldPath.Of(ttl.Name), FilterOperator.Eq, FilterValue.Of(null)),
            notExpired);
    }
}
