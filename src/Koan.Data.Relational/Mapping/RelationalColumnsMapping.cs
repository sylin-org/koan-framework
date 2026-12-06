using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Koan.Core.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>What the Columns binder (03a section 6) reads: the Entity, the catalog, and the store's value rules.</summary>
internal sealed record RelationalColumnsRequest(
    Type EntityType,
    Type KeyType,
    string Source,
    StorageAddress Address,
    RelationalTableShape? Catalog,
    RelationalForeignValueRules Rules,
    bool JsonTextQueryable,
    DataSubjectScope Scope,
    RelationalSchemaMatchingMode Matching,
    bool ReportMode)
{
    /// <summary>The provider that answers, for the texts that name it.</summary>
    public required string Provider { get; init; }

    /// <summary>The table a bind refusal names (<c>CatalogTable</c>).</summary>
    public required RelationalTableDefinition Table { get; init; }

    /// <summary>The table as messages and the report spell it: <c>schema.table</c> when not the store default.</summary>
    public required string Container { get; init; }

    /// <summary>
    /// Whether a created row converter is an <c>EntityRowConverter</c> of <see cref="EntityType"/> (03a section 9 step 2).
    /// The generic caller supplies the cast test (<c>converter is EntityRowConverter&lt;TEntity&gt;</c>), so the binder needs
    /// no reflection over the converter's base types. Without it every declared converter is refused (B30).
    /// </summary>
    public Func<object, bool>? AcceptsConverter { get; init; }

    /// <summary>Whether the Entity's effective storage policy is read-only (DATA-0183).</summary>
    public bool ReadOnly { get; init; }
}

/// <summary>What the Columns binder produced: a plan and its binding, or (in report mode) the reasons it could not.</summary>
internal sealed record RelationalColumnsResolution(
    MappingPlan? Mapping,
    RelationalColumnsBinding? Binding,
    IReadOnlyList<SchemaPropertyBinding> Properties,
    IReadOnlyList<SchemaPhysicalColumn> Columns,
    IReadOnlyList<SchemaInvestigationFinding> Findings,
    string? SuggestedEntitySource);

/// <summary>One value choice of the automatic codec table (03a section 7): a shape, a codec, and the comparisons it keeps.</summary>
internal sealed record RelationalValueChoice(
    MappingValueShape Shape,
    IDataMappingCodec? Codec,
    bool Equatable,
    bool Rangeable,
    bool Orderable,
    bool Aggregable,
    bool CollectionQueryable,
    string? Caveat)
{
    /// <summary>The refusal code when the pair cannot be read and written faithfully; <see langword="null"/> otherwise.</summary>
    public string? Refusal { get; init; }

    public bool IsRefused => Refusal is not null;

    /// <summary>
    /// Whether a comparison with null (<c>Eq null</c>, <c>Ne null</c>, <c>Exists</c>) means what it says in the store.
    /// False under <c>[Stored(Null = ...)]</c>, where a declared token, not SQL NULL, means null (F1).
    /// </summary>
    public bool NullComparable { get; init; } = true;

    /// <summary>Whether StartsWith pushes down although equality does not (<c>[Stored(Trim = true)]</c>: padding differs by store).</summary>
    public bool PrefixMatchable { get; init; }

    /// <summary>The values a declared-encoding refusal text names (B25-B29); <see langword="null"/> otherwise.</summary>
    public RelationalStoredRefusal? Stored { get; init; }

    /// <summary>The codec id, or the driver word when the value reaches the driver untouched.</summary>
    public string Encoding => Codec?.Id ?? RelationalColumnNames.EncodingDriver;
}

/// <summary>
/// The Columns layout's binder (DATA-0183, 03a sections 4-7): binds each persisted property of an Entity to one column
/// of a table Koan did not create, by name against the catalog, and chooses one codec per binding. The same function
/// answers a bind (non-report mode, which throws every refusal) and an investigation (report mode, which never throws).
/// </summary>
internal static class RelationalColumnsMapping
{
    private const string KeyBindingPrefix = "Key:";
    private const string ColumnBindingPrefix = "Column:";
    private const string ObjectBindingPrefix = "Object:";
    private const string ProbeBindingPrefix = "Probe:";
    private const string BindingArrow = "->";
    private const string TableSubject = "Table";
    private const string EntitySubject = "Entity";
    private const string NoKeyCorrection = "The Columns layout requires an Id property or one [Identifier] property.";

    /// <summary>
    /// A plan holding only the key binding, so an adapter can build its executor for the catalog read. Never cached,
    /// readied or written through. An Entity whose index or lexical declarations name other properties gets those bound
    /// under their CLR names as well, because the compiler resolves every declared index.
    /// </summary>
    internal static MappingPlan Probe(Type entityType, string source, StorageAddress address)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(address);
        var key = KeyPropertyOf(entityType) ?? throw new MappingCompilationException(source, entityType, NoKeyCorrection);
        var column = TryExplicitColumnName(entityType, key, out var declared) ? declared : key.Name;
        var keyPath = MappingPath.Of(key.Name);
        var keyBinding = new MappingBindingDescriptor(
            $"{KeyBindingPrefix}{keyPath}{BindingArrow}{column}",
            keyPath,
            MappingRole.Key,
            key.PropertyType,
            new PhysicalPath(column),
            MappingValueShape.Scalar);
        var identity = new MappingIdentityDescriptor(keyPath, key.PropertyType, [keyBinding]);
        try
        {
            return MappingPlanCompiler.Compile(new MappingDescriptor(source, entityType, address, identity, [keyBinding]));
        }
        catch (MappingCompilationException)
        {
            var objectColumn = string.Equals(column, "Json", StringComparison.Ordinal) ? "__probe_json" : "Json";
            var objectBinding = new MappingBindingDescriptor(
                $"Object:$->{objectColumn}",
                MappingPath.Root,
                MappingRole.Object,
                entityType,
                new PhysicalPath(objectColumn),
                MappingValueShape.Object,
                codec: new ProbeRootObjectCodec(entityType, keyPath));
            return MappingPlanCompiler.Compile(new MappingDescriptor(
                source, entityType, address, identity, [keyBinding, objectBinding]));
        }
    }

    /// <summary>Binds <paramref name="request"/>'s Entity to its catalog (03a section 6).</summary>
    internal static RelationalColumnsResolution Resolve(RelationalColumnsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new Resolver(request).Run();
    }

    /// <summary>The automatic value choice for a non-key property (03a section 7).</summary>
    internal static RelationalValueChoice Choose(
        PropertyInfo property,
        RelationalColumnState? state,
        RelationalForeignValueRules rules,
        bool jsonTextQueryable) => Choose(property, state, rules, jsonTextQueryable, isKey: false);

    /// <summary>
    /// The value choice (03a sections 7 and 8): a <c>[Stored]</c> declaration, or an enum member's <c>[StoredValue]</c>,
    /// replaces the automatic row; otherwise the automatic row. A key keeps order and range on a Guid (trap 6).
    /// </summary>
    internal static RelationalValueChoice Choose(
        PropertyInfo property,
        RelationalColumnState? state,
        RelationalForeignValueRules rules,
        bool jsonTextQueryable,
        bool isKey)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(rules);
        return RelationalStoredEncodings.Read(property) is { } declaration
            ? RelationalStoredEncodings.Choose(property, declaration, state,
                () => ChooseAutomatic(property, state, rules, jsonTextQueryable, isKey))
            : ChooseAutomatic(property, state, rules, jsonTextQueryable, isKey);
    }

    /// <summary>The automatic value choice (03a section 7); a key keeps order and range on a Guid (trap 6).</summary>
    private static RelationalValueChoice ChooseAutomatic(
        PropertyInfo property,
        RelationalColumnState? state,
        RelationalForeignValueRules rules,
        bool jsonTextQueryable,
        bool isKey)
    {
        var type = property.PropertyType;
        var e = Nullable.GetUnderlyingType(type) ?? type;
        var f = state?.Family ?? RelationalColumnFamily.Unknown;

        if (IsUnsupportedScalar(e)) return Refuse(SchemaInvestigationCodes.TypeIncompatible);

        if (e == typeof(string))
        {
            var classified = MemberOf(property) is { } member && (member.Flags & EntityMemberFlags.Classified) != 0;
            if (f is RelationalColumnFamily.Text or RelationalColumnFamily.Json or RelationalColumnFamily.Unknown)
                return classified
                    ? Pass(Traits.None, SchemaInvestigationCodes.Caveats.ClassifiedForeignReaders)
                    : Pass(Traits.Ordered);
            return Refuse(classified ? SchemaInvestigationCodes.ClassifiedRequiresText : SchemaInvestigationCodes.TypeIncompatible);
        }

        if (e == typeof(bool))
        {
            return f switch
            {
                RelationalColumnFamily.Boolean or RelationalColumnFamily.Unknown => Pass(Traits.Equality),
                RelationalColumnFamily.Integer => Coded(new RelationalBoolIntegerCodec(type), Traits.Equality),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e.IsEnum)
        {
            return f switch
            {
                RelationalColumnFamily.Integer or RelationalColumnFamily.Decimal =>
                    Enum.GetUnderlyingType(e) == typeof(ulong)
                        ? Refuse(SchemaInvestigationCodes.TypeIncompatible)
                        : Coded(new RelationalEnumIntegerCodec(type), Traits.Ordered),
                RelationalColumnFamily.Text => Pass(Traits.Ordered),
                RelationalColumnFamily.Unknown => Refuse(SchemaInvestigationCodes.EnumStorageUnknown),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (IsIntegral(e))
        {
            return f is RelationalColumnFamily.Integer or RelationalColumnFamily.Decimal or RelationalColumnFamily.Unknown
                ? Pass(Traits.All)
                : Refuse(SchemaInvestigationCodes.TypeIncompatible);
        }

        if (e == typeof(float) || e == typeof(double))
        {
            return f is RelationalColumnFamily.Real or RelationalColumnFamily.Decimal or RelationalColumnFamily.Unknown
                ? Pass(Traits.All)
                : Refuse(SchemaInvestigationCodes.TypeIncompatible);
        }

        if (e == typeof(decimal))
        {
            return f switch
            {
                RelationalColumnFamily.Decimal or RelationalColumnFamily.Unknown => Pass(Traits.All),
                RelationalColumnFamily.Real => Pass(Traits.All, SchemaInvestigationCodes.Caveats.DecimalOnReal),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Equality, SchemaInvestigationCodes.Caveats.TextScalarDriverForm)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(Guid))
        {
            if (isKey)
            {
                return f switch
                {
                    RelationalColumnFamily.Uuid or RelationalColumnFamily.Unknown =>
                        Pass(Traits.Ordered, SchemaInvestigationCodes.Caveats.GuidKeyStoreOrder),
                    RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                        ? Pass(Traits.Ordered, SchemaInvestigationCodes.Caveats.GuidKeyStoreOrder)
                        : Coded(new RelationalGuidTextCodec(type), Traits.Ordered, SchemaInvestigationCodes.Caveats.GuidKeyStoreOrder),
                    RelationalColumnFamily.Binary => Refuse(SchemaInvestigationCodes.GuidBinaryUnsupported),
                    _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
                };
            }

            return f switch
            {
                RelationalColumnFamily.Uuid or RelationalColumnFamily.Unknown => Pass(Traits.Equality),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Equality, SchemaInvestigationCodes.Caveats.GuidTextForm)
                    : Coded(new RelationalGuidTextCodec(type), Traits.Equality, SchemaInvestigationCodes.Caveats.GuidTextForm),
                RelationalColumnFamily.Binary => Refuse(SchemaInvestigationCodes.GuidBinaryUnsupported),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(DateTime))
        {
            return f switch
            {
                RelationalColumnFamily.Timestamp or RelationalColumnFamily.Unknown => Pass(Traits.Ordered),
                RelationalColumnFamily.TimestampTz => rules.TimestampTzRequiresUtc
                    ? Coded(new RelationalDateTimeUtcCodec(type), Traits.Ordered)
                    : Pass(Traits.Ordered),
                RelationalColumnFamily.Date => Pass(Traits.Ordered, SchemaInvestigationCodes.Caveats.DateDropsTime),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Ordered)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                RelationalColumnFamily.Integer => Refuse(SchemaInvestigationCodes.TemporalIntegerAmbiguous),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(DateTimeOffset))
        {
            return f switch
            {
                RelationalColumnFamily.TimestampTz => rules.TimestampTzRequiresUtc
                    ? Coded(new RelationalDateTimeOffsetUtcCodec(type), Traits.Ordered)
                    : Pass(Traits.Ordered),
                // Ruling Q3: a column without an offset (or without a declared type) gives no offset guarantee.
                RelationalColumnFamily.Timestamp or RelationalColumnFamily.Unknown =>
                    Refuse(SchemaInvestigationCodes.NaiveTimestampZoneRequired),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.None)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                RelationalColumnFamily.Integer => Refuse(SchemaInvestigationCodes.TemporalIntegerAmbiguous),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(DateOnly))
        {
            return f switch
            {
                RelationalColumnFamily.Date or RelationalColumnFamily.Timestamp =>
                    Coded(new RelationalDateOnlyCodec(type), Traits.Ordered),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Ordered)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(TimeOnly))
        {
            return f switch
            {
                RelationalColumnFamily.Time => Coded(new RelationalTimeOnlyCodec(type), Traits.Ordered),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Ordered)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(TimeSpan))
        {
            return f switch
            {
                RelationalColumnFamily.Time or RelationalColumnFamily.Interval or RelationalColumnFamily.Unknown =>
                    Pass(Traits.Ordered),
                RelationalColumnFamily.Integer => Refuse(SchemaInvestigationCodes.TimespanUnitAmbiguous),
                RelationalColumnFamily.Text => rules.DriverWritesTextScalars
                    ? Pass(Traits.Equality)
                    : Refuse(SchemaInvestigationCodes.TextScalarUnsupported),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        if (e == typeof(byte[]))
        {
            return f is RelationalColumnFamily.Binary or RelationalColumnFamily.Unknown
                ? Pass(Traits.Equality)
                : Refuse(SchemaInvestigationCodes.TypeIncompatible);
        }

        if (!IsScalarValue(e))
        {
            var queryable = IsCollection(e) && CollectionElementType(e) is { } element && IsQueryableElement(element);
            var objectChoice = new RelationalValueChoice(MappingValueShape.Object, null, false, false, false, false, queryable, null);
            return f switch
            {
                RelationalColumnFamily.Json => objectChoice,
                RelationalColumnFamily.Text => jsonTextQueryable
                    ? objectChoice
                    : Coded(new RelationalJsonTextCodec(type), Traits.None),
                RelationalColumnFamily.Unknown => Coded(new RelationalJsonTextCodec(type), Traits.None),
                _ => Refuse(SchemaInvestigationCodes.TypeIncompatible)
            };
        }

        return Refuse(SchemaInvestigationCodes.TypeIncompatible);
    }

    /// <summary>The key property: the descriptor's identity (<c>[Identifier]</c>, else <c>Id</c>); null for a type that is not an Entity.</summary>
    internal static PropertyInfo? KeyPropertyOf(Type entityType) =>
        EntityDescriptor.TryFor(entityType, out var descriptor) ? descriptor.Identity.Property : null;

    /// <summary>R8: the descriptor's stored members other than the key, in declaration order.</summary>
    internal static IEnumerable<PropertyInfo> PersistedProperties(Type entityType, PropertyInfo key) =>
        EntityDescriptor.For(entityType).Members
            .Where(member => (member.Flags & EntityMemberFlags.Ignored) == 0 &&
                             !string.Equals(member.Name, key.Name, StringComparison.Ordinal))
            .Select(static member => member.Property)
            .OrderBy(static property => DeclarationOrder.Of(property));

    private static bool TryExplicitColumnName(Type entityType, PropertyInfo property, out string declared)
    {
        if (EntityDescriptor.TryFor(entityType, out var descriptor) && descriptor.Member(property.Name) is { } member)
        {
            if (member.ExplicitColumnName is { } name)
            {
                declared = name;
                return true;
            }
            declared = null!;
            return false;
        }
        return ProjectionResolver.TryExplicitColumnName(property, out declared!);
    }

    // The member a property of an Entity names; null for a property of a type that is not an Entity.
    private static EntityMember? MemberOf(PropertyInfo property) =>
        property.ReflectedType is { } owner && EntityDescriptor.TryFor(owner, out var descriptor)
            ? descriptor.Member(property.Name)
            : null;

    // Copied verbatim from MappingPlanCompiler.IsScalar, which is private (03a R11).
    internal static bool IsScalarValue(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective.IsPrimitive || effective.IsEnum || effective == typeof(string) || effective == typeof(decimal) ||
               effective == typeof(Guid) || effective == typeof(DateTime) || effective == typeof(DateTimeOffset) ||
               effective == typeof(DateOnly) || effective == typeof(TimeOnly) || effective == typeof(TimeSpan) ||
               effective == typeof(byte[]);
    }

    // Copied verbatim from MappingPlanCompiler.IsCollection, which is private (03a R11).
    internal static bool IsCollection(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective != typeof(string) && effective != typeof(byte[]) &&
               typeof(System.Collections.IEnumerable).IsAssignableFrom(effective);
    }

    private static Type? CollectionElementType(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        if (effective.IsArray) return effective.GetElementType();
        if (effective.IsGenericType && effective.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            return effective.GetGenericArguments()[0];
        return effective.GetInterfaces()
            .FirstOrDefault(static candidate => candidate.IsGenericType &&
                                                candidate.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            ?.GetGenericArguments()[0];
    }

    // Collection operators are pushed down only for string, number, bool and Guid elements (risk R5).
    private static bool IsQueryableElement(Type element)
    {
        var effective = Nullable.GetUnderlyingType(element) ?? element;
        return effective == typeof(string) || effective == typeof(bool) || effective == typeof(Guid) ||
               IsIntegral(effective) || effective == typeof(float) || effective == typeof(double) ||
               effective == typeof(decimal);
    }

    internal static bool IsIntegral(Type type) =>
        type == typeof(sbyte) || type == typeof(byte) || type == typeof(short) || type == typeof(ushort) ||
        type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong);

    private static bool IsUnsupportedScalar(Type type) =>
        type == typeof(char) || type == typeof(Half) || type == typeof(System.Numerics.BigInteger) || type == typeof(Uri) ||
        type == typeof(nint) || type == typeof(nuint);

    private static RelationalValueChoice Pass(Traits traits, string? caveat = null) =>
        Coded(null, traits, caveat);

    private static RelationalValueChoice Coded(IDataMappingCodec? codec, Traits traits, string? caveat = null) =>
        new(MappingValueShape.Scalar, codec, traits.Equatable, traits.Rangeable, traits.Orderable, traits.Aggregable,
            CollectionQueryable: false, caveat);

    private static RelationalValueChoice Refuse(string code) =>
        new(MappingValueShape.Scalar, null, false, false, false, false, false, null) { Refusal = code };

    /// <summary>The trait sets of the codec table: Eq Rg Or Ag; Eq Rg Or (Min/Max only); Eq; none.</summary>
    private readonly record struct Traits(bool Equatable, bool Rangeable, bool Orderable, bool Aggregable)
    {
        public static Traits All { get; } = new(true, true, true, true);
        public static Traits Ordered { get; } = new(true, true, true, false);
        public static Traits Equality { get; } = new(true, false, false, false);
        public static Traits None { get; } = new(false, false, false, false);
    }

    /// <summary>One bind or investigation: collects every finding, then compiles or refuses.</summary>
    private sealed class Resolver(RelationalColumnsRequest request)
    {
        private readonly List<SchemaInvestigationFinding> _findings = [];
        private readonly Dictionary<string, SchemaPropertyBinding> _properties = new(StringComparer.Ordinal);
        private readonly List<string> _propertyOrder = [];
        private readonly Dictionary<string, string> _claims = new(StringComparer.Ordinal);
        private readonly Dictionary<string, RelationalColumnTraits> _traits = new(StringComparer.Ordinal);
        private readonly List<MappingBindingDescriptor> _bindings = [];
        private string E => request.EntityType.Name;
        private string EF => request.EntityType.FullName ?? request.EntityType.Name;
        private string T => request.Container;

        public RelationalColumnsResolution Run()
        {
            var catalog = request.Catalog;
            if (catalog is null)
            {
                Refuse(SchemaInvestigationCodes.TableAbsent, TableSubject,
                    $"{E} binds native columns (Columns layout) but table {T} does not exist on source '{request.Source}'. " +
                    "Koan never creates a table for the Columns layout.",
                    "Create the table, correct [Storage(Name = ...)], or route the entity to a Document source.");
                return Finish(null, null, [], null);
            }

            var columns = catalog.Columns.Keys.ToArray();
            EntityRefusals();

            var key = KeyPropertyOf(request.EntityType);
            if (key is null)
                Refuse(SchemaInvestigationCodes.KeyUnresolved, EntitySubject, $"{E} has no key property.", NoKeyCorrection);

            var pk = catalog.Identity;
            if (pk.Count == 0)
                Refuse(SchemaInvestigationCodes.NoPrimaryKey, TableSubject,
                    $"Table {T} has no primary key; Get, Save and Remove need a unique identity.",
                    "Add a primary key, or declare an explicit map.");
            else if (pk.Count > 1)
                Refuse(SchemaInvestigationCodes.CompositeKey, TableSubject,
                    $"Table {T} has a composite primary key [{string.Join(", ", pk)}]; the Columns layout binds one key column.",
                    "Declare an explicit map with CompositeKey(...).");

            MappingBindingDescriptor? keyBinding = null;
            var keyGenerated = false;
            var keyColumn = key is null ? null : ResolveKeyColumn(key, columns, pk);
            if (key is not null && keyColumn is not null)
                keyBinding = BindKey(key, keyColumn, State(catalog, keyColumn), out keyGenerated);

            var persisted = key is null ? [] : PersistedProperties(request.EntityType, key).ToArray();

            // R18 (T3b, 03a section 9): the row converter's claimed properties leave R9 and are reported Converted.
            var declaredConverter = key is null ? null : ReadConverter(persisted);
            if (declaredConverter is not null)
            {
                foreach (var claimed in persisted.Where(candidate => declaredConverter.Claimed.Contains(candidate.Name)))
                    AddProperty(claimed, SchemaBindingState.Converted, null, RelationalColumnNames.RuleConverter);
                persisted = persisted.Where(candidate => !declaredConverter.Claimed.Contains(candidate.Name)).ToArray();
            }
            BindProperties(persisted, catalog, columns);
            var converter = declaredConverter is null ? null : BindConverterColumns(declaredConverter, catalog, columns);
            var converterReads = converter?.ReadColumns ?? [];
            var converterWrites = converter?.WriteColumns ?? [];

            // R14: both converter lists are claimed; RequiredUnmapped still fences a NOT NULL column the converter only reads.
            var unmapped = columns.Where(column => !_claims.ContainsKey(column) &&
                                                   !converterReads.Contains(column, StringComparer.Ordinal) &&
                                                   !converterWrites.Contains(column, StringComparer.Ordinal)).ToArray();
            var requiredUnmapped = new List<string>();
            foreach (var readOnly in converterReads.Where(candidate => !converterWrites.Contains(candidate, StringComparer.Ordinal)))
            {
                var readState = State(catalog, readOnly);
                if (!readState.Nullable && !readState.IsGenerated && !readState.IsProjected && readState.HasDefault == false)
                    requiredUnmapped.Add(readOnly);
            }
            foreach (var column in unmapped)
            {
                var state = State(catalog, column);
                var required = !state.Nullable && !state.IsGenerated && !state.IsProjected;
                if (required && state.HasDefault == false) requiredUnmapped.Add(column);
                if (required && state.HasDefault is null)
                    Strictly(SchemaInvestigationCodes.ColumnDefaultUnknown, column,
                        $"Column {column} of {T} is NOT NULL and unmapped, and {request.Provider} cannot say whether it " +
                        "has a default; Koan does not fence inserts on it.",
                        $"Map {column}, or confirm it has a DEFAULT in the database.");
                var line = RelationalColumnNames.SuggestPropertyLine(column, state);
                var message = required && state.HasDefault == false
                    ? request.ReadOnly
                        ? $"Column {column} of {T} is NOT NULL with no default and is bound to no property of {E}; " +
                          "updates preserve it."
                        : $"Column {column} of {T} is NOT NULL with no default and is bound to no property of {E}; " +
                          "updates preserve it and inserts are refused."
                    : $"Column {column} of {T} is bound to no property of {E}; updates preserve it.";
                Strictly(SchemaInvestigationCodes.ColumnUnmapped, column,
                    message,
                    $"To bind it, add: {line}",
                    severity: SchemaFindingSeverity.Info);
            }

            // R15a: a converter write column is writable too (T3b).
            var hasWritable = converterWrites.Count != 0 || _bindings.Any(static binding =>
                binding.Role != MappingRole.Key && binding.Direction != MappingDirection.ReadOnly);
            if (!hasWritable)
                Info(SchemaInvestigationCodes.NoWritableColumn, EntitySubject,
                    $"{E} has no writable column in {T}; Save, Insert and ReplaceIf are refused.",
                    $"Declare [Storage(ReadOnly = true)] on {E}, or map a writable column.");

            MappingPlan? plan = null;
            if (!HasRefusal && keyBinding is not null && key is not null)
                plan = Compile(key, keyBinding);

            var fingerprint = Fingerprint(catalog);
            RelationalColumnsBinding? binding = null;
            if (plan is not null && !HasRefusal)
            {
                binding = new RelationalColumnsBinding
                {
                    Container = T,
                    PrimaryKey = pk.ToArray(),
                    KeyGenerated = keyGenerated,
                    KeyIntegral = IsIntegral(Nullable.GetUnderlyingType(request.KeyType) ?? request.KeyType),
                    Traits = new Dictionary<string, RelationalColumnTraits>(_traits, StringComparer.Ordinal),
                    UnmappedColumns = unmapped,
                    RequiredUnmapped = requiredUnmapped.ToArray(),
                    HasWritableColumn = hasWritable,
                    Findings = _findings.ToArray(),
                    Fingerprint = fingerprint,
                    Entity = E,
                    Source = request.Source,
                    Provider = request.Provider,
                    KeyProperty = key!.Name,
                    KeyColumn = keyColumn!,
                    ClaimedProperties = converter?.ClaimedProperties ?? new HashSet<string>(StringComparer.Ordinal),
                    Converter = converter
                };
            }

            var physical = columns.Select(column =>
            {
                var state = State(catalog, column);
                if (!_claims.TryGetValue(column, out var boundTo) && converter is not null &&
                    (converterReads.Contains(column, StringComparer.Ordinal) ||
                     converterWrites.Contains(column, StringComparer.Ordinal)))
                    boundTo = converter.ConverterType.Name;
                return new SchemaPhysicalColumn
                {
                    Name = column,
                    NativeType = state.NativeType,
                    Family = state.Family.ToString(),
                    Nullable = catalog.Columns[column] is null ? null : state.Nullable,
                    HasDefault = state.HasDefault,
                    IsGenerated = state.IsGenerated,
                    IsComputed = state.IsProjected,
                    IsKey = pk.Contains(column, StringComparer.Ordinal),
                    BoundTo = boundTo,
                    SuggestedProperty = boundTo is null ? RelationalColumnNames.SuggestPropertyLine(column, state) : null
                };
            }).ToArray();

            var suggestion = request.ReportMode
                ? RelationalColumnNames.SuggestEntitySource(E, request.Address.Name, catalog, pk)
                : null;
            return Finish(plan, binding, physical, suggestion);
        }

        private bool HasRefusal => _findings.Any(static finding => finding.Severity == SchemaFindingSeverity.Refusal);

        private RelationalColumnsResolution Finish(
            MappingPlan? plan,
            RelationalColumnsBinding? binding,
            IReadOnlyList<SchemaPhysicalColumn> columns,
            string? suggestion)
        {
            var refusals = _findings.Where(static finding => finding.Severity == SchemaFindingSeverity.Refusal).ToArray();
            if (refusals.Length != 0 && !request.ReportMode)
                throw new SchemaMismatchException(
                    EF,
                    request.Table,
                    request.Matching,
                    refusals.Select(static finding => new RelationalSchemaFinding(
                        finding.Subject,
                        RelationalSchemaFindingKind.Drift,
                        FullText(finding),
                        Corrective: true) { Code = finding.Code }).ToArray(),
                    ddlAllowed: false);

            var failed = refusals.Length != 0;
            return new RelationalColumnsResolution(
                failed ? null : plan,
                failed ? null : binding,
                _propertyOrder.Select(name => _properties[name]).ToArray(),
                columns,
                _findings.ToArray(),
                suggestion);
        }

        private void EntityRefusals()
        {
            var managed = ManagedFieldRegistry.ForType(request.EntityType).Select(static field => field.StorageName)
                .Concat(request.Scope.Fields.Select(static field => field.StorageName))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            if (managed.Length != 0)
                Refuse(SchemaInvestigationCodes.ManagedFieldsUnsupported, EntitySubject,
                    $"{E} carries framework-managed fields [{string.Join(", ", managed)}] but the Columns layout binds " +
                    $"native columns only, and {T} has no column Koan may own for them.",
                    $"Route {E} to a Document source, or remove the trait.");

            if (EntityDescriptor.TryFor(request.EntityType, out var root) &&
                (root.IsVariant || EntityTypeCatalog.HasVariants(root.RootType)))
                Refuse(SchemaInvestigationCodes.PolymorphismUnsupported, EntitySubject,
                    $"{E} is part of a polymorphic Entity family; the variant discriminator lives in Koan's document and {T} has none.",
                    "Use a Document source for the family.");

            if (EntityDescriptor.TryFor(request.EntityType, out var described) && described.DeclaresExpiry)
                Refuse(SchemaInvestigationCodes.TtlUnsupported, EntitySubject,
                    $"{E} declares expiry ([Ttl]/[ExpiresAfter]); Koan never deletes rows from a table it does not own.",
                    "Remove the expiry or use a Document source.");
        }

        // R5: declared, then the property name through T1-T3, then the entity-qualified fold, then the primary key.
        private string? ResolveKeyColumn(PropertyInfo key, IReadOnlyList<string> columns, IReadOnlyList<string> pk)
        {
            var pkText = string.Join(", ", pk);
            string? column = null;
            if (TryExplicitColumnName(request.EntityType, key, out var declared))
            {
                column = Declared(declared, columns);
                if (column is null)
                {
                    Refuse(SchemaInvestigationCodes.KeyUnresolved, key.Name,
                        $"{E}.{key.Name} declares column '{declared}', which {T} does not have.",
                        $"Correct [Column(...)] on {key.Name}; the primary key is [{pkText}].");
                    return null;
                }
                AddProperty(key, SchemaBindingState.Bound, column, RelationalColumnNames.RuleDeclared);
            }
            else
            {
                var (tier, matches) = RelationalColumnNames.Match(key.Name, columns);
                if (matches.Count > 1)
                {
                    Ambiguous(key, matches);
                    return null;
                }
                if (matches.Count == 1)
                {
                    column = matches[0];
                    AddProperty(key, SchemaBindingState.Bound, column, RelationalColumnNames.RuleOf(tier));
                }
                else
                {
                    var (_, qualified) = RelationalColumnNames.Match(request.EntityType.Name + key.Name, columns, foldOnly: true);
                    if (qualified.Count > 1)
                    {
                        Ambiguous(key, qualified);
                        return null;
                    }
                    if (qualified.Count == 1)
                    {
                        column = qualified[0];
                        AddProperty(key, SchemaBindingState.Bound, column, RelationalColumnNames.RuleFold);
                    }
                    else if (pk.Count == 1)
                    {
                        column = pk[0];
                        AddProperty(key, SchemaBindingState.Bound, column, RelationalColumnNames.RulePrimaryKey);
                    }
                }
            }

            if (column is null) return null;
            if (pk.Count > 0 && !pk.Contains(column, StringComparer.Ordinal))
            {
                Refuse(SchemaInvestigationCodes.KeyNotPrimary, key.Name,
                    $"{E}.{key.Name} resolves to column {column}, but the primary key of {T} is [{pkText}].",
                    pk.Count == 1
                        ? $"Declare [Column(\"{pk[0]}\")] on {key.Name}."
                        : "Declare an explicit map with CompositeKey(...).");
                return null;
            }
            if (pk.Count != 1) return null;
            _claims[column] = key.Name;
            return column;
        }

        // R5 (type), R6 (generation, trap 5).
        private MappingBindingDescriptor? BindKey(
            PropertyInfo key,
            string column,
            RelationalColumnState state,
            out bool generated)
        {
            generated = state.IsGenerated;
            var choice = Choose(key, state, request.Rules, request.JsonTextQueryable, isKey: true);
            if (choice is { IsRefused: true, Stored: not null })
            {
                // A declared encoding on the key that cannot apply names its own declaration (B25-B29).
                RefuseValue(key, column, state, choice.Refusal!, choice.Stored);
                return null;
            }
            if (choice.IsRefused || choice.Shape != MappingValueShape.Scalar)
            {
                Refuse(SchemaInvestigationCodes.KeyTypeMismatch, key.Name,
                    $"{E}.{key.Name} is {RelationalColumnNames.FriendlyName(key.PropertyType)} but key column {column} is {N(state)}.",
                    $"Use Entity<{RelationalColumnNames.SuggestClrType(state.Family, state.NativeType)}> or a matching key column.");
                return null;
            }

            var keyType = Nullable.GetUnderlyingType(request.KeyType) ?? request.KeyType;
            if (generated && !IsIntegral(keyType))
            {
                Refuse(SchemaInvestigationCodes.GeneratedKeyType, key.Name,
                    $"Key column {column} is store-generated, so {E}.{key.Name} must be an integer type " +
                    $"(it is {RelationalColumnNames.FriendlyName(key.PropertyType)}).",
                    "Use Entity<long> or Entity<int>.");
                return null;
            }

            var keyPath = MappingPath.Of(key.Name);
            var binding = new MappingBindingDescriptor(
                $"{KeyBindingPrefix}{keyPath}{BindingArrow}{column}",
                keyPath,
                MappingRole.Key,
                key.PropertyType,
                new PhysicalPath(column),
                MappingValueShape.Scalar,
                MappingDirection.ReadWrite,
                generated ? MappingGeneration.Provider : MappingGeneration.Application,
                MappingAuthority.Canonical,
                choice.Codec);
            _bindings.Add(binding);
            _traits[binding.Id] = TraitsOf(column, state, choice);
            Describe(key, state, choice);
            return binding;
        }

        private void BindProperties(PropertyInfo[] persisted, RelationalTableShape catalog, IReadOnlyList<string> columns)
        {
            var resolved = new Dictionary<string, (string Column, string Rule, string? Prior)>(StringComparer.Ordinal);
            var writable = persisted.Where(static property => property.SetMethod is not null).ToArray();
            foreach (var property in persisted.Where(static property => property.SetMethod is null))
                AddProperty(property, SchemaBindingState.NotPersisted, null, null);

            // Pass 1, R9a: a declared column binds first and is the only path that can claim a claimed column.
            foreach (var property in writable)
            {
                if (!TryExplicitColumnName(request.EntityType, property, out var declared)) continue;
                var column = Declared(declared, columns);
                if (column is null)
                {
                    Refuse(SchemaInvestigationCodes.DeclaredColumnAbsent, property.Name,
                        $"{E}.{property.Name} declares column '{declared}', which {T} does not have.",
                        $"Correct [Column(...)], or mark {property.Name} [NotMapped].");
                    AddProperty(property, SchemaBindingState.Unbound, null, RelationalColumnNames.RuleDeclared);
                    continue;
                }
                if (!Claim(property, column)) continue;
                resolved[property.Name] = (column, RelationalColumnNames.RuleDeclared, null);
            }

            // Pass 2, R9b: the canonical name through T1-T3 over unclaimed columns. The canonical name always beats a prior name.
            foreach (var property in writable)
            {
                if (_properties.ContainsKey(property.Name) || resolved.ContainsKey(property.Name)) continue;
                var (tier, matches) = RelationalColumnNames.Match(property.Name, Unclaimed(columns));
                if (matches.Count > 1)
                {
                    Ambiguous(property, matches);
                    continue;
                }
                if (matches.Count == 1 && Claim(property, matches[0]))
                    resolved[property.Name] = (matches[0], RelationalColumnNames.RuleOf(tier), null);
            }

            // Pass 3, R9c: prior names from [RenamedFrom].
            foreach (var property in writable)
            {
                if (_properties.ContainsKey(property.Name) || resolved.ContainsKey(property.Name)) continue;
                foreach (var prior in PriorNames(property))
                {
                    var (_, matches) = RelationalColumnNames.Match(prior, Unclaimed(columns));
                    if (matches.Count > 1)
                    {
                        Ambiguous(property, matches);
                        break;
                    }
                    if (matches.Count != 1 || !Claim(property, matches[0])) continue;
                    resolved[property.Name] = (matches[0], RelationalColumnNames.RuleRenamedFrom, prior);
                    Info(SchemaInvestigationCodes.RenamedFrom, property.Name,
                        $"{E}.{property.Name} binds column {matches[0]} through its prior name '{prior}' ([RenamedFrom]).",
                        $"Rename the column, or declare [Column(\"{matches[0]}\")] on {property.Name}, to bind it by name.");
                    break;
                }
            }

            // Pass 4, R9d: unresolved.
            foreach (var property in writable)
            {
                if (_properties.ContainsKey(property.Name) || resolved.ContainsKey(property.Name)) continue;
                var priors = PriorNames(property);
                var nearest = RelationalColumnNames.Nearest(property.Name, Unclaimed(columns), RelationalColumnNames.NearestCount);
                Refuse(SchemaInvestigationCodes.UnresolvedProperty, property.Name,
                    $"{E}.{property.Name} has no column in {T} (tried {property.Name}, case-insensitive, fold " +
                    $"'{RelationalColumnNames.Fold(property.Name)}'" +
                    (priors.Count == 0 ? string.Empty : $", prior names {string.Join(", ", priors)}") + ").",
                    "Declare [Column(\"<column>\")]" +
                    (nearest.Count == 0 ? string.Empty : $" - nearest: {string.Join(", ", nearest)}") +
                    $", or mark {property.Name} [NotMapped].");
                AddProperty(property, SchemaBindingState.Unbound, null, null);
            }

            // R11-R13, R15: one value choice and one descriptor per bound property, in declaration order.
            foreach (var property in writable)
            {
                if (!resolved.TryGetValue(property.Name, out var bound)) continue;
                var state = State(catalog, bound.Column);
                var choice = Choose(property, state, request.Rules, request.JsonTextQueryable);
                if (choice.IsRefused)
                {
                    RefuseValue(property, bound.Column, state, choice.Refusal!, choice.Stored);
                    AddProperty(property, SchemaBindingState.Unbound, bound.Column, bound.Rule, state, choice);
                    continue;
                }

                var computed = state.IsGenerated || state.IsProjected;
                if (computed)
                    Info(SchemaInvestigationCodes.ColumnStoreComputed, bound.Column,
                        $"Column {bound.Column} of {T} is computed or generated by the store; {E}.{property.Name} is read and never written.",
                        null);

                var direction = computed ? MappingDirection.ReadOnly : MappingDirection.ReadWrite;
                var generation = computed ? MappingGeneration.Provider : MappingGeneration.Application;
                var path = MappingPath.Of(property.Name);
                var descriptor = choice.Shape == MappingValueShape.Object
                    ? new MappingBindingDescriptor($"{ObjectBindingPrefix}{property.Name}{BindingArrow}{bound.Column}", path,
                        MappingRole.Property, property.PropertyType, new PhysicalPath(bound.Column), MappingValueShape.Object,
                        direction, generation, MappingAuthority.Canonical, codec: null)
                    : new MappingBindingDescriptor($"{ColumnBindingPrefix}{property.Name}{BindingArrow}{bound.Column}", path,
                        MappingRole.Property, property.PropertyType, new PhysicalPath(bound.Column), choice.Shape,
                        direction, generation, MappingAuthority.Canonical, choice.Codec);
                _bindings.Add(descriptor);
                _traits[descriptor.Id] = TraitsOf(bound.Column, state, choice);

                if (!IsScalarValue(property.PropertyType))
                {
                    Info(SchemaInvestigationCodes.JsonMemberKoanEncoding, property.Name,
                        $"{E}.{property.Name} is written into column {bound.Column} in Koan's JSON encoding; its nested " +
                        "members are never filtered in the store.",
                        null);
                    if (IsCollection(property.PropertyType) && !choice.CollectionQueryable)
                        Info(SchemaInvestigationCodes.JsonCollectionElementUnsupported, property.Name,
                            $"{E}.{property.Name} is a collection {request.Provider} cannot query in column {bound.Column}; " +
                            "collection filters on it are refused.",
                            "Filter in memory after Query().");
                }

                var valueType = property.PropertyType;
                if (valueType.IsValueType && Nullable.GetUnderlyingType(valueType) is null && state.Nullable)
                    Strictly(SchemaInvestigationCodes.NullableMismatch, property.Name,
                        $"{E}.{property.Name} is non-nullable {RelationalColumnNames.FriendlyName(valueType)} but column " +
                        $"{bound.Column} accepts NULL; a NULL row would fail to hydrate.",
                        $"Make {property.Name} nullable.");

                AddProperty(
                    property,
                    bound.Prior is not null ? SchemaBindingState.BoundByAlias
                        : computed ? SchemaBindingState.ReadOnly
                        : SchemaBindingState.Bound,
                    bound.Column,
                    bound.Rule,
                    state,
                    choice);
            }
        }

        // R18 steps 1-3 (03a section 9): the declaration folded on EntityDescriptor (R51), its type, and the claimed properties (B30, B31).
        private ConverterDeclaration? ReadConverter(IReadOnlyList<PropertyInfo> persisted)
        {
            var attribute = EntityDescriptor.For(request.EntityType).Policy.RowConverter;
            if (attribute is null) return null;
            var type = attribute.ConverterType;
            var name = type.Name;

            object? instance;
            try
            {
                instance = attribute.CreateConverter();
            }
            catch (TargetInvocationException)
            {
                instance = null;
            }
            if (instance is not null && request.AcceptsConverter?.Invoke(instance) != true) instance = null;
            if (instance is null)
            {
                Refuse(SchemaInvestigationCodes.ConverterTypeInvalid, EntitySubject,
                    $"{E}: row converter {name} must derive from EntityRowConverter<{E}> and implement IRowConverterColumns.",
                    null);
                return null;
            }

            // Ruling Q5: the static lists are read once, here, and never again.
            var read = (attribute.ReadColumns ?? []).ToArray();
            var write = (attribute.WriteColumns ?? []).ToArray();
            var persistedNames = persisted.Select(static property => property.Name).ToHashSet(StringComparer.Ordinal);
            var claimed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var claimedName in attribute.ClaimedProperties ?? [])
            {
                if (persistedNames.Contains(claimedName))
                {
                    claimed.Add(claimedName);
                    continue;
                }
                Refuse(SchemaInvestigationCodes.ConverterPropertyUnknown, claimedName,
                    $"{E}: row converter {name} claims '{claimedName}', which is not a persisted property of {E}.", null);
            }
            return new ConverterDeclaration(type, instance, read, write, claimed);
        }

        // R18 step 4 (03a section 9): each declared column in catalog spelling (B32, B33, B34).
        private RelationalRowConverterBinding? BindConverterColumns(
            ConverterDeclaration declaration,
            RelationalTableShape catalog,
            IReadOnlyList<string> columns)
        {
            var name = declaration.Type.Name;
            var reads = new List<string>(declaration.Read.Count);
            var writes = new List<string>(declaration.Write.Count);
            var failed = false;
            foreach (var (declared, isWrite) in declaration.Read.Select(static entry => (entry, false))
                         .Concat(declaration.Write.Select(static entry => (entry, true))))
            {
                var column = Declared(declared, columns);
                if (column is null)
                {
                    Refuse(SchemaInvestigationCodes.ConverterColumnAbsent, declared,
                        $"{E}: row converter {name} declares column '{declared}', which {T} does not have.", null);
                    failed = true;
                    continue;
                }
                if (_claims.TryGetValue(column, out var holder))
                {
                    Refuse(SchemaInvestigationCodes.ConverterColumnClaimed, column,
                        $"{E}: column {column} is declared by row converter {name} and also bound to {E}.{holder}.",
                        $"Mark {holder} [NotMapped] or drop the column from the converter.");
                    failed = true;
                    continue;
                }
                var target = isWrite ? writes : reads;
                if (target.Contains(column, StringComparer.Ordinal)) continue;
                if (isWrite)
                {
                    var state = State(catalog, column);
                    if (state.IsGenerated || state.IsProjected)
                    {
                        Refuse(SchemaInvestigationCodes.ConverterColumnComputed, column,
                            $"{E}: row converter {name} writes column {column}, which {T} computes or generates.",
                            "Remove it from WriteColumns.");
                        failed = true;
                        continue;
                    }
                }
                target.Add(column);
            }
            return failed
                ? null
                : new RelationalRowConverterBinding(declaration.Type, declaration.Instance, reads.ToArray(), writes.ToArray(),
                    declaration.Claimed);
        }

        private sealed record ConverterDeclaration(
            Type Type,
            object Instance,
            IReadOnlyList<string> Read,
            IReadOnlyList<string> Write,
            IReadOnlySet<string> Claimed);

        private void RefuseValue(
            PropertyInfo property,
            string column,
            RelationalColumnState state,
            string code,
            RelationalStoredRefusal? stored = null)
        {
            var p = property.Name;
            var clr = RelationalColumnNames.FriendlyName(property.PropertyType);
            var n = N(state);
            var (detail, correction) = code switch
            {
                SchemaInvestigationCodes.ClassifiedRequiresText =>
                    ($"{E}.{p} is [Classified]; its ciphertext needs a text column, but {column} is {n}.", (string?)null),
                SchemaInvestigationCodes.EnumStorageUnknown =>
                    ($"{E}.{p} is an enum and {request.Provider} cannot describe column {column}, so Koan cannot tell " +
                     "whether it stores names or numbers.", "Declare an explicit map with an enum codec."),
                SchemaInvestigationCodes.GuidBinaryUnsupported =>
                    ($"{E}.{p} is a Guid stored as {n}; binary Guid byte order is writer-specific.",
                        "Store it as text or a native uuid, or use an explicit map with a codec."),
                SchemaInvestigationCodes.TextScalarUnsupported =>
                    ($"{E}.{p} is {clr} stored as text in column {column}; this store's driver gives no canonical text form for it.",
                        "Use a native column type, or an explicit map with a codec."),
                SchemaInvestigationCodes.TemporalIntegerAmbiguous =>
                    ($"{E}.{p} is {clr} stored as an integer in column {column}; the unit cannot be known.",
                        $"Declare an explicit map with a codec, or declare [Stored(Epoch = ...)] on {p}."),
                // An epoch does not apply to a TimeSpan, so its T3b correction names the custom codec instead.
                SchemaInvestigationCodes.TimespanUnitAmbiguous =>
                    ($"{E}.{p} is {clr} stored as an integer in column {column}; the unit cannot be known.",
                        $"Declare an explicit map with a codec, or declare [Stored(Codec = typeof(...))] on {p}."),
                SchemaInvestigationCodes.NaiveTimestampZoneRequired =>
                    ($"{E}.{p} is DateTimeOffset but column {column} is {n}, which stores no offset; Koan does not assume a zone.",
                        $"Map {p} as DateTime, store the column with a time zone, or declare " +
                        $"[Stored(Zone = \"<TimeZoneInfo id>\")] on {p}."),
                SchemaInvestigationCodes.StoredDeclarationInvalid =>
                    ($"{E}.{p}: [Stored({stored?.Members})] combines encodings that exclude each other, or names one " +
                     $"that does not apply to {clr}.",
                        $"Keep one of {stored?.Members}."),
                SchemaInvestigationCodes.StoredEncodingFamily =>
                    ($"{E}.{p}: [Stored({stored?.Encoding})] does not apply to column {column}, which is {n}.",
                        $"Use an encoding for {state.Family} columns, or a custom Codec."),
                SchemaInvestigationCodes.StoredFallbackInvalid =>
                    ($"{E}.{p}: Fallback '{stored?.Fallback}' is not one of the declared tokens ({stored?.Tokens}).",
                        "Use one of them."),
                SchemaInvestigationCodes.StoredZoneUnknown =>
                    ($"{E}.{p}: zone '{stored?.Zone}' is not a time zone this host knows.",
                        "Use an IANA or Windows TimeZoneInfo id."),
                SchemaInvestigationCodes.CodecTypeInvalid =>
                    ($"{E}.{p}: codec {stored?.CodecType} must implement IDataMappingCodec with LogicalType {clr}, " +
                     "CanEncode and CanDecode, and a public parameterless constructor.", null),
                _ =>
                    ($"{E}.{p} is {clr} but column {column} is {n}; Koan cannot read and write that pair faithfully.",
                        "Change the property type, or declare an explicit map with a codec.")
            };
            Refuse(code, p, detail, correction);
        }

        // R16; then the post-compile R2 refusals.
        private MappingPlan? Compile(PropertyInfo key, MappingBindingDescriptor keyBinding)
        {
            MappingPlan plan;
            try
            {
                plan = MappingPlanCompiler.Compile(new MappingDescriptor(
                    request.Source,
                    request.EntityType,
                    request.Address,
                    new MappingIdentityDescriptor(MappingPath.Of(key.Name), key.PropertyType, [keyBinding]),
                    [keyBinding, .. _bindings.Where(binding => !ReferenceEquals(binding, keyBinding))]));
            }
            catch (MappingCompilationException error)
            {
                Refuse(SchemaInvestigationCodes.TypeIncompatible, EntitySubject,
                    $"{E}: the Columns binding of {T} does not compile ({error.Correction})",
                    "Change the property type, or declare an explicit map with a codec.");
                return null;
            }

            if (plan.Lexical is not null)
                Refuse(SchemaInvestigationCodes.LexicalUnsupported, EntitySubject,
                    $"{E} declares [Searchable]; lexical indexes require DDL on {T}, which the Columns layout never issues.",
                    "Remove [Searchable] or use a Document source.");
            foreach (var index in plan.Indexes.Where(static index => index.Required && !index.Primary))
                Refuse(SchemaInvestigationCodes.RequiredIndexUnsupported, EntitySubject,
                    $"{E} declares required index '{index.Name}'; Koan does not build indexes on a table it does not own.",
                    "Build it in the database and drop Required.");
            return plan;
        }

        private static string Fingerprint(RelationalTableShape catalog)
        {
            var text = new StringBuilder();
            foreach (var (name, described) in catalog.Columns)
            {
                var state = described ?? new RelationalColumnState(name, Nullable: true);
                text.Append(name).Append('|').Append(state.Family).Append('|')
                    .Append(state.Nullable ? '1' : '0').Append('|')
                    .Append(state.HasDefault switch { true => '1', false => '0', null => '?' }).Append('|')
                    .Append(state.IsGenerated ? '1' : '0').Append('|')
                    .Append(state.IsProjected ? '1' : '0').Append(';');
            }
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()))).ToLowerInvariant();
        }

        private IReadOnlyList<string> PriorNames(PropertyInfo property) =>
            EntityDescriptor.TryFor(request.EntityType, out var shape) ? shape.GetPriorNames(property.Name) : [];

        private IReadOnlyList<string> Unclaimed(IReadOnlyList<string> columns) =>
            columns.Where(column => !_claims.ContainsKey(column)).ToArray();

        private static string? Declared(string declared, IReadOnlyList<string> columns)
        {
            var exact = columns.FirstOrDefault(column => string.Equals(column, declared, StringComparison.Ordinal));
            if (exact is not null) return exact;
            var cased = columns.Where(column => string.Equals(column, declared, StringComparison.OrdinalIgnoreCase)).ToArray();
            return cased.Length == 1 ? cased[0] : null;
        }

        private bool Claim(PropertyInfo property, string column)
        {
            if (_claims.TryGetValue(column, out var holder))
            {
                Refuse(SchemaInvestigationCodes.DuplicateColumn, column,
                    $"Column {column} of {T} is claimed by both {E}.{holder} and {E}.{property.Name}.",
                    "Give one of them a [Column(...)] or [NotMapped].");
                AddProperty(property, SchemaBindingState.Unbound, column, null);
                return false;
            }
            _claims[column] = property.Name;
            return true;
        }

        private void Ambiguous(PropertyInfo property, IReadOnlyList<string> matches)
        {
            Refuse(SchemaInvestigationCodes.AmbiguousColumn, property.Name,
                $"{E}.{property.Name} matches more than one column of {T} ({string.Join(", ", matches)}).",
                $"Declare [Column(\"<one of them>\")] on {property.Name}.");
            AddProperty(property, SchemaBindingState.Ambiguous, null, null);
        }

        private void AddProperty(
            PropertyInfo property,
            SchemaBindingState state,
            string? column,
            string? rule,
            RelationalColumnState? described = null,
            RelationalValueChoice? choice = null)
        {
            if (!_properties.ContainsKey(property.Name)) _propertyOrder.Add(property.Name);
            _properties[property.Name] = new SchemaPropertyBinding
            {
                Property = property.Name,
                ClrType = RelationalColumnNames.FriendlyName(property.PropertyType),
                State = state,
                Column = column,
                Rule = rule,
                NativeType = described?.NativeType,
                Family = described?.Family.ToString(),
                Encoding = choice is { IsRefused: false } ? choice.Encoding : null,
                Filterable = choice is { IsRefused: false, Equatable: true },
                Rangeable = choice is { IsRefused: false, Rangeable: true },
                Orderable = choice is { IsRefused: false, Orderable: true },
                Caveat = choice?.Caveat
            };
        }

        private void Describe(PropertyInfo key, RelationalColumnState state, RelationalValueChoice choice)
        {
            var existing = _properties[key.Name];
            _properties[key.Name] = existing with
            {
                NativeType = state.NativeType,
                Family = state.Family.ToString(),
                Encoding = choice.Encoding,
                Filterable = choice.Equatable,
                Rangeable = choice.Rangeable,
                Orderable = choice.Orderable,
                Caveat = choice.Caveat,
                State = state.IsGenerated ? SchemaBindingState.ReadOnly : SchemaBindingState.Bound
            };
        }

        private static RelationalColumnTraits TraitsOf(string column, RelationalColumnState state, RelationalValueChoice choice) =>
            new(column, state.Family, choice.Equatable, choice.Rangeable, choice.Orderable, choice.Aggregable,
                choice.CollectionQueryable, choice.Caveat)
            {
                NativeType = state.NativeType,
                NullComparable = choice.NullComparable,
                PrefixMatchable = choice.PrefixMatchable
            };

        private static RelationalColumnState State(RelationalTableShape catalog, string column) =>
            catalog.Columns.TryGetValue(column, out var state) && state is not null
                ? state
                : new RelationalColumnState(column, Nullable: true);

        private static string N(RelationalColumnState state) =>
            RelationalColumnNames.NativeOrFamily(state.NativeType, state.Family);

        private static string FullText(SchemaInvestigationFinding finding) =>
            finding.Correction is null ? finding.Detail : $"{finding.Detail} {finding.Correction}";

        private void Refuse(string code, string subject, string detail, string? correction) =>
            Add(code, SchemaFindingSeverity.Refusal, subject, detail, correction);

        private void Info(string code, string subject, string detail, string? correction) =>
            Add(code, SchemaFindingSeverity.Info, subject, detail, correction);

        // Strict matching promotes nullable-mismatch, column-unmapped and column-default-unknown to refusals.
        private void Strictly(
            string code,
            string subject,
            string detail,
            string? correction,
            SchemaFindingSeverity severity = SchemaFindingSeverity.Warning) =>
            Add(code,
                request.Matching == RelationalSchemaMatchingMode.Strict ? SchemaFindingSeverity.Refusal : severity,
                subject, detail, correction);

        private void Add(string code, SchemaFindingSeverity severity, string subject, string detail, string? correction) =>
            _findings.Add(new SchemaInvestigationFinding
            {
                Code = code,
                Severity = severity,
                Subject = subject,
                Detail = detail,
                Correction = correction
            });
    }

    private sealed class ProbeRootObjectCodec(Type entityType, MappingPath identity) : IRootObjectMappingCodec
    {
        public string Id => "koan.relational.probe-object.v1";
        public Type LogicalType => entityType;
        public Type PhysicalType => typeof(DataObject);
        public bool CanEncode => true;
        public bool CanDecode => true;
        public IReadOnlySet<MappingPath> ExcludedLogicalPaths { get; } = new HashSet<MappingPath> { identity };
        public object? Encode(object? logical) => throw new NotSupportedException();
        public object? Decode(object? physical) => throw new NotSupportedException();
    }
}
