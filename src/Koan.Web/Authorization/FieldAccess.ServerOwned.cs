using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Lifecycle;
using Koan.Data.Core.Model;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Web.Authorization;

// SEC-0044: a server-owned member is shown on the wire and never bound from it. Its declaration is
// FieldPolicy.IsWireWriteDenied ([ServerOwned], folded on the Entity descriptor), plus the state member of every Entity
// whose host declares Lifecycle.States(...). FieldAccess is the one enforcer: a write path that holds the stored value
// reconciles the bound candidate against it (DemandServerOwned); an intake body, which only ever creates, refuses a
// server-owned member while it is bound (AsIntake).
public sealed partial class FieldAccess
{
    private static readonly ConcurrentDictionary<Type, OwnedMember[]> DeclaredOwnedCache = new();
    private static readonly ConcurrentDictionary<Type, OwnedMember[]> ChildrenCache = new();
    private static readonly ConcurrentDictionary<Type, bool> ReachCache = new();
    private static readonly ConcurrentDictionary<(Type Type, string Member), object?> BaselineCache = new();

    // The server-owned members a wire document named, recorded on the instance it was bound into (see TrackWire).
    private static readonly ConditionalWeakTable<object, HashSet<string>> WireNamed = new();

    private readonly List<(Type Entity, string Member)> _stateMembers = [];
    private readonly Dictionary<Type, OwnedMember[]> _owned = new();
    private bool _intake;
    private bool _intakeIdentity;

    /// <summary>
    /// Whether the prepared contract binds a server-owned member (SEC-0044), so a write path must reconcile what it
    /// bound against what is stored with <see cref="DemandServerOwned"/>.
    /// </summary>
    public bool HasServerOwned => _types.Any(type => Owned(type).Length != 0 || Reaches(type));

    /// <summary>
    /// Marks this preparation as an intake body: an arrival that only ever creates, so any value it supplies for a
    /// server-owned member is refused while it is bound, and with <paramref name="serverAssignsIdentity"/> its identity
    /// is refused too (the server resolves it, for instance by match keys).
    /// </summary>
    public FieldAccess AsIntake(bool serverAssignsIdentity)
    {
        _intake = true;
        _intakeIdentity = serverAssignsIdentity;
        return this;
    }

    /// <summary>
    /// Reconciles a wire-bound <paramref name="candidate"/> with the <paramref name="stored"/> value it would replace
    /// (null on create). For each server-owned member, in the candidate and in every object it carries: an absent value
    /// keeps the stored one, a value equal to the stored one is accepted, and any other value, or any value on create,
    /// is refused with an <see cref="UnauthorizedAccessException"/> naming the member. A member whose value is an object
    /// rather than a scalar is never taken from the wire: it keeps the stored value, or a new instance's on create.
    /// </summary>
    public void DemandServerOwned(object candidate, object? stored)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        Reconcile(candidate, stored, new HashSet<object>(ReferenceEqualityComparer.Instance));
    }

    private void FoldStateMembers(IServiceProvider services)
    {
        foreach (var catalog in services.GetServices<IEntityStateMachineCatalog>())
            foreach (var machine in catalog.StateMachines)
                _stateMembers.Add((catalog.EntityType, machine.StatePropertyName));
    }

    // The names a wire document supplied for the server-owned members of this instance; null when the instance was not
    // bound from a wire document by this serializer contract.
    private static HashSet<string>? NamedOnWire(object candidate)
        => WireNamed.TryGetValue(candidate, out var named) ? named : null;

    // Whether the guarded serializer records which server-owned members the wire document named while binding.
    internal bool BindsServerOwned => HasServerOwned;

    // Wraps the setter of a server-owned member so binding it records that the document named it: presence on the wire,
    // not equality with a new instance's initializer, decides whether the client supplied it.
    private void TrackWire(System.Text.Json.Serialization.Metadata.JsonPropertyInfo property, MemberInfo member, Type type)
    {
        if (type.IsValueType || property.Set is not { } assign) return;
        if (!FieldPolicy.Resolve(member).IsWireWriteDenied && !IsStateMember(type, member.Name)) return;
        var name = member.Name;
        property.Set = (instance, value) =>
        {
            WireNamed.GetOrCreateValue(instance).Add(name);
            assign(instance, value);
        };
    }

    // Records the document on every bound instance of a type that carries server-owned members, so a body that names none
    // of them (the omit case) still has an entry: absence is known from the wire, never inferred from an initializer.
    private void TrackInstance(System.Text.Json.Serialization.Metadata.JsonTypeInfo typeInfo)
    {
        var type = typeInfo.Type;
        if (type.IsValueType) return;
        if (DeclaredOwned(type).Length == 0 && !_stateMembers.Any(state => state.Entity.IsAssignableFrom(type))) return;
        var previous = typeInfo.OnDeserializing;
        typeInfo.OnDeserializing = instance =>
        {
            WireNamed.GetValue(instance, static _ => new HashSet<string>(StringComparer.Ordinal));
            previous?.Invoke(instance);
        };
    }

    private bool IsStateMember(Type type, string member)
        => _stateMembers.Any(state => state.Entity.IsAssignableFrom(type) && string.Equals(state.Member, member, StringComparison.Ordinal));

    private void Reconcile(object candidate, object? stored, HashSet<object> visited)
    {
        if (!visited.Add(candidate)) return;
        var type = candidate.GetType();
        if (stored is not null && !type.IsInstanceOfType(stored)) stored = null;
        var named = NamedOnWire(candidate);

        foreach (var member in Owned(type))
        {
            var value = member.Get(candidate);
            if (!IsScalar(member.Type))
            {
                if (member.Set is null) continue;
                // An object-valued server-owned member is never taken from the wire.
                member.Set(candidate, stored is not null ? member.Get(stored) : FreshValue(type, member));
                continue;
            }

            if (named is not null)
            {
                // The wire document is known: what it named is what the client supplied, whatever the instance's initializer produced.
                if (!named.Contains(member.Name))
                {
                    // Absent from the wire: the stored value stays, and a create keeps the new instance's own value.
                    if (stored is not null) member.Set?.Invoke(candidate, member.Get(stored));
                    continue;
                }

                if (Equals(value, stored is not null ? member.Get(stored) : Baseline(type, member))) continue;
                throw new UnauthorizedAccessException(Refusal(type, member));
            }

            // No wire document (trusted in-process candidate, or a document applied as a patch over the stored row): a value
            // equal to what a new instance carries is taken as absent.
            var fresh = Baseline(type, member);
            var kept = stored is not null ? member.Get(stored) : fresh;
            if (Equals(value, kept)) continue;
            if (Equals(value, fresh))
            {
                // Absent from the wire: the stored value stays.
                if (stored is not null) member.Set?.Invoke(candidate, kept);
                continue;
            }

            throw new UnauthorizedAccessException(Refusal(type, member));
        }

        foreach (var child in Children(type))
        {
            var value = child.Get(candidate);
            if (value is null) continue;
            var prior = stored is null ? null : child.Get(stored);
            if (value is IEnumerable items && value is not string)
            {
                List<object?> priors = prior is IEnumerable priorItems && prior is not string ? Items(priorItems).ToList() : new List<object?>();
                foreach (var item in Items(items))
                    if (item is not null) Reconcile(item, Match(item, priors), visited);
            }
            else
            {
                Reconcile(value, prior, visited);
            }
        }
    }

    // A carried item (an element of a list or dictionary) is matched to the stored item whose server-owned values are the
    // ones it sends; an item that sends none is new, and one that sends values no stored item holds is refused.
    private object? Match(object item, List<object?> priors)
    {
        var type = item.GetType();
        var named = NamedOnWire(item);
        var supplied = Owned(type)
            .Where(member => IsScalar(member.Type)
                && (named is not null ? named.Contains(member.Name) : !Equals(member.Get(item), Baseline(type, member))))
            .ToArray();
        if (supplied.Length == 0) return null;
        return priors.FirstOrDefault(prior => prior is not null && prior.GetType() == type
            && supplied.All(member => Equals(member.Get(item), member.Get(prior))));
    }

    private static IEnumerable<object?> Items(IEnumerable value)
        => value is IDictionary dictionary ? dictionary.Values.Cast<object?>() : value.Cast<object?>();

    private string Refusal(Type type, OwnedMember member)
        => IsStateMember(type, member.Name)
            ? $"Field '{member.WireName}' is server-owned: it moves only through its transitions. Omit it or send back the value you read, and call the transition to change it."
            : $"Field '{member.WireName}' is server-owned: a request cannot set it. Omit it, or send back the value you read.";

    private OwnedMember[] Owned(Type type)
    {
        if (_owned.TryGetValue(type, out var owned)) return owned;
        var declared = DeclaredOwned(type);
        var states = _stateMembers
            .Where(state => state.Entity.IsAssignableFrom(type) && declared.All(member => member.Name != state.Member))
            .Select(state => OwnedMemberNamed(type, state.Member))
            .OfType<OwnedMember>()
            .ToArray();
        var resolved = states.Length == 0 ? declared : declared.Concat(states).ToArray();
        _owned[type] = resolved;
        return resolved;
    }

    private bool Reaches(Type type)
        => Children(type).Length != 0 || _stateMembers.Any(state => state.Entity.IsAssignableFrom(type));

    // ---------------------------------------------------------------- intake

    private bool RefusesIntakeMembers
        => _intake && _types.Any(type => DescribeMembers(type).Any(member => IsIntakeRefused(member, type)));

    private IEnumerable<MemberInfo> DescribeMembers(Type type) => Describe(type).Members;

    private bool IsIntakeRefused(MemberInfo member, Type type)
    {
        if (!_intake) return false;
        if (FieldPolicy.Resolve(member).IsWireWriteDenied || IsStateMember(type, member.Name)) return true;
        return _intakeIdentity && IsIntakeRoot(type)
            && EntityDescriptor.TryFor(type, out var descriptor)
            && string.Equals(descriptor.Identity.Name, member.Name, StringComparison.Ordinal);
    }

    private bool IsIntakeRoot(Type type)
    {
        if (type == _root) return true;
        var info = MetadataOptions.GetTypeInfo(_root);
        return info.Kind == System.Text.Json.Serialization.Metadata.JsonTypeInfoKind.Enumerable
            && (info.ElementType ?? ResolveEnumerableItemType(_root)) == type;
    }

    private string IntakeRefusal(MemberInfo member, string wireName, Type type)
        => !FieldPolicy.Resolve(member).IsWireWriteDenied && !IsStateMember(type, member.Name)
            ? $"Field '{wireName}' is assigned by the server on this intake: a request cannot name it. Omit it; the server resolves it."
            : $"Field '{wireName}' is server-owned: a request cannot set it on this intake. Omit it.";

    private void AppendIntakeSignature(StringBuilder sb)
    {
        if (_intake) sb.Append("|intake:").Append(_intakeIdentity ? '1' : '0');
        foreach (var (entity, member) in _stateMembers.OrderBy(static s => s.Entity.FullName, StringComparer.Ordinal).ThenBy(static s => s.Member, StringComparer.Ordinal))
            sb.Append('|').Append(entity.FullName).Append('.').Append(member);
    }

    // ---------------------------------------------------------------- type facts

    private static OwnedMember[] DeclaredOwned(Type type) => DeclaredOwnedCache.GetOrAdd(type, static type =>
    {
        if (IsScalar(type) || type == typeof(object)) return [];
        // An Entity's server-owned members are folded once on its descriptor (generated, so NativeAOT reads no attribute).
        if (EntityDescriptor.TryFor(type, out var descriptor))
            return descriptor.Members
                .Where(static member => member.Policy.IsWireWriteDenied)
                .Select(static member => FromEntityMember(member))
                .ToArray();
        return Properties(type)
            .Where(static property => FieldPolicy.Resolve(property).IsWireWriteDenied)
            .Select(FromProperty)
            .ToArray();
    });

    private static OwnedMember? OwnedMemberNamed(Type type, string name)
    {
        if (EntityDescriptor.TryFor(type, out var descriptor))
            return descriptor.Member(name) is { } member ? FromEntityMember(member) : null;
        return Properties(type).FirstOrDefault(property => property.Name == name) is { } found ? FromProperty(found) : null;
    }

    // The members whose value can carry a server-owned member further down (a BlobRef, a list of them).
    private static OwnedMember[] Children(Type type) => ChildrenCache.GetOrAdd(type, static type =>
    {
        if (IsScalar(type) || IsFrameworkType(type)) return [];
        var owned = DeclaredOwned(type).Select(static member => member.Name).ToHashSet(StringComparer.Ordinal);
        return Properties(type)
            .Where(property => !owned.Contains(property.Name) && CarriesServerOwned(property.PropertyType))
            .Select(FromProperty)
            .ToArray();
    });

    private static bool CarriesServerOwned(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (ReachCache.TryGetValue(type, out var known)) return known;
        var reaches = CarriesServerOwned(type, new HashSet<Type>());
        ReachCache[type] = reaches;
        return reaches;
    }

    private static bool CarriesServerOwned(Type type, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (IsScalar(type) || type == typeof(object) || !visited.Add(type)) return false;
        if (ItemType(type) is { } item) return CarriesServerOwned(item, visited);
        if (IsFrameworkType(type)) return false;
        if (DeclaredOwned(type).Length != 0) return true;
        return Properties(type).Any(property => CarriesServerOwned(property.PropertyType, visited));
    }

    private static Type? ItemType(Type type)
    {
        if (type == typeof(string)) return null;
        if (type.IsArray) return type.GetElementType();
        var interfaces = new List<Type>();
        if (type.IsInterface) interfaces.Add(type);
        interfaces.AddRange(type.GetInterfaces());
        foreach (var iface in interfaces)
        {
            if (!iface.IsGenericType) continue;
            var definition = iface.GetGenericTypeDefinition();
            if (definition == typeof(IDictionary<,>) || definition == typeof(IReadOnlyDictionary<,>))
                return iface.GetGenericArguments()[1];
        }
        foreach (var iface in interfaces)
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return iface.GetGenericArguments()[0];
        return null;
    }

    private static bool IsFrameworkType(Type type)
        => type.Namespace is { } ns && (ns == "System" || ns.StartsWith("System.", StringComparison.Ordinal)
            || ns.StartsWith("Microsoft.", StringComparison.Ordinal));

    private static IEnumerable<PropertyInfo> Properties(Type type)
        => type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(static property => property.GetIndexParameters().Length == 0 && property.GetGetMethod() is not null);

    private static bool IsScalar(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)
            || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(TimeSpan)
            || type == typeof(Guid) || type == typeof(DateOnly) || type == typeof(TimeOnly) || type == typeof(Uri);
    }

    // The value a new instance of the containing type carries: what the server sets when the wire says nothing.
    private static object? Baseline(Type type, OwnedMember member)
        => BaselineCache.GetOrAdd((type, member.Name), static (_, state) =>
            TryCreate(state.Type) is { } fresh ? state.Member.Get(fresh) : DefaultOf(state.Member.Type), (Type: type, Member: member));

    private static object? FreshValue(Type type, OwnedMember member)
        => TryCreate(type) is { } fresh ? member.Get(fresh) : DefaultOf(member.Type);

    private static object? TryCreate(Type type)
    {
        if (type.IsAbstract || type.IsInterface) return null;
        try
        {
            return Activator.CreateInstance(type);
        }
        catch (Exception error) when (error is MissingMethodException or MemberAccessException or TargetInvocationException
            or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static object? DefaultOf(Type type)
        => type.IsValueType && Nullable.GetUnderlyingType(type) is null ? RuntimeHelpers.GetUninitializedObject(type) : null;

    private static OwnedMember FromEntityMember(EntityMember member)
        => new(member.Name, member.JsonName, member.ClrType, member.Get,
            member.CanWrite ? new Action<object, object?>(member.Set) : null);

    private static OwnedMember FromProperty(PropertyInfo property)
    {
        var wire = property.GetCustomAttribute<JsonPropertyNameAttribute>(inherit: true)?.Name;
        var setter = property.GetSetMethod(nonPublic: true);
        return new OwnedMember(
            property.Name,
            string.IsNullOrEmpty(wire) ? JsonNamingPolicy.CamelCase.ConvertName(property.Name) : wire,
            property.PropertyType,
            new Func<object, object?>(property.GetValue),
            setter is null ? null : new Action<object, object?>(property.SetValue));
    }

    private sealed record OwnedMember(
        string Name,
        string WireName,
        Type Type,
        Func<object, object?> Get,
        Action<object, object?>? Set);
}
