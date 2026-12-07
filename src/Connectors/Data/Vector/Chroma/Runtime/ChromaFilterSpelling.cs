using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;

namespace Koan.Data.Vector.Connector.Chroma;

internal sealed class ChromaFilterSpelling : IFilterSpelling<JsonObject>
{
    internal static readonly ChromaFilterSpelling Instance = new();

    private ChromaFilterSpelling()
    {
    }

    public FilterSupport Support { get; } = FilterSupport.Uniform(
        nestedPaths: false,
        ignoreCase: false,
        FilterOperator.Eq, FilterOperator.Ne,
        FilterOperator.Gt, FilterOperator.Gte, FilterOperator.Lt, FilterOperator.Lte,
        FilterOperator.In, FilterOperator.Nin) with
    {
        SupportsNegation = false,
        SupportsNullComparison = false,
        NumericRangeOnly = true
    };

    public JsonObject And(IReadOnlyList<JsonObject> operands) =>
        operands.Count == 1
            ? (JsonObject)operands[0].DeepClone()
            : new JsonObject { ["$and"] = ToArray(operands) };

    public JsonObject Or(IReadOnlyList<JsonObject> operands) =>
        operands.Count == 1
            ? (JsonObject)operands[0].DeepClone()
            : new JsonObject { ["$or"] = ToArray(operands) };

    public JsonObject Not(JsonObject operand)
        => throw new NotSupportedException("Chroma cannot push negation.");

    public JsonObject Eq(FilterField field, object? value, bool ignoreCase)
        => Comparison(field, "$eq", value, ignoreCase);

    public JsonObject Ne(FilterField field, object? value, bool ignoreCase)
        => Comparison(field, "$ne", value, ignoreCase);

    public JsonObject Gt(FilterField field, object? value)
        => Range(field, "$gt", value);

    public JsonObject Gte(FilterField field, object? value)
        => Range(field, "$gte", value);

    public JsonObject Lt(FilterField field, object? value)
        => Range(field, "$lt", value);

    public JsonObject Lte(FilterField field, object? value)
        => Range(field, "$lte", value);

    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Set(field, "$in", values, ignoreCase);

    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Set(field, "$nin", values, ignoreCase);

    internal static void WritePointMetadata(
        Utf8JsonWriter writer,
        string logicalKey,
        string scopeIdentity,
        string? metadataJson,
        DataObject? metadata)
    {
        writer.WriteStartObject();
        writer.WriteString(Infrastructure.Constants.Wire.Id, logicalKey);
        writer.WriteString(Infrastructure.Constants.Wire.Scope, scopeIdentity);
        if (metadataJson is not null)
            writer.WriteString(Infrastructure.Constants.Wire.Metadata, metadataJson);
        if (metadata is not null)
        {
            foreach (var property in metadata.Properties)
            {
                if (property.Value is null or DataObject or DataArray) continue;
                writer.WritePropertyName(Infrastructure.Constants.Wire.Index + "." + property.Name);
                WriteIndexValue(writer, property.Value);
            }
        }
        writer.WriteEndObject();
    }

    internal static JsonObject? ScopeCondition(string scopeIdentity) =>
        string.IsNullOrEmpty(scopeIdentity)
            ? null
            : new JsonObject
            {
                [Infrastructure.Constants.Wire.Scope] = new JsonObject
                {
                    ["$eq"] = scopeIdentity
                }
            };

    internal static JsonObject? CombineWithScope(JsonObject? filter, string scopeIdentity)
    {
        var scope = ScopeCondition(scopeIdentity);
        if (scope is null && filter is null) return null;
        if (scope is null) return (JsonObject)filter!.DeepClone();
        if (filter is null) return scope;
        return new JsonObject
        {
            ["$and"] = new JsonArray(scope, filter.DeepClone())
        };
    }

    internal static JsonObject BuildClearWhere(JsonObject? scopeFilter, string scopeIdentity) =>
        CombineWithScope(scopeFilter, scopeIdentity) ?? new JsonObject
        {
            [Infrastructure.Constants.Wire.Id] = new JsonObject
            {
                ["$ne"] = string.Empty
            }
        };

    private static JsonObject Comparison(FilterField field, string op, object? value, bool ignoreCase)
    {
        if (ignoreCase)
            throw new NotSupportedException($"Chroma does not support case-insensitive comparison on '{field.Path}'.");
        if (value is null)
            throw new NotSupportedException($"Chroma cannot push null comparison on '{field.Path}'.");

        var key = Key(field.Path);
        return new JsonObject
        {
            [key] = new JsonObject
            {
                [op] = ToJsonNode(value)
            }
        };
    }

    private static JsonObject Range(FilterField field, string op, object? value)
    {
        var key = Key(field.Path);
        if (!IsFiniteNumber(value))
            throw new NotSupportedException($"Chroma range '{op}' on '{field.Path}' requires a finite numeric value.");

        return new JsonObject
        {
            [key] = new JsonObject
            {
                [op] = ToJsonNode(value)
            }
        };
    }

    private static JsonObject Set(FilterField field, string op, IReadOnlyList<object> values, bool ignoreCase)
    {
        if (ignoreCase)
            throw new NotSupportedException($"Chroma does not support case-insensitive comparison on '{field.Path}'.");

        var key = Key(field.Path);
        var array = new JsonArray();
        for (var i = 0; i < values.Count; i++)
        {
            if (values[i] is null)
                throw new NotSupportedException($"Chroma cannot push null element in '{op}' on '{field.Path}'.");
            array.Add(ToJsonNode(values[i]));
        }

        return new JsonObject
        {
            [key] = new JsonObject
            {
                [op] = array
            }
        };
    }

    private static JsonArray ToArray(IReadOnlyList<JsonObject> operands)
    {
        var array = new JsonArray();
        for (var i = 0; i < operands.Count; i++)
            array.Add(operands[i].DeepClone());
        return array;
    }

    private static string Key(FieldPath path)
    {
        if (path.Segments.Count != 1 ||
            string.IsNullOrWhiteSpace(path.Segments[0]) ||
            path.Segments[0].Contains('.', StringComparison.Ordinal))
        {
            throw new NotSupportedException($"Chroma cannot address nested or dotted field path '{path}'.");
        }

        return Infrastructure.Constants.Wire.Index + "." + path.Segments[0];
    }

    private static bool IsFiniteNumber(object? value) => value switch
    {
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal => true,
        float single => float.IsFinite(single),
        double dbl => double.IsFinite(dbl),
        _ => false
    };

    private static JsonNode? ToJsonNode(object? value) => value switch
    {
        null => null,
        string text => JsonValue.Create(text),
        bool boolean => JsonValue.Create(boolean),
        sbyte number => JsonValue.Create(number),
        byte number => JsonValue.Create(number),
        short number => JsonValue.Create(number),
        ushort number => JsonValue.Create(number),
        int number => JsonValue.Create(number),
        uint number => JsonValue.Create(number),
        long number => JsonValue.Create(number),
        ulong number => JsonValue.Create(number),
        float number when float.IsFinite(number) => JsonValue.Create(number),
        double number when double.IsFinite(number) => JsonValue.Create(number),
        decimal number => JsonValue.Create(number),
        Guid guid => JsonValue.Create(guid.ToString("D")),
        DateOnly date => JsonValue.Create(date.ToString("O", CultureInfo.InvariantCulture)),
        TimeOnly time => JsonValue.Create(time.ToString("O", CultureInfo.InvariantCulture)),
        DateTime date => JsonValue.Create(date.ToString("O", CultureInfo.InvariantCulture)),
        DateTimeOffset date => JsonValue.Create(date.ToString("O", CultureInfo.InvariantCulture)),
        TimeSpan duration => JsonValue.Create(duration.ToString("c", CultureInfo.InvariantCulture)),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        _ => throw new NotSupportedException($"Chroma cannot serialize filter value type '{value.GetType().FullName}'.")
    };

    private static void WriteIndexValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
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
                    value is null
                        ? "Chroma cannot serialize null metadata value."
                        : $"Chroma cannot serialize value type '{value.GetType().FullName}'.");
        }
    }
}
