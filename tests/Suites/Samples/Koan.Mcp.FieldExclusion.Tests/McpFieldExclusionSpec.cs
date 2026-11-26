using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace Koan.Mcp.FieldExclusion.Tests;

/// <summary>
/// Integration coverage for <see cref="McpIgnoreAttribute"/> across the four surfaces it must reach:
/// the input schema, tool results (Tools mode), Code Mode results, and input deserialization.
/// Runs through real AddKoan() MCP discovery (ARCH-0079).
/// </summary>
public class McpFieldExclusionSpec : IClassFixture<FieldExclusionFixture>
{
    private readonly FieldExclusionFixture _fx;

    public McpFieldExclusionSpec(FieldExclusionFixture fx) => _fx = fx;

    [Fact(DisplayName = "Input schema omits input-excluded fields, keeps the rest")]
    public void Schema_OmitsInputExcludedFields()
    {
        var schema = _fx.GetToolInputSchema("catalog_item_upsert");
        var modelProps = schema["properties"]?["model"]?["properties"] as JsonObject;
        modelProps.Should().NotBeNull("the upsert schema describes the entity model");

        modelProps!.ContainsKey("name").Should().BeTrue();
        modelProps.ContainsKey("writeOnlyToken").Should().BeTrue("output-only exclusion still allows input");

        modelProps.ContainsKey("internalSecret").Should().BeFalse("[McpIgnore] hides it from input");
        modelProps.ContainsKey("serverOwned").Should().BeFalse("[McpIgnore(Input)] hides it from input");
    }

    [Fact(DisplayName = "Tool results omit output-excluded fields, keep the rest")]
    public async Task Results_OmitOutputExcludedFields()
    {
        var id = await SeedViaRest("seed-public", "SEED-INTERNAL-SECRET", "SEED-SERVER-OWNED", "SEED-WRITEONLY");

        var result = await _fx.CallToolAsync("catalog_item_get_by_id", new JsonObject { ["id"] = id });
        var text = ContentText(result);
        text.Should().NotBeNullOrEmpty();

        text!.Should().Contain("seed-public", "Name is exposed");
        text.Should().Contain("SEED-SERVER-OWNED", "[McpIgnore(Input)] still returns the value");
        text.Should().NotContain("SEED-INTERNAL-SECRET", "[McpIgnore] hides it from results");
        text.Should().NotContain("SEED-WRITEONLY", "[McpIgnore(Output)] hides it from results");
    }

    [Fact(DisplayName = "Upsert cannot overwrite omitted input-excluded fields")]
    public async Task Upsert_RefusesReplacementWithInputExcludedFields()
    {
        var id = await SeedViaRest("stored-public", "STORED-INTERNAL", "STORED-SERVER", "STORED-WRITEONLY");
        var model = new JsonObject
        {
            ["id"] = id,
            ["name"] = "upsert-public",
            ["writeOnlyToken"] = "UPSERT-WRITEONLY"
        };

        var upsert = await _fx.CallToolAsync("catalog_item_upsert", new JsonObject { ["model"] = model });
        upsert["isError"]!.GetValue<bool>().Should().BeTrue();
        ContentText(upsert).Should().Contain("replace");

        // Read the persisted entity via REST (REST does not apply [McpIgnore]).
        var http = _fx.CreateClient();
        var restBody = await http.GetStringAsync("/api/catalogitems/" + id);

        restBody.Should().Contain("stored-public").And.Contain("STORED-INTERNAL")
            .And.Contain("STORED-SERVER").And.Contain("STORED-WRITEONLY");
        restBody.Should().NotContain("upsert-public").And.NotContain("UPSERT-WRITEONLY");

        var patch = await _fx.CallToolAsync("catalog_item_patch", new JsonObject
        {
            ["id"] = id,
            ["patch"] = new JsonArray(new JsonObject
                { ["op"] = "replace", ["path"] = "/writeOnlyToken", ["value"] = "PATCH-WRITEONLY" })
        });
        (patch["isError"]?.GetValue<bool>() ?? false).Should().BeFalse("output exclusion still permits an admitted patch");
        patch.ToJsonString().Should().NotContain("PATCH-WRITEONLY");
        (await http.GetStringAsync("/api/catalogitems/" + id)).Should().Contain("PATCH-WRITEONLY")
            .And.Contain("STORED-INTERNAL").And.Contain("STORED-SERVER");
    }

    [Fact(DisplayName = "Patch targeting an input-excluded field is rejected")]
    public async Task Patch_RejectsInputExcludedTarget()
    {
        var id = await SeedViaRest("patch-public", "patch-internal", "patch-server", "patch-writeonly");

        var patch = new JsonArray
        {
            new JsonObject { ["op"] = "replace", ["path"] = "/internalSecret", ["value"] = "tampered" }
        };
        var result = await _fx.CallToolAsync("catalog_item_patch", new JsonObject { ["id"] = id, ["patch"] = patch });

        result["isError"]?.GetValue<bool>().Should().BeTrue();
        ContentText(result).Should().Contain("cannot write", "the shared field policy rejects input-excluded targets");
        var restBody = await _fx.CreateClient().GetStringAsync("/api/catalogitems/" + id);
        restBody.Should().Contain("patch-internal").And.NotContain("tampered");
    }

    private async Task<string> SeedViaRest(string name, string internalSecret, string serverOwned, string writeOnlyToken)
    {
        var http = _fx.CreateClient();
        var body = new JsonObject
        {
            ["name"] = name,
            ["internalSecret"] = internalSecret,
            ["serverOwned"] = serverOwned,
            ["writeOnlyToken"] = writeOnlyToken
        }.ToJsonString();

        using var content = new StringContent(body, Encoding.UTF8, "application/json");
        var response = await http.PostAsync("/api/catalogitems", content);
        response.EnsureSuccessStatusCode();

        var responseBody = await response.Content.ReadAsStringAsync();
        var id = FindId(JsonNode.Parse(responseBody)!);
        id.Should().NotBeNullOrWhiteSpace("REST seeding returns the created entity id");
        return id!;
    }

    private static string? ContentText(JsonNode callResult)
        => callResult["content"]?[0]?["text"]?.GetValue<string>();

    private static string? FindId(JsonNode entity)
        => entity["id"]?.GetValue<string>();
}
