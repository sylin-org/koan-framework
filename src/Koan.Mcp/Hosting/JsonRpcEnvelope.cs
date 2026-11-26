using System.Text.Json;
using System.Text.Json.Nodes;

namespace Koan.Mcp.Hosting;

/// <summary>
/// A parsed JSON-RPC request envelope — the transport-agnostic unit every MCP HTTP surface dispatches through
/// <see cref="McpRpcDispatcher"/>. <see cref="TryParse"/> is the single shared parser (AI-0037 — one parse path), so
/// a malformed body is rejected identically on the Streamable endpoint and the legacy <c>/rpc</c> shim.
/// </summary>
public sealed record JsonRpcEnvelope(string Jsonrpc, string Method, JsonNode? Params, JsonNode? Id)
{
    public static bool TryParse(JsonNode? node, out JsonRpcEnvelope envelope, out string? error)
    {
        envelope = default!;
        error = null;

        if (node is not JsonObject obj)
        {
            error = "Payload must be a JSON object.";
            return false;
        }

        if (!obj.TryGetPropertyValue("method", out var methodNode)
            || methodNode is not JsonValue methodVal
            || methodVal.GetValueKind() != JsonValueKind.String
            || methodVal.GetValue<string>() is not { Length: > 0 } method)
        {
            error = "Missing method.";
            return false;
        }

        var jsonRpc = obj.TryGetPropertyValue("jsonrpc", out var rpcNode)
            && rpcNode is JsonValue rpcVal
            && rpcVal.GetValueKind() == JsonValueKind.String
            ? rpcVal.GetValue<string>() ?? "2.0"
            : "2.0";
        var parameters = obj.TryGetPropertyValue("params", out var paramsNode) ? paramsNode : null;
        var id = obj.TryGetPropertyValue("id", out var idNode) ? idNode : null;

        envelope = new JsonRpcEnvelope(jsonRpc, method, parameters, id);
        return true;
    }
}
