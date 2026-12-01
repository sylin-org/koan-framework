using System.Globalization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Core;
using Koan.Data.Relational.Mapping;

namespace Koan.Data.Relational.Execution;

public abstract partial class RelationalRepositoryBase<TEntity, TKey>
{
    public async Task<object?> Aggregate(
        QueryDefinition query,
        ScalarAggregateKind kind,
        FieldPath field,
        Type resultType,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(resultType);

        var verb = kind switch
        {
            ScalarAggregateKind.Sum => "SUM",
            ScalarAggregateKind.Average => "AVG",
            ScalarAggregateKind.Min => "MIN",
            ScalarAggregateKind.Max => "MAX",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unsupported scalar aggregate kind.")
        };

        var plan = await BoundPlan(ct).ConfigureAwait(false);
        await Ready(plan, ct).ConfigureAwait(false);

        // F6 (DATA-0183): a property the row converter produces never reaches Mapping.Use.
        if (plan.Columns?.RefuseField(field) is { } claimed)
            throw new NotSupportedException(claimed);
        var binding = plan.Mapping.Use(MappingPath.Of(field.Segments.ToArray()), MappingConsumer.Projection)
            .Bindings.Single();
        // F3 (DATA-0183): Sum/Average need the store to add the stored form faithfully, Min/Max to order it.
        if (plan.Columns?.RefuseAggregate(binding, kind) is { } refusal)
            throw new NotSupportedException(refusal);
        var readExpr = RelationalMappingReads.ReadWithAliases(plan.Dialect, typeof(TEntity), binding);
        var (where, values) = Where(plan, query.Filter);

        var sql = $"SELECT {verb}({readExpr}) FROM {FromTable(plan)}" +
                  (where is null ? string.Empty : $" WHERE {where}");

        await using var session = await OpenSession(ct).ConfigureAwait(false);
        var raw = await ExecuteScalar(session, sql, PositionalParameters(values), ct).ConfigureAwait(false);
        if (raw is null or DBNull) return null;
        if (plan.Columns is null) return ConvertAggregateScalar(raw, resultType);
        return ColumnsAggregateScalar(plan, binding, kind, raw, resultType);
    }

    // A Columns Min/Max returns a stored value, so a coded binding decodes it through its own codec (DATA-0183, 03a
    // section 8). A value nothing recognizes becomes a StoredValueException with no inner chain: .NET's conversion
    // messages quote their input (04 section 2).
    private static object? ColumnsAggregateScalar(
        RelationalEntityPlan<TEntity, TKey> plan,
        MappingBindingPlan binding,
        ScalarAggregateKind kind,
        object raw,
        Type resultType)
    {
        try
        {
            return kind is ScalarAggregateKind.Min or ScalarAggregateKind.Max && binding.Descriptor.Codec is { } codec
                ? codec.Decode(raw)
                : ConvertAggregateScalar(raw, resultType);
        }
        catch (Exception error) when (error is not OperationCanceledException and not StoredValueException)
        {
            throw new StoredValueException(
                typeof(TEntity).Name,
                plan.Mapping.Source,
                AggregateRowKey,
                binding.LogicalPath.ToString(),
                binding.PhysicalPath.Name,
                Convert.ToString(raw, CultureInfo.InvariantCulture) ?? string.Empty,
                inner: null);
        }
    }

    // An aggregate reads no single row, so its decode failure names no row key.
    private const string AggregateRowKey = "(aggregate)";

    private static object? ConvertAggregateScalar(object value, Type targetType)
    {
        var effective = Nullable.GetUnderlyingType(targetType) ?? targetType;
        if (effective.IsInstanceOfType(value))
            return value;

        if (effective.IsEnum)
        {
            return value is string text
                ? EnumStorageEncoding.Parse(text, effective)
                : Enum.ToObject(effective, Convert.ChangeType(value, Enum.GetUnderlyingType(effective), CultureInfo.InvariantCulture)!);
        }

        if (effective == typeof(Guid) && value is string guid)
            return Guid.Parse(guid);

        if (effective == typeof(DateOnly) && value is string date)
            return DateOnly.Parse(date, CultureInfo.InvariantCulture);

        if (effective == typeof(TimeOnly) && value is string time)
            return TimeOnly.Parse(time, CultureInfo.InvariantCulture);

        if (effective == typeof(DateTimeOffset))
        {
            if (value is DateTime dt)
                return new DateTimeOffset(dt.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(dt, DateTimeKind.Utc) : dt);
            if (value is string offset)
                return DateTimeOffset.Parse(offset, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        }

        if (effective == typeof(TimeSpan))
        {
            if (value is string span)
                return TimeSpan.Parse(span, CultureInfo.InvariantCulture);
            if (value is IConvertible ticks)
                return TimeSpan.FromTicks(ticks.ToInt64(CultureInfo.InvariantCulture));
        }

        if (effective == typeof(bool))
        {
            return value switch
            {
                string s when bool.TryParse(s, out var b) => b,
                string s when long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n != 0,
                IConvertible c => c.ToInt64(CultureInfo.InvariantCulture) != 0,
                _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
            };
        }

        return Convert.ChangeType(value, effective, CultureInfo.InvariantCulture);
    }
}
