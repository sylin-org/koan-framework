using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Koan.Core.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Instructions;
using Koan.Data.Core.Polymorphism;
using Koan.Web.Hooks;

namespace Koan.Web.Authorization;

/// <summary>Operation-bound property admission shared by Web and protocol adapters. Application declarations use Access.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed partial class FieldAccess
{
    private static readonly JsonSerializerOptions MetadataOptions = CreateMetadataOptions();
    private static readonly ConcurrentDictionary<Type, Metadata> MetadataCache = new();
    private static readonly ConditionalWeakTable<JsonSerializerOptions, ConcurrentDictionary<string, JsonSerializerOptions>> GuardedCache = new();

    private readonly Type _root;
    private ClaimsPrincipal _subject = new();
    private readonly Dictionary<(Type Type, PropertyInfo Member), (bool Read, bool Write)> _decisions = new();
    private readonly HashSet<Type> _types = [];
    private readonly Func<MemberInfo, bool>? _excludeInput;
    private readonly Func<MemberInfo, bool>? _excludeOutput;
    private readonly ConcurrentDictionary<JsonSerializerOptions, JsonSerializerOptions> _instanceCache = new();

    private FieldAccess(Type root, Func<MemberInfo, bool>? excludeInput, Func<MemberInfo, bool>? excludeOutput)
    {
        _root = root;
        _excludeInput = excludeInput;
        _excludeOutput = excludeOutput;
    }

    private static JsonSerializerOptions CreateMetadataOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            TypeInfoResolver = JsonTypeInfoResolver.Combine(
                Serialization.KoanWebJsonContext.Default,
                new DefaultJsonTypeInfoResolver()),
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>Whether the prepared typed contract contains conditional properties.</summary>
    public bool HasRestrictions => _decisions.Count != 0 || _types.SelectMany(type => Describe(type).Members)
        .Any(member => _excludeInput?.Invoke(member) == true
            || _excludeOutput?.Invoke(member) == true
            || !FieldPolicy.Resolve(member).MayLeave(Egress.Wire));

    /// <summary>
    /// Unknown declared runtime types need the same guarded serializer as known conditional members, and so does an
    /// intake body that binds a server-owned member (SEC-0044): there a server-owned member counts as conditional.
    /// </summary>
    public bool RequiresGuardedSerialization => HasRestrictions || _types.Any(IsUnresolved) || RefusesIntakeMembers;

    private static bool IsUnresolved(Type type)
    {
        if (type == typeof(object)) return true;
        if (typeof(System.Dynamic.IDynamicMetaObjectProvider).IsAssignableFrom(type)) return true;
        if (typeof(System.Runtime.Serialization.ISerializable).IsAssignableFrom(type)) return true;

        var typeInfo = MetadataOptions.GetTypeInfo(type);
        if (!type.IsValueType && !type.IsSealed && typeInfo.Kind == JsonTypeInfoKind.Object)
            return true;

        if (type.IsInterface && typeInfo.Kind is not JsonTypeInfoKind.Enumerable and not JsonTypeInfoKind.Dictionary)
            return true;

        return false;
    }

    /// <summary>Refuse conditional typed contracts in a context-free serializer that cannot bind authority.</summary>
    public static void RequireUnconditional(Type rootType)
    {
        var pending = new Stack<Type>();
        var visited = new HashSet<Type>();
        pending.Push(rootType);
        while (pending.TryPop(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!visited.Add(type)) continue;
            var metadata = Describe(type);
            if (metadata.Members.Any(member => member.GetCustomAttribute<AccessAttribute>(true) is not null
                || !FieldPolicy.Resolve(member).MayLeave(Egress.Wire)))
                throw new NotSupportedException("Conditional fields require a request-bound serializer. Use the governed endpoint or custom tool operation.");
            foreach (var child in metadata.Children) pending.Push(child);
        }
    }

    /// <summary>Prepare only the root's declared type closure. Never visits object values or captures authority globally.</summary>
    public static async Task<FieldAccess> Prepare(Type rootType, IServiceProvider services,
        ClaimsPrincipal principal, CancellationToken ct = default,
        Func<MemberInfo, bool>? excludeInput = null, Func<MemberInfo, bool>? excludeOutput = null)
    {
        var access = new FieldAccess(rootType, excludeInput, excludeOutput);
        IAccessGateCache? cache = null;
        IAgentGrantStore? grants = null;
        // A mutable caller principal cannot change the decisions halfway through preparation.
        var subject = new ClaimsPrincipal(principal.Identities.Select(identity => identity.Clone()));
        access._subject = subject;
        var pending = new Stack<Type>();
        pending.Push(rootType);
        while (pending.TryPop(out var type))
        {
            ct.ThrowIfCancellationRequested();
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (!access._types.Add(type)) continue;
            var metadata = Describe(type);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Koan.Data.Core.Model.RelationshipGraph<>))
            {
                var relationships = services.GetRequiredService<Koan.Data.Core.Relationships.IRelationshipMetadata>();
                var entity = type.GetGenericArguments()[0];
                foreach (var (_, parent) in relationships.GetParentRelationships(entity)) pending.Push(parent);
                foreach (var (_, child) in relationships.GetChildRelationships(entity)) pending.Push(child);
            }
            foreach (var member in metadata.Members.OfType<PropertyInfo>())
            {
                var hasAccess = member.GetCustomAttribute<AccessAttribute>(true) is not null;
                var policy = FieldPolicy.Resolve(member);
                if (!hasAccess && policy.MayLeave(Egress.Wire)) continue;

                var readAllowed = policy.MayLeave(Egress.Wire);
                var writeAllowed = true;
                if (hasAccess)
                {
                    if (cache is null)
                    {
                        cache = services.GetRequiredService<IAccessGateCache>();
                        grants = services.GetService<IAgentGrantStore>();
                    }
                    var gate = cache.GetOrCompile(member);
                    var read = await EntityFloorAuthorizationProvider.EvaluateGate(gate.For(EntityAuthorizeActions.Read),
                        type, subject, grants, ct).ConfigureAwait(false);
                    var write = await EntityFloorAuthorizationProvider.EvaluateGate(gate.For(EntityAuthorizeActions.Write),
                        type, subject, grants, ct).ConfigureAwait(false);
                    readAllowed = readAllowed && read is AuthorizeDecision.Allow;
                    writeAllowed = write is AuthorizeDecision.Allow;
                }
                access._decisions[(type, member)] = (readAllowed, writeAllowed);
            }
            foreach (var child in metadata.Children) pending.Push(child);
        }
        access.FoldStateMembers(services);
        return access;
    }

    internal bool IsCurrent(Type rootType, ClaimsPrincipal principal)
        => rootType == _root && _subject.Identities.Count() == principal.Identities.Count()
            && _subject.Identities.Zip(principal.Identities).All(pair =>
                pair.First.AuthenticationType == pair.Second.AuthenticationType
                && pair.First.NameClaimType == pair.Second.NameClaimType
                && pair.First.RoleClaimType == pair.Second.RoleClaimType
                && pair.First.Claims.Select(ClaimValue).SequenceEqual(pair.Second.Claims.Select(ClaimValue)));

    private static (string, string, string, string, string) ClaimValue(Claim claim)
        => (claim.Type, claim.Value, claim.ValueType, claim.Issuer, claim.OriginalIssuer);

    internal Type RootType => _root;

    /// <summary>Admit fields copied into the framework's map/dict representation.</summary>
    public void DemandShape(string? shape)
    {
        if (!string.Equals(shape, "map", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(shape, "dict", StringComparison.OrdinalIgnoreCase)) return;
        DemandReadPath("Id");
        foreach (var name in new[] { "Name", "Title", "Label" })
            if (_root.GetProperty(name) is not null) DemandReadPath(name);
    }

    /// <summary>Read admission for a CLR property; an unprepared conditional runtime type refuses.</summary>
    public bool CanRead(MemberInfo member, Type? containingType = null) => Decision(member, containingType ?? _root).Read && _excludeOutput?.Invoke(member) != true;

    /// <summary>Write admission for a CLR property; an unprepared conditional runtime type refuses.</summary>
    public bool CanWrite(MemberInfo member, Type? containingType = null) => Decision(member, containingType ?? _root).Write && _excludeInput?.Invoke(member) != true;

    private (bool Read, bool Write) Decision(MemberInfo member, Type containingType)
    {
        var policy = FieldPolicy.Resolve(member);
        if (member is not PropertyInfo property || property.GetCustomAttribute<AccessAttribute>(true) is null)
            return (policy.MayLeave(Egress.Wire), true);
        if (_decisions.TryGetValue((containingType, property), out var decision))
            return (decision.Read && policy.MayLeave(Egress.Wire), decision.Write);
        throw new NotSupportedException($"Conditional field access for {property.DeclaringType?.Name}.{property.Name} was not prepared. Return a concrete typed contract instead of a polymorphic or dynamic governed value.");
    }

    /// <summary>Reject replacement when it could clear an omitted protected member.</summary>
    public void DemandReplacement()
    {
        foreach (var type in _types)
            foreach (var member in Describe(type).Members)
                if (!CanWrite(member, type)) Denied(member, "replace");
    }

    /// <summary>Validate a caller's dotted member path or JSON Pointer, including governed descendants.</summary>
    public void DemandReadPath(string path) => DemandPath(path, write: false);

    /// <summary>Validate a caller's assignment path, including governed descendants.</summary>
    public void DemandWritePath(string path) => DemandPath(path, write: true);

    /// <summary>Admit only caller-authored row filters; trusted server filters are not passed here.</summary>
    public void DemandFilter(Filter? filter)
    {
        switch (filter)
        {
            case null: return;
            case FieldFilter field:
                DemandReadPath(field.Field.ToString());
                return;
            case AllOf all:
                foreach (var child in all.Operands) DemandFilter(child);
                return;
            case AnyOf any:
                foreach (var child in any.Operands) DemandFilter(child);
                return;
            case Not not:
                DemandFilter(not.Operand);
                return;
            default:
                throw new NotSupportedException("Caller filters require typed row-field operations for field access admission.");
        }
    }

    /// <summary>Admit normalized patch paths, including disclosure and removal through from.</summary>
    public void DemandPatch(IEnumerable<PatchOp> operations)
    {
        foreach (var operation in operations)
        {
            switch (operation.Op.ToLowerInvariant())
            {
                case "test": DemandReadPath(operation.Path); break;
                case "copy":
                case "move":
                    if (string.IsNullOrEmpty(operation.From)) throw new InvalidOperationException("Patch copy/move requires from.");
                    DemandReadPath(operation.From);
                    if (operation.Op.Equals("move", StringComparison.OrdinalIgnoreCase)) DemandWritePath(operation.From);
                    DemandWritePath(operation.Path);
                    break;
                case "add":
                case "replace":
                case "remove": DemandWritePath(operation.Path); break;
                default: throw new NotSupportedException("This patch operation has no supported field access semantics.");
            }
        }
    }

    private void DemandPath(string path, bool write)
    {
        var parts = path.StartsWith('/')
            ? path[1..].Split('/').Select(part => part.Replace("~1", "/").Replace("~0", "~")).ToArray()
            : path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        var current = _root;
        foreach (var part in parts.Where(part => part.Length != 0))
        {
            current = Nullable.GetUnderlyingType(current) ?? current;
            var typeInfo = MetadataOptions.GetTypeInfo(current);
            if (typeInfo.Kind == JsonTypeInfoKind.Enumerable)
            {
                current = typeInfo.ElementType ?? ResolveEnumerableItemType(current) ?? typeof(object);
                if (part == "-" || int.TryParse(part, out _)) continue;
                typeInfo = MetadataOptions.GetTypeInfo(current);
            }
            if (typeInfo.Kind == JsonTypeInfoKind.Dictionary)
            {
                current = typeInfo.ElementType ?? typeof(object);
                continue;
            }
            if (typeInfo.Kind != JsonTypeInfoKind.Object)
                throw new NotSupportedException("Caller field access requires a concrete typed member path.");
            var property = FindProperty(typeInfo, part);
            if (property is null)
                throw new InvalidOperationException($"Unknown caller field '{part}'.");
            if (Member(property) is { } member && !(write ? CanWrite(member, current) : CanRead(member, current))) Denied(member, write ? "write" : "read");
            current = property.PropertyType;
        }
        DemandDescendants(current, write, []);
    }

    private static JsonPropertyInfo? FindProperty(JsonTypeInfo typeInfo, string part)
    {
        JsonPropertyInfo? wireInsensitive = null;
        JsonPropertyInfo? clrInsensitive = null;
        foreach (var property in typeInfo.Properties)
        {
            if (property.IsExtensionData) continue;
            if (string.Equals(property.Name, part, StringComparison.Ordinal))
                return property;
            if (wireInsensitive is null && string.Equals(property.Name, part, StringComparison.OrdinalIgnoreCase))
                wireInsensitive = property;
            if (clrInsensitive is null && Member(property) is { } member && string.Equals(member.Name, part, StringComparison.OrdinalIgnoreCase))
                clrInsensitive = property;
        }
        return wireInsensitive ?? clrInsensitive;
    }

    private void DemandDescendants(Type type, bool write, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!visited.Add(type)) return;
        var metadata = Describe(type);
        foreach (var member in metadata.Members)
            if (!(write ? CanWrite(member, type) : CanRead(member, type))) Denied(member, write ? "write" : "read");
        foreach (var child in metadata.Children) DemandDescendants(child, write, visited);
    }

    private static void Denied(MemberInfo member, string operation)
        => throw new UnauthorizedAccessException($"Caller cannot {operation} field '{member.Name}'.");

    /// <summary>Copy serializer options and apply this operation's decisions plus optional stricter protocol exclusions.</summary>
    public JsonSerializerOptions CreateSerializerOptions(JsonSerializerOptions template)
    {
        ArgumentNullException.ThrowIfNull(template);

        if (!UsesStandardResolver(template.TypeInfoResolver))
        {
            if (RequiresGuardedSerialization)
                throw new NotSupportedException("Conditional field access requires the standard System.Text.Json type info resolver. Remove the custom resolver for this typed response.");
            return template;
        }

        foreach (var type in _types)
        {
            if (!ContainsRestriction(type, [])) continue;
            var typeInfo = MetadataOptions.GetTypeInfo(type);
            if (HasCustomTypeConverter(template, type))
                throw new NotSupportedException($"A custom converter for {type.Name} bypasses conditional field access. Return a typed response using the standard object contract.");

            if (typeInfo.Kind == JsonTypeInfoKind.Object)
            {
                foreach (var property in typeInfo.Properties)
                {
                    if (property.IsExtensionData) continue;
                    var member = Member(property);
                    if (HasCustomPropertyConverter(member)
                        && (member?.GetCustomAttribute<AccessAttribute>(true) is not null
                            || (member is not null && !FieldPolicy.Resolve(member).MayLeave(Egress.Wire))
                            || ContainsRestriction(property.PropertyType, [])))
                    {
                        throw new NotSupportedException($"A custom property converter on {type.Name} bypasses conditional field access.");
                    }
                }
            }
        }

        // A body that binds a server-owned member is bound through the guarded contract too, which records what the wire named.
        if (!RequiresGuardedSerialization && !BindsServerOwned)
            return template;

        if (_excludeInput is null && _excludeOutput is null)
        {
            var map = GuardedCache.GetOrCreateValue(template);
            return map.GetOrAdd(DecisionSignature(), static (_, state) => state.Self.BuildGuardedOptions(state.Template), (Self: this, Template: template));
        }

        return _instanceCache.GetOrAdd(template, static (tpl, self) => self.BuildGuardedOptions(tpl), this);
    }

    private JsonSerializerOptions BuildGuardedOptions(JsonSerializerOptions template)
    {
        var options = new JsonSerializerOptions(template);
        var baseResolver = options.TypeInfoResolver ?? new DefaultJsonTypeInfoResolver();
        options.TypeInfoResolver = baseResolver.WithAddedModifier(ApplyContract);
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    private void ApplyContract(JsonTypeInfo typeInfo)
    {
        if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

        if (typeof(System.Dynamic.IDynamicMetaObjectProvider).IsAssignableFrom(typeInfo.Type)
            || typeof(System.Runtime.Serialization.ISerializable).IsAssignableFrom(typeInfo.Type))
        {
            throw new NotSupportedException(
                $"Conditional members on {typeInfo.Type.Name} require a standard System.Text.Json object contract; custom serialization cannot bypass their gates.");
        }

        KoanJsonModifiers.ApplyBase(typeInfo);

        foreach (var property in typeInfo.Properties)
        {
            if (property.IsExtensionData) continue;
            if (Member(property) is not { } member) continue;

            var read = CanRead(member, typeInfo.Type);
            var write = CanWrite(member, typeInfo.Type);

            if (!read)
            {
                property.ShouldSerialize = static (_, _) => false;
            }

            if (!write)
            {
                var wireName = property.Name;
                property.Set = (_, _) => throw new JsonException($"Caller cannot write field '{wireName}'.");
            }
            else if (IsIntakeRefused(member, typeInfo.Type))
            {
                var refusal = IntakeRefusal(member, property.Name, typeInfo.Type);
                property.Set = (_, _) => throw new JsonException(refusal);
            }
            else
            {
                TrackWire(property, member, typeInfo.Type);
            }
        }

        TrackInstance(typeInfo);
    }

    private string DecisionSignature()
    {
        var sb = new StringBuilder(_root.AssemblyQualifiedName ?? _root.FullName ?? _root.Name);
        AppendIntakeSignature(sb);
        if (_decisions.Count == 0) return sb.ToString();

        var ordered = _decisions
            .OrderBy(static kv => kv.Key.Type.FullName, StringComparer.Ordinal)
            .ThenBy(static kv => kv.Key.Member.Name, StringComparer.Ordinal);
        foreach (var (key, value) in ordered)
        {
            sb.Append('|')
              .Append(key.Type.FullName)
              .Append('.')
              .Append(key.Member.Name)
              .Append(':')
              .Append(value.Read ? '1' : '0')
              .Append(value.Write ? '1' : '0');
        }
        return sb.ToString();
    }

    internal static bool UsesStandardResolver(IJsonTypeInfoResolver? resolver)
        => resolver is null
           || resolver.GetType() == typeof(DefaultJsonTypeInfoResolver)
           || (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported
               && (resolver is JsonSerializerContext || resolver.GetType().Assembly == typeof(JsonSerializerOptions).Assembly));

    internal static void CopyOptions(JsonSerializerOptions source, JsonSerializerOptions destination)
    {
        destination.AllowOutOfOrderMetadataProperties = source.AllowOutOfOrderMetadataProperties;
        destination.AllowTrailingCommas = source.AllowTrailingCommas;
        destination.DefaultBufferSize = source.DefaultBufferSize;
        destination.DefaultIgnoreCondition = source.DefaultIgnoreCondition;
        destination.DictionaryKeyPolicy = source.DictionaryKeyPolicy;
        destination.Encoder = source.Encoder;
        destination.IgnoreReadOnlyFields = source.IgnoreReadOnlyFields;
        destination.IgnoreReadOnlyProperties = source.IgnoreReadOnlyProperties;
        destination.IncludeFields = source.IncludeFields;
        destination.IndentCharacter = source.IndentCharacter;
        destination.IndentSize = source.IndentSize;
        destination.MaxDepth = source.MaxDepth;
        destination.NewLine = source.NewLine;
        destination.NumberHandling = source.NumberHandling;
        destination.PreferredObjectCreationHandling = source.PreferredObjectCreationHandling;
        destination.PropertyNameCaseInsensitive = source.PropertyNameCaseInsensitive;
        destination.PropertyNamingPolicy = source.PropertyNamingPolicy;
        destination.ReadCommentHandling = source.ReadCommentHandling;
        destination.ReferenceHandler = source.ReferenceHandler;
        destination.RespectNullableAnnotations = source.RespectNullableAnnotations;
        destination.RespectRequiredConstructorParameters = source.RespectRequiredConstructorParameters;
        destination.TypeInfoResolver = source.TypeInfoResolver;
        destination.UnknownTypeHandling = source.UnknownTypeHandling;
        destination.UnmappedMemberHandling = source.UnmappedMemberHandling;
        destination.WriteIndented = source.WriteIndented;

        destination.Converters.Clear();
        foreach (var converter in source.Converters)
            destination.Converters.Add(converter);
    }

    private bool ContainsRestriction(Type type, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!visited.Add(type)) return false;
        var metadata = Describe(type);
        return IsUnresolved(type) || metadata.Members.Any(member => member.GetCustomAttribute<AccessAttribute>(true) is not null
                || !FieldPolicy.Resolve(member).MayLeave(Egress.Wire)
                || _excludeInput?.Invoke(member) == true || _excludeOutput?.Invoke(member) == true)
            || metadata.Children.Any(child => ContainsRestriction(child, visited));
    }

    private static bool HasCustomTypeConverter(JsonSerializerOptions template, Type type)
    {
        if (template.Converters.Any(converter => converter.CanConvert(type) && !IsAllowedConverter(converter)))
            return true;

        if (type.GetCustomAttribute<JsonConverterAttribute>(inherit: true) is { } attr
            && !IsAllowedProblemConverterType(attr.ConverterType))
            return true;

        return false;
    }

    private static bool HasCustomPropertyConverter(MemberInfo? member)
        => member?.GetCustomAttribute<JsonConverterAttribute>(inherit: true) is { } attr
           && !IsAllowedProblemConverterType(attr.ConverterType);

    // Built-in Koan/enum/additive converters and ASP.NET Core ProblemDetails converters delegate
    // retained object values back through the active JsonSerializerOptions / TypeInfoResolver.
    private static bool IsAllowedConverter(JsonConverter converter)
    {
        if (converter is KoanEnumJsonConverterFactory or EntityPolymorphicConverterFactory or JsonStringEnumConverter)
            return true;
        if (converter.GetType() == EnumStorageEncoding.ConverterFactory.GetType())
            return true;
        var fullName = converter.GetType().FullName ?? "";
        if (fullName.StartsWith("Koan.Core.Json.", StringComparison.Ordinal))
            return true;
        return IsAllowedProblemConverterType(converter.GetType());
    }

    private static bool IsAllowedProblemConverterType(Type? converterType)
    {
        var fullName = converterType?.FullName;
        return fullName is not null
               && fullName.StartsWith("Microsoft.AspNetCore.", StringComparison.Ordinal)
               && fullName.EndsWith("ProblemDetailsJsonConverter", StringComparison.Ordinal);
    }

    internal static MemberInfo? Member(JsonPropertyInfo property)
    {
        if (property.AttributeProvider is MemberInfo member)
            return member;
        var type = property.DeclaringType;
        return (MemberInfo?)type?.GetProperty(property.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase)
            ?? type?.GetField(property.Name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
    }

    private static Type? ResolveEnumerableItemType(Type type)
    {
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                return iface.GetGenericArguments()[0];
        }
        return null;
    }

    private static Metadata Describe(Type type) => MetadataCache.GetOrAdd(type, static type =>
    {
        if (type == typeof(object)) return new([], []);
        if (typeof(System.Dynamic.IDynamicMetaObjectProvider).IsAssignableFrom(type)
            || typeof(System.Runtime.Serialization.ISerializable).IsAssignableFrom(type))
        {
            if (type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .Any(member => member.GetCustomAttribute<AccessAttribute>(true) is not null
                    || !FieldPolicy.Resolve(member).MayLeave(Egress.Wire)))
            {
                throw new NotSupportedException($"Conditional members on {type.Name} require a standard System.Text.Json object contract; custom serialization cannot bypass their gates.");
            }
            return new([], []);
        }

        var typeInfo = MetadataOptions.GetTypeInfo(type);
        if (typeInfo.Kind != JsonTypeInfoKind.Object && type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Any(member => member.GetCustomAttribute<AccessAttribute>(true) is not null
                || !FieldPolicy.Resolve(member).MayLeave(Egress.Wire)))
        {
            throw new NotSupportedException($"Conditional members on {type.Name} require a standard System.Text.Json object contract; custom serialization cannot bypass their gates.");
        }

        switch (typeInfo.Kind)
        {
            case JsonTypeInfoKind.Enumerable:
                return new([], (typeInfo.ElementType ?? ResolveEnumerableItemType(type)) is { } item ? [item] : []);
            case JsonTypeInfoKind.Dictionary:
                return new([], typeInfo.ElementType is { } value ? [value] : []);
            case JsonTypeInfoKind.Object when !type.IsInterface:
            {
                var members = new List<MemberInfo>();
                var seen = new HashSet<MemberInfo>();
                var children = new HashSet<Type>();
                foreach (var prop in typeInfo.Properties)
                {
                    if (prop.IsExtensionData) continue;
                    if (Member(prop) is { } m && seen.Add(m))
                        members.Add(m);
                    children.Add(prop.PropertyType);
                }
                foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (prop.GetIndexParameters().Length != 0) continue;
                    if ((prop.GetCustomAttribute<AccessAttribute>(true) is not null || !FieldPolicy.Resolve(prop).MayLeave(Egress.Wire)) && seen.Add(prop))
                    {
                        members.Add(prop);
                        children.Add(prop.PropertyType);
                    }
                }
                foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (field.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)) continue;
                    if ((field.IsPublic || field.GetCustomAttribute<AccessAttribute>(true) is not null) && seen.Add(field))
                    {
                        members.Add(field);
                        children.Add(field.FieldType);
                    }
                }
                return new(members.ToArray(), children.ToArray());
            }
            default:
                return new([], []);
        }
    });

    private sealed record Metadata(MemberInfo[] Members, Type[] Children);
}
