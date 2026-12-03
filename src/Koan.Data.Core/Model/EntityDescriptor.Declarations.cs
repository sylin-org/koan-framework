using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Model;

/// <summary>
/// The declaration fold (data 2). An attribute is its own parser: the generated registration constructs each
/// <see cref="IEntityDeclaration"/> application (and those of the bases the Abstractions assembly names with
/// <see cref="EntityDeclarationBaseAttribute"/>), the reflective build reads the same applications, and this fold turns
/// the instances into the descriptor's index declarations and projection. Two builds, one meaning.
/// </summary>
public sealed partial class EntityDescriptor
{
    private static readonly HashSet<Type> ScalarTypes =
    [
        typeof(string), typeof(bool), typeof(byte), typeof(sbyte), typeof(short), typeof(ushort),
        typeof(int), typeof(uint), typeof(long), typeof(ulong), typeof(float), typeof(double), typeof(decimal),
        typeof(DateTime), typeof(DateTimeOffset), typeof(Guid),
    ];

    /// <summary>The type's declaration attributes, nearest type first, as <c>GetCustomAttributes(inherit: true)</c> lists them.</summary>
    internal IReadOnlyList<Attribute> Declarations { get; }

    /// <summary>
    /// The index declarations: the implicit primary key on the identity, then the members' <c>[Index]</c> and
    /// <c>[Unique]</c> (grouped by name or group, ordered by <c>Order</c>), the type's, and the <c>[Ttl]</c> member's.
    /// </summary>
    public IReadOnlyList<IndexSpec> Indexes { get; }

    /// <summary>
    /// The scalar members a store projects to columns: every persisted member but the identity whose type is a scalar or
    /// an enum, with its column name and whether a non-TTL index covers it.
    /// </summary>
    public IReadOnlyList<ProjectedProperty> Projection { get; }

    internal static TAttribute? Declaration<TAttribute>(IReadOnlyList<Attribute> declarations) where TAttribute : Attribute
    {
        foreach (var declaration in declarations)
        {
            if (declaration is TAttribute match) return match;
        }

        return null;
    }

    // The reflective build's feed: the declaration attributes among those reflection lists, in its order.
    private static Attribute[] DeclarationsOf(object[] attributes)
    {
        List<Attribute>? declarations = null;
        foreach (var attribute in attributes)
        {
            if (attribute is not Attribute declared || !IsDeclaration(declared)) continue;
            (declarations ??= []).Add(declared);
        }

        return declarations?.ToArray() ?? [];
    }

    private static bool IsDeclaration(Attribute attribute)
    {
        if (attribute is IEntityDeclaration) return true;
        foreach (var baseType in DeclarationBases.Value)
        {
            if (baseType.IsInstanceOfType(attribute)) return true;
        }

        return false;
    }

    private static readonly Lazy<Type[]> DeclarationBases = new(static () => typeof(IEntityDeclaration).Assembly
        .GetCustomAttributes<EntityDeclarationBaseAttribute>()
        .Select(static declared => declared.AttributeType)
        .ToArray());

    private IndexSpec[] FoldIndexes()
    {
        var identity = Identity.Property;
        var results = new List<IndexSpec>
        {
            // Adapters derive the primary key's name (pk_{storage}).
            new(Name: null, Properties: [identity], Unique: true, IsPrimaryKey: true, IsImplicit: true),
        };

        // Member [Index] and [Unique]: grouped by Name, else Group; an anonymous one is its own group, keyed by its
        // position on the member, so the key is stable while two on one member stay distinct. Groups keep the order
        // they were first seen in.
        var order = new List<string>();
        var groups = new Dictionary<string, List<(int Order, PropertyInfo Property, string? Name, bool Unique, bool Ttl)>>(StringComparer.Ordinal);
        foreach (var member in _members)
        {
            var declared = new List<(string? Name, string? Group, int Order, bool Unique, bool Ttl)>();
            foreach (var declaration in member.Declarations)
            {
                if (declaration is IndexAttribute index) declared.Add((index.Name, index.Group, index.Order, index.Unique, index.Ttl));
            }

            foreach (var declaration in member.Declarations)
            {
                if (declaration is UniqueAttribute unique) declared.Add((unique.Name, unique.Group, unique.Order, true, false));
            }

            if (declared.Count > 0) EnsureIndexable(member);
            for (var i = 0; i < declared.Count; i++)
            {
                var (name, group, position, isUnique, isTtl) = declared[i];
                var key = name ?? group ?? $"__single__:{member.Name}:{i}";
                if (!groups.TryGetValue(key, out var list))
                {
                    groups[key] = list = [];
                    order.Add(key);
                }

                list.Add((position, member.Property, name, isUnique, isTtl));
            }
        }

        foreach (var key in order)
        {
            var list = groups[key];
            // A single-member index on the identity is the primary key's.
            if (list.Count == 1 && list[0].Property == identity) continue;

            var ordered = list.OrderBy(static entry => entry.Order).ToList();
            results.Add(new IndexSpec(
                ordered.Select(static entry => entry.Name).FirstOrDefault(static name => !string.IsNullOrWhiteSpace(name)),
                ordered.Select(static entry => entry.Property).ToArray(),
                ordered.Any(static entry => entry.Unique),
                IsPrimaryKey: false,
                IsImplicit: false,
                Ttl: ordered.Any(static entry => entry.Ttl)));
        }

        // The type's [Index(Fields = ...)] and [Unique(Fields = ...)]; a field no member carries is skipped.
        var typeIndexes = new List<(string? Name, string? Group, string[]? Fields, bool Unique, bool Ttl)>();
        foreach (var declaration in Declarations)
        {
            if (declaration is IndexAttribute index) typeIndexes.Add((index.Name, index.Group, index.Fields, index.Unique, index.Ttl));
        }

        foreach (var declaration in Declarations)
        {
            if (declaration is UniqueAttribute unique) typeIndexes.Add((unique.Name, unique.Group, unique.Fields, true, false));
        }

        foreach (var (name, group, fields, isUnique, isTtl) in typeIndexes)
        {
            var declared = IndexAttribute.ResolveFieldsFor(EntityType, name, group, fields, anchoredPropertyName: null);
            var properties = new List<PropertyInfo>();
            foreach (var field in declared)
            {
                if (Member(field) is not { } member || !string.Equals(member.Name, field, StringComparison.Ordinal)) continue;
                EnsureIndexable(member);
                if (member == Identity && declared.Count == 1)
                {
                    properties.Clear();
                    break;
                }

                properties.Add(member.Property);
            }

            if (properties.Count > 0)
                results.Add(new IndexSpec(name, properties, isUnique, IsPrimaryKey: false, IsImplicit: false, Ttl: isTtl));
        }

        // The [Ttl] member (validated with the member table): one TTL index, merged into a single-member index already
        // declared on it.
        if (Ttl is { } ttl && ttl != Identity)
        {
            var ttlName = ttl.Declared<TtlAttribute>()?.Name;
            var existing = results.FindIndex(index =>
                !index.IsPrimaryKey && index.Properties.Count == 1 && index.Properties[0] == ttl.Property);
            if (existing >= 0)
                results[existing] = results[existing] with { Name = ttlName ?? results[existing].Name, Ttl = true, FallbackPlainIndex = true };
            else
                results.Add(new IndexSpec(ttlName, [ttl.Property], Unique: false, IsPrimaryKey: false, IsImplicit: false, Ttl: true)
                {
                    FallbackPlainIndex = true,
                });
        }

        return results.ToArray();
    }

    private ProjectedProperty[] FoldProjection()
    {
        // A TTL index is honored only by a TTL-capable store, so a member only a TTL index covers is not "indexed".
        var indexed = new HashSet<PropertyInfo>(Indexes.Where(static index => !index.Ttl).SelectMany(static index => index.Properties));
        var projection = new List<ProjectedProperty>();
        foreach (var member in _members)
        {
            if (member == Identity || member.Has(EntityMemberFlags.Ignored)) continue;
            var isEnum = member.ClrType.IsEnum;
            if (!isEnum && !ScalarTypes.Contains(member.ClrType)) continue;
            projection.Add(new ProjectedProperty(member.Property, member.ColumnName, isEnum, indexed.Contains(member.Property)));
        }

        return projection.ToArray();
    }

    private void EnsureIndexable(EntityMember member)
    {
        if (member.Has(EntityMemberFlags.Classified))
            throw new InvalidOperationException(
                $"[Index] cannot be placed on classified property '{EntityType.Name}.{member.Name}'. " +
                "Classified fields are encrypted with a randomized nonce at rest and cannot be indexed; remove [Index].");
        if (member.Has(EntityMemberFlags.Ignored))
            throw new InvalidOperationException(
                $"[Index] cannot be placed on unpersisted property '{EntityType.Name}.{member.Name}' marked [IgnoreStorage] or [NotMapped]. " +
                "Remove [Index] or persist the property.");
    }
}
