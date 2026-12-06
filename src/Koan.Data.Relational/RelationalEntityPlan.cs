using System.Collections;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational;

/// <summary>
/// What one entity looks like in a relational store: the table it lives in, the columns a read selects, how a
/// row becomes an instance, and how a value becomes a parameter.
///
/// <para>This is the same work in every relational store, and it used to be written out once per adapter. Four
/// copies drift: the same fix lands in one and not the others, and the difference is invisible because each
/// copy reads correctly on its own. The four this replaced had already diverged on the comparer used to cache
/// decoded roots, for no reason and with no test that could see it.</para>
///
/// <para>A store differs from its siblings in three ways, and each is a seam here rather than a reason to copy
/// the file: what qualifies the table name (a schema, a database, or nothing), how a root appears in a SELECT
/// (<see cref="Project"/>), and whether a scalar is encoded on its way into a parameter
/// (<see cref="EncodeScalar"/>). What a store needs beyond those it adds as its own member; it does not
/// override behaviour it shares with the others.</para>
/// </summary>
/// <typeparam name="TEntity">The entity this plan maps.</typeparam>
/// <typeparam name="TKey">That entity's identity type.</typeparam>
public abstract class RelationalEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly RelationalStructuredValueCodec _structured;
    private readonly MappingBindingPlan[] _readBindings;
    private readonly Dictionary<string, bool> _structuredRoots;
    private readonly Action<TEntity, object?>? _generatedSetter;
    private readonly MappingBindingPlan? _generatedBinding;
    private readonly List<string> _roots;
    private string? _select;

    /// <param name="mapping">The compiled map from entity to table.</param>
    /// <param name="scope">Which fields the framework manages rather than the application.</param>
    /// <param name="dialect">The store's dialect.</param>
    /// <param name="qualifier">What precedes the table name — a schema, a database, or <see langword="null"/>
    /// for a store with no such concept.</param>
    protected RelationalEntityPlan(
        MappingPlan mapping,
        DataScopePlan scope,
        IRelationalDialect dialect,
        string? qualifier)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(dialect);

        Mapping = mapping;
        Commands = new RelationalCommandPlanner(mapping);
        Dialect = dialect;
        Table = mapping.Container.Name;
        QualifiedTable = qualifier is null
            ? dialect.QuoteIdent(Table)
            : $"{dialect.QuoteIdent(qualifier)}.{dialect.QuoteIdent(Table)}";
        Target = qualifier is null
            ? $"{Table}/{mapping.Id}"
            : $"{qualifier}/{Table}/{mapping.Id}";
        _readBindings = mapping.Read().Bindings.ToArray();

        // Keyed by Koan's own physical names, so an exact comparison is the correct one. The row dictionary an
        // adapter hands to Hydrate is a different thing and is deliberately case-insensitive, because the names
        // in it came back from the server.
        _structuredRoots = mapping.Bindings
            .GroupBy(static binding => binding.PhysicalPath.Name, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => group.Any(binding =>
                    binding.Shape == MappingValueShape.Object || binding.PhysicalPath.IsNested),
                StringComparer.Ordinal);
        _structured = new RelationalStructuredValueCodec(scope.For(typeof(TEntity)).Fields);
        _roots = _readBindings.Select(static binding => binding.PhysicalPath.Name)
            .Distinct(StringComparer.Ordinal).ToList();
        Roots = _roots.AsReadOnly();
        IdentityRoots = mapping.Identity.Parts.Select(static part => part.PhysicalPath.Name).ToArray();

        if (mapping.Identity.IsGenerated && mapping.Identity.Parts.Count == 1 &&
            mapping.Identity.LogicalPath.Segments.Count == 1)
        {
            _generatedBinding = mapping.Bindings.Single(binding => binding.Id == mapping.Identity.Parts[0].Id);
            var property = typeof(TEntity).GetProperty(mapping.Identity.LogicalPath.Segments[0])
                ?? throw new MappingValueException(mapping.Id, mapping.Identity.LogicalPath.ToString(),
                    "Generated identity requires a writable Entity property.");
            var setter = property.SetMethod
                ?? throw new MappingValueException(mapping.Id, mapping.Identity.LogicalPath.ToString(),
                    "Generated identity requires a writable Entity property.");
            // Trap 9 (DATA-0183): no expression compilation. The Entity's own identity setter comes from its shape (the
            // source-generated fields under NativeAOT); an explicit map whose identity is another property falls back to
            // the setter's MethodInfo. The names are compared, not the PropertyInfos, whose ReflectedType can differ.
            var identity = EntityDescriptor.For<TEntity>().Identity;
            var setterMethod = setter;
            _generatedSetter = property.Name == identity.Name && identity.CanWrite
                ? (target, value) => identity.Set(target, value)
                : (target, value) => setterMethod.Invoke(target, [value]);
        }
    }

    public MappingPlan Mapping { get; }

    /// <summary>
    /// The Columns binding (DATA-0183) this plan was bound with, or <see langword="null"/> for a Document or
    /// explicit-map plan. Set once, before the plan is published; adapters never read it.
    /// </summary>
    internal RelationalColumnsBinding? Columns { get; private set; }

    internal void AttachColumns(RelationalColumnsBinding binding)
    {
        if (Columns is not null) throw new InvalidOperationException("Columns binding is attached once.");
        Columns = binding;
    }

    /// <summary>
    /// The row converter of a bound Columns plan (DATA-0183, 03b section M), or <see langword="null"/>. Set once, before
    /// the plan is published; adapters never read it.
    /// </summary>
    internal RelationalRowTransform<TEntity>? RowTransform { get; private set; }

    /// <summary>
    /// Attaches the row converter's transform, once, before the plan is published and before <see cref="Select"/> is first
    /// built: its read columns join <see cref="Roots"/>, and its writer joins every insert and update.
    /// </summary>
    internal void AttachRowTransform(RelationalRowTransform<TEntity> transform)
    {
        ArgumentNullException.ThrowIfNull(transform);
        if (RowTransform is not null) throw new InvalidOperationException("A row transform is attached once.");
        if (_select is not null)
            throw new InvalidOperationException("A row transform is attached before the SELECT list is first built.");
        foreach (var column in transform.ReadColumns)
            if (!_roots.Contains(column, StringComparer.OrdinalIgnoreCase)) _roots.Add(column);
        RowTransform = transform;
        Commands.AttachRowWriter(transform);
    }

    public RelationalCommandPlanner Commands { get; }
    public IRelationalDialect Dialect { get; }
    public string Table { get; }
    public string QualifiedTable { get; }

    /// <summary>
    /// How this table names itself in readiness reporting and diagnostics: qualifier, table, and map. A store
    /// without a qualifier simply omits that leg, which is why this is stated once here rather than assembled
    /// from a differently-named property in each adapter.
    /// </summary>
    public string Target { get; }

    /// <summary>Every distinct column a read touches, in declaration order.</summary>
    public IReadOnlyList<string> Roots { get; }

    public IReadOnlyList<string> IdentityRoots { get; }

    /// <summary>
    /// The SELECT list. Built on first use rather than in the constructor, so <see cref="Project"/> is never
    /// called on a half-constructed derived instance.
    /// </summary>
    public string Select => _select ??= string.Join(", ", Roots.Select(Project));

    public string SelectQualified(string rowQualifier) =>
        string.Join(", ", _roots.Select(root => $"{rowQualifier}.{Dialect.QuoteIdent(root)}"));

    /// <summary>How one column appears in a SELECT. The default names it; a store overrides to cast or alias it.</summary>
    protected virtual string Project(string root) => Dialect.QuoteIdent(root);

    /// <summary>
    /// A scalar on its way into a parameter. The default passes it through; a store whose comparisons need an
    /// order-preserving form (DATA-0100) encodes it here, once, rather than at every call site.
    /// </summary>
    protected virtual object? EncodeScalar(object? value) => value;

    /// <summary>
    /// Normalizes a non-null raw column value read from a <see cref="DbDataReader"/> before hydration
    /// (e.g., draining provider-specific streams into <see cref="byte"/>[]).
    /// </summary>
    protected virtual object? ReadColumnValue(object? raw) => raw;

    /// <summary>Turns one row into an entity. The row is keyed by whatever the server called each column.</summary>
    public TEntity Hydrate(IReadOnlyDictionary<string, object?> row)
    {
        var decoded = new Dictionary<string, object?>(StringComparer.Ordinal);
        var values = new List<MappedValue>(_readBindings.Length);
        foreach (var binding in _readBindings)
        {
            if (!row.TryGetValue(binding.PhysicalPath.Name, out var raw)) continue;
            object? value;
            if (_structuredRoots[binding.PhysicalPath.Name])
            {
                if (!decoded.TryGetValue(binding.PhysicalPath.Name, out var root))
                {
                    root = _structured.Deserialize(raw);
                    decoded.Add(binding.PhysicalPath.Name, root);
                }
                value = binding.PhysicalPath.IsNested
                    ? RelationalStructuredValueCodec.ReadPath(root, binding.PhysicalPath.Segments)
                    : root;
            }
            else value = raw is DBNull ? null : raw;
            values.Add(new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, value));
        }
        var entity = Materialize(values, row);
        ReadConverted(row, entity);
        return entity;
    }

    /// <summary>
    /// Runs the row converter (03b section M). A converter parses raw driver values, and .NET's parse and cast messages
    /// quote their input, so any failure becomes a <see cref="StoredValueException"/> naming the row key and the read
    /// columns, with no inner exception: neither its message nor its <c>ToString()</c> can carry the stored value.
    /// </summary>
    private void ReadConverted(IReadOnlyDictionary<string, object?> row, TEntity entity)
    {
        if (RowTransform is not { } transform) return;
        try
        {
            transform.Read(row, entity);
        }
        catch (Exception error) when (error is not OperationCanceledException and not StoredValueException)
        {
            throw new StoredValueException(
                typeof(TEntity).Name,
                Mapping.Source,
                RowKeyText(row, failingColumn: null),
                string.Join(",", transform.ClaimedProperties),
                string.Join(",", transform.ReadColumns),
                ConverterStoredValue,
                inner: null);
        }
    }

    // A converter reads several columns, so its failure names no single stored value.
    private const string ConverterStoredValue = "(converter)";

    // The row key a message shows when the key itself is the value its encoding does not recognize.
    private const string UnreadableKey = "(unreadable key)";

    // The row key a StoredValueException message names: never the failing value itself (an undecodable key column holds
    // exactly what StoredValue keeps), and truncated like StoredValue.
    private string RowKeyText(IReadOnlyDictionary<string, object?> row, string? failingColumn)
    {
        if (failingColumn is not null && IdentityRoots.Contains(failingColumn, StringComparer.OrdinalIgnoreCase))
            return UnreadableKey;
        row.TryGetValue(IdentityRoots[0], out var key);
        var text = StoredText(key);
        if (text.Length <= StoredValueException.MaximumValueLength) return text;
        var length = char.IsHighSurrogate(text[StoredValueException.MaximumValueLength - 1])
            ? StoredValueException.MaximumValueLength - 1
            : StoredValueException.MaximumValueLength;
        return text[..length];
    }

    private static string StoredText(object? value) =>
        value is null or DBNull ? "(null)" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "(null)";

    /// <summary>
    /// Hydrates <paramref name="values"/>. On a Columns plan a value its encoding does not recognize becomes a
    /// <see cref="StoredValueException"/> naming the row key and the column (DATA-0183, 03b section N); its inner is a fresh
    /// <see cref="MappingValueException"/> with no inner chain, because a driver or conversion failure below the original
    /// can quote the stored text. Document plans keep the <see cref="MappingValueException"/>.
    /// </summary>
    private TEntity Materialize(List<MappedValue> values, IReadOnlyDictionary<string, object?> row)
    {
        try
        {
            return Mapping.Hydrate<TEntity>(values);
        }
        catch (MappingValueException error) when (Columns is not null)
        {
            var binding = Mapping.Bindings.FirstOrDefault(candidate => candidate.Id == error.BindingId);
            var column = binding?.PhysicalPath.Name ?? error.BindingId;
            row.TryGetValue(column, out var stored);
            throw new StoredValueException(
                typeof(TEntity).Name,
                Mapping.Source,
                RowKeyText(row, column),
                binding?.LogicalPath.ToString() ?? error.BindingId,
                column,
                StoredText(stored),
                new MappingValueException(error.PlanId, error.BindingId, error.Correction));
        }
        // A decode that bypasses MappingPlan's wrap (composite identity parts) throws the conversion's own exception,
        // whose message can quote the stored text: it is replaced by a fresh one with a constant correction.
        catch (Exception error) when (Columns is not null &&
                                      error is FormatException or InvalidCastException or OverflowException or System.Text.Json.JsonException)
        {
            var identity = Mapping.Identity.LogicalPath.ToString();
            throw new StoredValueException(
                typeof(TEntity).Name,
                Mapping.Source,
                UnreadableKey,
                identity,
                string.Join(",", IdentityRoots),
                string.Join(",", IdentityRoots.Select(root => StoredText(row.TryGetValue(root, out var part) ? part : null))),
                new MappingValueException(Mapping.Id, identity, IdentityUnreadableCorrection));
        }
    }

    private const string IdentityUnreadableCorrection = "The physical identity value could not be decoded.";

    /// <summary>Reads the current row from <paramref name="reader"/> into an entity instance.</summary>
    public virtual TEntity Hydrate(DbDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : ReadColumnValue(reader.GetValue(i));
        }
        return Hydrate(row);
    }

    /// <summary>
    /// A value on its way into a parameter. A Columns plan skips <see cref="EncodeScalar"/>: Koan's DATA-0100 form is
    /// wrong for a column Koan did not write, and the binding's own codec already chose the stored form (DATA-0183).
    /// </summary>
    public object? Parameter(RelationalValue value) =>
        value.Binding.Shape == MappingValueShape.Object
            ? _structured.Serialize(value.Value, value.Binding.LogicalPath.IsRoot)
            : Columns is null ? EncodeScalar(value.Value) : value.Value;

    public string JsonParameter(RelationalValue value) => _structured.Serialize(value.Value);

    /// <summary>
    /// The filter translator for this table: paths from the compiled map, managed fields through
    /// <see cref="ManagedPath(ResolvedField, string?)"/>, and a real column's comparand encoded the way
    /// <see cref="Parameter"/> writes it, so a filter and a write never disagree about a column's form.
    ///
    /// <para>A Columns plan's comparands pass through untouched, as its writes do, and its binding refuses the operators
    /// its stored forms cannot honour (DATA-0183).</para>
    /// </summary>
    public SqlFilterSpelling CreateFilterSpelling(string? rowQualifier = null) =>
        CreateFilterSpelling(rowQualifier, loweredSetOrdinals: null, unmovable: null);

    internal SqlFilterSpelling CreateFilterSpelling(
        string? rowQualifier,
        IReadOnlySet<int>? loweredSetOrdinals,
        HashSet<int>? unmovable) => Columns is null
        ? new(Dialect, Mapping, ManagedPath, EncodeScalar, columns: null, rowQualifier, loweredSetOrdinals, unmovable)
        : new SqlFilterSpelling(Dialect, Mapping, ManagedPath, static v => v, Columns, rowQualifier, loweredSetOrdinals, unmovable);

    public string NestedRoot(IEnumerable<RelationalValue> values)
    {
        var root = new Node();
        foreach (var value in values)
        {
            var current = root;
            foreach (var segment in value.Binding.PhysicalPath.Segments)
            {
                if (!current.Children.TryGetValue(segment, out var child))
                {
                    child = new Node();
                    current.Children.Add(segment, child);
                }
                current = child;
            }
            current.Value = value.Value;
            current.HasValue = true;
        }
        return _structured.Serialize(ToObject(root));
    }

    public string ManagedPath(ResolvedField field, string? rowQualifier = null) => ManagedPath(
        field.StorageName ?? throw new MappingValueException(Mapping.Id, "managed", "Managed storage name is missing."),
        field.ComparableType,
        rowQualifier);

    public virtual string ManagedPath(string storageName, Type type, string? rowQualifier = null) =>
        Dialect.ReadPath(new PhysicalPath(ManagedRoot(storageName), storageName), MappingValueShape.Scalar, type, rowQualifier);

    /// <summary>The document column that framework-managed fields live inside.</summary>
    protected string ManagedRoot(string storageName) =>
        (Mapping.Bindings.SingleOrDefault(static binding =>
            binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)
            ?? throw new MappingValueException(Mapping.Id, storageName,
                "Declare a root Object binding to persist framework-managed fields.")).PhysicalPath.Name;

    public bool IsStructuredRoot(string root) => _structuredRoots.TryGetValue(root, out var result) && result;

    public void AssignGenerated(TEntity entity, object? value)
    {
        if (_generatedSetter is null || _generatedBinding is null)
            throw new MappingValueException(Mapping.Id, Mapping.Identity.LogicalPath.ToString(),
                "This map does not declare one writable generated identity.");
        _generatedSetter(entity, _generatedBinding.Decode(value));
    }

    public RelationalProjectionPlan<TEntity>? TryBuildProjection(
        IReadOnlyList<FieldPath>? fields,
        bool supportsJsonFunctions)
    {
        if (fields is null || fields.Count == 0)
            return null;

        if (EntityDescriptor.TryFor(typeof(TEntity), out var rootDesc) &&
            (rootDesc.IsVariant || EntityTypeCatalog.HasVariants(rootDesc.RootType)))
            return null;

        var selectColumns = new List<string>(IdentityRoots.Count + fields.Count);
        var selectedRoots = new HashSet<string>(IdentityRoots, StringComparer.Ordinal);
        foreach (var idRoot in IdentityRoots)
            selectColumns.Add(Project(idRoot));

        var identityBindingIds = Mapping.Identity.Parts.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var canonicalPhysical = new List<MappingBindingPlan>(Mapping.Identity.Parts.Count + fields.Count);
        foreach (var part in Mapping.Identity.Parts)
            canonicalPhysical.Add(Mapping.Bindings.Single(b => b.Id == part.Id));

        var objectBindingsByRoot = Mapping.Bindings
            .Where(static b => b.Descriptor.Authority == MappingAuthority.Canonical && b.Shape == MappingValueShape.Object)
            .ToDictionary(static b => b.PhysicalPath.Name, StringComparer.Ordinal);
        var rootObjectBinding = Mapping.Bindings.SingleOrDefault(static b =>
            b.Descriptor.Authority == MappingAuthority.Canonical &&
            b.Shape == MappingValueShape.Object &&
            b.LogicalPath.IsRoot);

        var nestedSlots = new List<ProjectedNestedSlot>(fields.Count);
        var selectedNested = new List<PhysicalPath>(fields.Count);
        var converted = false;

        foreach (var field in fields)
        {
            if (field.ManagedClrType is not null || field.Segments.Count == 0)
                return null;

            // A property the row converter claims has no binding (DATA-0183, 03b M.5): select its read columns and let the
            // converter fill it. It is never resolved through Mapping.Use.
            if (RowTransform is { } transform && transform.ClaimedProperties.Contains(field.Segments[0]))
            {
                converted = true;
                foreach (var column in transform.ReadColumns)
                    if (selectedRoots.Add(column)) selectColumns.Add(Project(column));
                continue;
            }

            IReadOnlyList<MappingBindingPlan> bindings;
            try
            {
                bindings = Mapping.Use(MappingPath.Of(field.Segments.ToArray()), MappingConsumer.Projection).Bindings;
            }
            catch (MappingValueException)
            {
                bindings = [];
            }

            if (bindings.Count == 0 || (bindings.Count > 1 && supportsJsonFunctions && rootObjectBinding is not null))
            {
                if (!supportsJsonFunctions || rootObjectBinding is null)
                    return null;

                var clrType = ResolveClrPropertyType(typeof(TEntity), field.Segments);
                if (clrType is null)
                    return null;

                var syntheticPath = new PhysicalPath(
                    rootObjectBinding.PhysicalPath.Name,
                    [.. rootObjectBinding.PhysicalPath.Segments, .. field.Segments]);

                if (IsCoveredBySelectedNested(selectedNested, syntheticPath))
                    continue;

                if (!TryFormatAliasedRead(
                        syntheticPath,
                        MappingValueShape.Object,
                        clrType,
                        field.Segments[0],
                        nestedSlots.Count,
                        out var expr,
                        out var alias))
                    return null;

                selectedNested.Add(syntheticPath);
                selectColumns.Add(expr);
                nestedSlots.Add(new ProjectedNestedSlot(
                    alias,
                    CanonicalBinding: null,
                    ParentObjectBinding: rootObjectBinding,
                    syntheticPath,
                    MappingValueShape.Object,
                    clrType));
                continue;
            }

            foreach (var binding in bindings)
            {
                if (binding.LogicalPath.IsRoot || identityBindingIds.Contains(binding.Id))
                    continue;

                if (!binding.PhysicalPath.IsNested)
                {
                    if (selectedRoots.Add(binding.PhysicalPath.Name))
                    {
                        selectColumns.Add(Project(binding.PhysicalPath.Name));
                        if (binding.Descriptor.Authority == MappingAuthority.Canonical)
                            canonicalPhysical.Add(binding);
                    }
                    continue;
                }

                if (IsCoveredBySelectedNested(selectedNested, binding.PhysicalPath))
                    continue;

                MappingBindingPlan? canonicalBinding = null;
                MappingBindingPlan? parentObjectBinding = null;
                if (binding.Descriptor.Authority == MappingAuthority.Canonical)
                {
                    canonicalBinding = binding;
                }
                else if (!objectBindingsByRoot.TryGetValue(binding.PhysicalPath.Name, out parentObjectBinding))
                {
                    return null;
                }

                var topLogical = binding.LogicalPath.Segments.Count > 0 ? binding.LogicalPath.Segments[0] : null;
                if (!TryFormatAliasedRead(
                        binding.PhysicalPath,
                        binding.Shape,
                        binding.PhysicalType,
                        topLogical,
                        nestedSlots.Count,
                        out var expr,
                        out var alias))
                    return null;

                selectedNested.Add(binding.PhysicalPath);
                selectColumns.Add(expr);
                nestedSlots.Add(new ProjectedNestedSlot(
                    alias,
                    canonicalBinding,
                    parentObjectBinding,
                    binding.PhysicalPath,
                    binding.Shape,
                    binding.LogicalType));
            }
        }

        var selectClause = string.Join(", ", selectColumns);
        return new RelationalProjectionPlan<TEntity>(
            selectClause,
            reader => HydrateProjected(reader, canonicalPhysical, nestedSlots, rootObjectBinding, converted));
    }

    private bool TryFormatAliasedRead(
        PhysicalPath physicalPath,
        MappingValueShape shape,
        Type physicalType,
        string? topLogicalProperty,
        int ordinal,
        out string expression,
        out string alias)
    {
        alias = $"__koan_proj_{ordinal.ToString(CultureInfo.InvariantCulture)}";
        try
        {
            var read = RelationalMappingReads.ReadWithAliases(
                Dialect,
                typeof(TEntity),
                physicalPath,
                shape,
                physicalType,
                topLogicalProperty);
            expression = $"{read} AS {Dialect.QuoteIdent(alias)}";
            return true;
        }
        catch (NotSupportedException)
        {
            expression = null!;
            return false;
        }
    }

    private TEntity HydrateProjected(
        DbDataReader reader,
        List<MappingBindingPlan> canonicalPhysical,
        List<ProjectedNestedSlot> nestedSlots,
        MappingBindingPlan? rootObjectBinding,
        bool converted)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : ReadColumnValue(reader.GetValue(i));

        var values = new List<MappedValue>(canonicalPhysical.Count + nestedSlots.Count + 1);
        foreach (var binding in canonicalPhysical)
        {
            if (!row.TryGetValue(binding.PhysicalPath.Name, out var raw)) continue;
            var value = binding.Shape == MappingValueShape.Object || _structuredRoots[binding.PhysicalPath.Name]
                ? _structured.Deserialize(raw)
                : raw;
            values.Add(new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, value));
        }

        Dictionary<MappingBindingPlan, Node>? nestedTrees = null;
        foreach (var slot in nestedSlots)
        {
            row.TryGetValue(slot.Alias, out var raw);
            if (slot.CanonicalBinding is { } canonical)
            {
                var value = canonical.Shape == MappingValueShape.Object ? _structured.Deserialize(raw) : raw;
                values.Add(new MappedValue(canonical.Id, canonical.PhysicalPath, canonical.Shape, value));
                continue;
            }

            var parent = slot.ParentObjectBinding!;
            var (include, normalized) = NormalizeProjectedValue(raw, slot.Shape, slot.LogicalType);
            if (!include) continue;

            nestedTrees ??= new Dictionary<MappingBindingPlan, Node>();
            if (!nestedTrees.TryGetValue(parent, out var treeRoot))
            {
                treeRoot = new Node();
                nestedTrees.Add(parent, treeRoot);
            }

            var relativeSegments = slot.PhysicalPath.Segments.Skip(parent.PhysicalPath.Segments.Count);
            var current = treeRoot;
            foreach (var segment in relativeSegments)
            {
                if (!current.Children.TryGetValue(segment, out var child))
                {
                    child = new Node();
                    current.Children.Add(segment, child);
                }
                current = child;
            }
            current.Value = normalized;
            current.HasValue = true;
        }

        var rootObjectAdded = false;
        if (nestedTrees is not null)
        {
            foreach (var (parent, treeRoot) in nestedTrees)
            {
                if (ReferenceEquals(parent, rootObjectBinding)) rootObjectAdded = true;
                values.Add(new MappedValue(parent.Id, parent.PhysicalPath, parent.Shape, ToObject(treeRoot)));
            }
        }

        if (rootObjectBinding is not null && !rootObjectAdded)
            values.Add(new MappedValue(rootObjectBinding.Id, rootObjectBinding.PhysicalPath, rootObjectBinding.Shape, new DataObject([])));

        var entity = Materialize(values, row);
        if (converted) ReadConverted(row, entity);
        return entity;
    }

    private (bool Include, object? Value) NormalizeProjectedValue(object? raw, MappingValueShape shape, Type logicalType)
    {
        if (raw is null)
        {
            if (shape == MappingValueShape.Scalar &&
                logicalType.IsValueType &&
                Nullable.GetUnderlyingType(logicalType) is null)
                return (false, null);
            return (true, null);
        }

        if (shape == MappingValueShape.Object || IsCollectionType(logicalType) || !IsScalarType(logicalType))
            return (true, _structured.Deserialize(raw));

        var effective = Nullable.GetUnderlyingType(logicalType) ?? logicalType;
        if (effective == typeof(bool) && raw is not bool)
        {
            var flag = raw switch
            {
                string s when bool.TryParse(s, out var parsed) => parsed,
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var num) => num != 0,
                IConvertible c => c.ToInt64(CultureInfo.InvariantCulture) != 0,
                _ => Convert.ToBoolean(raw, CultureInfo.InvariantCulture)
            };
            return (true, flag);
        }

        return (true, raw);
    }

    private static bool IsCoveredBySelectedNested(List<PhysicalPath> selected, PhysicalPath candidate)
    {
        for (var i = 0; i < selected.Count; i++)
        {
            var existing = selected[i];
            if (existing.Equals(candidate) || existing.IsPrefixOf(candidate))
                return true;
        }
        return false;
    }

    // A segment on an Entity is its member (an unpersisted one projects nothing); a nested type that is not an Entity is
    // read by reflection.
    private static Type? ResolveClrPropertyType(Type rootType, IReadOnlyList<string> segments)
    {
        var current = rootType;
        for (var i = 0; i < segments.Count; i++)
        {
            current = Nullable.GetUnderlyingType(current) ?? current;
            if (EntityDescriptor.TryFor(current, out var entity))
            {
                if (entity.Member(segments[i]) is not { } member
                    || !string.Equals(member.Name, segments[i], StringComparison.Ordinal)
                    || member.Has(EntityMemberFlags.Ignored))
                    return null;
                current = member.ClrType;
                continue;
            }

            var prop = current.GetProperty(segments[i], BindingFlags.Instance | BindingFlags.Public);
            if (prop is null ||
                prop.GetMethod is null ||
                prop.GetIndexParameters().Length > 0 ||
                prop.GetCustomAttribute<NotMappedAttribute>(inherit: true) is not null ||
                prop.GetCustomAttribute<IgnoreStorageAttribute>(inherit: true) is not null)
                return null;
            current = prop.PropertyType;
        }
        return current;
    }

    private static bool IsScalarType(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective.IsPrimitive || effective.IsEnum || effective == typeof(string) || effective == typeof(decimal) ||
               effective == typeof(Guid) || effective == typeof(DateTime) || effective == typeof(DateTimeOffset) ||
               effective == typeof(DateOnly) || effective == typeof(TimeOnly) || effective == typeof(TimeSpan) ||
               effective == typeof(byte[]);
    }

    private static bool IsCollectionType(Type type)
    {
        var effective = Nullable.GetUnderlyingType(type) ?? type;
        return effective != typeof(string) && effective != typeof(byte[]) && typeof(IEnumerable).IsAssignableFrom(effective);
    }

    private sealed record ProjectedNestedSlot(
        string Alias,
        MappingBindingPlan? CanonicalBinding,
        MappingBindingPlan? ParentObjectBinding,
        PhysicalPath PhysicalPath,
        MappingValueShape Shape,
        Type LogicalType);

    private static DataObject ToObject(Node node) => new(node.Children.Select(pair =>
        new DataProperty(pair.Key, pair.Value.HasValue ? pair.Value.Value : ToObject(pair.Value))));

    private sealed class Node
    {
        public Dictionary<string, Node> Children { get; } = new(StringComparer.Ordinal);
        public object? Value { get; set; }
        public bool HasValue { get; set; }
    }
}

public sealed record RelationalProjectionPlan<TEntity>(
    string SelectClause,
    Func<DbDataReader, TEntity> Hydrate);

/// <summary>
/// Dialect-typed specialization of <see cref="RelationalEntityPlan{TEntity, TKey}"/> so an adapter reaches its
/// own dialect members without a cast.
/// </summary>
/// <typeparam name="TEntity">The entity this plan maps.</typeparam>
/// <typeparam name="TKey">That entity's identity type.</typeparam>
/// <typeparam name="TDialect">The store's concrete dialect.</typeparam>
public abstract class RelationalEntityPlan<TEntity, TKey, TDialect> : RelationalEntityPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
    where TDialect : IRelationalDialect
{
    protected RelationalEntityPlan(
        MappingPlan mapping,
        DataScopePlan scope,
        TDialect dialect,
        string? qualifier)
        : base(mapping, scope, dialect, qualifier)
        => Dialect = dialect;

    public new TDialect Dialect { get; }
}
