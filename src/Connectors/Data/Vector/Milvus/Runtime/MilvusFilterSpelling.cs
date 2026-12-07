using System.Globalization;
using System.Text;
using System.Text.Json;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Connector.Milvus;

internal sealed class MilvusFilterSpelling : IFilterSpelling<string>
{
    internal static readonly MilvusFilterSpelling Instance = new();

    private MilvusFilterSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: true,
        ignoreCase: false,
        FilterOperator.Eq,
        FilterOperator.Ne,
        FilterOperator.In,
        FilterOperator.Nin,
        FilterOperator.Has,
        FilterOperator.HasAny,
        FilterOperator.HasAll,
        FilterOperator.HasNone,
        FilterOperator.Exists) with
    {
        SupportsNegation = false
    };

    public string And(IReadOnlyList<string> operands) =>
        operands.Count == 1
            ? operands[0]
            : $"({string.Join(" and ", operands)})";

    public string Or(IReadOnlyList<string> operands) =>
        operands.Count == 1
            ? operands[0]
            : $"({string.Join(" or ", operands)})";

    public string Not(string operand) =>
        throw new NotSupportedException("Milvus cannot push negation.");

    public string Eq(FilterField field, object? value, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        var path = JsonPath(field.Path);
        return value is null
            ? $"({path} is null)"
            : $"{path} == {FormatLiteral(value)}";
    }

    public string Ne(FilterField field, object? value, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        var path = JsonPath(field.Path);
        return value is null
            ? $"({path} is not null)"
            : $"({path} is null or {path} != {FormatLiteral(value)})";
    }

    public string In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        var path = JsonPath(field.Path);
        var (hasNull, literals) = PartitionValues(values);
        if (literals.Count == 0)
            return hasNull ? $"({path} is null)" : FalseExpression();

        var set = $"{path} in [{string.Join(", ", literals)}]";
        return hasNull ? $"({path} is null or {set})" : set;
    }

    public string Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        var path = JsonPath(field.Path);
        var (hasNull, literals) = PartitionValues(values);
        if (literals.Count == 0)
            return hasNull ? $"({path} is not null)" : TrueExpression();

        var notIn = $"{path} not in [{string.Join(", ", literals)}]";
        return hasNull
            ? $"({path} is not null and {notIn})"
            : $"({path} is null or {notIn})";
    }

    public string Has(FilterField field, object? value, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        var path = JsonPath(field.Path);
        return value is null
            ? $"json_contains({path}, null)"
            : $"json_contains({path}, {FormatLiteral(value)})";
    }

    public string HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        if (values.Count == 0) return FalseExpression();
        var path = JsonPath(field.Path);
        return $"json_contains_any({path}, [{FormatArray(values)}])";
    }

    public string HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        if (values.Count == 0) return TrueExpression();
        var path = JsonPath(field.Path);
        return $"json_contains_all({path}, [{FormatArray(values)}])";
    }

    public string HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        EnsureCaseSensitive(field, ignoreCase);
        if (values.Count == 0) return TrueExpression();
        var path = JsonPath(field.Path);
        return $"({path} is null or not json_contains_any({path}, [{FormatArray(values)}]))";
    }

    public string Exists(FilterField field, bool exists)
    {
        var path = JsonPath(field.Path);
        return exists ? $"({path} is not null)" : $"({path} is null)";
    }

    internal static string? CombineWithScope(string? filter, string scopeIdentity)
    {
        var scope = ScopeCondition(scopeIdentity);
        if (scope is null && filter is null) return null;
        if (scope is null) return filter;
        if (filter is null) return scope;
        return $"({scope}) and ({filter})";
    }

    internal static string BuildClearFilter(string? scopeFilter, string scopeIdentity) =>
        CombineWithScope(scopeFilter, scopeIdentity) ?? TrueExpression();

    internal static string? ScopeCondition(string scopeIdentity) =>
        string.IsNullOrEmpty(scopeIdentity)
            ? null
            : $"{Infrastructure.Constants.Wire.Scope} == {FormatStringLiteral(scopeIdentity)}";

    internal static string FormatStringLiteral(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < ' ')
                        sb.Append("\\u").Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(ch);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    internal static void WriteFilterJson(Utf8JsonWriter writer, DataObject? metadata)
    {
        writer.WriteStartObject();
        if (metadata is not null)
        {
            foreach (var property in metadata.Properties)
            {
                writer.WritePropertyName(property.Name);
                WriteFilterValue(writer, property.Value);
            }
        }
        writer.WriteEndObject();
    }

    private static void WriteFilterValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null: writer.WriteNullValue(); break;
            case DataObject data:
                writer.WriteStartObject();
                foreach (var property in data.Properties)
                {
                    writer.WritePropertyName(property.Name);
                    WriteFilterValue(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case DataArray array:
                writer.WriteStartArray();
                foreach (var item in array.Items) WriteFilterValue(writer, item);
                writer.WriteEndArray();
                break;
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
            case Guid guid: writer.WriteStringValue(guid); break;
            case DateOnly date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeOnly time: writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTime date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeSpan duration: writer.WriteStringValue(duration.ToString("c", CultureInfo.InvariantCulture)); break;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); break;
            default:
                throw new NotSupportedException(
                    $"Milvus cannot serialize metadata value type '{value.GetType().FullName}'.");
        }
    }

    private static string JsonPath(FieldPath path)
    {
        if (path.Segments.Count == 0)
            throw new NotSupportedException("Milvus filter path cannot be empty.");

        var sb = new StringBuilder(Infrastructure.Constants.Wire.Metadata);
        foreach (var segment in path.Segments)
        {
            if (string.IsNullOrWhiteSpace(segment))
                throw new NotSupportedException($"Milvus cannot address empty segment in path '{path}'.");
            sb.Append('[').Append(FormatStringLiteral(segment)).Append(']');
        }
        return sb.ToString();
    }

    private static (bool HasNull, List<string> Literals) PartitionValues(IReadOnlyList<object> values)
    {
        var hasNull = false;
        var literals = new List<string>(values.Count);
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is null) hasNull = true;
            else literals.Add(FormatLiteral(values[i]));
        }
        return (hasNull, literals);
    }

    private static string FormatArray(IReadOnlyList<object?> values)
    {
        var items = new string[values.Count];
        for (var i = 0; i < values.Count; i++)
            items[i] = values[i] is null ? "null" : FormatLiteral(values[i]!);
        return string.Join(", ", items);
    }

    private static string FormatLiteral(object value) => value switch
    {
        string text => FormatStringLiteral(text),
        bool boolean => boolean ? "true" : "false",
        sbyte number => number.ToString(CultureInfo.InvariantCulture),
        byte number => number.ToString(CultureInfo.InvariantCulture),
        short number => number.ToString(CultureInfo.InvariantCulture),
        ushort number => number.ToString(CultureInfo.InvariantCulture),
        int number => number.ToString(CultureInfo.InvariantCulture),
        uint number => number.ToString(CultureInfo.InvariantCulture),
        long number => number.ToString(CultureInfo.InvariantCulture),
        ulong number => number.ToString(CultureInfo.InvariantCulture),
        float number when float.IsFinite(number) => number.ToString("R", CultureInfo.InvariantCulture),
        double number when double.IsFinite(number) => number.ToString("R", CultureInfo.InvariantCulture),
        decimal number => number.ToString(CultureInfo.InvariantCulture),
        Guid guid => FormatStringLiteral(guid.ToString("D")),
        DateOnly date => FormatStringLiteral(date.ToString("O", CultureInfo.InvariantCulture)),
        TimeOnly time => FormatStringLiteral(time.ToString("O", CultureInfo.InvariantCulture)),
        DateTime date => FormatStringLiteral(date.ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset date => FormatStringLiteral(date.ToString("O", CultureInfo.InvariantCulture)),
        TimeSpan duration => FormatStringLiteral(duration.ToString("c", CultureInfo.InvariantCulture)),
        byte[] bytes => FormatStringLiteral(Convert.ToBase64String(bytes)),
        _ => throw new NotSupportedException(
            $"Milvus cannot format filter value type '{value.GetType().FullName}'.")
    };

    private static string TrueExpression() => $"{Infrastructure.Constants.Wire.Id} != \"\"";
    private static string FalseExpression() => $"{Infrastructure.Constants.Wire.Id} == \"\"";

    private static void EnsureCaseSensitive(FilterField field, bool ignoreCase)
    {
        if (ignoreCase)
            throw new NotSupportedException($"Milvus does not support case-insensitive comparison on '{field.Path}'.");
    }
}
