using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Pipeline;

/// <summary>
/// Built-in write-stamp that normalizes the descriptor's writable <c>[Trim]</c>, <c>[Lowercase]</c> and
/// <c>[Uppercase]</c> string members in place, before validation and persistence transforms. A member it cannot
/// normalize (not a string, or not writable) is left alone: hygiene never throws.
/// </summary>
internal sealed class HygieneWriteStamp : IWriteStamp
{
    private const EntityMemberFlags Hygiene = EntityMemberFlags.Trim | EntityMemberFlags.Lowercase | EntityMemberFlags.Uppercase;

    private readonly EntityMember[] _members;

    private HygieneWriteStamp(EntityMember[] members) => _members = members;

    /// <summary>The stamp for <paramref name="descriptor"/>, or <see langword="null"/> when it declares no hygiene.</summary>
    public static HygieneWriteStamp? For(EntityDescriptor descriptor)
    {
        var members = descriptor.Members
            .Where(static m => (m.Flags & Hygiene) != 0 && m.CanWrite && m.ClrType == typeof(string))
            .ToArray();
        return members.Length == 0 ? null : new HygieneWriteStamp(members);
    }

    /// <summary>50 — after identity (0), before <c>[Timestamp]</c> (100) and value-protecting transforms.</summary>
    public int Priority => 50;

    public void Apply(object entity)
    {
        foreach (var member in _members)
        {
            if (member.Get(entity) is not string { Length: > 0 } current) continue;
            var normalized = HygieneTransform.Apply(
                current,
                member.Has(EntityMemberFlags.Trim),
                member.Has(EntityMemberFlags.Lowercase),
                member.Has(EntityMemberFlags.Uppercase));
            if (!string.Equals(normalized, current, StringComparison.Ordinal)) member.Set(entity, normalized);
        }
    }
}
