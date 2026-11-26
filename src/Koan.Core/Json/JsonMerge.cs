using System.Text.Json.Nodes;

namespace Koan.Core.Json;

public static class JsonMerge
{
    public sealed class JsonMergeOptions
    {
        public ArrayMergeStrategy ArrayStrategy { get; init; } = ArrayMergeStrategy.Union;
        /// <summary>
        /// Optional property name to treat arrays of objects as sets keyed by this property. Only applies when ArrayStrategy is Union.
        /// When provided, merges strong/weak arrays by key: strong wins on conflicts; preserves order from strong and appends unseen from weak.
        /// </summary>
        public string? ArrayObjectKey { get; init; }
    }

    /// <summary>
    /// Merge layers in order of strength: earlier = stronger. Stronger values win on conflicts.
    /// Arrays follow the provided strategy (default Union-by-index).
    /// </summary>
    public static JsonNode? Merge(ArrayMergeStrategy arrayStrategy = ArrayMergeStrategy.Union, params string[] jsonFragments)
    {
        var options = new JsonMergeOptions { ArrayStrategy = arrayStrategy };
        return Merge(options, jsonFragments);
    }

    /// <summary>
    /// Merge with options (non-breaking overload). Earlier layers are stronger. Default behavior matches previous Union behavior.
    /// </summary>
    public static JsonNode? Merge(JsonMergeOptions options, params string[] jsonFragments)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(jsonFragments);

        JsonNode? acc = null;
        var hasAcc = false;
        for (int i = 0; i < jsonFragments.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(jsonFragments[i])) continue;
            var node = JsonNode.Parse(jsonFragments[i]);
            acc = !hasAcc ? node : MergeNodes(acc, node, options);
            hasAcc = true;
        }
        return hasAcc ? acc : new JsonObject();
    }

    private static JsonNode? MergeNodes(JsonNode? strong, JsonNode? weak, JsonMergeOptions options)
    {
        return (strong, weak) switch
        {
            (JsonObject sObj, JsonObject wObj) => MergeObjects(sObj, wObj, options),
            (JsonArray sArr, JsonArray wArr) => MergeArrays(sArr, wArr, options),
            _ => strong?.DeepClone()
        };
    }

    private static JsonObject MergeObjects(JsonObject strong, JsonObject weak, JsonMergeOptions options)
    {
        var result = new JsonObject();
        var names = strong.Select(p => p.Key).Union(weak.Select(p => p.Key), StringComparer.Ordinal);
        foreach (var name in names)
        {
            var hasS = strong.TryGetPropertyValue(name, out var s);
            var hasW = weak.TryGetPropertyValue(name, out var w);
            if (!hasS && hasW)
            {
                result[name] = w?.DeepClone();
            }
            else if (hasS && !hasW)
            {
                result[name] = s?.DeepClone();
            }
            else if (hasS && hasW)
            {
                result[name] = MergeNodes(s, w, options);
            }
        }
        return result;
    }

    private static JsonArray MergeArrays(JsonArray strong, JsonArray weak, JsonMergeOptions options)
    {
        if (options.ArrayStrategy == ArrayMergeStrategy.Replace)
            return (JsonArray)strong.DeepClone();
        if (options.ArrayStrategy == ArrayMergeStrategy.Concat)
        {
            var concat = new JsonArray();
            foreach (var c in strong) concat.Add(c?.DeepClone());
            foreach (var c in weak) concat.Add(c?.DeepClone());
            return concat;
        }

        if (!string.IsNullOrWhiteSpace(options.ArrayObjectKey)
            && AllObjectsWithKey(strong, options.ArrayObjectKey!)
            && AllObjectsWithKey(weak, options.ArrayObjectKey!))
        {
            return UnionByKey(strong, weak, options.ArrayObjectKey!, options);
        }
        return UnionByIndex(strong, weak, options);
    }

    private static bool AllObjectsWithKey(JsonArray arr, string key)
    {
        foreach (var node in arr)
        {
            if (node is not JsonObject o) return false;
            if (!o.TryGetPropertyValue(key, out var val) || val is null) return false;
        }
        return true;
    }

    private static JsonArray UnionByIndex(JsonArray strong, JsonArray weak, JsonMergeOptions options)
    {
        var max = Math.Max(strong.Count, weak.Count);
        var result = new JsonArray();
        for (int i = 0; i < max; i++)
        {
            var inS = i < strong.Count;
            var inW = i < weak.Count;
            if (inS && inW)
            {
                result.Add(MergeNodes(strong[i], weak[i], options));
            }
            else if (inS)
            {
                result.Add(strong[i]?.DeepClone());
            }
            else
            {
                result.Add(weak[i]?.DeepClone());
            }
        }
        return result;
    }

    private static JsonArray UnionByKey(JsonArray strong, JsonArray weak, string key, JsonMergeOptions options)
    {
        var weakMap = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var node in weak)
        {
            var obj = (JsonObject)node!;
            var k = obj[key]!.ToString();
            weakMap[k] = obj;
        }

        var result = new JsonArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var node in strong)
        {
            var sObj = (JsonObject)node!;
            var k = sObj[key]!.ToString();
            if (weakMap.TryGetValue(k, out var wObj))
            {
                result.Add(MergeObjects(sObj, wObj, options));
            }
            else
            {
                result.Add((JsonObject)sObj.DeepClone());
            }
            seen.Add(k);
        }

        foreach (var node in weak)
        {
            var wObj = (JsonObject)node!;
            var k = wObj[key]!.ToString();
            if (!seen.Contains(k))
            {
                result.Add((JsonObject)wObj.DeepClone());
            }
        }
        return result;
    }
}
