using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp (priority 110) that stamps an unset <c>[Ttl]</c> member from <c>[ExpiresAfter]</c>
/// using <see cref="EntityContext.Clock"/> and normalizes an explicit <see cref="DateTime"/> value to UTC.
/// </summary>
internal sealed class TtlWriteStamp(EntityMember ttl, TimeSpan? duration) : ITimedWriteStamp
{
    public int Priority => 110;

    /// <summary>
    /// <paramref name="now"/> in the <c>[Ttl]</c> member's own clock type: a <see cref="DateTimeOffset"/>, or a UTC
    /// <see cref="DateTime"/>. Stamping, the read filter and the purge compare against this one value.
    /// </summary>
    public static object Instant(EntityMember ttl, DateTimeOffset now)
        => (Nullable.GetUnderlyingType(ttl.ClrType) ?? ttl.ClrType) == typeof(DateTimeOffset) ? (object)now : now.UtcDateTime;

    public void Apply(object entity) => Apply(entity, EntityContext.Clock);

    public void Apply(object entity, TimeProvider clock)
    {
        var current = ttl.Get(entity);
        if (current is null || current is DateTimeOffset { Ticks: 0 } || current is DateTime { Ticks: 0 })
        {
            if (duration is { } d) ttl.Set(entity, Instant(ttl, clock.GetUtcNow() + d));
            return;
        }

        if (current is DateTime { Kind: not DateTimeKind.Utc } local)
        {
            ttl.Set(entity, local.Kind == DateTimeKind.Unspecified
                ? DateTime.SpecifyKind(local, DateTimeKind.Utc)
                : local.ToUniversalTime());
        }
    }
}
