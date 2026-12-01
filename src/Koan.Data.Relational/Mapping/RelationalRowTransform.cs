using System.Collections.ObjectModel;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Diagnostics;

namespace Koan.Data.Relational.Mapping;

/// <summary>
/// What the Columns binder (03a section 9, R18) accepted from an Entity's <c>[RowConverter&lt;T&gt;]</c>: the converter
/// instance and its three lists, copied once at bind time (ruling Q5) with the columns in catalog spelling.
/// </summary>
internal sealed record RelationalRowConverterBinding(
    Type ConverterType,
    object Converter,
    IReadOnlyList<string> ReadColumns,
    IReadOnlyList<string> WriteColumns,
    IReadOnlySet<string> ClaimedProperties);

/// <summary>
/// The row-transform seam of a bound Columns plan (DATA-0183, 03b section M): after the compiled map hydrates an Entity,
/// the row converter fills its claimed properties from exactly its read columns; on every insert and update it sets its
/// write columns, which reach the driver untouched by any codec. One instance per bound plan.
/// </summary>
/// <typeparam name="TEntity">The Entity the converter reads and writes.</typeparam>
internal sealed class RelationalRowTransform<TEntity> : IRelationalRowWriter where TEntity : class
{
    private const string ConverterBindingPrefix = "Converter:";
    private const string ConverterEncodingPrefix = "converter:";
    private const string WriterBindingId = "Converter";

    private readonly EntityRowConverter<TEntity> _converter;
    private readonly string _planId;
    private readonly HashSet<string> _declaredWrites;
    private readonly RelationalPathBinding[] _writeBindings;

    private RelationalRowTransform(
        EntityRowConverter<TEntity> converter,
        RelationalRowConverterBinding binding,
        string planId)
    {
        _converter = converter;
        _planId = planId;
        ConverterType = binding.ConverterType;
        ReadColumns = binding.ReadColumns.ToArray();
        WriteColumns = binding.WriteColumns.ToArray();
        ClaimedProperties = new HashSet<string>(binding.ClaimedProperties, StringComparer.Ordinal);
        _declaredWrites = new HashSet<string>(WriteColumns, StringComparer.OrdinalIgnoreCase);
        var encoding = $"{ConverterEncodingPrefix}{ConverterType.FullName ?? ConverterType.Name}";
        _writeBindings = WriteColumns.Select(column => new RelationalPathBinding(
            $"{ConverterBindingPrefix}{column}",
            MappingPath.Of(column),
            new PhysicalPath(column),
            MappingValueShape.Scalar,
            typeof(object),
            encoding,
            IsIdentity: false)).ToArray();
        BindingIds = _writeBindings.Select(static write => write.BindingId).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The converter type, as declared.</summary>
    public Type ConverterType { get; }

    /// <summary>The columns the converter reads, in catalog spelling.</summary>
    public IReadOnlyList<string> ReadColumns { get; }

    /// <summary>The columns the converter writes, in catalog spelling.</summary>
    public IReadOnlyList<string> WriteColumns { get; }

    /// <summary>The Entity properties the converter produces; no column binds them.</summary>
    public IReadOnlySet<string> ClaimedProperties { get; }

    /// <inheritdoc />
    public IReadOnlySet<string> BindingIds { get; }

    /// <summary>
    /// The transform for <paramref name="binding"/> on plan <paramref name="planId"/>. The binder already refused a
    /// converter that is not an <see cref="EntityRowConverter{TEntity}"/> (<c>converter-type-invalid</c>), so a failed
    /// cast here is a Koan defect.
    /// </summary>
    internal static RelationalRowTransform<TEntity> From(RelationalRowConverterBinding binding, string planId)
    {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        var converter = binding.Converter as EntityRowConverter<TEntity>
            ?? throw new InvalidOperationException(
                $"Koan defect: row converter {binding.ConverterType.FullName} reached the plan of " +
                $"'{typeof(TEntity).FullName}' although it is not an EntityRowConverter of that Entity.");
        return new RelationalRowTransform<TEntity>(converter, binding, planId);
    }

    /// <summary>Fills the claimed properties of <paramref name="entity"/> from exactly the read columns of <paramref name="row"/>.</summary>
    public void Read(IReadOnlyDictionary<string, object?> row, TEntity entity)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(entity);
        var values = new Dictionary<string, object?>(ReadColumns.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var column in ReadColumns)
            values[column] = row.TryGetValue(column, out var raw) && raw is not DBNull ? raw : null;
        _converter.Read(new ReadOnlyDictionary<string, object?>(values), entity);
    }

    /// <inheritdoc />
    public IReadOnlyList<RelationalValue> Write(object entity)
    {
        ArgumentNullException.ThrowIfNull(entity);
        var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        _converter.Write((TEntity)entity, row);

        var missing = WriteColumns.Where(column => !row.ContainsKey(column)).ToArray();
        if (missing.Length != 0)
            throw new MappingValueException(_planId, WriterBindingId,
                $"{SchemaInvestigationCodes.ConverterWriteIncomplete}: row converter {ConverterType.Name} did not set " +
                $"column(s) [{string.Join(", ", missing)}] it declared in WriteColumns. Set every declared column.");

        var undeclared = row.Keys.FirstOrDefault(column => !_declaredWrites.Contains(column));
        if (undeclared is not null)
            throw new MappingValueException(_planId, WriterBindingId,
                $"{SchemaInvestigationCodes.ConverterWriteUndeclared}: row converter {ConverterType.Name} set column " +
                $"'{undeclared}', which is not in WriteColumns. Declare it, or stop writing it.");

        var values = new RelationalValue[_writeBindings.Length];
        for (var index = 0; index < _writeBindings.Length; index++)
            values[index] = new RelationalValue(_writeBindings[index], row[WriteColumns[index]]);
        return values;
    }
}
