using System.Text.Json;
using System.Text.Json.Nodes;
using Koan.Mcp.Hosting;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>
/// The STDIO transport frames JSON-RPC and MCP payloads with unified System.Text.Json options,
/// ensuring <see cref="JsonObject"/> schemas and tool-call arguments serialize and round-trip cleanly.
/// </summary>
public sealed class StdioWireFormatSpec
{
    // The exact options the STDIO dispatcher frames messages with.
    private static JsonSerializerOptions WireOptions() => StreamJsonRpcTransportDispatcher.WireSerializerOptions;

    [Fact]
    public void Tool_call_arguments_survive_the_wire()
    {
        const string json = """
        {"name":"book_upsert","arguments":{"model":{"title":"Fix Verification","status":"Unread"}}}
        """;

        var parameters = JsonSerializer.Deserialize<McpRpcHandler.ToolsCallParams>(json, WireOptions());

        Assert.NotNull(parameters);
        Assert.Equal("book_upsert", parameters!.Name);
        Assert.NotNull(parameters.Arguments);
        Assert.Equal("Fix Verification", (string?)parameters.Arguments!["model"]?["title"]);
    }

    [Fact]
    public void Absent_arguments_stay_null()
    {
        var parameters = JsonSerializer.Deserialize<McpRpcHandler.ToolsCallParams>(
            """{"name":"book_collection"}""", WireOptions());

        Assert.NotNull(parameters);
        Assert.Null(parameters!.Arguments);
    }

    [Fact]
    public void A_json_object_serializes_as_its_value_not_its_internals()
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject { ["title"] = new JsonObject { ["type"] = "string" } }
        };

        var written = JsonSerializer.Serialize(schema, WireOptions());

        Assert.Contains("\"type\":\"object\"", written);
        Assert.Contains("\"title\"", written);
        Assert.DoesNotContain("[[", written);
    }

    [Fact]
    public void A_json_object_round_trips()
    {
        var original = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } };

        var written = JsonSerializer.Serialize(original, WireOptions());
        var read = JsonSerializer.Deserialize<JsonObject>(written, WireOptions());

        Assert.NotNull(read);
        Assert.False((bool)read!["tools"]!["listChanged"]!);
    }
}
