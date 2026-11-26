using System.Text.Json;
using System.Text.Json.Nodes;

namespace Koan.Core.Json;

public static class JsonExtensions
{
    private static readonly JsonSerializerOptions CanonicalWriterOptions = new() { WriteIndented = false };

    public static string ToJson(this object? source, JsonSerializerOptions? options = null)
        => JsonSerializer.Serialize(source, options ?? JsonDefaults.Options);

    public static T? FromJson<T>(this string json, JsonSerializerOptions? options = null)
        => JsonSerializer.Deserialize<T>(json, options ?? JsonDefaults.Options);

    public static bool TryFromJson<T>(this string json, out T? value, JsonSerializerOptions? options = null)
    {
        try
        {
            value = JsonSerializer.Deserialize<T>(json, options ?? JsonDefaults.Options);
            return true;
        }
        catch
        {
            value = default;
            return false;
        }
    }

    public static object? FromJson(this string json, Type type, JsonSerializerOptions? options = null)
        => JsonSerializer.Deserialize(json, type, options ?? JsonDefaults.Options);

    public static bool TryFromJson(this string json, Type type, out object? value, JsonSerializerOptions? options = null)
    {
        try
        {
            value = JsonSerializer.Deserialize(json, type, options ?? JsonDefaults.Options);
            return true;
        }
        catch
        {
            value = null;
            return false;
        }
    }

    /// <summary>
    /// Produce a canonical JSON string: objects have properties sorted by name (with non-arrays before arrays),
    /// no whitespace. Arrays keep their original order; values are recursively normalized.
    /// </summary>
    public static string ToCanonicalJson(this string json)
    {
        var node = JsonNode.Parse(json);
        return ToCanonicalJson(node);
    }

    public static string ToCanonicalJson(this JsonNode? node)
    {
        var normalized = Normalize(node);
        return normalized is null ? "null" : normalized.ToJsonString(CanonicalWriterOptions);
    }

    private static JsonNode? Normalize(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonObject obj:
            {
                var props = obj
                    .Select(kvp => new KeyValuePair<string, JsonNode?>(kvp.Key, Normalize(kvp.Value)))
                    .OrderBy(kvp => kvp.Value is JsonArray ? 1 : 0)
                    .ThenBy(kvp => kvp.Key, StringComparer.Ordinal);
                var sorted = new JsonObject();
                foreach (var kvp in props)
                    sorted[kvp.Key] = kvp.Value;
                return sorted;
            }
            case JsonArray arr:
            {
                var normArr = new JsonArray();
                foreach (var item in arr)
                    normArr.Add(Normalize(item));
                return normArr;
            }
            default:
                return node.DeepClone();
        }
    }
}
