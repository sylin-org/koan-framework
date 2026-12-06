using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Core;
using Koan.Data.Core.Scope;

namespace Koan.Data.Relational;

/// <summary>One relational-family conversion between Data's structured value algebra and JSON storage.</summary>
public sealed class RelationalStructuredValueCodec
{
    private readonly JsonSerializerOptions _options;

    public RelationalStructuredValueCodec(IEnumerable<DataScopeField>? scopeFields = null)
    {
        var options = ApplyRealConverters(ComparableScalarEncoding.Apply(new JsonSerializerOptions
        {
            PropertyNamingPolicy = null,
            DictionaryKeyPolicy = null,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            PreferredObjectCreationHandling = JsonObjectCreationHandling.Replace,
            AllowOutOfOrderMetadataProperties = true,
        }, scopeFields));
        options.MakeReadOnly(populateMissingResolver: true);
        _options = options;
    }

    /// <summary>
    /// A member name exactly as <see cref="Serialize"/> spells it inside a stored document, without the surrounding
    /// quotes: the serializer's default encoder writes a quote, a backslash and every character outside its safe
    /// set as an escape. A store that matches a JSON path label against that raw text, rather than the name it
    /// decodes to, must be given this spelling (see <c>RelationalJsonPath</c>). It lives beside the options so the
    /// two cannot drift: giving these options an encoder means passing the same one here.
    /// </summary>
    public static string StoredMemberName(string name) => JsonEncodedText.Encode(name).ToString();

    internal static JsonSerializerOptions ApplyRealConverters(JsonSerializerOptions options)
    {
        if (!options.Converters.Any(static c => c is WholeRealDoubleConverter))
            options.Converters.Add(new WholeRealDoubleConverter());
        if (!options.Converters.Any(static c => c is WholeRealSingleConverter))
            options.Converters.Add(new WholeRealSingleConverter());
        return options;
    }

    public string Serialize(
        object? value,
        bool includeManagedFields = false,
        IReadOnlyDictionary<string, object?>? managedFields = null)
    {
        var node = ToNode(value);
        if (includeManagedFields && node is JsonObject item &&
            (managedFields ?? ManagedFieldWriteScope.Effective) is { Count: > 0 } managed)
        {
            foreach (var pair in managed)
            {
                EntityFamilyStorage.EnsureFieldAvailable(pair.Key, "A framework-managed field");
                item[pair.Key] = ToNode(pair.Value);
            }
        }
        return node?.ToJsonString(_options) ?? "null";
    }

    public object? Deserialize(object? value)
    {
        if (value is null or DBNull) return null;
        var json = value as string ?? value.ToString()
            ?? throw new InvalidDataException("The relational provider returned an empty structured value.");
        using var document = JsonDocument.Parse(json);
        return FromElement(document.RootElement);
    }

    public static object? ReadPath(object? root, IReadOnlyList<string> segments)
    {
        var current = root;
        foreach (var segment in segments)
        {
            if (current is not DataObject item) return null;
            var matches = item.Properties.Where(property =>
                string.Equals(property.Name, segment, StringComparison.Ordinal)).ToArray();
            if (matches.Length > 1)
                throw new InvalidDataException($"Structured value has duplicate property '{segment}'.");
            if (matches.Length == 0) return null;
            current = matches[0].Value;
        }
        return current;
    }

    private JsonNode? ToNode(object? value) => value switch
    {
        null => null,
        JsonNode node => node.DeepClone(),
        DataObject item => ToObject(item),
        DataArray array => new JsonArray(array.Items.Select(ToNode).ToArray()),
        byte[] bytes => JsonValue.Create(Convert.ToBase64String(bytes)),
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), _options)
    };

    private JsonObject ToObject(DataObject value)
    {
        var result = new JsonObject();
        foreach (var property in value.Properties)
        {
            if (result.ContainsKey(property.Name))
                throw new InvalidDataException($"JSON storage cannot preserve duplicate property '{property.Name}'.");
            result[property.Name] = ToNode(property.Value);
        }
        return result;
    }

    private static object? FromElement(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        // A whole number past a long (or a real number) becomes double; decimal members read digits where typed (DATA-0164).
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? (object)integer : element.GetDouble(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Array => new DataArray(element.EnumerateArray().Select(FromElement)),
        JsonValueKind.Object => new DataObject(element.EnumerateObject()
            .Select(property => new DataProperty(property.Name, FromElement(property.Value)))),
        _ => element.GetRawText()
    };

    private sealed class WholeRealDoubleConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetDouble();

        public override void Write(Utf8JsonWriter writer, double value, JsonSerializerOptions options)
        {
            if (!double.IsFinite(value))
            {
                writer.WriteNumberValue(value);
                return;
            }

            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOfAny(['.', 'E', 'e']) < 0)
                writer.WriteRawValue(text + ".0", skipInputValidation: true);
            else
                writer.WriteNumberValue(value);
        }
    }

    private sealed class WholeRealSingleConverter : JsonConverter<float>
    {
        public override float Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetSingle();

        public override void Write(Utf8JsonWriter writer, float value, JsonSerializerOptions options)
        {
            if (!float.IsFinite(value))
            {
                writer.WriteNumberValue(value);
                return;
            }

            var text = value.ToString("R", CultureInfo.InvariantCulture);
            if (text.IndexOfAny(['.', 'E', 'e']) < 0)
                writer.WriteRawValue(text + ".0", skipInputValidation: true);
            else
                writer.WriteNumberValue(value);
        }
    }
}
