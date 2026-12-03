using System.ComponentModel.DataAnnotations.Schema;
using Koan.Data.Abstractions.Annotations;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Koan.Data.Core;

public static class IndexMetadata
{
    // Type-plane memoization (DATA-0105 §3). The index set is a pure function of the entity type; it is read
    // on every relational schema-ensure and on several adapter write paths, so it is computed once per type.
    private static readonly ConditionalWeakTable<Type, Indexes> Cache = new();

    public static IReadOnlyList<IndexSpec> GetIndexes(Type aggregateType)
        => Cache.GetValue(aggregateType, static type => new Indexes(Compute(type))).Items;

    private static IReadOnlyList<IndexSpec> Compute(Type aggregateType)
    {
        var results = new List<IndexSpec>();

        // Implicit PK/unique from [Identifier] (or Id by convention)
        var identity = Model.EntityDescriptor.TryFor(aggregateType, out var descriptor) ? descriptor.Identity.Property : null;
        if (identity is not null)
        {
            results.Add(new IndexSpec(
                Name: null, // adapters derive e.g., pk_{storage}
                Properties: new[] { identity },
                Unique: true,
                IsPrimaryKey: true,
                IsImplicit: true
            ));
        }

        // Property-level [Index] and [Unique]. Insertion order is tracked explicitly so iteration is deterministic
        // (a Dictionary's enumeration order is not contractually stable), and an anonymous single-property
        // index is disambiguated by its attribute POSITION — not a per-call Guid — so the group key is stable
        // across calls while two attributes on the same property still stay distinct.
        var props = aggregateType.GetProperties(BindingFlags.Instance | BindingFlags.Public);
        var order = new List<string>();
        var groups = new Dictionary<string, List<(int order, PropertyInfo prop, string? name, bool unique, bool ttl)>>();

        foreach (var p in props)
        {
            var attrs = CollectPropertyIndexes(p);
            if (attrs.Count > 0)
                EnsureIndexable(aggregateType, p);
            for (var i = 0; i < attrs.Count; i++)
            {
                var attr = attrs[i];
                var key = attr.Name ?? attr.Group ?? $"__single__:{p.Name}:{i}";
                if (!groups.TryGetValue(key, out var list))
                {
                    groups[key] = list = new();
                    order.Add(key);
                }
                list.Add((attr.Order, p, attr.Name, attr.Unique, attr.Ttl));
            }
        }

        foreach (var key in order)
        {
            var list = groups[key];
            // Skip explicit single-field index on Identifier (covered by PK)
            if (list.Count == 1 && identity is not null && list[0].prop == identity) continue;

            var ordered = list.OrderBy(t => t.order).ToList();
            var properties = ordered.Select(t => t.prop).ToArray();
            // If any attribute in the group has Unique=true, treat as unique
            var unique = ordered.Any(t => t.unique);
            var ttl = ordered.Any(t => t.ttl);
            var name = ordered.Select(t => t.name).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
            results.Add(new IndexSpec(name, properties, unique, IsPrimaryKey: false, IsImplicit: false, Ttl: ttl));
        }

        // Class-level [Index(Fields=[...])] and [Unique(Fields=[...])]
        foreach (var idx in CollectClassIndexes(aggregateType))
        {
            var declared = IndexAttribute.ResolveFieldsFor(aggregateType, idx.Name, idx.Group, idx.Fields, anchoredPropertyName: null);
            var fields = new List<PropertyInfo>();
            foreach (var fieldName in declared)
            {
                var p = props.FirstOrDefault(pp => string.Equals(pp.Name, fieldName, StringComparison.Ordinal));
                if (p is null) continue; // ignore invalid
                EnsureIndexable(aggregateType, p);
                // Skip explicit Id-only index
                if (p == identity && declared.Count == 1) { fields.Clear(); break; }
                fields.Add(p);
            }
            if (fields.Count == 0) continue;
            results.Add(new IndexSpec(idx.Name, fields, idx.Unique, IsPrimaryKey: false, IsImplicit: false, Ttl: idx.Ttl));
        }

        // Property-level [Ttl]: emit one Ttl=true, FallbackPlainIndex=true IndexSpec, deduplicating if [Index] was also placed on it.
        foreach (var p in props)
        {
            var ttlAttr = p.GetCustomAttribute<TtlAttribute>(inherit: true);
            if (ttlAttr is null) continue;
            EnsureTtlIndexable(aggregateType, p);
            if (identity == p) continue;

            var existingIndex = results.FindIndex(ix =>
                !ix.IsPrimaryKey && ix.Properties.Count == 1 && ix.Properties[0] == p);
            if (existingIndex >= 0)
            {
                var existing = results[existingIndex];
                results[existingIndex] = existing with
                {
                    Name = ttlAttr.Name ?? existing.Name,
                    Ttl = true,
                    FallbackPlainIndex = true
                };
            }
            else
            {
                results.Add(new IndexSpec(
                    ttlAttr.Name,
                    new[] { p },
                    Unique: false,
                    IsPrimaryKey: false,
                    IsImplicit: false,
                    Ttl: true)
                {
                    FallbackPlainIndex = true
                });
            }
        }

        return results.ToArray();
    }

    private static void EnsureTtlIndexable(Type entityType, PropertyInfo property)
    {
        if (property.IsDefined(typeof(ClassifiedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Ttl] cannot be placed on classified property '{entityType.Name}.{property.Name}'.");
        if (property.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
            property.IsDefined(typeof(NotMappedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Ttl] cannot be placed on unpersisted property '{entityType.Name}.{property.Name}' marked [IgnoreStorage] or [NotMapped].");
        var effective = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        if (effective != typeof(DateTime) && effective != typeof(DateTimeOffset))
            throw new InvalidOperationException(
                $"[Ttl] on '{entityType.Name}.{property.Name}' requires DateTime, DateTime?, DateTimeOffset, or DateTimeOffset?.");
    }

    private static List<(string? Name, string? Group, int Order, bool Unique, bool Ttl)> CollectPropertyIndexes(PropertyInfo property)
    {
        var list = new List<(string? Name, string? Group, int Order, bool Unique, bool Ttl)>();
        foreach (var attr in property.GetCustomAttributes<IndexAttribute>(inherit: true))
            list.Add((attr.Name, attr.Group, attr.Order, attr.Unique, attr.Ttl));
        foreach (var attr in property.GetCustomAttributes<UniqueAttribute>(inherit: true))
            list.Add((attr.Name, attr.Group, attr.Order, Unique: true, Ttl: false));
        return list;
    }

    private static List<(string? Name, string? Group, string[]? Fields, bool Unique, bool Ttl)> CollectClassIndexes(Type aggregateType)
    {
        var list = new List<(string? Name, string? Group, string[]? Fields, bool Unique, bool Ttl)>();
        foreach (var attr in aggregateType.GetCustomAttributes<IndexAttribute>(inherit: true))
            list.Add((attr.Name, attr.Group, attr.Fields, attr.Unique, attr.Ttl));
        foreach (var attr in aggregateType.GetCustomAttributes<UniqueAttribute>(inherit: true))
            list.Add((attr.Name, attr.Group, attr.Fields, Unique: true, Ttl: false));
        return list;
    }

    private static void EnsureIndexable(Type entityType, PropertyInfo property)
    {
        if (property.IsDefined(typeof(ClassifiedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Index] cannot be placed on classified property '{entityType.Name}.{property.Name}'. " +
                "Classified fields are encrypted with a randomized nonce at rest and cannot be indexed; remove [Index].");
        if (property.IsDefined(typeof(IgnoreStorageAttribute), inherit: true) ||
            property.IsDefined(typeof(NotMappedAttribute), inherit: true))
            throw new InvalidOperationException(
                $"[Index] cannot be placed on unpersisted property '{entityType.Name}.{property.Name}' marked [IgnoreStorage] or [NotMapped]. " +
                "Remove [Index] or persist the property.");
    }

    private sealed record Indexes(IReadOnlyList<IndexSpec> Items);
}
