using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using Koan.Data.Abstractions.Annotations;

namespace Koan.Data.Core.Model;

public sealed partial class EntityDescriptor
{
    // An owned-object chain deeper than this is not walked: a real document is far shallower, and the bound keeps a
    // pathological type graph from costing the build.
    private const int NestedDepthLimit = 8;

    /// <summary>
    /// The policy-bearing members nested below this Entity's own members, in owned objects and list or array elements
    /// (SEC-0045 §2), folded once when the descriptor is built. An encrypt-at-rest member here is reachable by the
    /// at-rest transform: one it cannot reach refuses the build.
    /// </summary>
    internal IReadOnlyList<EntityMemberPath> NestedMembers { get; }

    /// <summary>
    /// The first member, top-level or nested, whose value may not leave in the clear on <paramref name="egress"/>
    /// (its name or path); null when every member may.
    /// </summary>
    internal string? Withholds(Egress egress)
    {
        foreach (var member in _declared)
            if (!member.Policy.MayLeave(egress)) return member.Name;
        foreach (var nested in NestedMembers)
            if (!nested.Policy.MayLeave(egress)) return nested.Path;
        foreach (var (path, policy) in UnreachableNested)
            if (!policy.MayLeave(egress)) return path;
        return null;
    }

    /// <summary>
    /// The privileged, not encrypted, members nested where no path can express them (a dictionary value, nested
    /// collections, no setter, a recursive owner, past the depth bound), with their declared policy. They are not in
    /// <see cref="NestedMembers"/>, so <see cref="Withholds"/> reads them here: a value that cannot be reached to transform
    /// is withheld from every egress its declaration closes, never silently let through. One past the depth bound or in a
    /// recursive type is recorded as write-only, the strictest posture a plain privileged member can hold.
    /// </summary>
    internal IReadOnlyList<(string Path, FieldPolicy Policy)> UnreachableNested { get; }

    /// <summary>The members, top-level and nested, whose declaration demands encryption at rest, by name or path.</summary>
    internal IEnumerable<string> EncryptedAtRest()
    {
        foreach (var member in _declared)
            if (member.Policy.EncryptAtRest) yield return member.Name;
        foreach (var nested in NestedMembers)
            if (nested.Policy.EncryptAtRest) yield return nested.Path;
    }

    // Nested types have no generated member table: the generator emits the Entity's own members only. Their
    // declarations are read here, once per Entity type, from the members' CLR types.
    private static IReadOnlyList<EntityMemberPath> FoldNestedMembers(
        Type entityType,
        IReadOnlyList<EntityMember> members,
        out IReadOnlyList<(string Path, FieldPolicy Policy)> unreachable)
    {
        List<EntityMemberPath>? found = null;
        List<(string Path, FieldPolicy Policy)>? blocked = null;
        foreach (var member in members)
        {
            if (member.Policy.IsPrivileged || member.Has(EntityMemberFlags.Identity)) continue;
            if (!TryShape(member.ClrType, out var owned, out var elements, out var why)) continue;
            if (Bearing(owned) == Bears.Nothing) continue;

            var path = member.Name + (elements ? "[]" : "");
            var columnPath = member.ColumnName + (elements ? "[]" : "");
            why ??= !member.CanWrite ? $"'{member.Name}' has no setter"
                : owned.IsValueType ? $"its owner '{owned.Name}' is a value type"
                : null;
            var visiting = new HashSet<Type> { entityType, owned };
            Fold(entityType, member, elements, owned, [], path, columnPath, why, visiting, 1, ref found, ref blocked);
        }

        unreachable = blocked is null ? Array.Empty<(string, FieldPolicy)>() : blocked.AsReadOnly();
        return found is null ? Array.Empty<EntityMemberPath>() : found.AsReadOnly();
    }

    private static void Fold(
        Type entityType,
        EntityMember root,
        bool rootElements,
        Type ownerType,
        List<(PropertyInfo Property, bool Elements)> through,
        string path,
        string columnPath,
        string? unreachable,
        HashSet<Type> visiting,
        int depth,
        ref List<EntityMemberPath>? found,
        ref List<(string Path, FieldPolicy Policy)>? blocked)
    {
        foreach (var property in Readable(ownerType))
        {
            var type = property.PropertyType;
            var policy = FieldPolicy.Resolve(property);
            var memberPath = $"{path}.{property.Name}";
            if (policy.IsPrivileged)
            {
                if (policy.EncryptAtRest)
                {
                    var refusal = unreachable
                        ?? (type != typeof(string) ? $"it is '{type.Name}', and encryption at rest covers string members only"
                            : property.GetSetMethod(nonPublic: true) is null ? "it has no setter"
                            : null);
                    if (refusal is not null) throw Unreachable(entityType, memberPath, refusal);
                }

                if (unreachable is null)
                    (found ??= []).Add(new EntityMemberPath(
                        root, rootElements, through.ToArray(), property, policy, memberPath, $"{columnPath}.{property.Name}"));
                else
                    (blocked ??= []).Add((memberPath, policy));
                continue;
            }

            if (!TryShape(type, out var owned, out var elements, out var why)) continue;
            var bearing = Bearing(owned);
            if (bearing == Bears.Nothing) continue;

            // A classified member past the depth bound or inside a recursive type would be reached on one path and missed
            // on the next: refuse it rather than store any copy of it in the clear.
            if (depth >= NestedDepthLimit || visiting.Contains(owned))
            {
                if (bearing == Bears.Encrypted)
                    throw Unreachable(entityType, $"{memberPath}.*", depth >= NestedDepthLimit
                        ? $"it is nested deeper than {NestedDepthLimit} owned objects"
                        : $"it is held in a recursive type ('{owned.Name}')");
                (blocked ??= []).Add(($"{memberPath}.*", new FieldPolicy(true, false, WirePolicy.WriteOnly, null)));
                continue;
            }

            visiting.Add(owned);

            why ??= unreachable
                ?? (property.GetSetMethod(nonPublic: true) is null ? $"'{property.Name}' on its path has no setter"
                    : owned.IsValueType ? $"its owner '{owned.Name}' is a value type"
                    : null);
            through.Add((property, elements));
            var suffix = elements ? "[]" : "";
            Fold(entityType, root, rootElements, owned, through, memberPath + suffix, $"{columnPath}.{property.Name}{suffix}",
                why, visiting, depth + 1, ref found, ref blocked);
            through.RemoveAt(through.Count - 1);
            visiting.Remove(owned);
        }
    }

    private static InvalidOperationException Unreachable(Type entityType, string memberPath, string why)
        => new($"Entity '{entityType.FullName}' declares [Classified] member '{memberPath}', which encryption at rest cannot " +
               $"reach: {why}. Make it a writable string on an owned object or on an array or List<T> element, or declare " +
               "it [Privileged] if it need not be encrypted (SEC-0045).");

    private static IEnumerable<PropertyInfo> Readable(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetGetMethod() is null) continue;
            var propertyType = property.PropertyType;
            if (propertyType.IsByRefLike || propertyType.IsPointer || propertyType.IsByRef) continue;
            yield return property;
        }
    }

    private enum Bears
    {
        Nothing = 0,
        Privileged = 1,
        Encrypted = 2,
    }

    private static readonly ConcurrentDictionary<Type, Bears> Bearings = new();

    // What a type's whole reachable member graph declares, once per type: the walk descends only where a declaration is.
    private static Bears Bearing(Type type) => Bearings.GetOrAdd(type, static root =>
    {
        var bears = Bears.Nothing;
        var seen = new HashSet<Type> { root };
        var pending = new Stack<Type>();
        pending.Push(root);
        while (pending.TryPop(out var current))
        {
            foreach (var property in Readable(current))
            {
                var policy = FieldPolicy.Resolve(property);
                if (policy.EncryptAtRest) return Bears.Encrypted;
                if (policy.IsPrivileged)
                {
                    bears = Bears.Privileged;
                    continue;
                }

                if (TryShape(property.PropertyType, out var owned, out _, out _) && seen.Add(owned)) pending.Push(owned);
            }
        }

        return bears;
    });

    // The object type a member owns, if any: itself, or the element of one array or list level. A dictionary value, a
    // non-list collection or a collection of collections is still walked, so a classified member in it is found, but it
    // is unreachable (why) and refuses the build.
    private static bool TryShape(Type declared, out Type owned, out bool elements, out string? why)
    {
        owned = Nullable.GetUnderlyingType(declared) ?? declared;
        elements = false;
        why = null;
        var levels = 0;
        while (true)
        {
            if (levels >= NestedDepthLimit)
            {
                why ??= $"it is held in collections nested deeper than {NestedDepthLimit} levels";
                break;
            }

            if (owned == typeof(string) || owned.IsArray && owned.GetElementType() == typeof(byte)) return false;
            if (DictionaryValue(owned) is { } value)
            {
                why ??= $"it is held under a dictionary value ('{owned.Name}')";
                owned = Nullable.GetUnderlyingType(value) ?? value;
                levels++;
                continue;
            }

            if (Element(owned, out var listShaped) is { } element)
            {
                if (!listShaped) why ??= $"'{owned.Name}' is not an array or a list";
                if (levels > 0 || elements) why ??= $"it is held in a collection of collections ('{owned.Name}')";
                owned = Nullable.GetUnderlyingType(element) ?? element;
                if (levels == 0 && !elements) elements = true;
                levels++;
                continue;
            }

            break;
        }

        return !IsLeaf(owned);
    }

    private static Type? DictionaryValue(Type type)
    {
        foreach (var candidate in Self(type))
        {
            if (!candidate.IsGenericType) continue;
            var definition = candidate.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>))
                return candidate.GetGenericArguments()[1];
        }

        return null;
    }

    private static Type? Element(Type type, out bool listShaped)
    {
        listShaped = false;
        if (type.IsArray)
        {
            listShaped = type.GetArrayRank() == 1;
            return type.GetElementType();
        }

        foreach (var candidate in Self(type))
        {
            if (!candidate.IsGenericType || candidate.GetGenericTypeDefinition() != typeof(IEnumerable<>)) continue;
            var definition = type.IsGenericType ? type.GetGenericTypeDefinition() : null;
            listShaped = typeof(IList).IsAssignableFrom(type)
                || type.IsInterface && (definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>)
                    || definition == typeof(IList<>) || definition == typeof(IReadOnlyList<>)
                    || definition == typeof(IReadOnlyCollection<>));
            return candidate.GetGenericArguments()[0];
        }

        return null;
    }

    private static IEnumerable<Type> Self(Type type)
    {
        if (type.IsInterface) yield return type;
        foreach (var implemented in type.GetInterfaces()) yield return implemented;
    }

    // A value no member declaration can live in: a scalar, or a framework type (JSON nodes, URIs, versions).
    private static bool IsLeaf(Type type)
        => type.IsPrimitive || type.IsEnum || type.IsPointer || type == typeof(object) || type == typeof(decimal)
           || type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)
                                           || ns == "Microsoft" || ns.StartsWith("Microsoft.", StringComparison.Ordinal));
}
