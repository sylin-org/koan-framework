using System;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Koan.Core.Json;
using Koan.Web.Authorization;

namespace Koan.Mcp.Execution;

/// <summary>Single JSON policy and <see cref="JsonNode"/> helpers for application-owned MCP inputs and outputs.</summary>
internal static class McpJson
{
    internal static readonly JsonSerializerOptions CompactOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions Template = CreateTemplate();

    private static JsonSerializerOptions CreateTemplate()
    {
        var options = KoanJson.CreateWireOptions();
        options.Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>JSON as it was sent: a string that looks like a date stays that string (ARCH-0141).</summary>
    public static JsonNode? Parse(string json) => JsonNode.Parse(json);

    public static string ToCompactJson(JsonNode? node)
        => node is null ? "null" : node.ToJsonString(CompactOptions);

    public static Task<FieldAccess> Prepare(Type rootType, IServiceProvider services,
        ClaimsPrincipal? principal, CancellationToken ct)
        => FieldAccess.Prepare(rootType, services, principal ?? new ClaimsPrincipal(), ct,
            McpFieldPolicy.IsExcludedFromInput, McpFieldPolicy.IsExcludedFromOutput);

    public static JsonSerializerOptions CreateApplicationOptions(FieldAccess access)
        => access.CreateSerializerOptions(Template);

    public static async Task<JsonNode?> FromApplicationObject(object? value, IServiceProvider services,
        ClaimsPrincipal? principal, CancellationToken ct)
    {
        if (value is null) return null;
        // Already-built JSON has no CLR member provenance. Typed results are governed before this boundary.
        if (value is JsonNode node) return node;
        if (value is JsonElement element) return element.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(element.GetRawText());
        if (value is JsonDocument doc) return doc.RootElement.ValueKind == JsonValueKind.Null ? null : JsonNode.Parse(doc.RootElement.GetRawText());
        var access = await Prepare(value.GetType(), services, principal, ct).ConfigureAwait(false);
        return JsonSerializer.SerializeToNode(value, CreateApplicationOptions(access));
    }

    public static bool TryGetProperty(JsonObject? obj, string name, out string actualKey, out JsonNode? value)
    {
        if (obj is not null)
        {
            if (obj.TryGetPropertyValue(name, out value))
            {
                actualKey = name;
                return true;
            }

            foreach (var kv in obj)
            {
                if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
                {
                    actualKey = kv.Key;
                    value = kv.Value;
                    return true;
                }
            }
        }

        actualKey = name;
        value = null;
        return false;
    }

    public static JsonNode? TryGet(JsonObject? obj, string name)
        => TryGetProperty(obj, name, out _, out var value) ? value : null;

    public static bool RemoveCaseInsensitive(JsonObject obj, string name)
    {
        if (TryGetProperty(obj, name, out var actualKey, out _))
        {
            return obj.Remove(actualKey);
        }

        return false;
    }

    public static string? AsString(JsonNode? node)
    {
        if (node is null) return null;
        if (node is JsonValue jv)
        {
            return jv.GetValueKind() switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => jv.GetValue<string>(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => ToCompactJson(jv)
            };
        }
        return ToCompactJson(node);
    }

    public static bool TryGetStrictString(JsonNode? node, out string? value)
    {
        if (node is JsonValue jv && jv.GetValueKind() == JsonValueKind.String)
        {
            value = jv.GetValue<string>();
            return true;
        }
        value = null;
        return false;
    }

    public static bool TryGetBool(JsonNode? node, out bool value)
    {
        if (node is JsonValue jv)
        {
            var kind = jv.GetValueKind();
            if (kind == JsonValueKind.True) { value = true; return true; }
            if (kind == JsonValueKind.False) { value = false; return true; }
            if (kind == JsonValueKind.String && bool.TryParse(jv.GetValue<string>(), out value)) return true;
        }
        value = false;
        return false;
    }

    public static bool TryGetInt32(JsonNode? node, out int value)
    {
        if (node is JsonValue jv)
        {
            var kind = jv.GetValueKind();
            if (kind == JsonValueKind.Number && jv.TryGetValue<int>(out value)) return true;
            if (kind == JsonValueKind.String && int.TryParse(jv.GetValue<string>(), out value)) return true;
        }
        value = 0;
        return false;
    }
}
