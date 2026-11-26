using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Koan.Core.Json;

/// <summary>
/// Flatten/expand JSON to/from a normalized dictionary of dotted paths.
/// - Arrays: path[index]
/// - Escape dot in keys using \u002e (literal dot allowed inside key by replacing on expand/flatten)
/// </summary>
public static class JsonPathMapper
{
    private static readonly Regex Indexer = new("^(.*)\\[(\\d+)\\]$", RegexOptions.Compiled);

    public static IDictionary<string, JsonNode?> Flatten(JsonNode? token)
    {
        var dict = new Dictionary<string, JsonNode?>();
        Recurse(token, prefix: null, dict);
        return dict;
    }

    private static void Recurse(JsonNode? token, string? prefix, IDictionary<string, JsonNode?> dict)
    {
        switch (token)
        {
            case JsonObject obj:
                foreach (var prop in obj)
                {
                    var key = Escape(prop.Key);
                    var path = string.IsNullOrEmpty(prefix) ? key : prefix + "." + key;
                    Recurse(prop.Value, path, dict);
                }
                break;
            case JsonArray arr:
                for (int i = 0; i < arr.Count; i++)
                {
                    var path = (prefix ?? "") + "[" + i + "]";
                    Recurse(arr[i], path, dict);
                }
                break;
            default:
                dict[prefix ?? ""] = token?.DeepClone();
                break;
        }
    }

    public static JsonNode? Expand(IDictionary<string, JsonNode?> flat)
    {
        ArgumentNullException.ThrowIfNull(flat);
        var root = new JsonObject();
        foreach (var kvp in flat)
        {
            Apply(root, kvp.Key, kvp.Value);
        }
        return root;
    }

    private static void Apply(JsonObject root, string path, JsonNode? value)
    {
        var segments = path.Split('.', StringSplitOptions.RemoveEmptyEntries);
        JsonNode current = root;
        for (int i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            var m = Indexer.Match(seg);
            if (m.Success)
            {
                var name = Unescape(m.Groups[1].Value);
                var index = int.Parse(m.Groups[2].Value);
                var obj = current as JsonObject ?? throw new InvalidOperationException("Invalid path container");
                if (obj[name] is not JsonArray arr)
                {
                    arr = new JsonArray();
                    obj[name] = arr;
                }
                EnsureSize(arr, index + 1);
                if (i == segments.Length - 1)
                {
                    arr[index] = value?.DeepClone();
                    return;
                }
                if (arr[index] is not JsonObject nextObj)
                {
                    nextObj = new JsonObject();
                    arr[index] = nextObj;
                }
                current = nextObj;
                continue;
            }

            var key = Unescape(seg);
            var asObj = current as JsonObject ?? throw new InvalidOperationException("Invalid path container");
            if (i == segments.Length - 1)
            {
                asObj[key] = value?.DeepClone();
                return;
            }
            if (asObj[key] is not JsonObject child)
            {
                child = new JsonObject();
                asObj[key] = child;
            }
            current = child;
        }
    }

    private static void EnsureSize(JsonArray arr, int size)
    {
        while (arr.Count < size) arr.Add((JsonNode?)null);
    }

    private static string Escape(string key) => key.Replace(".", "\\u002e");
    private static string Unescape(string key) => key.Replace("\\u002e", ".");
}
