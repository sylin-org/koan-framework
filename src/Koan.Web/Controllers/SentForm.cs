using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Core.Commands;
using Koan.Web.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace Koan.Web.Controllers;

/// <summary>
/// A page's form as a declared entity operation reads it (WEB-0088): the JSON object a sender reading JSON would have sent, each field under
/// the name it was sent as and typed as the member it names, so a form and JSON are admitted, written and refused by one path. The fields a
/// form carries for the framework (<see cref="KoanWebConstants.Form"/>) are not among them.
/// </summary>
internal static class SentForm
{
    /// <summary>The members <paramref name="form"/> names as one object: a field naming a member of the entity or of the input of
    /// <paramref name="operation"/> takes that member's type, an empty one being no value where the member is not text, a collection takes
    /// every value sent, and any other field stays the text it was so the operation refuses it by name. A value that cannot be its member's
    /// type is the refusal, naming its field, as it is where it was sent as JSON.</summary>
    public static (JsonObject Words, Reason? Unfit) Words(IFormCollection form, EntityOperation operation, JsonSerializerOptions options)
    {
        var words = new JsonObject();
        foreach (var (name, values) in form)
        {
            if (string.Equals(name, KoanWebConstants.Form.Method, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, KoanWebConstants.Form.Return, StringComparison.OrdinalIgnoreCase)) continue;
            var type = operation.Member(name)?.PropertyType;
            if (type is not null && type != typeof(string) && typeof(IEnumerable).IsAssignableFrom(type))
            {
                var array = new JsonArray();
                foreach (var value in values)
                    array.Add(JsonValue.Create(value));
                words[name] = array;
                continue;
            }

            var text = values.Count > 0 ? values[^1] : null;
            if (type is null || type == typeof(string) || type == typeof(object))
            {
                words[name] = JsonValue.Create(text);
                continue;
            }

            if (string.IsNullOrEmpty(text))
            {
                words[name] = null;
                continue;
            }

            try
            {
                words[name] = CoerceScalar(text, type, options);
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidCastException or ArgumentException or OverflowException or NotSupportedException)
            {
                return (words, EntityOperation.CannotTake(name));
            }
        }
        return (words, null);
    }

    internal static JsonNode? CoerceScalar(string text, Type type, JsonSerializerOptions options)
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

    /// <summary>What <paramref name="form"/> sent, each field with its values, but the method it asked for.</summary>
    public static IReadOnlyDictionary<string, string[]> Fields(IFormCollection form)
        => form.Where(field => !string.Equals(field.Key, KoanWebConstants.Form.Method, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(field => field.Key, field => field.Value.Select(value => value ?? "").ToArray(), StringComparer.Ordinal);
}
