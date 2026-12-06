using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Optimization;

namespace Koan.Data.Core.Model;

/// <summary>
/// The declaration fold (data 2). An attribute is its own parser: the generated registration constructs each
/// <see cref="IEntityDeclaration"/> application (and those of the bases the Abstractions assembly names with
/// <see cref="EntityDeclarationBaseAttribute"/>), the reflective build reads the same applications, and this fold turns
/// the instances into the descriptor's facts: member flags, type facts, storage, policy, traits, indexes, projection and
/// search. Two builds, one meaning.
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
    /// The declarations on the Entity type itself, without its base types': the storage policy reads only these (rule 1:
    /// a type's policy is never inherited).
    /// </summary>
    internal IReadOnlyList<Attribute> OwnDeclarations { get; }

    // [Storage] (inherited), whose Name wins over [StorageName], and [StorageNaming]. Two different names are an
    // invalid declaration that still works: composition warns once naming the one used, and the Entity serves.
    private EntityStorageBinding? FoldStorage()
    {
        var storage = Declaration<StorageAttribute>(Declarations);
        var storageName = Declaration<StorageNameAttribute>(Declarations);
        var naming = Declaration<StorageNamingAttribute>(Declarations);
        if (storage is null && storageName is null && naming is null) return null;

        var declared = string.IsNullOrWhiteSpace(storage?.Name) ? null : storage.Name.Trim();
        var shortcut = string.IsNullOrWhiteSpace(storageName?.Name) ? null : storageName.Name.Trim();
        if (declared is not null && shortcut is not null && !string.Equals(declared, shortcut, StringComparison.Ordinal))
            _warnings.Add($"Entity '{EntityType.Name}' declares the storage name '{declared}' with [Storage(Name)] and " +
                          $"'{shortcut}' with [StorageName]; '{declared}' is used. Declare one name.");
        return new EntityStorageBinding(declared ?? shortcut, storage?.Namespace, naming?.Style);
    }

    // The type's own [Storage], [FrameworkEntity] and [RowConverter<T>]; [OptimizeStorage] is inherited.
    private EntityPolicy FoldPolicy()
    {
        var storage = Declaration<StorageAttribute>(OwnDeclarations);
        var optimize = Declaration<OptimizeStorageAttribute>(Declarations);
        var rowConverter = Declaration<RowConverterAttribute>(OwnDeclarations);
        var policy = new EntityPolicy(
            storage?.Layout ?? StorageLayout.Document,
            storage?.ReadOnly ?? false,
            storage?.IgnoreAmbientPartition ?? false,
            Declaration<FrameworkEntityAttribute>(OwnDeclarations) is not null,
            optimize?.OptimizationType,
            optimize?.Reason)
        {
            RowConverter = rowConverter
        };
        return policy == EntityPolicy.Default ? EntityPolicy.Default : policy;
    }

    private EntityTraitKind FoldTraits()
    {
        var traits = EntityTraitKind.None;
        foreach (var declaration in Declarations)
        {
            if (declaration is IEntityTraitAttribute trait) traits |= trait.Traits;
        }

        return traits;
    }

    /// <summary>
    /// The index declarations: the implicit primary key on the identity, then the members' <c>[Index]</c> and
    /// <c>[Unique]</c> (grouped by name or group, ordered by <c>Order</c>), the type's, and the <c>[Ttl]</c> member's.
    /// </summary>
    public IReadOnlyList<IndexSpec> Indexes { get; }

    /// <summary>
    /// What the declaration asks for that cannot be honored as written, one sentence each (an index naming a field
    /// the Entity does not have, two different storage names). Composition warns once per sentence; the Entity serves.
    /// </summary>
    public IReadOnlyList<string> Warnings => _warnings;

    private readonly List<string> _warnings = [];

    /// <summary>
    /// The scalar members a store projects to columns: every persisted member but the identity whose type is a scalar or
    /// an enum, with its column name and whether a non-TTL index covers it.
    /// </summary>
    public IReadOnlyList<ProjectedProperty> Projection { get; }

    /// <summary>
    /// The search declaration: the members a type-level <c>[Searchable]</c> covers (its own <c>[Searchable]</c> members
    /// keep their settings), else the <c>[Searchable]</c> members, else, for an <see cref="EntityTraitKind.Embedded"/>
    /// Entity, <see cref="PortableSearchFields"/>. Null when none of these applies.
    /// </summary>
    public SearchableSpec? Search { get; }

    /// <summary>The text members a portable search reads when the Entity declares no search: see <see cref="IsSearchText"/>.</summary>
    public IReadOnlyList<SearchableFieldSpec> PortableSearchFields { get; }

    /// <summary>The lexical index an explicit <c>[Searchable]</c> declares, for a store that keeps one.</summary>
    public LexicalSpec? Lexical { get; }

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
        var groups = new Dictionary<string, List<(int Order, PropertyInfo Property, string? Name, bool Unique, bool Ttl, bool Required)>>(StringComparer.Ordinal);
        foreach (var member in _declared)
        {
            var declared = new List<(string? Name, string? Group, int Order, bool Unique, bool Ttl, bool Required)>();
            foreach (var declaration in member.Declarations)
            {
                if (declaration is IndexAttribute index) declared.Add((index.Name, index.Group, index.Order, index.Unique, index.Ttl, index.Required));
            }

            foreach (var declaration in member.Declarations)
            {
                if (declaration is UniqueAttribute unique) declared.Add((unique.Name, unique.Group, unique.Order, true, false, unique.Required));
            }

            if (declared.Count > 0) EnsureIndexable(member);
            for (var i = 0; i < declared.Count; i++)
            {
                var (name, group, position, isUnique, isTtl, isRequired) = declared[i];
                var key = name ?? group ?? $"__single__:{member.Name}:{i}";
                if (!groups.TryGetValue(key, out var list))
                {
                    groups[key] = list = [];
                    order.Add(key);
                }

                list.Add((position, member.Property, name, isUnique, isTtl, isRequired));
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
                Ttl: ordered.Any(static entry => entry.Ttl))
            {
                Required = ordered.Any(static entry => entry.Required),
            });
        }

        // The type's [Index(Fields = ...)] and [Unique(Fields = ...)]. An index naming a field no member carries is an
        // invalid declaration: the Entity serves without that index and composition warns once; a Required one refuses
        // the Entity's first use with the same sentence.
        var typeIndexes = new List<(string? Name, string? Group, string[]? Fields, bool Unique, bool Ttl, bool Required)>();
        foreach (var declaration in Declarations)
        {
            if (declaration is IndexAttribute index) typeIndexes.Add((index.Name, index.Group, index.Fields, index.Unique, index.Ttl, index.Required));
        }

        foreach (var declaration in Declarations)
        {
            if (declaration is UniqueAttribute unique) typeIndexes.Add((unique.Name, unique.Group, unique.Fields, true, false, unique.Required));
        }

        foreach (var (name, group, fields, isUnique, isTtl, isRequired) in typeIndexes)
        {
            var declared = IndexAttribute.ResolveFieldsFor(EntityType, name, group, fields, anchoredPropertyName: null);
            var properties = new List<PropertyInfo>();
            var unknown = declared.FirstOrDefault(field =>
                Member(field) is not { } named || !string.Equals(named.Name, field, StringComparison.Ordinal));
            if (unknown is not null)
            {
                var sentence = $"Entity '{EntityType.Name}' declares index '{name ?? group ?? string.Join(",", declared)}' " +
                               $"on field '{unknown}', which it does not have. Name a member of '{EntityType.Name}' in the " +
                               "index's Fields, or remove the index.";
                if (isRequired) throw new InvalidOperationException(sentence);
                _warnings.Add(sentence);
                continue;
            }

            foreach (var field in declared)
            {
                var member = Member(field)!;
                EnsureIndexable(member);
                if (member == Identity && declared.Count == 1)
                {
                    properties.Clear();
                    break;
                }

                properties.Add(member.Property);
            }

            if (properties.Count > 0)
                results.Add(new IndexSpec(name, properties, isUnique, IsPrimaryKey: false, IsImplicit: false, Ttl: isTtl) { Required = isRequired });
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
        foreach (var member in _declared)
        {
            if (member == Identity || member.Has(EntityMemberFlags.Ignored)) continue;
            var isEnum = member.ClrType.IsEnum;
            if (!isEnum && !ScalarTypes.Contains(member.ClrType)) continue;
            projection.Add(new ProjectedProperty(member.Property, member.ColumnName, isEnum, indexed.Contains(member.Property)));
        }

        return projection.ToArray();
    }

    private SearchableFieldSpec[] FoldPortableSearchFields()
        => _declared.Where(IsSearchText)
            .Select(static member => new SearchableFieldSpec(member.Property, 1.0, CaseSensitive: false, Language: null))
            .ToArray();

    private SearchableSpec? FoldSearch()
    {
        var typeSearch = Declaration<SearchableAttribute>(Declarations);
        var fields = new List<SearchableFieldSpec>();
        string? language = null;
        if (typeSearch is not null)
        {
            if (!string.IsNullOrWhiteSpace(typeSearch.Language)) language = SearchLanguage(null, typeSearch.Language);
            EnsureSearchWeight(null, typeSearch.Weight);
            foreach (var member in _declared)
            {
                if (member.Declared<SearchableAttribute>() is { } own)
                {
                    EnsureSearchable(member, own, ref language);
                    fields.Add(new SearchableFieldSpec(member.Property, own.Weight, own.CaseSensitive || typeSearch.CaseSensitive,
                        own.Language ?? typeSearch.Language));
                }
                else if (IsSearchText(member))
                {
                    fields.Add(new SearchableFieldSpec(member.Property, typeSearch.Weight, typeSearch.CaseSensitive, typeSearch.Language));
                }
            }

            return fields.Count == 0 ? null : new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);
        }

        foreach (var member in _declared)
        {
            if (member.Declared<SearchableAttribute>() is not { } own) continue;
            EnsureSearchable(member, own, ref language);
            fields.Add(new SearchableFieldSpec(member.Property, own.Weight, own.CaseSensitive, own.Language));
        }

        if (fields.Count > 0)
            return new SearchableSpec(fields.AsReadOnly(), language ?? SearchableSpec.DefaultLanguage, HasExplicitAttribute: true);

        return (Traits & EntityTraitKind.Embedded) != 0 && PortableSearchFields.Count > 0
            ? new SearchableSpec(PortableSearchFields, SearchableSpec.DefaultLanguage, HasExplicitAttribute: false)
            : null;
    }

    // A text member search reads without being named: a persisted string that is not the identity, not privileged and
    // not left out of embeddings.
    private bool IsSearchText(EntityMember member)
        => member.ClrType == typeof(string)
           && member != Identity
           && !string.Equals(member.Name, "Id", StringComparison.Ordinal)
           && !member.Has(EntityMemberFlags.Privileged)
           && !member.Has(EntityMemberFlags.Ignored)
           && !member.Has(EntityMemberFlags.EmbeddingIgnored);

    private void EnsureSearchable(EntityMember member, SearchableAttribute declared, ref string? language)
    {
        if (member.Has(EntityMemberFlags.Classified))
            throw new InvalidOperationException(
                $"[Searchable] on {EntityType.Name}.{member.Name} is not supported because the property is marked [Classified]. " +
                "Classified fields are encrypted at rest and cannot be indexed for plaintext search; remove [Searchable] from the classified property.");
        if (member.Has(EntityMemberFlags.Ignored))
            throw new InvalidOperationException(
                $"[Searchable] on {EntityType.Name}.{member.Name} is not supported because the property is marked [IgnoreStorage] or [NotMapped]. " +
                "Unpersisted properties cannot participate in search indexing; remove [Searchable] or persist the property.");
        if (member.ClrType != typeof(string))
            throw new InvalidOperationException(
                $"[Searchable] on {EntityType.Name}.{member.Name} requires a string property; {member.ClrType.Name} cannot be tokenized.");

        EnsureSearchWeight(member.Name, declared.Weight);
        if (string.IsNullOrWhiteSpace(declared.Language)) return;

        var named = SearchLanguage(member.Name, declared.Language);
        if (language is not null && !string.Equals(language, named, StringComparison.Ordinal))
            throw new InvalidOperationException(
                $"{EntityType.Name} declares two search languages ('{language}' and '{named}'); one entity tokenizes by one language.");
        language = named;
    }

    private void EnsureSearchWeight(string? memberName, double weight)
    {
        if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0)
            throw new InvalidOperationException(
                $"[Searchable(Weight = {weight})] on {SearchTarget(memberName)} requires a positive finite weight.");
    }

    private string SearchLanguage(string? memberName, string raw)
    {
        var named = raw.Trim().ToLowerInvariant();
        if (!LexicalSpec.IsLanguageName(named))
            throw new InvalidOperationException(
                $"[Searchable(Language = \"{raw}\")] on {SearchTarget(memberName)} is not a text search " +
                "configuration name: use lower-case letters and underscores, such as \"english\" or \"simple\".");
        return named;
    }

    private string SearchTarget(string? memberName) => memberName is null ? EntityType.Name : $"{EntityType.Name}.{memberName}";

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
