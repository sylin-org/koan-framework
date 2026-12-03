using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Sorting;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Sorting;

/// <summary>
/// Resolves dot-path strings into structured <see cref="MemberPath"/> instances. Strict by default —
/// unresolvable segments throw <see cref="InvalidSortFieldException"/>.
///
/// The member chain is the filter path's (<see cref="FieldPathResolver"/>): one field-binding contract, memoized on the
/// Entity's descriptor. Sorting adds its own refusals: a dictionary key, a classified member and an unpersisted one.
/// </summary>
public static class MemberPathResolver
{
    /// <summary>
    /// Resolves a dot-path against <typeparamref name="T"/>. Throws if any segment fails to resolve.
    /// </summary>
    public static MemberPath ResolveStrict<T>(string field) => ResolveStrict(typeof(T), field);

    /// <summary>
    /// Resolves a dot-path against the given root type. Throws if any segment fails to resolve.
    /// </summary>
    public static MemberPath ResolveStrict(Type rootType, string field)
    {
        if (rootType is null) throw new ArgumentNullException(nameof(rootType));
        if (string.IsNullOrWhiteSpace(field))
            throw new InvalidSortFieldException(field ?? string.Empty, rootType, string.Empty, "Field is empty.");

        var segments = field.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (segments.Length == 0)
            throw new InvalidSortFieldException(field, rootType, string.Empty, "Field is empty after trim.");

        ResolvedField resolved;
        try
        {
            resolved = FieldPathResolver.Members(rootType, FieldPath.Of(segments));
        }
        catch (InvalidFilterFieldException error)
        {
            throw new InvalidSortFieldException(field, rootType, error.FailedSegment);
        }

        if (resolved.DynamicSegments is { } dynamic)
        {
            for (var i = 0; i < dynamic.Count; i++)
                if (dynamic[i]) throw new InvalidSortFieldException(field, rootType, segments[i]);
        }

        var members = resolved.Members;
        foreach (var member in members) EnsureSortable(rootType, member);

        // Where the path first crosses into a collection: a mid-path collection is walked into before the next segment.
        var traversesCollection = false;
        var collectionIdx = -1;
        var currentType = rootType;
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0 && TryGetCollectionElementType(currentType) is not null && collectionIdx < 0)
            {
                traversesCollection = true;
                collectionIdx = i;
            }

            currentType = ((PropertyInfo)members[i]).PropertyType;
        }

        // A leaf collection (rare for sort, supported by aggregation) sorts by its element.
        var leafValueType = currentType;
        if (TryGetCollectionElementType(currentType) is { } leafElement)
        {
            traversesCollection = true;
            if (collectionIdx < 0) collectionIdx = members.Count - 1;
            leafValueType = leafElement;
        }

        return new MemberPath(rootType, members.ToArray(), leafValueType, traversesCollection, collectionIdx);
    }

    /// <summary>
    /// Refuses a member sorting cannot honour: a classified one (randomized ciphertext) or an unpersisted one. An Entity's
    /// member answers from the descriptor; a nested type that is not an Entity is read from its attributes.
    /// </summary>
    internal static void EnsureSortable(Type rootType, MemberInfo member)
    {
        bool classified, ignored;
        if (EntityDescriptor.MemberOf(member) is { } entityMember)
        {
            classified = entityMember.Has(EntityMemberFlags.Classified);
            ignored = entityMember.Has(EntityMemberFlags.Ignored);
        }
        else
        {
            classified = member.IsDefined(typeof(ClassifiedAttribute), inherit: true);
            ignored = member.IsDefined(typeof(IgnoreStorageAttribute), inherit: true)
                || member.IsDefined(typeof(NotMappedAttribute), inherit: true);
        }

        if (classified)
            throw new NotSupportedException(
                $"Property '{rootType.Name}.{member.Name}' is marked [Classified] and is encrypted with a randomized nonce at rest; sorting on classified fields is not supported.");
        if (ignored)
            throw new NotSupportedException(
                $"Property '{rootType.Name}.{member.Name}' is marked [IgnoreStorage] or [NotMapped] and is not persisted; sorting on unpersisted fields is not supported.");
    }

    /// <summary>
    /// Returns the element type when <paramref name="t"/> is a generic <see cref="IEnumerable{T}"/> (excluding string),
    /// otherwise null.
    /// </summary>
    internal static Type? TryGetCollectionElementType(Type t) => FieldPathResolver.TryGetElementType(t);
}
