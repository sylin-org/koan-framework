using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Core.Optimization;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Relationships;

namespace Koan.Data.Core.Model;

/// <summary>Resolved storage binding annotations declared on an entity type.</summary>
public sealed record EntityStorageBinding(
    string? Name,
    string? Namespace,
    StorageNamingStyle? NamingStyle);

/// <summary>
/// The storage policy an entity type declares on itself, never inherited from a base type (ADR rule 1): its own
/// <c>[Storage]</c> layout, read-only flag and ambient-partition opt-out, <c>[FrameworkEntity]</c>, and
/// <c>[OptimizeStorage]</c>. A source's settings combine with it in <see cref="EffectiveStoragePolicy"/>.
/// </summary>
public sealed record EntityPolicy(
    StorageLayout Layout = StorageLayout.Document,
    bool ReadOnly = false,
    bool IgnoreAmbientPartition = false,
    bool IsFramework = false,
    StorageOptimizationType? Optimization = null,
    string? OptimizationReason = null)
{
    /// <summary>An entity that declares none of it.</summary>
    public static EntityPolicy Default { get; } = new();

    /// <summary>Whether its own <c>[Storage]</c> asks for something other than a writable document.</summary>
    public bool DeclaresStorage => Layout != StorageLayout.Document || ReadOnly;
}

/// <summary>Compiled metadata and foreign-key accessors for a child <see cref="ParentAttribute"/> edge.</summary>
public sealed record CompiledChildEdge(
    Type ChildType,
    Type ChildKeyType,
    string ReferenceProperty,
    DeleteBehavior OnDelete,
    Func<object, object?> GetForeignKeyBoxed,
    Action<object, object?>? SetForeignKeyBoxed);

/// <summary>What a member declares, as one bit each (data 2). A flag records the declaration, not a policy derived from it.</summary>
[Flags]
public enum EntityMemberFlags
{
    None = 0,
    /// <summary>The Entity's identity: the <c>[Identifier]</c> property, else <c>Id</c>.</summary>
    Identity = 1 << 0,
    /// <summary><c>[NotMapped]</c> or <c>[IgnoreStorage]</c>: not persisted.</summary>
    Ignored = 1 << 1,
    /// <summary><c>[Ttl]</c>.</summary>
    Ttl = 1 << 2,
    /// <summary><c>[Classified]</c> or one of its forms (<c>[Pii]</c>, <c>[Phi]</c>, ...).</summary>
    Classified = 1 << 3,
    /// <summary><c>[Searchable]</c> on the member itself.</summary>
    Searchable = 1 << 4,
    /// <summary>The concurrency token: <c>[Version]</c>, <c>[ConcurrencyToken]</c> or <c>[ConcurrencyCheck]</c>.</summary>
    Version = 1 << 5,
    /// <summary><c>[Parent]</c>: a reference to a parent Entity's identity.</summary>
    ParentReference = 1 << 6,
    /// <summary><c>[Privileged]</c>, which <c>[Classified]</c> also is.</summary>
    Privileged = 1 << 7,
    /// <summary><c>[Trim]</c>: a string member normalized on write.</summary>
    Trim = 1 << 8,
    /// <summary><c>[Lowercase]</c>.</summary>
    Lowercase = 1 << 9,
    /// <summary><c>[Uppercase]</c>.</summary>
    Uppercase = 1 << 10,
    /// <summary><c>[Timestamp]</c>: stamped once, when it is still at its default.</summary>
    Timestamp = 1 << 11,
    /// <summary><c>[Timestamp(OnSave = true)]</c>: stamped on every save.</summary>
    TimestampOnSave = 1 << 12,
    /// <summary><c>[EmbeddingIgnore]</c> (Koan.Data.AI): left out of embedding text and of search's text fallback.</summary>
    EmbeddingIgnored = 1 << 13,
}

/// <summary>
/// One row of an Entity's member table: a public instance property with its CLR type, JSON name, accessors and
/// declarations. Built once, by the generated registration or the reflective builder (data 2). The declaration
/// attributes it receives (<see cref="IEntityDeclaration"/>) are folded here and in the descriptor; nothing reads the
/// property's attributes again.
/// </summary>
public sealed class EntityMember
{
    private readonly Func<object, object?> _getter;
    private readonly Action<object, object?>? _setter;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public EntityMember(
        PropertyInfo property,
        string? declaredJsonName,
        Func<object, object?> getter,
        Action<object, object?>? setter,
        EntityMemberFlags flags,
        Type? parent = null,
        DeleteBehavior onDelete = DeleteBehavior.None,
        IReadOnlyList<string>? priorNames = null,
        IReadOnlyList<Attribute>? declarations = null)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(getter);
        Property = property;
        Name = property.Name;
        ClrType = property.PropertyType;
        JsonName = string.IsNullOrEmpty(declaredJsonName) ? JsonNamingPolicy.CamelCase.ConvertName(Name) : declaredJsonName;
        _getter = getter;
        _setter = setter;
        Declarations = declarations is { Count: > 0 } ? declarations : Array.Empty<Attribute>();
        Flags = flags
                | (Declared<TtlAttribute>() is null ? EntityMemberFlags.None : EntityMemberFlags.Ttl)
                | (Declared<SearchableAttribute>() is null ? EntityMemberFlags.None : EntityMemberFlags.Searchable);
        Parent = parent;
        OnDelete = onDelete;
        PriorNames = priorNames is { Count: > 0 } ? priorNames : Array.Empty<string>();
        ColumnName = ProjectionResolver.DeclaredColumnName(Declarations) ?? Name;
    }

    /// <summary>
    /// The property as the Entity type reflects it (its most derived declaration of the name). Resolved once with the
    /// descriptor; a reader takes it from here and never looks it up again.
    /// </summary>
    public PropertyInfo Property { get; }

    public string Name { get; }
    public Type ClrType { get; }

    /// <summary><c>[JsonPropertyName]</c> when declared, else the camel-case form of <see cref="Name"/>.</summary>
    public string JsonName { get; }

    public EntityMemberFlags Flags { get; }

    /// <summary>The parent Entity type of a <see cref="EntityMemberFlags.ParentReference"/> member.</summary>
    public Type? Parent { get; }

    /// <summary>The delete behaviour a <see cref="EntityMemberFlags.ParentReference"/> member declares.</summary>
    public DeleteBehavior OnDelete { get; }

    /// <summary>The names this member was stored under before (<c>[RenamedFrom]</c>), in declaration order.</summary>
    public IReadOnlyList<string> PriorNames { get; }

    /// <summary>The storage column: <c>[Column]</c>, else <c>[StorageName]</c>, else <see cref="Name"/>.</summary>
    public string ColumnName { get; }

    /// <summary>The member's declaration attributes, nearest declaration first, as <c>GetCustomAttributes(inherit: true)</c> lists them.</summary>
    internal IReadOnlyList<Attribute> Declarations { get; }

    internal TAttribute? Declared<TAttribute>() where TAttribute : Attribute => EntityDescriptor.Declaration<TAttribute>(Declarations);

    public bool CanWrite => _setter is not null;

    public bool Has(EntityMemberFlags flag) => (Flags & flag) == flag;

    public object? Get(object entity) => _getter(entity);

    public void Set(object entity, object? value)
        => (_setter ?? throw new InvalidOperationException(
            $"Member '{Name}' has no public setter."))(entity, value);
}

/// <summary>
/// The Entity descriptor (data 2): an Entity type's facts, built once from its source-generated registration or, for
/// a type the generator did not see, by one reflective build. A static type fact with a dense, process-wide
/// <see cref="Number"/>; <see cref="EntityCatalog"/> holds a host's descriptors by that number. It describes the
/// type; it reaches no store and runs no operation.
/// </summary>
public sealed partial class EntityDescriptor
{
    private static readonly ConcurrentDictionary<Type, Func<EntityDescriptor>> Declared = new();
    private static readonly ConcurrentDictionary<Type, EntityDescriptor> Built = new();
    private static readonly object Gate = new();
    private static EntityDescriptor[] _numbered = new EntityDescriptor[64];
    private static int _count;

    private readonly EntityMember[] _members;
    // The member table in declaration order, as the builder passed it: the order indexes, projection and search fold in
    // (the order GetProperties lists, most derived type first).
    private readonly EntityMember[] _declared;
    private readonly Dictionary<string, EntityMember> _byName;

    [EditorBrowsable(EditorBrowsableState.Never)]
    public EntityDescriptor(
        Type entityType,
        Type keyType,
        Type rootType,
        Type? variantType,
        IReadOnlyList<EntityMember> members,
        string? dataSource,
        string? sourceAdapter,
        string? dataAdapter,
        EntityStorageBinding? storage,
        EntityPolicy? policy,
        IReadOnlyList<Attribute>? declarations,
        EntityTraitKind traits)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(keyType);
        ArgumentNullException.ThrowIfNull(rootType);
        ArgumentNullException.ThrowIfNull(members);

        EntityType = entityType;
        KeyType = keyType;
        RootType = rootType;
        VariantType = variantType;
        DataSource = string.IsNullOrWhiteSpace(dataSource) ? null : dataSource.Trim();
        Adapter = DeclaredAdapter(sourceAdapter, dataAdapter);
        Declarations = declarations is { Count: > 0 } ? declarations : Array.Empty<Attribute>();
        Storage = Declaration<StorageNameAttribute>(Declarations) is { } storageName
            ? new EntityStorageBinding(storageName.Name, storage?.Namespace, storage?.NamingStyle)
            : storage;
        Policy = policy ?? EntityPolicy.Default;
        Traits = traits;
        Number = -1;

        _declared = members.ToArray();
        _members = _declared.OrderBy(static m => m.Name, StringComparer.Ordinal).ToArray();
        _byName = new Dictionary<string, EntityMember>(_members.Length, StringComparer.OrdinalIgnoreCase);
        EntityMember? identity = null;
        EntityMember? version = null;
        EntityMember? ttl = null;
        var parents = new List<EntityMember>();
        foreach (var member in _members)
        {
            _byName[member.Name] = member;
            if (member.Has(EntityMemberFlags.Identity))
            {
                if (identity is not null)
                    throw new InvalidOperationException(
                        $"Entity '{entityType.FullName}' declares more than one identifier ('{identity.Name}' and '{member.Name}').");
                identity = member;
            }

            if (member.Has(EntityMemberFlags.Version))
            {
                if (version is not null)
                    throw new InvalidOperationException(
                        $"Entity '{entityType.FullName}' declares multiple [Version]/[ConcurrencyCheck] properties ('{version.Name}' and '{member.Name}'). Only one concurrency token property is supported.");
                ValidateVersion(entityType, member);
                version = member;
            }

            if (member.Has(EntityMemberFlags.ParentReference))
            {
                ValidateParent(entityType, member);
                parents.Add(member);
            }

            if (member.Has(EntityMemberFlags.Ttl))
            {
                if (ttl is not null)
                    throw new InvalidOperationException(
                        $"Entity '{entityType.FullName}' declares multiple [Ttl] properties ('{ttl.Name}' and '{member.Name}'). Only one [Ttl] property is supported.");
                ValidateTtl(entityType, member);
                ttl = member;
            }
        }

        Identity = identity
            ?? throw new InvalidOperationException($"Entity '{entityType.FullName}' does not expose an identifier property.");
        Version = version;
        Ttl = ttl;
        TtlDefault = ttl is null
            ? null
            : (ttl.Declared<ExpiresAfterAttribute>() ?? Declaration<ExpiresAfterAttribute>(Declarations))?.Duration;
        Parents = parents.Count == 0 ? Array.Empty<EntityMember>() : parents.AsReadOnly();
        HasRenamedMembers = _members.Any(static m => m.PriorNames.Count > 0);
        EnsureIdentity = BuildEnsureIdentity(KeyType, Identity);
        StorageOptimization = Optimize(EntityType, KeyType, Identity.Name, Policy);
        Indexes = FoldIndexes();
        Projection = FoldProjection();
        PortableSearchFields = FoldPortableSearchFields();
        Search = FoldSearch();
        Lexical = Search is { HasExplicitAttribute: true } explicitSearch
            ? new LexicalSpec(explicitSearch.Properties, explicitSearch.Language)
            : null;

        // The validation plan is built now, from the member table. Child edges are a fact about two types and depend on
        // what a host composed, so the host's EntityCatalog holds them.
        ValidationPlan = EntityValidationPlan.Compile(this);
    }

    /// <summary>The dense, process-wide entity number; <c>-1</c> for a descriptor built outside the registry.</summary>
    public int Number { get; private set; }

    public Type EntityType { get; }
    public Type KeyType { get; }
    public Type RootType { get; }
    public Type? VariantType { get; }
    public bool IsVariant => VariantType is not null;
    public bool IsRoot => !EntityType.IsAbstract && !IsVariant && EntityType == RootType;

    /// <summary>The member table, ordered by name (ordinal).</summary>
    public IReadOnlyList<EntityMember> Members => _members;

    public EntityMember Identity { get; }

    /// <summary>The concurrency token member, when one is declared.</summary>
    public EntityMember? Version { get; }

    /// <summary>The <c>[Ttl]</c> member: a writable <c>DateTimeOffset</c> or <c>DateTime</c>, nullable or not.</summary>
    public EntityMember? Ttl { get; }

    /// <summary>The <c>[ExpiresAfter]</c> duration a <see cref="Ttl"/> member is stamped with when unset (the member's, else the type's).</summary>
    public TimeSpan? TtlDefault { get; }

    /// <summary>The <see cref="EntityMemberFlags.ParentReference"/> members.</summary>
    public IReadOnlyList<EntityMember> Parents { get; }

    /// <summary><c>[DataSource]</c> on the type itself, trimmed; a blank name is none.</summary>
    public string? DataSource { get; }

    /// <summary>The adapter the type names: <c>[SourceAdapter]</c>, else <c>[DataAdapter]</c>; a blank name is none.</summary>
    public string? Adapter { get; }

    /// <summary>The storage policy the type declares on itself.</summary>
    public EntityPolicy Policy { get; }

    /// <summary>How the identity is stored: a GUID-shaped string for <see cref="Model.Entity"/> and <c>[OptimizeStorage]</c>, else as it is.</summary>
    public StorageOptimizationInfo StorageOptimization { get; }

    /// <summary><c>[Storage]</c>, <c>[StorageName]</c> (which names it over <c>[Storage]</c>) and <c>[StorageNaming]</c>.</summary>
    public EntityStorageBinding? Storage { get; }

    public EntityTraitKind Traits { get; }
    public bool IsAudited => (Traits & EntityTraitKind.Audited) != 0;

    /// <summary>
    /// <c>[SoftDelete]</c>, or a delete override registered by the active host. Carried over from the shape as it was;
    /// the host half moves to the operation context with D4.
    /// </summary>
    public bool IsSoftDelete
        => (Traits & EntityTraitKind.SoftDelete) != 0
           || Koan.Data.Abstractions.Pipeline.OperationOverrideRegistry.ForDelete(EntityType) is not null;
    public bool StreamsChanges => (Traits & EntityTraitKind.StreamsChanges) != 0;

    public bool HasRenamedMembers { get; }

    /// <summary>Assigns a new string (GUID v7 text) or <see cref="Guid"/> identity when the entity has none.</summary>
    public Action<object> EnsureIdentity { get; }

    internal EntityValidationPlan ValidationPlan { get; }

    public EntityMember? Member(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return _byName.TryGetValue(name, out var member) ? member : null;
    }

    /// <summary>The member called <paramref name="name"/>; throws when the type has none.</summary>
    public EntityMember RequireMember(string name)
        => Member(name) ?? throw new ArgumentException($"Property '{name}' not found on type '{EntityType.Name}'", nameof(name));

    public IReadOnlyList<string> GetPriorNames(string name)
        => Member(name)?.PriorNames ?? Array.Empty<string>();

    public object? GetId(object entity) => Identity.Get(entity);

    // ---------------------------------------------------------------- keys

    public object CoerceKey(object key)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (KeyType.IsInstanceOfType(key)) return key;
        if (KeyType == typeof(string)) return key.ToString() ?? "";
        if (KeyType == typeof(Guid))
        {
            if (key is string gs && Guid.TryParse(gs, out var parsedGuid)) return parsedGuid;
        }
        if (KeyType == typeof(long))
        {
            if (key is int i) return (long)i;
            if (key is short s) return (long)s;
            if (key is byte b) return (long)b;
            if (key is sbyte sb) return (long)sb;
            if (key is uint ui) return (long)ui;
            if (key is ushort us) return (long)us;
        }
        if (KeyType == typeof(int))
        {
            if (key is short s) return (int)s;
            if (key is byte b) return (int)b;
            if (key is sbyte sb) return (int)sb;
            if (key is ushort us) return (int)us;
            if (key is long l && l is >= int.MinValue and <= int.MaxValue) return (int)l;
        }
        if (KeyType == typeof(short))
        {
            if (key is byte b) return (short)b;
            if (key is sbyte sb) return (short)sb;
            if (key is int i && i is >= short.MinValue and <= short.MaxValue) return (short)i;
            if (key is long l && l is >= short.MinValue and <= short.MaxValue) return (short)l;
        }
        if (KeyType.IsEnum)
        {
            if (key is string es && Enum.TryParse(KeyType, es, ignoreCase: true, out var enumValue) && enumValue is not null)
                return enumValue;
            if (key is IConvertible)
                return Enum.ToObject(KeyType, key);
        }
        if (key is string raw && TryParseKey(raw, out var parsed) && parsed is not null)
        {
            return parsed;
        }
        if (key is IConvertible && KeyType.IsPrimitive)
        {
            return Convert.ChangeType(key, KeyType, CultureInfo.InvariantCulture);
        }

        throw new InvalidOperationException(
            $"Key of type '{key.GetType().FullName}' cannot be coerced to '{EntityType.Name}' key type '{KeyType.FullName}'.");
    }

    public bool TryParseKey(string? raw, out object? key)
    {
        key = null;
        if (raw is null) return false;
        if (KeyType == typeof(string)) { key = raw; return true; }
        if (KeyType == typeof(Guid)) { if (Guid.TryParse(raw, out var g)) key = g; return key is not null; }
        if (KeyType == typeof(int)) { if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(long)) { if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(short)) { if (short.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(byte)) { if (byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(uint)) { if (uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(ulong)) { if (ulong.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(ushort)) { if (ushort.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType == typeof(sbyte)) { if (sbyte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) key = v; return key is not null; }
        if (KeyType.IsEnum) return Enum.TryParse(KeyType, raw, ignoreCase: true, out key);

        var converter = TypeDescriptor.GetConverter(KeyType);
        if (!converter.CanConvertFrom(typeof(string))) return false;
        try
        {
            key = converter.ConvertFromInvariantString(raw);
            return key is not null;
        }
        catch
        {
            key = null;
            return false;
        }
    }

    /// <summary>
    /// Parses a textual identifier into the key type. Throws <see cref="FormatException"/> when <paramref name="raw"/>
    /// is not a valid key, so an HTTP or MCP surface can map it to a bad request (ARCH-0150).
    /// </summary>
    public object ParseKey(string raw)
    {
        ArgumentNullException.ThrowIfNull(raw);
        if (TryParseKey(raw, out var key) && key is not null) return key;
        throw new FormatException(
            $"'{raw}' is not a valid identifier for '{EntityType.Name}': its key type is '{KeyType.Name}'.");
    }

    /// <summary>A string is parsed as <see cref="ParseKey(string)"/> parses it; any other value is coerced.</summary>
    public object ParseKey(object key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return key is string raw ? ParseKey(raw) : CoerceKey(key);
    }

    public static string? FormatKey(object? key)
        => key switch
        {
            null => null,
            string s => s,
            Guid g => g.ToString(),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => key.ToString()
        };

    // ---------------------------------------------------------------- registry

    /// <summary>
    /// Declares an Entity: the generated module initializer's one call per Entity. It records the descriptor's build
    /// and the Entity's key-typed operations, so neither is ever closed at run time (ARCH-0150).
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void Register<TEntity, TKey>(Func<EntityDescriptor> declare)
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(declare);
        Declared[typeof(TEntity)] = declare;
        EntityOperations.Register<TEntity, TKey>();
    }

    /// <summary>
    /// Declares an Entity the generated member table cannot describe (a custom trait attribute, a member type or
    /// identity setter generated code cannot name): its descriptor is the reflective build, and its key-typed operations
    /// are registered as for <see cref="Register{TEntity, TKey}"/>. The host's catalog knows it either way.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [RequiresUnreferencedCode("The Entity's descriptor is the reflective build: its member table could not be generated.")]
    [RequiresDynamicCode("The Entity's descriptor is the reflective build: its member table could not be generated.")]
    public static void Declare<TEntity, TKey>()
        where TEntity : class, IEntity<TKey>
        where TKey : notnull
        => Register<TEntity, TKey>(static () => Reflect(typeof(TEntity)));

    /// <summary>
    /// Declares an Entity generated code cannot name (a private nested type, or one whose key it cannot name): its
    /// descriptor is the reflective build. The host's catalog knows it either way.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    [RequiresUnreferencedCode("The Entity's descriptor is the reflective build: its member table could not be generated.")]
    [RequiresDynamicCode("The Entity's descriptor is the reflective build: its member table could not be generated.")]
    public static void Declare(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        Declared.TryAdd(entityType, () => Reflect(entityType));
    }

    public static EntityDescriptor For(Type entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        return Built.TryGetValue(entityType, out var descriptor) ? descriptor : Build(entityType);
    }

    public static EntityDescriptor For<TEntity>() where TEntity : class, IEntity
        => Of<TEntity>.Value ??= For(typeof(TEntity));

    public static bool TryFor(Type entityType, [NotNullWhen(true)] out EntityDescriptor? descriptor)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        if (!typeof(IEntity).IsAssignableFrom(entityType))
        {
            descriptor = null;
            return false;
        }

        try
        {
            descriptor = For(entityType);
            return true;
        }
        catch (InvalidOperationException)
        {
            descriptor = null;
            return false;
        }
    }

    /// <summary>
    /// The host's catalog: every declared (generated) Entity's descriptor, built now. Composition calls this once per host.
    /// A declaration the constructor refuses is kept with its error rather than failing the host; it is never numbered,
    /// so its first use builds it again and throws the same correction.
    /// </summary>
    internal static EntityCatalog BuildCatalog()
    {
        var refused = new Dictionary<Type, InvalidOperationException>();
        foreach (var type in Declared.Keys)
        {
            try
            {
                _ = For(type);
            }
            catch (InvalidOperationException error)
            {
                refused[type] = error;
            }
        }

        lock (Gate) return new EntityCatalog(_numbered.AsSpan(0, _count).ToArray(), refused);
    }

    private static EntityDescriptor Build(Type entityType)
    {
        lock (Gate)
        {
            if (Built.TryGetValue(entityType, out var existing)) return existing;
            if (!typeof(IEntity).IsAssignableFrom(entityType))
                throw new InvalidOperationException($"Type '{entityType.FullName}' is not a Koan Entity.");

            var descriptor = Declared.TryGetValue(entityType, out var declare) ? declare() : Reflect(entityType);
            if (descriptor.EntityType != entityType)
                throw new InvalidOperationException(
                    $"The registration for '{entityType.FullName}' built a descriptor for '{descriptor.EntityType.FullName}'.");

            descriptor.Number = _count;
            if (_count == _numbered.Length) Array.Resize(ref _numbered, _count * 2);
            _numbered[_count++] = descriptor;
            Built[entityType] = descriptor;
            return descriptor;
        }
    }

    /// <summary>How many Entities the process has described; descriptors are numbered densely from zero.</summary>
    internal static int DescribedCount => Volatile.Read(ref _count);

    /// <summary>The descriptors numbered <paramref name="from"/> and up, in number order.</summary>
    internal static EntityDescriptor[] Described(int from)
    {
        lock (Gate) return from >= _count ? [] : _numbered.AsSpan(from, _count - from).ToArray();
    }

    private static class Of<TEntity>
    {
        internal static EntityDescriptor? Value;
    }

    // ---------------------------------------------------------------- reflective build

    /// <summary>
    /// The build for an Entity whose member table was not generated: one the generator declared with
    /// <see cref="Declare{TEntity, TKey}"/> or <see cref="Declare(Type)"/>, or one no generator saw (a generic Entity
    /// closed at run time, a dynamic assembly). Runs once per type and produces what the generated registration produces
    /// for the same type; the generated table is the NativeAOT path.
    /// </summary>
    [RequiresUnreferencedCode("Reads an Entity's members and attributes by reflection; an Entity with a generated member table never reaches it.")]
    [RequiresDynamicCode("Compiles member accessors at run time; an Entity with a generated member table never reaches it.")]
    internal static EntityDescriptor Reflect(Type entityType)
    {
        const string EmbeddingAttributeName = "Koan.Data.AI.Attributes.EmbeddingAttribute";
        const string EmbeddingIgnoreAttributeName = "Koan.Data.AI.Attributes.EmbeddingIgnoreAttribute";
        var root = EntityRootDescriptor.For(entityType);
        var identityName = IdentityName(entityType);
        var nullability = new NullabilityInfoContext();

        var chosen = new Dictionary<string, PropertyInfo>(StringComparer.Ordinal);
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0 || prop.GetGetMethod() is null) continue;
            var type = prop.PropertyType;
            if (type.IsByRefLike || type.IsPointer || type.IsByRef || type.IsFunctionPointer) continue;
            if (chosen.TryGetValue(prop.Name, out var prior) && Depth(prior.DeclaringType!) >= Depth(prop.DeclaringType!)) continue;
            chosen[prop.Name] = prop;
        }

        var members = new List<EntityMember>(chosen.Count);
        foreach (var prop in chosen.Values)
        {
            var flags = EntityMemberFlags.None;
            if (string.Equals(prop.Name, identityName, StringComparison.Ordinal)) flags |= EntityMemberFlags.Identity;
            if (Defined<NotMappedAttribute>(prop) || Defined<IgnoreStorageAttribute>(prop)) flags |= EntityMemberFlags.Ignored;
            if (Defined<ClassifiedAttribute>(prop)) flags |= EntityMemberFlags.Classified;
            if (Defined<VersionAttribute>(prop) || Defined<ConcurrencyTokenAttribute>(prop) || Defined<ConcurrencyCheckAttribute>(prop))
                flags |= EntityMemberFlags.Version;
            if (Defined<PrivilegedAttribute>(prop)) flags |= EntityMemberFlags.Privileged;
            if (Defined<TrimAttribute>(prop)) flags |= EntityMemberFlags.Trim;
            if (Defined<LowercaseAttribute>(prop)) flags |= EntityMemberFlags.Lowercase;
            if (Defined<UppercaseAttribute>(prop)) flags |= EntityMemberFlags.Uppercase;
            if (DeclaresByName(Attribute.GetCustomAttributes(prop, inherit: true), EmbeddingIgnoreAttributeName)) flags |= EntityMemberFlags.EmbeddingIgnored;
            if (Attribute.GetCustomAttribute(prop, typeof(Koan.Data.Abstractions.Annotations.TimestampAttribute), inherit: true)
                is Koan.Data.Abstractions.Annotations.TimestampAttribute stamp)
                flags |= stamp.OnSave ? EntityMemberFlags.TimestampOnSave : EntityMemberFlags.Timestamp;

            var parent = (ParentAttribute?)Attribute.GetCustomAttribute(prop, typeof(ParentAttribute), inherit: true);
            if (parent is not null)
            {
                flags |= EntityMemberFlags.ParentReference;
                if (parent.OnDelete == DeleteBehavior.SetNull
                    && !prop.PropertyType.IsValueType
                    && nullability.Create(prop).WriteState == NullabilityState.NotNull)
                {
                    throw new InvalidOperationException(
                        $"[Parent] with DeleteBehavior.SetNull on '{entityType.Name}.{prop.Name}' requires a nullable property.");
                }
            }

            // A member's setter is a public, non-init one; the identity's is whichever it declares (the generated table
            // reaches a non-public or init-only one through an UnsafeAccessor).
            var isIdentity = (flags & EntityMemberFlags.Identity) != 0;
            var setMethod = prop.GetSetMethod(nonPublic: isIdentity);
            var writable = setMethod is not null && (isIdentity || !IsInitOnly(setMethod));
            members.Add(new EntityMember(
                prop,
                ((JsonPropertyNameAttribute?)Attribute.GetCustomAttribute(prop, typeof(JsonPropertyNameAttribute), inherit: true))?.Name,
                CompileGetter(entityType, prop),
                writable ? CompileSetter(entityType, prop) : null,
                flags,
                parent?.ParentType,
                parent?.OnDelete ?? DeleteBehavior.None,
                PriorNames(prop),
                DeclarationsOf(Attribute.GetCustomAttributes(prop, inherit: true))));
        }

        var traits = EntityTraitKind.None;
        foreach (var attr in entityType.GetCustomAttributes(inherit: true))
        {
            if (attr is IEntityTraitAttribute trait) traits |= trait.Traits;
        }
        if (entityType.IsDefined(typeof(StreamChangesAttribute), inherit: true)) traits |= EntityTraitKind.StreamsChanges;
        if (DeclaresByName(entityType.GetCustomAttributes(inherit: true), EmbeddingAttributeName)) traits |= EntityTraitKind.Embedded;

        var storageAttr = entityType.GetCustomAttribute<StorageAttribute>(inherit: true);
        var storageNamingAttr = entityType.GetCustomAttribute<StorageNamingAttribute>(inherit: false);
        var storage = storageAttr is not null || storageNamingAttr is not null
            ? new EntityStorageBinding(storageAttr?.Name, storageAttr?.Namespace, storageNamingAttr?.Style)
            : null;

        var ownStorage = entityType.GetCustomAttribute<StorageAttribute>(inherit: false);
        var optimize = entityType.GetCustomAttribute<OptimizeStorageAttribute>(inherit: true);
        var policy = new EntityPolicy(
            ownStorage?.Layout ?? StorageLayout.Document,
            ownStorage?.ReadOnly ?? false,
            ownStorage?.IgnoreAmbientPartition ?? false,
            entityType.IsDefined(typeof(FrameworkEntityAttribute), inherit: false),
            optimize?.OptimizationType,
            optimize?.Reason);

        return new EntityDescriptor(
            entityType,
            root.KeyType,
            root.RootType,
            root.VariantType,
            members,
            entityType.GetCustomAttribute<DataSourceAttribute>(inherit: false)?.Name,
            entityType.GetCustomAttribute<SourceAdapterAttribute>(inherit: true)?.Provider,
            entityType.GetCustomAttribute<DataAdapterAttribute>(inherit: true)?.Provider,
            storage,
            policy,
            DeclarationsOf(entityType.GetCustomAttributes(inherit: true)),
            traits);

        // Koan.Data.AI's embedding attributes, matched by full name (Data Core does not reference AI) until they carry
        // the declaration marker (R47).
        static bool DeclaresByName(object[] attributes, string fullName)
        {
            foreach (var attribute in attributes)
            {
                for (var current = attribute.GetType(); current is not null && current != typeof(Attribute); current = current.BaseType)
                {
                    if (string.Equals(current.FullName, fullName, StringComparison.Ordinal)) return true;
                }
            }

            return false;
        }

        static bool Defined<TAttribute>(PropertyInfo prop) where TAttribute : Attribute
            => Attribute.IsDefined(prop, typeof(TAttribute), inherit: true);

        static int Depth(Type type)
        {
            var depth = 0;
            for (var current = type.BaseType; current is not null; current = current.BaseType) depth++;
            return depth;
        }

        static bool IsInitOnly(MethodInfo setMethod)
            => setMethod.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit));

        static IReadOnlyList<string>? PriorNames(PropertyInfo prop)
        {
            List<string>? priors = null;
            HashSet<string>? seen = null;
            foreach (RenamedFromAttribute attr in Attribute.GetCustomAttributes(prop, typeof(RenamedFromAttribute), inherit: true))
            {
                if (string.IsNullOrWhiteSpace(attr.PriorName)) continue;
                priors ??= new List<string>();
                seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (seen.Add(attr.PriorName)) priors.Add(attr.PriorName);
            }
            return priors?.AsReadOnly();
        }
    }

    // [Identifier] first, then "Id" (the generator mirrors this rule).
    /// <summary>The one adapter rule: <c>[SourceAdapter]</c> first, then <c>[DataAdapter]</c>; a blank name is none.</summary>
    private static string? DeclaredAdapter(string? sourceAdapter, string? dataAdapter)
        => !string.IsNullOrWhiteSpace(sourceAdapter) ? sourceAdapter
            : !string.IsNullOrWhiteSpace(dataAdapter) ? dataAdapter
            : null;

    /// <summary>
    /// A string identity is stored as a GUID for an <see cref="Model.Entity"/> (its auto-GUID v7 key) or under
    /// <c>[OptimizeStorage(Guid)]</c>; <c>Entity&lt;string&gt;</c>, a direct <c>IEntity&lt;string&gt;</c>, any other key
    /// type and <c>[OptimizeStorage(None)]</c> keep it as it is (DATA-0098).
    /// </summary>
    private static StorageOptimizationInfo Optimize(Type entityType, Type keyType, string identity, EntityPolicy policy)
    {
        if (keyType != typeof(string)) return StorageOptimizationInfo.None;
        if (policy.Optimization is { } declared)
            return new StorageOptimizationInfo { OptimizationType = declared, IdPropertyName = identity, Reason = policy.OptimizationReason ?? "" };
        if (typeof(Model.Entity).IsAssignableFrom(entityType))
            return new StorageOptimizationInfo
            {
                OptimizationType = StorageOptimizationType.Guid,
                IdPropertyName = identity,
                Reason = "Automatic GUID optimization for Entity base class (implicit auto-GUID string key)"
            };
        return new StorageOptimizationInfo
        {
            OptimizationType = StorageOptimizationType.None,
            IdPropertyName = identity,
            Reason = typeof(Model.Entity<string>).IsAssignableFrom(entityType)
                ? "No optimization for Entity<string> base class (explicit string key choice)"
                : "No optimization for direct IEntity<string> implementation (explicit string choice)"
        };
    }

    private static string? IdentityName(Type entityType)
    {
        foreach (var prop in entityType.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length == 0 && Attribute.IsDefined(prop, typeof(IdentifierAttribute), inherit: true))
                return prop.Name;
        }

        return entityType.GetProperty("Id", BindingFlags.Public | BindingFlags.Instance)?.Name;
    }

    private static void ValidateVersion(Type entityType, EntityMember member)
    {
        if (member.ClrType != typeof(long) && member.ClrType != typeof(int) && member.ClrType != typeof(string))
            throw new InvalidOperationException(
                $"Concurrency token property '{entityType.Name}.{member.Name}' has unsupported type '{member.ClrType.Name}'. Supported types are long, int, and string.");
        if (!member.CanWrite)
            throw new InvalidOperationException(
                $"Concurrency token property '{entityType.Name}.{member.Name}' must declare a setter.");
    }

    private static void ValidateTtl(Type entityType, EntityMember member)
    {
        if (member.Has(EntityMemberFlags.Classified))
            throw new InvalidOperationException($"[Ttl] cannot be placed on classified property '{entityType.Name}.{member.Name}'.");
        if (member.Has(EntityMemberFlags.Ignored))
            throw new InvalidOperationException(
                $"[Ttl] cannot be placed on unpersisted property '{entityType.Name}.{member.Name}' marked [IgnoreStorage] or [NotMapped].");
        if (!member.CanWrite)
            throw new InvalidOperationException($"[Ttl] property '{entityType.Name}.{member.Name}' must declare both a getter and a setter.");
        var effective = Nullable.GetUnderlyingType(member.ClrType) ?? member.ClrType;
        if (effective != typeof(DateTimeOffset) && effective != typeof(DateTime))
            throw new InvalidOperationException(
                $"[Ttl] property '{entityType.Name}.{member.Name}' has unsupported type '{member.ClrType.Name}'. Supported types are DateTimeOffset, DateTimeOffset?, DateTime, and DateTime?.");
    }

    private static void ValidateParent(Type entityType, EntityMember member)
    {
        if (member.OnDelete != DeleteBehavior.SetNull) return;
        if (!member.CanWrite)
            throw new InvalidOperationException(
                $"[Parent] with DeleteBehavior.SetNull on '{entityType.Name}.{member.Name}' requires a writable property.");
        if (member.ClrType.IsValueType && Nullable.GetUnderlyingType(member.ClrType) is null)
            throw new InvalidOperationException(
                $"[Parent] with DeleteBehavior.SetNull on '{entityType.Name}.{member.Name}' requires a nullable property (found '{member.ClrType.Name}').");
    }

    private static Action<object> BuildEnsureIdentity(Type keyType, EntityMember identity)
    {
        if (!identity.CanWrite) return static _ => { };

        if (keyType == typeof(string))
        {
            return entity =>
            {
                if (identity.Get(entity) is not string s || string.IsNullOrWhiteSpace(s))
                    identity.Set(entity, StringId.New());
            };
        }

        if (keyType == typeof(Guid))
        {
            return entity =>
            {
                if (identity.Get(entity) is Guid g && g == default)
                    identity.Set(entity, Guid.CreateVersion7());
            };
        }

        return static _ => { };
    }

    private static Func<object, object?> CompileGetter(Type entityType, PropertyInfo prop)
    {
        var param = Expression.Parameter(typeof(object), "entity");
        var access = Expression.Property(Expression.Convert(param, entityType), prop);
        return Expression.Lambda<Func<object, object?>>(Expression.Convert(access, typeof(object)), param).Compile();
    }

    private static Action<object, object?>? CompileSetter(Type entityType, PropertyInfo prop)
    {
        var setter = prop.GetSetMethod(nonPublic: true);
        if (setter is null) return null;

        var entityParam = Expression.Parameter(typeof(object), "entity");
        var valueParam = Expression.Parameter(typeof(object), "value");
        var call = Expression.Call(
            Expression.Convert(entityParam, entityType),
            setter,
            Expression.Convert(valueParam, prop.PropertyType));
        return Expression.Lambda<Action<object, object?>>(call, entityParam, valueParam).Compile();
    }

}
