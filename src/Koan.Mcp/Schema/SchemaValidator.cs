using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Mcp.Execution;

namespace Koan.Mcp.Schema;

/// <summary>
/// AN11 (docs/assessment/09 §14 — A3, invariant #16) — "did you mean?". Projects a correction for a bad
/// payload from SCHEMA FACTS ONLY (enum members, required fields) by walking the tool's generated input
/// schema against the supplied arguments. It NEVER touches row data / counts / which records exist — the
/// schema-not-rows boundary is walled-means-silent (#6) re-applied to the error channel, so the existence
/// leak the AN-leak fix closed on the read path cannot reopen through validation errors.
/// </summary>
internal static class SchemaValidator
{
    /// <summary>Returns the schema-derived issues for the arguments, or an empty array when they conform.
    /// Each issue is <c>{ field, reason: "enum"|"required", provided?, validValues? }</c>.</summary>
    public static JsonArray Validate(JsonObject schema, JsonObject? instance)
    {
        var issues = new JsonArray();
        Walk(schema, instance ?? new JsonObject(), path: "", issues);
        return issues;
    }

    private static void Walk(JsonObject schema, JsonNode? instance, string path, JsonArray issues)
    {
        // Enum nodes are leaves: a provided scalar must be one of the declared members (case-insensitive,
        // mirroring enum parsing on the bind path so a valid value is never falsely flagged).
        if (schema["enum"] is JsonArray enumArr && instance is JsonValue value && value.GetValueKind() != JsonValueKind.Null)
        {
            var provided = McpJson.AsString(value) ?? string.Empty;
            var member = enumArr.Any(e => string.Equals(McpJson.AsString(e), provided, StringComparison.OrdinalIgnoreCase));
            if (!member)
            {
                issues.Add(new JsonObject
                {
                    ["field"] = path,
                    ["reason"] = "enum",
                    ["provided"] = provided,
                    ["validValues"] = new JsonArray(enumArr.Select(e => JsonValue.Create(McpJson.AsString(e) ?? string.Empty)).ToArray<JsonNode?>())
                });
            }
            return;
        }

        var type = McpJson.AsString(schema["type"]);
        if (string.Equals(type, "object", StringComparison.Ordinal) && schema["properties"] is JsonObject properties)
        {
            var obj = instance as JsonObject ?? new JsonObject();

            if (schema["required"] is JsonArray required)
            {
                foreach (var entry in required)
                {
                    var name = McpJson.AsString(entry);
                    if (string.IsNullOrEmpty(name)) continue;
                    // Case-insensitive presence check (STJ options bind member names case-insensitively).
                    if (!McpJson.TryGetProperty(obj, name, out _, out _))
                    {
                        issues.Add(new JsonObject { ["field"] = Combine(path, name), ["reason"] = "required" });
                    }
                }
            }

            foreach (var property in properties)
            {
                if (!McpJson.TryGetProperty(obj, property.Key, out _, out var child) || child is null) continue;
                if (property.Value is JsonObject childSchema)
                {
                    Walk(childSchema, child, Combine(path, property.Key), issues);
                }
            }
        }
        else if (string.Equals(type, "array", StringComparison.Ordinal) && schema["items"] is JsonObject itemsSchema && instance is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                Walk(itemsSchema, array[i], $"{path}[{i}]", issues);
            }
        }
    }

    private static string Combine(string path, string name) => string.IsNullOrEmpty(path) ? name : $"{path}.{name}";
}
