using System.Collections;
using System.Collections.Immutable;
using System.ComponentModel.DataAnnotations.Schema;
using System.Data.Common;
using System.Globalization;
using System.Reflection;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Annotations;
using Koan.Data.Abstractions.Diagnostics;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Abstractions.Stores;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Koan.Data.Core.Polymorphism;
using Koan.Data.Core.Scope;
using Koan.Data.Relational.Execution;
using Koan.Data.Relational.Infrastructure;
using Koan.Data.Relational.Linq;
using Koan.Data.Relational.Orchestration;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// Per-column metadata carried on <see cref="RelationalBoundModel{TEntity, TKey}"/> and exposed via
/// <see cref="RelationalBindingPlan{TEntity, TKey}"/> (Rel §8).
/// </summary>
public sealed record RelationalColumnSlot(
    string Name,
    Type PhysicalType,
    IDataMappingCodec? Codec,
    RelationalColumnFamily Family,
    bool IsIdentity,
    bool IsGenerated,
    bool IsStructured,
    bool IsManaged);

internal enum RelationalSaveRoute
{
    Upsert,
    UpdateInPlace
}

/// <summary>
/// Resolved entity binding model (Rel §8): column set, hydrator (with scope/managed field extraction),
/// parameter encoding, filter spelling, projection compiler, and foreign-table save routing.
/// </summary>
public sealed class RelationalBoundModel<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string IdentityUnreadableCorrection = "The physical identity value could not be decoded.";
    private const string ConverterStoredValue = "(converter)";
    private const string UnreadableKey = "(unreadable key)";

    private readonly IRelationalDialect _dialect;
    private readonly RelationalStructuredValueCodec _structured;
    private readonly ImmutableArray<DataScopeField> _scopeFields;
    private readonly MappingBindingPlan[] _readBindings;
    private readonly Dictionary<string, bool> _structuredRoots;
    private readonly Action<TEntity, object?>? _generatedSetter;
    private readonly MappingBindingPlan? _generatedBinding;
    private readonly List<string> _roots;
    private readonly string? _rootObjectColumn;

    internal RelationalBoundModel(
        MappingPlan mapping,
        DataScopePlan scope,
        IRelationalDialect dialect,
        RelationalColumnsBinding? columns = null,
        RelationalRowTransform<TEntity>? rowTransform = null)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(dialect);

        Mapping = mapping;
        _dialect = dialect;
        Columns = columns;
        RowTransform = rowTransform;
        Commands = new RelationalCommandPlanner(mapping);
        if (rowTransform is not null)
            Commands.AttachRowWriter(rowTransform);

        _readBindings = mapping.Read().Bindings.ToArray();
        _structuredRoots = mapping.Bindings
            .GroupBy(static binding => binding.PhysicalPath.Name, StringComparer.Ordinal)
            .ToDictionary(
                static group => group.Key,
                static group => group.Any(binding =>
                    binding.Shape == MappingValueShape.Object || binding.PhysicalPath.IsNested),
                StringComparer.Ordinal);
        var scopeEntity = scope.For(typeof(TEntity));
        _scopeFields = scopeEntity.Fields;
        ScopeFieldNames = BuildScopeFieldNames(typeof(TEntity), _scopeFields);
        _structured = new RelationalStructuredValueCodec(_scopeFields);
        _roots = _readBindings.Select(static binding => binding.PhysicalPath.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (rowTransform is not null)
        {
            foreach (var col in rowTransform.ReadColumns)
                if (!_roots.Contains(col, StringComparer.OrdinalIgnoreCase))
                    _roots.Add(col);
        }
        Roots = _roots.AsReadOnly();
        IdentityRoots = mapping.Identity.Parts.Select(static part => part.PhysicalPath.Name).ToArray();
        _rootObjectColumn = mapping.Bindings
            .FirstOrDefault(static binding => binding.Shape == MappingValueShape.Object && binding.LogicalPath.IsRoot)
            ?.PhysicalPath.Name;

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
            var identity = EntityDescriptor.For<TEntity>().Identity;
            var setterMethod = setter;
            _generatedSetter = property.Name == identity.Name && identity.CanWrite
                ? (target, value) => identity.Set(target, value)
                : (target, value) => setterMethod.Invoke(target, [value]);
        }

        ColumnSet = BuildColumnSlots(mapping, dialect, columns, _structuredRoots, _scopeFields);
    }

    public MappingPlan Mapping { get; }
    internal IRelationalDialect Dialect => _dialect;
    internal string? RootObjectColumn => _rootObjectColumn;
    internal RelationalColumnsBinding? Columns { get; }
    internal RelationalRowTransform<TEntity>? RowTransform { get; }
    public RelationalCommandPlanner Commands { get; }
    public IReadOnlyList<string> Roots { get; }
    public IReadOnlyList<string> IdentityRoots { get; }
    public IReadOnlyList<RelationalColumnSlot> ColumnSet { get; }

    internal IReadOnlyList<string> ScopeFieldNames { get; }

    private static string[] BuildScopeFieldNames(Type entityType, ImmutableArray<DataScopeField> scopeFields) =>
        ManagedFieldRegistry.ForType(entityType).Select(static f => f.StorageName)
            .Concat(scopeFields.Select(static f => f.StorageName))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    internal object? EncodeShadowValue(MappingBindingPlan binding, TEntity entity) =>
        _dialect.EncodeScalar(binding.Read(entity));

    public bool IsStructuredRoot(string root) =>
        _structuredRoots.TryGetValue(root, out var result) && result;

    public string ManagedRoot(string storageName) =>
        _rootObjectColumn ?? throw new MappingValueException(Mapping.Id, storageName,
            "Declare a root Object binding to persist framework-managed fields.");

    public string ManagedPath(ResolvedField field, string? rowQualifier = null) => ManagedPath(
        field.StorageName ?? throw new MappingValueException(Mapping.Id, "managed", "Managed storage name is missing."),
        field.ComparableType,
        rowQualifier);

    public string ManagedPath(string storageName, Type type, string? rowQualifier = null) =>
        _dialect.ReadPath(new PhysicalPath(ManagedRoot(storageName), storageName), MappingValueShape.Scalar, type, rowQualifier);

    public SqlFilterSpelling CreateFilterSpelling(string? rowQualifier = null) =>
        CreateFilterSpelling(rowQualifier, loweredSetOrdinals: null, unmovable: null);

    internal SqlFilterSpelling CreateFilterSpelling(
        string? rowQualifier,
        IReadOnlySet<int>? loweredSetOrdinals,
        HashSet<int>? unmovable) => Columns is null
        ? new(_dialect, Mapping, ManagedPath, _dialect.EncodeScalar, columns: null, rowQualifier, loweredSetOrdinals, unmovable)
        : new SqlFilterSpelling(_dialect, Mapping, ManagedPath, static v => v, Columns, rowQualifier, loweredSetOrdinals, unmovable);

    public object? Parameter(RelationalValue value, IReadOnlyDictionary<string, object?>? managed = null) =>
        value.Binding.Shape == MappingValueShape.Object
            ? _structured.Serialize(value.Value, value.Binding.LogicalPath.IsRoot, managed)
            : Columns is null ? _dialect.EncodeScalar(value.Value) : value.Value;

    public string JsonParameter(RelationalValue value) => _structured.Serialize(value.Value);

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

    public void AssignGenerated(TEntity entity, object? value)
    {
        if (_generatedSetter is null || _generatedBinding is null)
            throw new MappingValueException(Mapping.Id, Mapping.Identity.LogicalPath.ToString(),
                "This map does not declare one writable generated identity.");
        _generatedSetter(entity, _generatedBinding.Decode(value));
    }

    public TEntity Hydrate(DbDataReader reader) => HydrateRecord(reader).Entity;

    public TEntity Hydrate(IReadOnlyDictionary<string, object?> row) => HydrateRecord(row).Entity;

    public StoredRecord<TEntity> HydrateRecord(DbDataReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var row = new Dictionary<string, object?>(reader.FieldCount, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
        {
            var name = reader.GetName(i);
            var value = reader.IsDBNull(i) ? null : _dialect.ReadColumn(reader, i);
            if (name.StartsWith("__koan_inline_", StringComparison.Ordinal))
            {
                if (value is not null)
                    row[name["__koan_inline_".Length..]] = value;
                continue;
            }
            if (value is not null || !row.ContainsKey(name))
                row[name] = value;
        }
        return HydrateRecord(row);
    }

    public StoredRecord<TEntity> HydrateRecord(IReadOnlyDictionary<string, object?> row)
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
            else
            {
                value = raw is DBNull ? null : raw;
            }
            values.Add(new MappedValue(binding.Id, binding.PhysicalPath, binding.Shape, value));
        }

        var entity = Materialize(values, row);
        ReadConverted(row, entity);
        var managed = ExtractManaged(decoded, row);
        return new StoredRecord<TEntity>(entity, managed, ExpiresAt: null);
    }

    private IReadOnlyDictionary<string, object?>? ExtractManaged(
        Dictionary<string, object?> decoded,
        IReadOnlyDictionary<string, object?> row)
    {
        if (_scopeFields.Length == 0 || _rootObjectColumn is null) return null;
        if (!decoded.TryGetValue(_rootObjectColumn, out var rootObj) || rootObj is not DataObject item)
        {
            if (row.TryGetValue(_rootObjectColumn, out var raw) && raw is not null and not DBNull)
                item = _structured.Deserialize(raw) as DataObject ?? new DataObject([]);
            else
                return null;
        }

        Dictionary<string, object?>? managed = null;
        foreach (var field in _scopeFields)
        {
            var match = item.Properties.FirstOrDefault(p => string.Equals(p.Name, field.StorageName, StringComparison.Ordinal));
            if (match is null) continue;
            managed ??= new Dictionary<string, object?>(_scopeFields.Length, StringComparer.Ordinal);
            managed[field.StorageName] = NormalizeManagedScalar(match.Value, field.ClrType);
        }
        return managed;
    }

    private static object? NormalizeManagedScalar(object? value, Type targetType)
    {
        if (value is null) return null;
        var effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effective.IsInstanceOfType(value)) return value;
        if (effective == typeof(Guid) && value is string guidText) return Guid.Parse(guidText);
        if (effective == typeof(string)) return Convert.ToString(value, CultureInfo.InvariantCulture);
        if (effective.IsEnum && value is string enumText) return EnumStorageEncoding.Parse(enumText, effective);
        if (value is IConvertible) return Convert.ChangeType(value, effective, CultureInfo.InvariantCulture);
        return value;
    }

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

    internal void GuardForeignInsert(TEntity model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (Columns is not { } columns) return;
        var isDefault = IsDefaultKey(model);
        if (!columns.HasWritableColumn) throw new NotSupportedException(columns.NoWritableColumn());
        if (columns.KeyGenerated && !isDefault) throw new NotSupportedException(columns.GeneratedKeyExplicit());
        if (columns.InsertsRefused) throw new NotSupportedException(columns.UnmappedRequired(model.Id));
        if (!columns.KeyGenerated && isDefault && columns.KeyIntegral)
            throw new NotSupportedException(columns.DefaultKey(model.Id));
    }

    internal bool SaveUpdatesInPlace(TEntity model) => RouteOf(model) == RelationalSaveRoute.UpdateInPlace;

    internal RelationalSaveRoute RouteOf(TEntity model)
    {
        if (Columns is not { } columns) return RelationalSaveRoute.Upsert;
        if (!columns.HasWritableColumn) throw new NotSupportedException(columns.NoWritableColumn());
        var isDefault = IsDefaultKey(model);
        if (columns.KeyGenerated)
        {
            if (!isDefault) return RelationalSaveRoute.UpdateInPlace;
            if (columns.InsertsRefused) throw new NotSupportedException(columns.UnmappedRequired(model.Id));
            return RelationalSaveRoute.Upsert;
        }
        if (isDefault && columns.KeyIntegral) throw new NotSupportedException(columns.DefaultKey(model.Id));
        return columns.InsertsRefused ? RelationalSaveRoute.UpdateInPlace : RelationalSaveRoute.Upsert;
    }

    private static bool IsDefaultKey(TEntity model) =>
        EqualityComparer<TKey>.Default.Equals(model.Id, default!) || (model.Id is string text && text.Length == 0);

    internal RelationalProjectionPlan<TEntity>? TryBuildProjection(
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
            selectColumns.Add(_dialect.QuoteIdent(idRoot));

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

            if (RowTransform is { } transform && transform.ClaimedProperties.Contains(field.Segments[0]))
            {
                converted = true;
                foreach (var column in transform.ReadColumns)
                    if (selectedRoots.Add(column)) selectColumns.Add(_dialect.QuoteIdent(column));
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
                        selectColumns.Add(_dialect.QuoteIdent(binding.PhysicalPath.Name));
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
                _dialect,
                typeof(TEntity),
                physicalPath,
                shape,
                physicalType,
                topLogicalProperty);
            expression = $"{read} AS {_dialect.QuoteIdent(alias)}";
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
            row[reader.GetName(i)] = reader.IsDBNull(i) ? null : _dialect.ReadColumn(reader, i);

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

    private static IReadOnlyList<RelationalColumnSlot> BuildColumnSlots(
        MappingPlan mapping,
        IRelationalDialect dialect,
        RelationalColumnsBinding? columns,
        Dictionary<string, bool> structuredRoots,
        ImmutableArray<DataScopeField> scopeFields)
    {
        var identityIds = mapping.Identity.Parts.Select(static p => p.Id).ToHashSet(StringComparer.Ordinal);
        var slots = new List<RelationalColumnSlot>();
        foreach (var group in mapping.Bindings.GroupBy(static b => b.PhysicalPath.Name, StringComparer.Ordinal))
        {
            var root = group.Key;
            var primary = group.FirstOrDefault(static b => !b.PhysicalPath.IsNested) ?? group.First();
            var isIdentity = group.Any(b => identityIds.Contains(b.Id));
            var isGenerated = isIdentity && mapping.Identity.IsGenerated;
            var isStructured = structuredRoots.TryGetValue(root, out var s) && s;
            var family = dialect.FamilyOf(dialect.StoreType(new RelationalColumnDefinition(
                root, primary.PhysicalType,
                isStructured ? RelationalStorageShape.Structured : RelationalStorageShape.Scalar,
                isIdentity, IsGenerated: isGenerated)));
            slots.Add(new RelationalColumnSlot(
                root,
                primary.PhysicalType,
                primary.Descriptor.Codec,
                family,
                isIdentity,
                isGenerated,
                isStructured,
                IsManaged: false));
        }

        if (columns is null)
        {
            foreach (var field in scopeFields)
            {
                slots.Add(new RelationalColumnSlot(
                    field.StorageName,
                    field.ClrType,
                    Codec: null,
                    dialect.FamilyOf(dialect.StoreType(new RelationalColumnDefinition(
                        field.StorageName, field.ClrType, RelationalStorageShape.Scalar,
                        IsIdentity: false))),
                    IsIdentity: false,
                    IsGenerated: false,
                    IsStructured: false,
                    IsManaged: true));
            }
        }
        return slots.AsReadOnly();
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

/// <summary>
/// Binding-level plan cached on the binding node's <c>AdapterNode.Slot</c> (Rel §8). Holds typed provider capability
/// references, entity/scope/layout declarations, and the bound column model (resolving Columns lazily once on first use).
/// </summary>
public sealed class RelationalBindingPlan<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private const string DefaultCatalogSchema = "dbo";

    private readonly SemaphoreSlim _bindGate = new(1, 1);
    private RelationalBoundModel<TEntity, TKey>? _bound;

    internal RelationalBindingPlan(
        IDataStoreBinding binding,
        IRelationalDialect dialect,
        RelationalSchemaPolicy baseSchemaPolicy,
        DataScopePlan scopePlan,
        MappingPlan? declaredMapping,
        bool jsonTextColumnsQueryable)
    {
        Binding = binding ?? throw new ArgumentNullException(nameof(binding));
        Dialect = dialect ?? throw new ArgumentNullException(nameof(dialect));
        ArgumentNullException.ThrowIfNull(baseSchemaPolicy);
        ScopePlan = scopePlan ?? throw new ArgumentNullException(nameof(scopePlan));
        DeclaredMapping = declaredMapping;
        JsonTextColumnsQueryable = jsonTextColumnsQueryable;

        HoldLock = dialect as IRelationalHoldLock;
        Savepoints = dialect as IRelationalSavepoints;
        SetParameter = dialect as IRelationalSetParameter;
        JsonPaths = dialect as IRelationalJsonPaths;
        FullText = dialect as IRelationalFullText;
        FastCount = dialect as IRelationalFastCount;
        FastClear = dialect as IRelationalFastClear;
        DatabaseCreation = dialect as IRelationalDatabaseCreation;
        MutationOutcome = dialect as IRelationalMutationOutcome;

        Descriptor = EntityDescriptor.For<TEntity>();
        Scope = scopePlan.For(typeof(TEntity));
        Structured = new RelationalStructuredValueCodec(Scope.Fields);
        LayoutDecision = RelationalLayoutDecision.Decide(typeof(TEntity), binding.Plan, declaredMapping);
        EffectiveLayout = LayoutDecision.Layout;
        IgnoreAmbientPartition = Descriptor.Policy.IgnoreAmbientPartition;
        BaseSchemaPolicy = baseSchemaPolicy with
        {
            TableOwnership = declaredMapping is not null ? RelationalTableOwnership.Unspecified
                : EffectiveLayout == StorageLayout.Columns ? RelationalTableOwnership.Foreign
                : RelationalTableOwnership.Framework
        };

        if (EffectiveLayout != StorageLayout.Columns)
        {
            if (declaredMapping is not null)
                ValidateDeclaredMapping(dialect.ProviderName, Scope);
            var mapping = declaredMapping ?? RelationalManagedMapping.Compile<TEntity>(
                binding.Source,
                DefaultStorageAddress(binding.BaseContainer));
            _bound = new RelationalBoundModel<TEntity, TKey>(mapping, scopePlan, dialect);
        }
    }

    public IDataStoreBinding Binding { get; }
    public IRelationalDialect Dialect { get; }
    public IRelationalHoldLock? HoldLock { get; }
    public IRelationalSavepoints? Savepoints { get; }
    public IRelationalSetParameter? SetParameter { get; }
    public IRelationalJsonPaths? JsonPaths { get; }
    public IRelationalFullText? FullText { get; }
    public IRelationalFastCount? FastCount { get; }
    public IRelationalFastClear? FastClear { get; }
    public IRelationalDatabaseCreation? DatabaseCreation { get; }
    public IRelationalMutationOutcome? MutationOutcome { get; }

    public DataScopePlan ScopePlan { get; }
    public DataSubjectScope Scope { get; }
    public RelationalStructuredValueCodec Structured { get; }
    public EntityDescriptor Descriptor { get; }
    public MappingPlan? DeclaredMapping { get; }
    internal RelationalLayoutDecision LayoutDecision { get; }
    public StorageLayout EffectiveLayout { get; }
    public bool IgnoreAmbientPartition { get; }
    public RelationalSchemaPolicy BaseSchemaPolicy { get; }
    public bool JsonTextColumnsQueryable { get; }

    public RelationalBoundModel<TEntity, TKey>? CurrentBound => Volatile.Read(ref _bound);

    public RelationalSchemaPolicy EffectiveSchemaPolicy(ContainerName container) =>
        IgnoreAmbientPartition || string.Equals(container.Value, Binding.BaseContainer.Value, StringComparison.Ordinal)
            ? BaseSchemaPolicy
            : BaseSchemaPolicy with { Partitioned = true };

    internal StorageAddress DefaultStorageAddress(ContainerName container) =>
        string.IsNullOrWhiteSpace(BaseSchemaPolicy.DefaultSchema) ||
        string.Equals(BaseSchemaPolicy.DefaultSchema, "main", StringComparison.OrdinalIgnoreCase)
            ? StorageAddress.From(container.Value)
            : StorageAddress.From(BaseSchemaPolicy.DefaultSchema, container.Value);

    internal static RelationalTableDefinition CatalogTable(MappingPlan mapping, string? defaultSchema) =>
        new(
            mapping.Container.Namespace.Count == 0
                ? (string.IsNullOrWhiteSpace(defaultSchema) ? DefaultCatalogSchema : defaultSchema)
                : string.Join('.', mapping.Container.Namespace),
            mapping.Container.Name, [], []);

    internal static string ContainerLabel(MappingPlan mapping, string? defaultSchema)
    {
        var container = mapping.Container;
        if (container.Namespace.Count == 0) return container.Name;
        var schema = string.Join('.', container.Namespace);
        return string.Equals(schema, defaultSchema, StringComparison.Ordinal)
            ? container.Name
            : $"{schema}.{container.Name}";
    }

    internal ValueTask<RelationalBoundModel<TEntity, TKey>> EnsureBound(
        ContainerName container,
        Func<RelationalTableDefinition, CancellationToken, Task<RelationalTableShape?>> describe,
        IServiceProvider services,
        CancellationToken ct)
    {
        if (Volatile.Read(ref _bound) is { } ready)
        {
            if (EffectiveLayout == StorageLayout.Columns && HasPartitionRefusal(container))
                throw PartitionRefusal(container);
            return ValueTask.FromResult(ready);
        }

        if (EffectiveLayout == StorageLayout.Columns && HasPartitionRefusal(container))
            throw PartitionRefusal(container);

        return new ValueTask<RelationalBoundModel<TEntity, TKey>>(BindColumns(describe, services, ct));
    }

    internal async ValueTask<bool> IdentityIsStoreGenerated(
        ContainerName container,
        Func<RelationalTableDefinition, CancellationToken, Task<RelationalTableShape?>> describe,
        IServiceProvider services,
        CancellationToken ct)
    {
        if (DeclaredMapping is not null) return DeclaredMapping.Identity.IsGenerated;
        if (EffectiveLayout != StorageLayout.Columns) return false;
        var model = await EnsureBound(container, describe, services, ct).ConfigureAwait(false);
        return model.Columns!.KeyGenerated;
    }

    internal bool HasPartitionRefusal(ContainerName container) =>
        !IgnoreAmbientPartition &&
        !string.Equals(container.Value, Binding.BaseContainer.Value, StringComparison.Ordinal);

    internal NotSupportedException PartitionRefusal(ContainerName container) => new(
        $"{SchemaInvestigationCodes.PartitionUnsupported}: {typeof(TEntity).Name} binds one existing table " +
        $"({_bound?.Columns?.Container ?? container.Value}) with the Columns layout and cannot accept an ambient partition.");

    private async Task<RelationalBoundModel<TEntity, TKey>> BindColumns(
        Func<RelationalTableDefinition, CancellationToken, Task<RelationalTableShape?>> describe,
        IServiceProvider services,
        CancellationToken ct)
    {
        await _bindGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _bound) is { } existing) return existing;

            var address = DefaultStorageAddress(Binding.BaseContainer);
            var probeMapping = RelationalColumnsMapping.Probe(typeof(TEntity), Binding.Source, address);
            var catalog = await describe(CatalogTable(probeMapping, BaseSchemaPolicy.DefaultSchema), ct).ConfigureAwait(false);
            var resolution = RelationalColumnsMapping.Resolve(new RelationalColumnsRequest(
                typeof(TEntity), typeof(TKey), Binding.Source, address, catalog,
                Dialect.ForeignValues, JsonTextColumnsQueryable, Scope,
                BaseSchemaPolicy.Matching, ReportMode: false)
            {
                Provider = Dialect.ProviderName,
                Table = CatalogTable(probeMapping, BaseSchemaPolicy.DefaultSchema),
                Container = ContainerLabel(probeMapping, BaseSchemaPolicy.DefaultSchema),
                AcceptsConverter = static converter => converter is EntityRowConverter<TEntity>,
                ReadOnly = LayoutDecision.Policy.ReadOnly
            });

            var transform = resolution.Binding!.Converter is { } converter
                ? RelationalRowTransform<TEntity>.From(converter, resolution.Mapping!.Id)
                : null;
            var model = new RelationalBoundModel<TEntity, TKey>(
                resolution.Mapping!, ScopePlan, Dialect, resolution.Binding, transform);
            RelationalFacts.RecordColumnsBound(services, typeof(TEntity), Binding.Source, LayoutDecision, resolution);
            Volatile.Write(ref _bound, model);
            return model;
        }
        catch (SchemaMismatchException error)
        {
            RelationalFacts.RecordColumnsRefused(services, typeof(TEntity), Binding.Source, LayoutDecision, error);
            throw;
        }
        finally
        {
            _bindGate.Release();
        }
    }

    private static void ValidateDeclaredMapping(string providerName, DataSubjectScope entityScope)
    {
        if (entityScope.HasLogicalFields || ManagedFieldRegistry.ForType(typeof(TEntity)).Count != 0)
            throw new NotSupportedException(
                $"Explicit {providerName} mapping for '{typeof(TEntity).Name}' requires explicit bindings for framework-managed fields.");
    }
}

/// <summary>Compiled projection query shape and native hydrator for <see cref="RelationalBoundModel{TEntity, TKey}"/>.</summary>
public sealed record RelationalProjectionPlan<TEntity>(
    string SelectClause,
    Func<DbDataReader, TEntity> Hydrate);
