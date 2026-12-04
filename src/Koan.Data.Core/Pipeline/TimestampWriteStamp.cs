using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp that applies <c>[Timestamp]</c> set-once (CreatedAt) and <c>[Timestamp(OnSave = true)]</c>
/// on-save (UpdatedAt) semantics to the descriptor's writable <see cref="DateTimeOffset"/> members. Every Entity write
/// path, including batches, consumes the same stamp plan.
/// </summary>
internal sealed class TimestampWriteStamp : ITimedWriteStamp
{
    private readonly EntityMember[] _always;
    private readonly EntityMember[] _once;

    private TimestampWriteStamp(EntityMember[] always, EntityMember[] once)
    {
        _always = always;
        _once = once;
    }

    /// <summary>The stamp for <paramref name="descriptor"/>, or <see langword="null"/> when it declares no timestamp.</summary>
    public static TimestampWriteStamp? For(EntityDescriptor descriptor)
    {
        var always = Stamped(descriptor, EntityMemberFlags.TimestampOnSave);
        var once = Stamped(descriptor, EntityMemberFlags.Timestamp);
        return always.Length == 0 && once.Length == 0 ? null : new TimestampWriteStamp(always, once);

        static EntityMember[] Stamped(EntityDescriptor descriptor, EntityMemberFlags flag)
            => descriptor.Members.Where(m => m.Has(flag) && m.CanWrite && m.ClrType == typeof(DateTimeOffset)).ToArray();
    }

    /// <summary>100 — after identity, before any value-protecting transform.</summary>
    public int Priority => 100;

    public void Apply(object entity) => Apply(entity, EntityContext.Clock);

    public void Apply(object entity, TimeProvider clock)
    {
        var now = clock.GetUtcNow();
        foreach (var member in _always) member.Set(entity, now);
        foreach (var member in _once)
        {
            if (member.Get(entity) is DateTimeOffset { Ticks: 0 }) member.Set(entity, now);
        }
    }
}
