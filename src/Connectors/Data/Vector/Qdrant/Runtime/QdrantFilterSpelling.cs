using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Naming;

namespace Koan.Data.Vector.Connector.Qdrant;

internal sealed class QdrantFilterSpelling : IFilterSpelling<JsonObject>
{
    internal static readonly QdrantFilterSpelling Instance = new();

    private QdrantFilterSpelling()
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

    public JsonObject And(IReadOnlyList<JsonObject> operands)
        => new() { ["must"] = ToArray(operands) };

    public JsonObject Or(IReadOnlyList<JsonObject> operands)
        => new() { ["should"] = ToArray(operands) };

    public JsonObject Not(JsonObject operand)
        => new() { ["must_not"] = new JsonArray(operand.DeepClone()) };

    public JsonObject Eq(FilterField field, object? value, bool ignoreCase)
    {
        var key = Key(field.Path);
        return value is null ? IsEmpty(key) : MatchValue(key, value);
    }

    public JsonObject Ne(FilterField field, object? value, bool ignoreCase)
        => Not(Eq(field, value, ignoreCase));

    public JsonObject Gt(FilterField field, object? value)
        => Range(Key(field.Path), "gt", value);

    public JsonObject Gte(FilterField field, object? value)
        => Range(Key(field.Path), "gte", value);

    public JsonObject Lt(FilterField field, object? value)
        => Range(Key(field.Path), "lt", value);

    public JsonObject Lte(FilterField field, object? value)
        => Range(Key(field.Path), "lte", value);

    public JsonObject In(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => MatchSet(field, values, includeNull: false);

    public JsonObject Nin(FilterField field, IReadOnlyList<object> values, bool ignoreCase)
        => Not(In(field, values, ignoreCase));

    public JsonObject Has(FilterField field, object? value, bool ignoreCase)
    {
        var key = Key(field.Path);
        return value is null ? IsNull(key) : MatchValue(key, value);
    }

    public JsonObject HasAny(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var nonNull = new List<object>(values.Count);
        var hasNull = false;
        foreach (var value in values)
        {
            if (value is null) hasNull = true;
            else nonNull.Add(value);
        }

        if (!hasNull)
            return MatchSet(field, nonNull, includeNull: false);

        var branches = new List<JsonObject>(nonNull.Count + 1);
        if (nonNull.Count > 0)
            branches.Add(MatchSet(field, nonNull, includeNull: false));
        branches.Add(IsNull(Key(field.Path)));
        return branches.Count == 1 ? branches[0] : Or(branches);
    }

    public JsonObject HasAll(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
    {
        var clauses = new JsonObject[values.Count];
        for (var i = 0; i < values.Count; i++)
            clauses[i] = Has(field, values[i], ignoreCase);
        return And(clauses);
    }

    public JsonObject HasNone(FilterField field, IReadOnlyList<object?> values, bool ignoreCase)
        => Not(HasAny(field, values, ignoreCase));

    public JsonObject Size(FilterField field, int size)
    {
        var key = Key(field.Path);
        if (size < 0)
            throw new NotSupportedException($"Qdrant cannot push negative Size '{size}' on '{key}'.");

        return new JsonObject
        {
            ["key"] = key,
            ["values_count"] = new JsonObject
            {
                ["gte"] = size,
                ["lte"] = size
            }
        };
    }

    public JsonObject Exists(FilterField field, bool exists)
    {
        var empty = IsEmpty(Key(field.Path));
        return exists ? Not(empty) : empty;
    }

    internal static void WriteIndex(Utf8JsonWriter writer, DataObject metadata)
    {
        writer.WriteStartObject();
        foreach (var property in metadata.Properties)
        {
            writer.WritePropertyName(property.Name);
            WriteValue(writer, property.Value);
        }
        writer.WriteEndObject();
    }

    internal static JsonObject MatchScope(string scope) =>
        MatchValue(Infrastructure.Constants.Wire.Scope, scope);

    private static JsonObject MatchSet(FilterField field, IReadOnlyList<object> values, bool includeNull)
    {
        if (values.Count == 0 && !includeNull)
            return new JsonObject { ["must_not"] = new JsonArray(new JsonObject()) };

        var key = Key(field.Path);
        if (AllStrings(values) || AllIntegers(values))
        {
            var any = new JsonArray();
            foreach (var value in values)
                any.Add(ToJsonNode(value));

            return new JsonObject
            {
                ["key"] = key,
                ["match"] = new JsonObject
                {
                    ["any"] = any
                }
            };
        }

        var branches = new JsonObject[values.Count];
        for (var i = 0; i < values.Count; i++)
            branches[i] = MatchValue(key, values[i]);
        return branches.Length == 1 ? branches[0] : new JsonObject { ["should"] = ToArray(branches) };
    }

    private static JsonObject MatchValue(string key, object value) =>
        new()
        {
            ["key"] = key,
            ["match"] = new JsonObject
            {
                ["value"] = ToJsonNode(value)
            }
        };

    private static JsonObject Range(string key, string operation, object? value)
    {
        if (value is null)
            throw new NotSupportedException($"Qdrant cannot push null range value on '{key}'.");

        return new JsonObject
        {
            ["key"] = key,
            ["range"] = new JsonObject
            {
                [operation] = ToJsonNode(value)
            }
        };
    }

    private static JsonObject IsEmpty(string key) =>
        new()
        {
            ["is_empty"] = new JsonObject
            {
                ["key"] = key
            }
        };

    private static JsonObject IsNull(string key) =>
        new()
        {
            ["is_null"] = new JsonObject
            {
                ["key"] = key
            }
        };

    private static JsonArray ToArray(IReadOnlyList<JsonObject> operands)
    {
        var array = new JsonArray();
        for (var i = 0; i < operands.Count; i++)
            array.Add(operands[i].DeepClone());
        return array;
    }

    private static string Key(FieldPath path)
    {
        var segments = path.Segments;
        if (segments.Count == 0 || segments.Any(static s => string.IsNullOrWhiteSpace(s) || s.Contains('.', StringComparison.Ordinal)))
            throw new NotSupportedException($"Qdrant cannot address empty or dot-containing field path '{path}'.");

        return Infrastructure.Constants.Wire.Index + "." + string.Join('.', segments);
    }

    private static bool AllStrings(IReadOnlyList<object> values)
    {
        if (values.Count == 0) return false;
        foreach (var value in values)
            if (value is not string) return false;
        return true;
    }

    private static bool AllIntegers(IReadOnlyList<object> values)
    {
        if (values.Count == 0) return false;
        foreach (var value in values)
            if (value is not (sbyte or byte or short or ushort or int or uint or long or ulong)) return false;
        return true;
    }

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
        _ => throw new NotSupportedException($"Qdrant cannot serialize filter value type '{value.GetType().FullName}'.")
    };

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
            case Guid guid: writer.WriteStringValue(guid); break;
            case DateOnly date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeOnly time: writer.WriteStringValue(time.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTime date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case DateTimeOffset date: writer.WriteStringValue(date.ToString("O", CultureInfo.InvariantCulture)); break;
            case TimeSpan duration: writer.WriteStringValue(duration.ToString("c", CultureInfo.InvariantCulture)); break;
            case byte[] bytes: writer.WriteBase64StringValue(bytes); break;
            case DataObject data: WriteIndex(writer, data); break;
            case DataArray array:
                writer.WriteStartArray();
                foreach (var item in array.Items) WriteValue(writer, item);
                writer.WriteEndArray();
                break;
            default:
                throw new NotSupportedException($"Qdrant cannot serialize value type '{value.GetType().FullName}'.");
        }
    }
}
