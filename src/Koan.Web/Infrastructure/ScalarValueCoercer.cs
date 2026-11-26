using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Koan.Web.Infrastructure;

/// <summary>
/// Coerces scalar query and form text into typed JSON nodes using invariant culture before falling back to JSON/TypeConverter.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class ScalarValueCoercer
{
    public static JsonNode? Coerce(string text, Type type, JsonSerializerOptions options)
    {
        var targetType = Nullable.GetUnderlyingType(type) ?? type;

        if (targetType == typeof(string) || targetType == typeof(object))
            return JsonValue.Create(text);
        if (targetType == typeof(bool))
            return JsonValue.Create(bool.Parse(text));
        if (targetType == typeof(byte))
            return JsonValue.Create(byte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(sbyte))
            return JsonValue.Create(sbyte.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(short))
            return JsonValue.Create(short.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(ushort))
            return JsonValue.Create(ushort.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(int))
            return JsonValue.Create(int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(uint))
            return JsonValue.Create(uint.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(long))
            return JsonValue.Create(long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(ulong))
            return JsonValue.Create(ulong.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture));
        if (targetType == typeof(float))
            return JsonValue.Create(float.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture));
        if (targetType == typeof(double))
            return JsonValue.Create(double.Parse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.InvariantCulture));
        if (targetType == typeof(decimal))
            return JsonValue.Create(decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture));

        try
        {
            var deserialized = JsonSerializer.Deserialize(JsonValue.Create(text)!.ToJsonString(), type, options);
            return JsonSerializer.SerializeToNode(deserialized, type, options);
        }
        catch (JsonException) when (!targetType.IsEnum)
        {
            var converter = TypeDescriptor.GetConverter(targetType);
            if (!converter.CanConvertFrom(typeof(string))) throw;
            var converted = converter.ConvertFromInvariantString(text);
            return JsonSerializer.SerializeToNode(converted, type, options);
        }
    }
}
