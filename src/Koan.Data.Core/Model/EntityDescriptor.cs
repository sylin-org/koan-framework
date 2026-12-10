using System.Collections.Concurrent;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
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
    /// <summary>The <c>[RowConverter&lt;T&gt;]</c> declared on the Entity type itself, or null (R51).</summary>
    public RowConverterAttribute? RowConverter { get; init; }

    /// <summary>An entity that declares none of it.</summary>
    public static EntityPolicy Default { get; } = new();

    /// <summary>Whether its own <c>[Storage]</c> asks for something other than a writable document.</summary>
    public bool DeclaresStorage => Layout != StorageLayout.Document || ReadOnly;
}

/// <summary>One enum member's declared <c>[StoredValue]</c> code (R52).</summary>
public sealed record StoredEnumCode(string Name, object Member, string Code);

/// <summary>A member's folded <c>[Stored]</c> declaration and enum <c>[StoredValue]</c> codes (R52).</summary>
public sealed record EntityMemberStored(
    StoredAttribute? Attribute,
    IReadOnlyList<StoredEnumCode> Codes);

/// <summary>Compiled metadata and foreign-key accessors for a child <see cref="ParentAttribute"/> edge.</summary>
public sealed record CompiledChildEdge(
    Type ChildType,
    Type ChildKeyType,
    string ReferenceProperty,
    DeleteBehavior OnDelete,
    Func<object, object?> GetForeignKeyBoxed,
    Action<object, object?>? SetForeignKeyBoxed);

/// <summary>
/// What a member declares, as one bit each (data 2). A flag records the declaration, not a policy derived from it; the
/// access bits (<see cref="Privileged"/>, <see cref="Classified"/>, <see cref="ServerOwned"/>, <see cref="Ignored"/>,
/// <see cref="EmbeddingIgnored"/>) are read from the member's one access fold, <c>MemberFacts</c> (SEC-0047).
/// </summary>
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
    /// <summary>A reference-typed member the compiler annotates as not nullable (structural, from its type).</summary>
    NonNullableReference = 1 << 14,
    /// <summary><c>[ServerOwned]</c> or a sensitivity declared <c>Wire = WirePolicy.ServerOwned</c>: shown on the wire, never bound from it (SEC-0044).</summary>
    ServerOwned = 1 << 15,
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

    /// <summary>
    /// Internal runtime member constructor. <paramref name="flags"/> carries the structural bits only:
    /// <see cref="EntityMemberFlags.Identity"/> (the identity rule both builders apply) and
    /// <see cref="EntityMemberFlags.NonNullableReference"/> (from the member's type). Every other
    /// bit, the JSON name, the parent edge and the prior names fold from declarations.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public EntityMember(
        PropertyInfo property,
        Func<object, object?> getter,
        Action<object, object?>? setter,
        EntityMemberFlags flags,
        IReadOnlyList<Attribute>? declarations = null,
        IReadOnlyList<StoredEnumCode>? enumCodes = null,
        IReadOnlyList<Attribute>? hiddenDeclarations = null)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(getter);
        Property = property;
        Name = property.Name;
        ClrType = property.PropertyType;
        _getter = getter;
        _setter = setter;
        Declarations = declarations is { Count: > 0 } ? declarations : Array.Empty<Attribute>();
        // SEC-0047: the access bits and the policy are one fold, so they cannot disagree. The members this one hides
        // (MemberFacts.HiddenDeclarations) add their sensitivity to the fold and nothing else.
        var facts = MemberFacts.Of(Declarations, hiddenDeclarations);
        Policy = facts.Policy;
        Flags = flags | FoldFlags(Declarations) | FactFlags(facts);
        var declaredJsonName = Declared<JsonPropertyNameAttribute>()?.Name;
        JsonName = string.IsNullOrEmpty(declaredJsonName) ? JsonNamingPolicy.CamelCase.ConvertName(Name) : declaredJsonName;
        var parent = Declared<ParentAttribute>();
        Parent = parent?.ParentType;
        OnDelete = parent?.OnDelete ?? DeleteBehavior.None;
        PriorNames = FoldPriorNames(Declarations);
        ExplicitColumnName = ProjectionResolver.DeclaredColumnName(Declarations);
        ColumnName = ExplicitColumnName ?? Name;
        Stored = FoldStored(Declared<StoredAttribute>(), ClrType, enumCodes);
    }

    private static EntityMemberStored? FoldStored(
        StoredAttribute? attribute,
        Type clrType,
        IReadOnlyList<StoredEnumCode>? enumCodes)
    {
        var effective = Nullable.GetUnderlyingType(clrType) ?? clrType;
        IReadOnlyList<StoredEnumCode> codes;
        if (!effective.IsEnum)
        {
            codes = Array.Empty<StoredEnumCode>();
        }
        else if (enumCodes is not null)
        {
            codes = enumCodes;
        }
        else
        {
            codes = FoldEnumCodes(effective);
        }

        return attribute is null && codes.Count == 0
            ? null
            : new EntityMemberStored(attribute, codes);
    }

    private static IReadOnlyList<StoredEnumCode> FoldEnumCodes(Type enumType)
    {
        List<StoredEnumCode>? codes = null;
        foreach (var name in Enum.GetNames(enumType))
        {
            var code = enumType.GetField(name, BindingFlags.Public | BindingFlags.Static)
                ?.GetCustomAttribute<StoredValueAttribute>(inherit: false);
            if (code is not null)
                (codes ??= []).Add(new StoredEnumCode(name, Enum.Parse(enumType, name), code.Value));
        }

        return codes is null ? Array.Empty<StoredEnumCode>() : codes.AsReadOnly();
    }

    // The access bits, read from the member's one access fold (MemberFacts) rather than from any single declaration.
    private static EntityMemberFlags FactFlags(MemberFacts facts)
    {
        var flags = EntityMemberFlags.None;
        if (facts.Policy.IsPrivileged) flags |= EntityMemberFlags.Privileged;
        if (facts.Policy.EncryptAtRest) flags |= EntityMemberFlags.Classified;
        if (facts.Policy.IsServerOwned) flags |= EntityMemberFlags.ServerOwned;
        if (facts.IsIgnored) flags |= EntityMemberFlags.Ignored;
        if (facts.IsEmbeddingIgnored) flags |= EntityMemberFlags.EmbeddingIgnored;
        return flags;
    }

    // The member's other declared bits, one per declaration: what the attribute is, not a policy derived from it.
    private static EntityMemberFlags FoldFlags(IReadOnlyList<Attribute> declarations)
    {
        var flags = EntityMemberFlags.None;
        foreach (var declaration in declarations)
        {
            flags |= declaration switch
            {
                TtlAttribute => EntityMemberFlags.Ttl,
                SearchableAttribute => EntityMemberFlags.Searchable,
                VersionAttribute or ConcurrencyTokenAttribute or ConcurrencyCheckAttribute => EntityMemberFlags.Version,
                ParentAttribute => EntityMemberFlags.ParentReference,
                TrimAttribute => EntityMemberFlags.Trim,
                LowercaseAttribute => EntityMemberFlags.Lowercase,
                UppercaseAttribute => EntityMemberFlags.Uppercase,
                Koan.Data.Abstractions.Annotations.TimestampAttribute { OnSave: true } => EntityMemberFlags.TimestampOnSave,
                Koan.Data.Abstractions.Annotations.TimestampAttribute => EntityMemberFlags.Timestamp,
                _ => EntityMemberFlags.None,
            };
        }

        return flags;
    }

    // [RenamedFrom] in declaration order, nearest declaration first; a blank or repeated name (case-insensitive) is skipped.
    private static IReadOnlyList<string> FoldPriorNames(IReadOnlyList<Attribute> declarations)
    {
        List<string>? priors = null;
        HashSet<string>? seen = null;
        foreach (var declaration in declarations)
        {
            if (declaration is not RenamedFromAttribute { PriorName: { } prior } || string.IsNullOrWhiteSpace(prior)) continue;
            seen ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (seen.Add(prior)) (priors ??= []).Add(prior);
        }

        return priors is null ? Array.Empty<string>() : priors.AsReadOnly();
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

    /// <summary>The storage column declared explicitly via <c>[Column]</c> or <c>[StorageName]</c>, or null.</summary>
    public string? ExplicitColumnName { get; }

    /// <summary>The storage column: <c>[Column]</c>, else <c>[StorageName]</c>, else <see cref="Name"/>.</summary>
    public string ColumnName { get; }

    /// <summary>The member's sensitivity and wire policy (<c>[Privileged]</c>, <c>[Classified]</c> and their forms).</summary>
    public FieldPolicy Policy { get; }

    /// <summary>The member's folded <c>[Stored]</c> declaration and enum <c>[StoredValue]</c> codes (R52), or null.</summary>
    public EntityMemberStored? Stored { get; }

    /// <summary>The member's declaration attributes, nearest declaration first, as <c>GetCustomAttributes(inherit: true)</c> lists them.</summary>
    internal IReadOnlyList<Attribute> Declarations { get; }

    internal TAttribute? Declared<TAttribute>() where TAttribute : Attribute => EntityDescriptor.Declaration<TAttribute>(Declarations);

    public bool CanWrite => _setter is not null;

    public bool Has(EntityMemberFlags flag) => (Flags & flag) == flag;

    public object? Get(object entity) => _getter(entity);

    public void Set(object entity, object? value)
        => (_setter ?? throw new InvalidOperationException(
            $"Member '{Name}' has no setter."))(entity, value);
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
        IReadOnlyList<Attribute>? declarations,
        IReadOnlyList<Attribute>? inheritedDeclarations,
        EntityTraitKind traits = EntityTraitKind.None)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(keyType);
        ArgumentNullException.ThrowIfNull(rootType);
        ArgumentNullException.ThrowIfNull(members);

        EntityType = entityType;
        KeyType = keyType;
        RootType = rootType;
        VariantType = variantType;
        OwnDeclarations = declarations is { Count: > 0 } ? declarations : Array.Empty<Attribute>();
        Declarations = inheritedDeclarations is { Count: > 0 }
            ? [.. OwnDeclarations, .. inheritedDeclarations]
            : OwnDeclarations;
        DataSource = Declaration<DataSourceAttribute>(Declarations)?.Name is { } dataSource && !string.IsNullOrWhiteSpace(dataSource)
            ? dataSource.Trim()
            : null;
        Adapter = DeclaredAdapter(
            Declaration<SourceAdapterAttribute>(Declarations)?.Provider,
            Declaration<DataAdapterAttribute>(Declarations)?.Provider);
        Traits = traits | FoldTraits();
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

            if (member.Has(EntityMemberFlags.Classified)) ValidateClassified(entityType, member);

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
        // The identity rule is structural (the generator shapes code by it); the fold confirms the builder chose the
        // member it declares.
        var declaredIdentity = _declared.FirstOrDefault(static m => m.Declared<IdentifierAttribute>() is not null)
            ?? (_byName.TryGetValue("Id", out var named) && named.Name == "Id" ? named : null);
        if (!ReferenceEquals(declaredIdentity, identity))
            throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' was built with identity '{identity.Name}', but declares '{declaredIdentity?.Name ?? "none"}'.");
        Version = version;
        Ttl = ttl;
        TtlDefault = ttl is null
            ? null
            : (ttl.Declared<ExpiresAfterAttribute>() ?? Declaration<ExpiresAfterAttribute>(Declarations))?.Duration;
        DeclaresExpiry = ttl is not null
            || Declaration<ExpiresAfterAttribute>(Declarations) is not null
            || _declared.Any(static member => member.Declared<ExpiresAfterAttribute>() is not null);
        Parents = parents.Count == 0 ? Array.Empty<EntityMember>() : parents.AsReadOnly();
        HasRenamedMembers = _members.Any(static m => m.PriorNames.Count > 0);
        EnsureIdentity = BuildEnsureIdentity(KeyType, Identity);
        Indexes = FoldIndexes();
        Projection = FoldProjection();

        // The validation plan is built now, from the member table. Child edges are a fact about two types and depend on
        // what a host composed, so the host's EntityCatalog holds them.
        ValidationPlan = EntityValidationPlan.Compile(this);
        TypeId = StoredTypeId(entityType);
        // SEC-0045 §2: classified members nested in owned objects and list elements, folded once; one the at-rest
        // transform cannot reach refuses the build, as a get-only top-level one does.
        NestedMembers = FoldNestedMembers(entityType, _declared, out var unreachableNested);
        UnreachableNested = unreachableNested;
    }

    /// <summary>
    /// The identifier a polymorphic family stores for this type, <c>{assembly}:{full name}</c>; null for a type that is
    /// not a concrete, closed class, which cannot be persisted.
    /// </summary>
    public string? TypeId { get; }

    /// <summary>
    /// The concrete types of the family this descriptor roots, read from the Entities described so far. Only a root's
    /// family has members; a variant's is its root's.
    /// </summary>
    internal Polymorphism.EntityFamily Family => IsVariant || RootType != EntityType
        ? For(RootType).Family
        : LazyInitializer.EnsureInitialized(ref _family, () => new Polymorphism.EntityFamily(this));

    private Polymorphism.EntityFamily? _family;

    private static string? StoredTypeId(Type entityType)
        => entityType.IsClass && !entityType.IsAbstract && !entityType.ContainsGenericParameters &&
           entityType.Assembly.GetName().Name is { } assembly && entityType.FullName is { } fullName
            ? $"{assembly}:{fullName}"
            : null;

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

    /// <summary>The member table in declaration order, most derived type first.</summary>
    internal IReadOnlyList<EntityMember> DeclaredMembers => _declared;

    /// <summary>
    /// The field paths resolved against this Entity (filter, sort, projection), memoized here because resolution is a
    /// pure function of the type and the path. Bounded: the least recently used path makes room for a new one.
    /// </summary>
    internal Koan.Core.Concurrency.BoundedMemo<(string Path, Type? Managed), Koan.Data.Abstractions.Filtering.ResolvedField> Paths
        => LazyInitializer.EnsureInitialized(ref _paths, static () => new(PathCapacity));

    private const int PathCapacity = 256;
    private Koan.Core.Concurrency.BoundedMemo<(string Path, Type? Managed), Koan.Data.Abstractions.Filtering.ResolvedField>? _paths;

    public EntityMember Identity { get; }

    /// <summary>The concurrency token member, when one is declared.</summary>
    public EntityMember? Version { get; }

    /// <summary>The <c>[Ttl]</c> member: a writable <c>DateTimeOffset</c> or <c>DateTime</c>, nullable or not.</summary>
    public EntityMember? Ttl { get; }

    /// <summary>The <c>[ExpiresAfter]</c> duration a <see cref="Ttl"/> member is stamped with when unset (the member's, else the type's).</summary>
    public TimeSpan? TtlDefault { get; }

    /// <summary>
    /// Whether the type asks for its records to expire: a <see cref="Ttl"/> member, or an <c>[ExpiresAfter]</c> on the
    /// type or a member (which only defaults a <see cref="Ttl"/> member, so alone it cannot expire anything).
    /// </summary>
    public bool DeclaresExpiry { get; }

    /// <summary>The <see cref="EntityMemberFlags.ParentReference"/> members.</summary>
    public IReadOnlyList<EntityMember> Parents { get; }

    /// <summary><c>[DataSource]</c> on the type itself, trimmed; a blank name is none.</summary>
    public string? DataSource { get; }

    /// <summary>The adapter the type names: <c>[SourceAdapter]</c>, else <c>[DataAdapter]</c>; a blank name is none.</summary>
    public string? Adapter { get; }

    /// <summary>The first declaration of <typeparamref name="T"/> on the type or its base Entities, or null.</summary>
    public T? Declaration<T>() where T : class => Declarations.OfType<T>().FirstOrDefault();

    /// <summary>The storage policy the type declares on itself.</summary>
    /// <summary>The storage and classification policy, owned by <see cref="PolicyFacet"/>.</summary>
    public EntityPolicy Policy => Facet<PolicyFacet>().Policy;

    /// <summary>How the identity is stored: a GUID-shaped string for <see cref="Model.Entity"/> and <c>[OptimizeStorage]</c>, else as it is.</summary>
    public StorageOptimizationInfo StorageOptimization => Facet<StorageFacet>().StorageOptimization;

    /// <summary><c>[Storage]</c>, <c>[StorageName]</c> (which names it over <c>[Storage]</c>) and <c>[StorageNaming]</c>.</summary>
    public EntityStorageBinding? Storage => Facet<StorageFacet>().Storage;

    public EntityTraitKind Traits { get; }
    public bool IsAudited => (Traits & EntityTraitKind.Audited) != 0;

    /// <summary>
    /// The type declares <c>[SoftDelete]</c>: a type fact only. Whether one remove kept its row (a host's delete override,
    /// or a target-scoped hard delete bypassing it) is the remove's own fact, <c>EntityLifecycleContext.RowKept</c>.
    /// </summary>
    public bool IsSoftDelete => (Traits & EntityTraitKind.SoftDelete) != 0;
    public bool StreamsChanges => (Traits & EntityTraitKind.StreamsChanges) != 0;

    public bool HasRenamedMembers { get; }

    /// <summary>Assigns a new string (GUID v7 text) or <see cref="Guid"/> identity when the entity has none.</summary>
    public Action<object> EnsureIdentity { get; }

    internal EntityValidationPlan ValidationPlan { get; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<Type, Lazy<object>> _facets = new();

    /// <summary>
    /// The pillar-owned facet for this Entity, compiled on first request and cached for the descriptor's lifetime.
    /// One Entity type has one facet instance per facet type, shared by every consumer of that pillar. A facet compiles
    /// exactly once even when hosts in one process ask for it at the same moment, so what it records on the descriptor
    /// (a warning) is recorded once.
    /// </summary>
    public T Facet<T>() where T : class, IEntityFacet, new() =>
        (T)_facets.GetOrAdd(
            typeof(T),
            static (_, descriptor) => new Lazy<object>(() =>
            {
                var facet = new T();
                facet.Compile(descriptor);
                return facet;
            }, LazyThreadSafetyMode.ExecutionAndPublication),
            this).Value;

    /// <summary>
    /// The member a reflected property names when the type it was reflected from is an Entity; null for any other member.
    /// For a reader that holds a <see cref="MemberInfo"/> (an expression's member, a resolved path) rather than a name.
    /// </summary>
    internal static EntityMember? MemberOf(MemberInfo member)
        => member is PropertyInfo && member.ReflectedType is { } owner && TryFor(owner, out var descriptor)
            ? descriptor.Member(member.Name)
            : null;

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
        var keyType = EntityKey(entityType)
            ?? throw new InvalidOperationException(
                $"Entity '{entityType.FullName}' does not expose one IEntity<TKey> contract.");
        var rootType = EntityRoot(entityType);
        Type? variantType = !entityType.IsAbstract && entityType != rootType ? entityType : null;
        ValidatePropertyNames(entityType);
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
            // The structural bits (EntityMember's flags); every declared one folds from the declarations.
            var flags = EntityMemberFlags.None;
            if (string.Equals(prop.Name, identityName, StringComparison.Ordinal)) flags |= EntityMemberFlags.Identity;
            if (!prop.PropertyType.IsValueType && nullability.Create(prop).ReadState == NullabilityState.NotNull)
                flags |= EntityMemberFlags.NonNullableReference;
            var attributes = Attribute.GetCustomAttributes(prop, inherit: true);

            // A member's setter is whichever it declares, however accessible (the generated table reaches a non-public or
            // init-only one through an UnsafeAccessor).
            var writable = prop.GetSetMethod(nonPublic: true) is not null;
            members.Add(new EntityMember(
                prop,
                CompileGetter(entityType, prop),
                writable ? CompileSetter(entityType, prop) : null,
                flags,
                DeclarationsOf(attributes),
                hiddenDeclarations: DeclarationsOf([.. MemberFacts.HiddenDeclarations(prop)])));
        }

        // The type's own declarations, then those its base types contribute: GetCustomAttributes(inherit: true) lists
        // the type's own first, so the inherited ones are what follows them.
        var own = DeclarationsOf(entityType.GetCustomAttributes(inherit: false));
        var all = DeclarationsOf(entityType.GetCustomAttributes(inherit: true));

        return new EntityDescriptor(
            entityType,
            keyType,
            rootType,
            variantType,
            members,
            own,
            all[own.Length..]);

        // The physical root is the highest concrete Entity in the chain (DATA-0109); an abstract type is its own.
        static Type EntityRoot(Type entityType)
        {
            Type? highestConcrete = null;
            for (var current = entityType; current is not null && typeof(IEntity).IsAssignableFrom(current); current = current.BaseType)
            {
                if (!current.IsAbstract) highestConcrete = current;
            }

            return highestConcrete ?? entityType;
        }

        static Type? EntityKey(Type entityType)
        {
            var keys = entityType.GetInterfaces()
                .Where(static type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEntity<>))
                .Select(static type => type.GetGenericArguments()[0])
                .Distinct()
                .ToArray();
            return keys.Length == 1 ? keys[0] : null;
        }

        // The generator sends an Entity with either shape here (it declares it), so this is the one place both refuse.
        static void ValidatePropertyNames(Type entityType)
        {
            var names = entityType
                .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Select(static property => property.Name)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            var collision = names
                .GroupBy(static name => name, StringComparer.OrdinalIgnoreCase)
                .Select(static group => group.OrderBy(static name => name, StringComparer.Ordinal).ToArray())
                .FirstOrDefault(static group => group.Length > 1);
            if (collision is not null)
            {
                throw new InvalidOperationException(
                    $"Entity '{entityType.FullName}' declares public properties whose names differ only by case: " +
                    $"{string.Join(", ", collision.Select(static name => $"'{name}'"))}. " +
                    "Rename one property so every persisted property has a unique case-insensitive name.");
            }

            if (names.Any(static name => string.Equals(name, EntityFamilyStorage.TypeField, StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException(
                    $"Entity '{entityType.FullName}' declares reserved persistence property " +
                    $"'{EntityFamilyStorage.TypeField}'. Rename it; Koan owns that field for Entity-family identity.");
            }
        }

        static int Depth(Type type)
        {
            var depth = 0;
            for (var current = type.BaseType; current is not null; current = current.BaseType) depth++;
            return depth;
        }
    }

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
    // The identity rule, structural: [Identifier] first, then "Id" (the generator applies the same rule).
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

    // A classified member is encrypted on write and decrypted on read, so it needs a setter (of any accessibility): a
    // get-only one could not take its plaintext back, and would otherwise be stored unprotected.
    private static void ValidateClassified(Type entityType, EntityMember member)
    {
        if (!member.CanWrite && !member.Has(EntityMemberFlags.Identity))
            throw new InvalidOperationException(
                $"[Classified] property '{entityType.Name}.{member.Name}' must declare a setter (it may be private or init-only); Classification sets the decrypted value back on read.");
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
        if (member.Has(EntityMemberFlags.NonNullableReference))
            throw new InvalidOperationException(
                $"[Parent] with DeleteBehavior.SetNull on '{entityType.Name}.{member.Name}' requires a nullable property.");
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
