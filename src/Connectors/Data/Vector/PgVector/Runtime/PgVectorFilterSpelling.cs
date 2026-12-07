using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Npgsql;

namespace Koan.Data.Vector.Connector.PgVector;

internal sealed class PgVectorSqlBindContext(NpgsqlCommand command, string column)
{
    private int _parameter;

    internal string Column { get; } = column;

    internal string Bind(object value)
    {
        var name = $"pf{_parameter++}";
        command.Parameters.AddWithValue(name, value);
        return name;
    }
}

internal sealed record PgVectorSqlFilter(Func<PgVectorSqlBindContext, string> Emit);

internal sealed class PgVectorFilterSpelling : IFilterSpelling<PgVectorSqlFilter>
{
    private const string TypeTag = "__koan_type";
    private const string TaggedValue = "value";

    internal static readonly PgVectorFilterSpelling Instance = new();

    private PgVectorFilterSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: true,
        ignoreCase: false,
        FilterOperator.Eq, FilterOperator.Ne,
        FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
        FilterOperator.In, FilterOperator.Nin,
        FilterOperator.Has, FilterOperator.HasAny, FilterOperator.HasAll, FilterOperator.HasNone,
        FilterOperator.Size, FilterOperator.Exists);

    public PgVectorSqlFilter And(IReadOnlyList<PgVectorSqlFilter> operands) =>
        Group(operands, "AND", identity: "TRUE");

    public PgVectorSqlFilter Or(IReadOnlyList<PgVectorSqlFilter> operands) =>
        Group(operands, "OR", identity: "FALSE");

    public PgVectorSqlFilter Not(PgVectorSqlFilter operand) =>
        new(ctx => $"(NOT {operand.Emit(ctx)})");

    public PgVectorSqlFilter Eq(FilterField field, object? value, bool ignoreCase) =>
        new(ctx => Equal(ctx, PathExpr(ctx, field), value));

    public PgVectorSqlFilter Ne(FilterField field, object? value, bool ignoreCase) =>
        new(ctx => $"(NOT {Equal(ctx, PathExpr(ctx, field), value)})");

    public PgVectorSqlFilter Gt(FilterField field, object? value) =>
        new(ctx => Compare(ctx, PathExpr(ctx, field), ">", value));

    public PgVectorSqlFilter Gte(FilterField field, object? value) =>
        new(ctx => Compare(ctx, PathExpr(ctx, field), ">=", value));

    public PgVectorSqlFilter Lt(FilterField field, object? value) =>
        new(ctx => Compare(ctx, PathExpr(ctx, field), "<", value));

    public PgVectorSqlFilter Lte(FilterField field, object? value) =>
        new(ctx => Compare(ctx, PathExpr(ctx, field), "<=", value));

    public PgVectorSqlFilter In(FilterField field, IReadOnlyList<object> values, bool ignoreCase) =>
        new(ctx => AnyEqual(ctx, PathExpr(ctx, field), values, negate: false));

    public PgVectorSqlFilter Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase) =>
        new(ctx => AnyEqual(ctx, PathExpr(ctx, field), values, negate: true));

    public PgVectorSqlFilter Has(FilterField field, object? value, bool ignoreCase) =>
        new(ctx => Contains(ctx, PathExpr(ctx, field), value));

    public PgVectorSqlFilter HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) =>
        new(ctx => AnyContains(ctx, PathExpr(ctx, field), values, requireAll: false, negate: false));

    public PgVectorSqlFilter HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) =>
        new(ctx => AnyContains(ctx, PathExpr(ctx, field), values, requireAll: true, negate: false));

    public PgVectorSqlFilter HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase) =>
        new(ctx => AnyContains(ctx, PathExpr(ctx, field), values, requireAll: false, negate: true));

    public PgVectorSqlFilter Size(FilterField field, int size) =>
        new(ctx =>
        {
            if (size < 0) return "FALSE";
            var expr = PathExpr(ctx, field);
            var parameter = ctx.Bind(size);
            return $"(CASE WHEN jsonb_typeof({expr}) = 'array' THEN jsonb_array_length({expr}) ELSE 0 END = @{parameter})";
        });

    public PgVectorSqlFilter Exists(FilterField field, bool exists) =>
        new(ctx =>
        {
            var expr = PathExpr(ctx, field);
            var present = $"({expr} IS NOT NULL AND {expr} <> 'null'::jsonb)";
            return exists ? present : $"(NOT {present})";
        });

    internal static string? ToIndexJson(DataObject? metadata)
    {
        if (metadata is null) return null;
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) WriteObject(writer, metadata);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static PgVectorSqlFilter Group(
        IReadOnlyList<PgVectorSqlFilter> operands,
        string op,
        string identity)
    {
        if (operands.Count == 0)
            return new PgVectorSqlFilter(_ => identity);

        return new PgVectorSqlFilter(ctx =>
        {
            var parts = new string[operands.Count];
            for (var i = 0; i < operands.Count; i++)
                parts[i] = operands[i].Emit(ctx);
            return $"({string.Join($" {op} ", parts)})";
        });
    }

    private static string PathExpr(PgVectorSqlBindContext ctx, FilterField field)
    {
        if (field.Path.Segments.Count == 0 || field.Path.Segments.Any(string.IsNullOrWhiteSpace))
            throw new NotSupportedException($"PgVector cannot push empty metadata path '{field.Path}'.");
        var path = ctx.Bind(field.Path.Segments.ToArray());
        return $"({ctx.Column} #> @{path})";
    }

    private static string Equal(PgVectorSqlBindContext ctx, string expression, object? value)
    {
        if (value is null)
            return $"({expression} IS NULL OR {expression} = 'null'::jsonb)";
        var parameter = ctx.Bind(ToJson(value));
        return $"COALESCE({expression} = CAST(@{parameter} AS jsonb), FALSE)";
    }

    private static string Compare(PgVectorSqlBindContext ctx, string expression, string operation, object? value)
    {
        if (value is null)
            return "FALSE";
        if (TryNumber(value, out var number))
        {
            var parameter = ctx.Bind(number);
            return $"COALESCE(CASE WHEN jsonb_typeof({expression}) = 'number' " +
                   $"THEN ({expression} #>> '{{}}')::numeric {operation} @{parameter} ELSE FALSE END, FALSE)";
        }
        if (value is bool boolean)
        {
            var parameter = ctx.Bind(boolean);
            return $"COALESCE(CASE WHEN jsonb_typeof({expression}) = 'boolean' " +
                   $"THEN ({expression} #>> '{{}}')::boolean {operation} @{parameter} ELSE FALSE END, FALSE)";
        }
        if (TryOrderedTag(value, out var type, out var order))
        {
            var typeParameter = ctx.Bind(type);
            var valueParameter = ctx.Bind(order);
            return $"COALESCE(CASE WHEN {expression} ->> '{TypeTag}' = @{typeParameter} " +
                   $"THEN ({expression} ->> '{TaggedValue}')::numeric {operation} @{valueParameter} " +
                   "ELSE FALSE END, FALSE)";
        }
        if (value is string text)
        {
            var parameter = ctx.Bind(text);
            return $"COALESCE(jsonb_typeof({expression}) = 'string' AND (({expression} #>> '{{}}') COLLATE \"C\" {operation} @{parameter}), FALSE)";
        }
        return "FALSE";
    }

    private static string AnyEqual(
        PgVectorSqlBindContext ctx,
        string expression,
        IReadOnlyList<object> values,
        bool negate)
    {
        var match = values.Count == 0
            ? "FALSE"
            : $"({string.Join(" OR ", values.Select(value => Equal(ctx, expression, value)))})";
        return negate ? $"(NOT {match})" : match;
    }

    private static string Contains(PgVectorSqlBindContext ctx, string expression, object? value)
    {
        var parameter = ctx.Bind(ToJson(value));
        return $"COALESCE(jsonb_typeof({expression}) = 'array' AND {expression} @> jsonb_build_array(CAST(@{parameter} AS jsonb)), FALSE)";
    }

    private static string AnyContains(
        PgVectorSqlBindContext ctx,
        string expression,
        IReadOnlyList<object?> values,
        bool requireAll,
        bool negate)
    {
        var identity = requireAll ? "TRUE" : "FALSE";
        var operation = requireAll ? " AND " : " OR ";
        var match = values.Count == 0
            ? identity
            : $"({string.Join(operation, values.Select(value => Contains(ctx, expression, value)))})";
        return negate ? $"(NOT {match})" : match;
    }

    private static bool TryNumber(object value, out decimal number)
    {
        switch (value)
        {
            case float item when float.IsFinite(item):
                number = Convert.ToDecimal(item, CultureInfo.InvariantCulture);
                return true;
            case double item when double.IsFinite(item):
                number = Convert.ToDecimal(item, CultureInfo.InvariantCulture);
                return true;
            case sbyte or byte or short or ushort or int or uint or long or ulong or decimal:
                number = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                return true;
            default:
                number = default;
                return false;
        }
    }

    private static bool TryOrderedTag(object value, out string type, out long order)
    {
        (type, order) = value switch
        {
            DateOnly item => ("date", item.DayNumber),
            TimeOnly item => ("time", item.Ticks),
            DateTime item => ("datetime", item.Ticks),
            DateTimeOffset item => ("datetimeoffset", item.UtcDateTime.Ticks),
            TimeSpan item => ("timespan", item.Ticks),
            _ => (string.Empty, 0L)
        };
        return type.Length > 0;
    }

    private static string ToJson(object? value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer)) WriteValue(writer, value);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static void WriteObject(Utf8JsonWriter writer, DataObject value)
    {
        writer.WriteStartObject();
        foreach (var property in value.Properties)
        {
            writer.WritePropertyName(property.Name);
            WriteValue(writer, property.Value);
        }
        writer.WriteEndObject();
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNullValue(); break;
            case string text: writer.WriteStringValue(text); break;
            case bool boolean: writer.WriteBooleanValue(boolean); break;
            case sbyte number: writer.WriteNumberValue(number); break;
            case byte number: writer.WriteNumberValue(number); break;
            case short number: writer.WriteNumberValue(number); break;
            case ushort number: writer.WriteNumberValue(number); break;
            case int number: writer.WriteNumberValue(number); break;
            case uint number: writer.WriteNumberValue(number); break;
            case long number: writer.WriteNumberValue(number); break;
            case ulong number: writer.WriteNumberValue(number); break;
            case float number when float.IsFinite(number): writer.WriteNumberValue(number); break;
            case double number when double.IsFinite(number): writer.WriteNumberValue(number); break;
            case decimal number: writer.WriteNumberValue(number); break;
            case Guid guid: WriteTagged(writer, "guid", guid.ToString("D")); break;
            case DateOnly date: WriteTagged(writer, "date", date.DayNumber); break;
            case TimeOnly time: WriteTagged(writer, "time", time.Ticks); break;
            case DateTime date: WriteTagged(writer, "datetime", date.Ticks); break;
            case DateTimeOffset date: WriteTagged(writer, "datetimeoffset", date.UtcDateTime.Ticks); break;
            case TimeSpan duration: WriteTagged(writer, "timespan", duration.Ticks); break;
            case byte[] bytes: WriteTagged(writer, "bytes", Convert.ToBase64String(bytes)); break;
            case DataObject data: WriteObject(writer, data); break;
            case DataArray array:
                writer.WriteStartArray();
                foreach (var item in array.Items) WriteValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                throw new NotSupportedException($"PgVector cannot serialize metadata value type '{value.GetType().FullName}'.");
        }
    }

    private static void WriteTagged(Utf8JsonWriter writer, string type, string value)
    {
        writer.WriteStartObject();
        writer.WriteString(TypeTag, type);
        writer.WriteString(TaggedValue, value);
        writer.WriteEndObject();
    }

    private static void WriteTagged(Utf8JsonWriter writer, string type, long value)
    {
        writer.WriteStartObject();
        writer.WriteString(TypeTag, type);
        writer.WriteNumber(TaggedValue, value);
        writer.WriteEndObject();
    }
}
