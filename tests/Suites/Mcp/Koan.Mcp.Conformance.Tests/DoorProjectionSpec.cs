using System.Linq;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Koan.Mcp.Options;
using Koan.Mcp.Resources;
using Koan.Mcp.TestKit;
using Microsoft.Extensions.DependencyInjection;

namespace Koan.Mcp.Conformance.Tests;

/// <summary>Boots an MCP host exposing the two <c>[Door]</c> entities.</summary>
public sealed class DoorEntityFixture : McpHarnessFixtureBase
{
    protected override void ConfigureMcp(McpServerOptions options)
    {
        options.AllowedEntities.Add("showcase");
        options.AllowedEntities.Add("vaultroom");
    }
}

/// <summary>
/// SEC-0005 (the Door / 09 §8 Wall·Door·Verb) — a <c>[Door]</c> entity discloses a verb the caller cannot invoke as
/// a <c>door</c> (named + how-to-unlock), drift-proof because the <c>needs</c> derives from the same gate that
/// enforces it. A role-gated (privilege) verb stays a silent Wall even with <c>[Door]</c>. STDIO local-trust has no
/// doors (everything is a Verb).
/// </summary>
public sealed class DoorProjectionSpec : IClassFixture<DoorEntityFixture>
{
    private readonly DoorEntityFixture _fx;

    public DoorProjectionSpec(DoorEntityFixture fx) => _fx = fx;

    private EntityCatalogResourceProvider Provider() => new(
        _fx.Services.GetRequiredService<McpEntityRegistry>(),
        _fx.Services.GetRequiredService<Koan.Data.Core.Relationships.IRelationshipMetadata>(),
        _fx.Services.GetRequiredService<Koan.Web.Authorization.IAccessGateCache>(),
        _fx.Services.GetRequiredService<IServiceScopeFactory>());

    private static JsonObject Entity(JsonObject doc, string name)
        => doc["entities"]!.AsArray().OfType<JsonObject>().First(e => e["name"]?.GetValue<string>() == name);

    private static string[] Ops(JsonObject entity, string key)
        => entity[key] is JsonArray arr ? arr.OfType<JsonObject>().Select(x => x["operation"]!.GetValue<string>()).ToArray() : System.Array.Empty<string>();

    [Fact]
    public void A_door_entity_discloses_a_denied_capability_with_its_needs()
    {
        // A concrete anonymous-remote caller (the per-grant path) lacks showcase:write.
        var doc = JsonNode.Parse(Provider().Read(EntityCatalogResourceProvider.ResourceUri, new ClaimsPrincipal(new ClaimsIdentity()))!.Text)!.AsObject();
        var showcase = Entity(doc, "showcase");

        // The open read verb is callable; the gated write is a DOOR, not a wall.
        Ops(showcase, "verbs").Should().Contain("Collection", "read is open → a callable verb");
        var doors = showcase["doors"]!.AsArray();
        var writeDoor = doors.OfType<JsonObject>().First(d => d["operation"]!.GetValue<string>() == "Upsert");
        writeDoor["needs"]!.GetValue<string>().Should().Be("requires scope:showcase:write",
            "the door signpost is the gate's needs — derived from the same gate that enforces it");
    }

    [Fact]
    public void A_role_gated_verb_stays_a_silent_wall_even_with_door()
    {
        var doc = JsonNode.Parse(Provider().Read(EntityCatalogResourceProvider.ResourceUri, new ClaimsPrincipal(new ClaimsIdentity()))!.Text)!.AsObject();
        var vaultroom = Entity(doc, "vaultroom");

        Ops(vaultroom, "doors").Should().NotContain("Delete", "a role/privilege-gated verb is never disclosed as a door (admin is a Wall)");
        Ops(vaultroom, "verbs").Should().NotContain("Delete", "and it is not callable either — it is a silent wall");
    }

    [Fact]
    public async Task Stdio_sees_the_doors_its_anonymous_local_principal_faces()
    {
        // SEC-0017: the raw handler projects for the STDIO principal (anonymous, origin:local), the one its calls run
        // as, so a scope-gated write is a door there too, not a verb that every call would deny.
        var contents = await _fx.ReadResourceAsync(EntityCatalogResourceProvider.ResourceUri);
        var doc = JsonNode.Parse(contents!["text"]!.GetValue<string>())!.AsObject();
        var doors = Entity(doc, "showcase")["doors"]!.AsArray();
        doors.OfType<JsonObject>().Select(d => d["operation"]!.GetValue<string>()).Should().Contain("Upsert");
    }
}
