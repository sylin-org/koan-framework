using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Data.Abstractions.Instructions;

namespace Koan.Web.PatchOps;

/// <summary>
/// Static helper for normalizing various patch formats (JSON Patch, Merge Patch, Partial JSON)
/// into a unified PatchPayload format.
/// Pure functions with no dependencies - all parameters passed explicitly.
/// Thread-safe by design with no mutable state.
/// </summary>
public static class PatchNormalizer
{
    /// <summary>
    /// Parses an RFC 6902 JSON Patch array payload into a list of <see cref="PatchOp"/> records.
    /// </summary>
    public static IReadOnlyList<PatchOp> ParseJsonPatch(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Array.Empty<PatchOp>();

        var node = JsonNode.Parse(raw);
        if (node is not JsonArray arr)
            throw new JsonException("RFC 6902 JSON Patch document must be a JSON array of operations.");

        var ops = new List<PatchOp>(arr.Count);
        foreach (var item in arr)
        {
            if (item is not JsonObject obj)
                throw new JsonException("Each RFC 6902 JSON Patch operation must be a JSON object.");

            if (!TryGetRequiredString(obj, "op", out var op))
                throw new JsonException("RFC 6902 JSON Patch operation requires a non-empty string 'op'.");

            if (!TryGetString(obj, "path", out var path) || path is null)
                throw new JsonException("RFC 6902 JSON Patch operation requires a string 'path'.");

            string? from = null;
            if (obj.TryGetPropertyValue("from", out var fromNode) && fromNode is not null)
            {
                if (fromNode is not JsonValue fromVal || !fromVal.TryGetValue<string>(out from))
                    throw new JsonException("RFC 6902 JSON Patch operation 'from' must be a string.");
            }

            obj.TryGetPropertyValue("value", out var valueNode);
            ops.Add(new PatchOp(op, path, from, valueNode?.DeepClone()));
        }

        return ops;
    }

    /// <summary>
    /// Normalizes a JSON Patch operation list (RFC 6902) to PatchPayload.
    /// </summary>
    public static PatchPayload<TKey> NormalizeJsonPatch<TKey>(
        TKey id,
        IReadOnlyList<PatchOp> ops,
        PatchOptions options)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(ops);
        return new PatchPayload<TKey>(id, null, null, "json-patch", ops, options);
    }

    /// <summary>
    /// Normalizes a Merge Patch document (RFC 7396) to PatchPayload.
    /// Merge semantics: null values mean "remove field".
    /// </summary>
    public static PatchPayload<TKey> NormalizeMergePatch<TKey>(
        TKey id,
        JsonNode? body,
        PatchOptions options)
        where TKey : notnull
    {
        return NormalizeObjectToOps(id, body, "merge-patch", mergeSemantics: true, options);
    }

    /// <summary>
    /// Normalizes a partial JSON document to PatchPayload.
    /// Partial semantics: null values mean "set to null".
    /// </summary>
    public static PatchPayload<TKey> NormalizePartialJson<TKey>(
        TKey id,
        JsonNode? body,
        PatchOptions options)
        where TKey : notnull
    {
        return NormalizeObjectToOps(id, body, "partial-json", mergeSemantics: false, options);
    }

    private static PatchPayload<TKey> NormalizeObjectToOps<TKey>(
        TKey id,
        JsonNode? body,
        string kindHint,
        bool mergeSemantics,
        PatchOptions options)
        where TKey : notnull
    {
        var ops = new List<PatchOp>();

        void Walk(JsonNode? token, string basePath)
        {
            if (token is JsonObject obj)
            {
                foreach (var p in obj)
                {
                    var path = basePath + "/" + p.Key;
                    if (p.Value is JsonObject)
                    {
                        Walk(p.Value, path);
                    }
                    else if (p.Value is null || p.Value.GetValueKind() == JsonValueKind.Null)
                    {
                        if (mergeSemantics)
                            ops.Add(new PatchOp("remove", path, null, null));
                        else
                            ops.Add(new PatchOp("replace", path, null, null));
                    }
                    else
                    {
                        ops.Add(new PatchOp("replace", path, null, p.Value.DeepClone()));
                    }
                }
            }
            else
            {
                // Primitives/arrays/null at root -> replace entire document path
                ops.Add(new PatchOp("replace", basePath, null, token?.DeepClone()));
            }
        }

        Walk(body, "");

        // Ensure pointers start at root ('/prop')
        ops = ops.Select(o => o with { Path = o.Path.StartsWith('/') ? o.Path : "/" + o.Path.TrimStart('/') }).ToList();

        return new PatchPayload<TKey>(id, null, null, kindHint, ops, options);
    }

    private static bool TryGetRequiredString(JsonObject obj, string key, out string value)
    {
        if (TryGetString(obj, key, out var s) && !string.IsNullOrWhiteSpace(s))
        {
            value = s;
            return true;
        }
        value = string.Empty;
        return false;
    }

    private static bool TryGetString(JsonObject obj, string key, out string? value)
    {
        foreach (var kv in obj)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                if (kv.Value is JsonValue jv && jv.TryGetValue<string>(out var s))
                {
                    value = s;
                    return true;
                }
                value = null;
                return false;
            }
        }
        value = null;
        return false;
    }
}
